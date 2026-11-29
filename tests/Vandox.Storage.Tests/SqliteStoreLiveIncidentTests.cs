using System.Text.Json;

using Microsoft.Data.Sqlite;

using Vandox.Core.Incidents;
using Vandox.Core.Model;
using Vandox.Core.Signatures;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for the live incident members of <see cref="SqliteStore"/>: the cursor, the touches of the agent's records and the incident windows
/// </summary>
[TestClass]
public class SqliteStoreLiveIncidentTests
{
    #region Constants

    private const string KillTail = "Killed process 4242 (mariadbd) total-vm:8400000kB, anon-rss:7400000kB, file-rss:0kB, shmem-rss:0kB, UID:110 pgtables:14600kB oom_score_adj:0";

    private const string Prefix = "[123456.789105] ";

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A new database has no cursor and the highest ID 0, and the highest ID counts the records of every origin.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task SqliteStoreLiveIncidentProgressHasNoCursorAndCountsEveryOrigin()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        // Act
        var empty = await store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        await WriteAsync(store, Samples.Log(RecordOrigin.Agent, 1, 0, "agent line"));
        await WriteAsync(store, Samples.Log(RecordOrigin.Import, 0, 1, "imported line"));

        var written = await store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        // Assert
        Assert.IsNull(empty.AfterId, "no cursor on a new database");
        Assert.AreEqual(0L, empty.HighestId, "no record");
        Assert.IsNull(written.AfterId, "writing records sets no cursor");
        Assert.AreEqual(2L, written.HighestId, "the imported record is the highest");
    }

    /// <summary>
    /// A saved cursor is read back, replaced by the next save and kept when the database is opened again.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task SqliteStoreLiveIncidentProgressSaveKeepsCursorAcrossReopen()
    {
        // Arrange
        using var directory = new TempDirectory();

        long? first;
        long? second;

        await using (var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken))
        {
            await WriteAsync(store, Samples.Log(RecordOrigin.Agent, 1, 0, "one"), Samples.Log(RecordOrigin.Agent, 2, 1, "two"), Samples.Log(RecordOrigin.Agent, 3, 2, "three"));

            // Act
            await store.SaveLiveIncidentProgressAsync(2, TestContext.CancellationToken);

            first = (await store.LiveIncidentProgressAsync(TestContext.CancellationToken)).AfterId;

            await store.SaveLiveIncidentProgressAsync(3, TestContext.CancellationToken);

            second = (await store.LiveIncidentProgressAsync(TestContext.CancellationToken)).AfterId;
        }

        await using var reopened = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var afterReopen = await reopened.LiveIncidentProgressAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(2L, first, "the first save");
        Assert.AreEqual(3L, second, "the second save replaces the first");
        Assert.AreEqual(3L, afterReopen.AfterId, "the cursor survives opening the database again");
        Assert.AreEqual(3L, afterReopen.HighestId, "the highest ID");
    }

    /// <summary>
    /// A touch is a record of origin agent above the cursor, in ID order, up to the limit; an import, a backend record and the cursor's own ID are no touches.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task SqliteStoreLiveIncidentTouchesAreAgentRecordsAboveCursor()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, Samples.Log(RecordOrigin.Agent, 1, 0, "agent line"));
        await WriteAsync(store, Samples.Log(RecordOrigin.Import, 0, 1, "imported line"));
        await WriteAsync(store, Samples.Metric(RecordOrigin.Agent, 2, 2, "load1"));
        await WriteAsync(store, Samples.Log(RecordOrigin.Backend, 0, 3, "backend line"));
        await WriteAsync(store, AgentGap(3, Samples.Base, Samples.Base.AddMinutes(-30), Samples.Base.AddMinutes(-10)));
        await WriteAsync(store, KernelKill(4, 5));

        // Act
        var all = await store.IncidentTouchesAsync(Touches(0, 6, 1000), TestContext.CancellationToken);
        var above = await store.IncidentTouchesAsync(Touches(1, 6, 1000), TestContext.CancellationToken);
        var limited = await store.IncidentTouchesAsync(Touches(0, 6, 2), TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual([1L, 3L, 5L, 6L], all.Select(touch => touch.Id), "agent records only, by ID");
        Assert.AreSequenceEqual([3L, 5L, 6L], above.Select(touch => touch.Id), "the cursor's own ID is not read again");
        Assert.AreSequenceEqual([1L, 3L], limited.Select(touch => touch.Id), "the limit keeps the lowest IDs");
        Assert.AreEqual(Samples.Base, all[0].Start, "a log line starts at its capture time");
        Assert.AreEqual(Samples.Base.AddTicks(1), all[0].End, "and ends one tick later");
        Assert.AreEqual(Samples.Base.AddSeconds(2), all[1].Start, "a metric starts at its capture time");
        Assert.AreEqual(Samples.Base.AddSeconds(2).AddTicks(1), all[1].End, "and ends one tick later");
        Assert.AreEqual(Samples.Base.AddMinutes(-30), all[2].Start, "a gap starts with its span");
        Assert.AreEqual(Samples.Base.AddMinutes(-10), all[2].End, "and ends with its span");
        Assert.AreSequenceEqual([false, false, false, true], all.Select(touch => touch.MayBeKill), "only the kernel event may be a kill");
    }

    /// <summary>
    /// The read stops at the highest ID the pass read: records stored later, and every record at or below the cursor, are not returned.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task SqliteStoreLiveIncidentTouchesStopAtHighestId()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, Samples.Log(RecordOrigin.Agent, 1, 0, "one"), Samples.Log(RecordOrigin.Agent, 2, 1, "two"), Samples.Log(RecordOrigin.Agent, 3, 2, "three"));

        var progress = await store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        await WriteAsync(store, Samples.Log(RecordOrigin.Agent, 4, 3, "stored after the progress was read"));

        // Act
        var upToHighest = await store.IncidentTouchesAsync(Touches(1, progress.HighestId, 1000), TestContext.CancellationToken);
        var upToTwo = await store.IncidentTouchesAsync(Touches(0, 2, 1000), TestContext.CancellationToken);
        var next = await store.IncidentTouchesAsync(Touches(progress.HighestId, long.MaxValue, 1000), TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(3L, progress.HighestId, "the highest ID when the pass started");
        Assert.AreSequenceEqual([2L, 3L], upToHighest.Select(touch => touch.Id), "the later record is left for the next pass");
        Assert.AreSequenceEqual([1L, 2L], upToTwo.Select(touch => touch.Id), "nothing above the upper ID");
        Assert.AreSequenceEqual([4L], next.Select(touch => touch.Id), "the next pass reads it");
    }

    /// <summary>
    /// A limit outside 1 to 1,000 and a missing query are refused.
    /// </summary>
    /// <param name="limit">The limit</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    [DataRow(0)]
    [DataRow(1001)]
    [DataRow(-1)]
    public async Task SqliteStoreLiveIncidentTouchesRefuseALimitOutsideTheRange(int limit)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        // Act and Assert
        await Assert.ThrowsExactlyAsync<InvalidQueryException>(() => store.IncidentTouchesAsync(Touches(0, 1, limit), TestContext.CancellationToken), "limit");
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => store.IncidentTouchesAsync(null!, TestContext.CancellationToken), "null query");
    }

    /// <summary>
    /// A gap's touch is its span cut to the band from 7 days before to 1 hour and a tick after its capture time, the exact band of the timeline's gap read;
    /// a span outside the band or one that cannot be read falls back to the capture time, and no capture time or span near the bounds of storage fails.
    /// </summary>
    /// <param name="kind">The kind of gap</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    [DataRow("inside")]
    [DataRow("long")]
    [DataRow("ends-before-band")]
    [DataRow("starts-after-band")]
    [DataRow("extreme")]
    [DataRow("unparsable")]
    [DataRow("captured-at-minimum")]
    [DataRow("captured-at-maximum")]
    public async Task SqliteStoreLiveIncidentGapTouchIsClippedToBand(string kind)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var captured = kind switch
                       {
                           "captured-at-minimum" => StorableTime.Min,
                           "captured-at-maximum" => StorableTime.Max,
                           _ => Samples.Base
                       };
        var (from, to, expectedStart, expectedEnd) = GapCase(kind, captured);

        await WriteAsync(store, AgentGap(1, captured, StorableTime.Min, StorableTime.Min.AddSeconds(1)));

        // The agent's gap spans are bound neither to the capture time nor to the storable range: the document is replaced after the write.
        var document = kind == "unparsable"
                           ? "{\"from\":\"not a time\",\"to\":3,\"cause\":\"agent_not_running\"}"
                           : JsonSerializer.Serialize(new Gap
                                                      {
                                                          From = from,
                                                          To = to,
                                                          Cause = GapCause.AgentNotRunning
                                                      });

        await ExecuteAsync(Path.Combine(directory.Path, StorageLimits.FileName), $"UPDATE records SET data = '{document}' WHERE id = 1");

        // Act
        var touches = await store.IncidentTouchesAsync(Touches(0, 1, 10), TestContext.CancellationToken);

        // Assert
        Assert.HasCount(1, touches, "one touch");
        Assert.AreEqual(expectedStart, touches[0].Start, "start of the touch");
        Assert.AreEqual(expectedEnd, touches[0].End, "end of the touch");
        Assert.IsFalse(touches[0].MayBeKill, "a gap is no kill");
    }

    /// <summary>
    /// A kernel kill report as a log line may be a kill in every form of the catalog, with and without the uptime prefix, and in more
    /// than the catalog matches; the catalog's own condition is the program kernel, with no source, so the store's superset needs no other program.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task SqliteStoreLiveIncidentMayBeKillCoversCatalogKillForms()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var forms = new[] { "Out of memory: ", "Out of memory (oom_kill_allocating_task): ", "Memory cgroup out of memory: " };
        var kills = forms.SelectMany(form => new[] { $"{form}{KillTail}", $"{Prefix}{form}{KillTail}" }).ToList();
        var oomKill = BuiltInSignatures.Catalog.Signatures.Single(signature => signature.Id == IncidentSignatures.OomKill);
        var seq = 0UL;
        var records = new List<DataRecord>();

        foreach (var message in kills)
        {
            records.Add(Samples.LogAt(RecordOrigin.Agent, ++seq, "journal", "kernel", Samples.Base.AddSeconds((long)seq), message));
        }

        records.Add(Samples.LogAt(RecordOrigin.Agent, ++seq, "journal", "kernel", Samples.Base.AddSeconds((long)seq), "Killed process 4242 (mariadbd)"));
        records.Add(Samples.LogAt(RecordOrigin.Agent, ++seq, "journal", "sshd", Samples.Base.AddSeconds((long)seq), $"{forms[0]}{KillTail}"));
        records.Add(Samples.LogAt(RecordOrigin.Agent, ++seq, "journal", "kernel", Samples.Base.AddSeconds((long)seq), "Out of memory: no victim"));
        records.Add(KernelBoot(++seq));

        await WriteAsync(store, [.. records]);
        await WriteAsync(store, KernelKill(++seq, (int)seq));

        // Act
        var touches = await store.IncidentTouchesAsync(Touches(0, 100, 1000), TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual(["kernel"], oomKill.Programs, "the catalog's kill matches the program kernel");
        Assert.IsEmpty(oomKill.Sources, "and no source");

        foreach (var message in kills)
        {
            Assert.HasCount(1, Detect(message), $"the built-in oom_kill matches: {message}");
        }

        Assert.IsEmpty(Detect("Killed process 4242 (mariadbd)"), "the catalog does not match a line without the resident size");
        Assert.HasCount(records.Count + 1, touches, "one touch per record");
        Assert.AreSequenceEqual(Enumerable.Repeat(true, kills.Count + 1).Concat([false, false, false, true]), touches.Select(touch => touch.MayBeKill), "the kill lines, the incomplete report and the kernel kill may be kills; a program other than kernel, a line without the report and a boot are not");
    }

    /// <summary>
    /// The windows are the stored incidents that overlap the range, as <see cref="SqliteStore.IncidentsAsync"/> reads them, with their number and window only.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task SqliteStoreLiveIncidentWindowsReadsOverlappingIncidents()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await store.SaveIncidentAsync(Sample(0, 2), Samples.Base.AddDays(1), TestContext.CancellationToken);
        await store.SaveIncidentAsync(Sample(3, 5), Samples.Base.AddDays(1), TestContext.CancellationToken);
        await store.SaveIncidentAsync(Sample(6, 8), Samples.Base.AddDays(1), TestContext.CancellationToken);

        // Act
        var inside = await store.IncidentWindowsAsync(Range(Hour(1), Hour(4), 100), TestContext.CancellationToken);
        var touching = await store.IncidentWindowsAsync(Range(Hour(2), Hour(3), 100), TestContext.CancellationToken);
        var limited = await store.IncidentWindowsAsync(Range(StorableTime.Min, StorableTime.Max, 1), TestContext.CancellationToken);
        var none = await store.IncidentWindowsAsync(Range(Hour(9), Hour(10), 100), TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual([1L, 2L], inside.Select(window => window.Id).Order(), "incidents that overlap the range");
        Assert.AreEqual(Hour(0), inside.Single(window => window.Id == 1).Start, "start of the window");
        Assert.AreEqual(Hour(2), inside.Single(window => window.Id == 1).End, "end of the window");
        Assert.AreEqual(Hour(5), inside.Single(window => window.Id == 2).End, "end of the second window");
        Assert.IsEmpty(touching, "incidents that only touch the range are not read");
        Assert.HasCount(1, limited, "the limit");
        Assert.IsEmpty(none, "no incident in the range");
    }

    /// <summary>
    /// A window query with an empty range or a limit of zero is refused.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task SqliteStoreLiveIncidentWindowsRefuseAnInvalidQuery()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        // Act and Assert
        await Assert.ThrowsExactlyAsync<InvalidQueryException>(() => store.IncidentWindowsAsync(Range(Hour(1), Hour(1), 10), TestContext.CancellationToken), "from not before to");
        await Assert.ThrowsExactlyAsync<InvalidQueryException>(() => store.IncidentWindowsAsync(Range(Hour(1), Hour(2), 0), TestContext.CancellationToken), "limit zero");
    }

    /// <summary>
    /// Returns the expected values of a gap case.
    /// </summary>
    /// <param name="kind">The kind of gap</param>
    /// <param name="captured">The capture time</param>
    /// <returns>The span of the gap and the span the touch is expected to have</returns>
    private static (DateTimeOffset From, DateTimeOffset To, DateTimeOffset Start, DateTimeOffset End) GapCase(string kind, DateTimeOffset captured)
    {
        var bandStart = captured - TimeSpan.FromDays(7);
        var bandEnd = captured + TimeSpan.FromHours(1) + TimeSpan.FromTicks(1);
        var fallbackEnd = captured + TimeSpan.FromTicks(1);

        return kind switch
               {
                   "inside" => (captured.AddHours(-1), captured.AddMinutes(-10), captured.AddHours(-1), captured.AddMinutes(-10)),
                   "long" => (captured.AddDays(-30), captured.AddDays(30), bandStart, bandEnd),
                   "ends-before-band" => (captured.AddDays(-30), captured.AddDays(-20), captured, fallbackEnd),
                   "starts-after-band" => (captured.AddHours(2), captured.AddHours(3), captured, fallbackEnd),
                   "extreme" => (DateTimeOffset.MinValue, DateTimeOffset.MaxValue, bandStart, bandEnd),
                   "unparsable" => (captured.AddHours(-1), captured.AddMinutes(-10), captured, fallbackEnd),
                   "captured-at-minimum" => (DateTimeOffset.MinValue, StorableTime.Min.AddHours(1), StorableTime.Min, StorableTime.Min.AddHours(1)),
                   _ => (StorableTime.Max.AddHours(-1), DateTimeOffset.MaxValue, StorableTime.Max.AddHours(-1), StorableTime.Max)
               };
    }

    /// <summary>
    /// Runs the built-in catalog over one agent kernel line.
    /// </summary>
    /// <param name="message">The message</param>
    /// <returns>The detected events</returns>
    private static List<DetectedEvent> Detect(string message)
    {
        var detector = new SignatureDetector(BuiltInSignatures.Catalog);
        var events = new List<DetectedEvent>();

        detector.Add(1, Samples.LogAt(RecordOrigin.Agent, 1, "journal", "kernel", Samples.Base, message), events);
        detector.Complete(events);

        return [.. events.Where(detected => detected.SignatureId == IncidentSignatures.OomKill)];
    }

    /// <summary>
    /// Creates a touch query.
    /// </summary>
    /// <param name="aboveId">The cursor</param>
    /// <param name="atMostId">The highest ID to read</param>
    /// <param name="limit">The limit</param>
    /// <returns>The query</returns>
    private static IncidentTouchQuery Touches(long aboveId, long atMostId, int limit)
    {
        return new IncidentTouchQuery
               {
                   AboveId = aboveId,
                   AtMostId = atMostId,
                   Limit = limit
               };
    }

    /// <summary>
    /// Creates a query of the incident windows.
    /// </summary>
    /// <param name="from">The start of the range</param>
    /// <param name="to">The end of the range</param>
    /// <param name="limit">The limit</param>
    /// <returns>The query</returns>
    private static IncidentQuery Range(DateTimeOffset from, DateTimeOffset to, int limit)
    {
        return new IncidentQuery
               {
                   From = from,
                   To = to,
                   Limit = limit
               };
    }

    /// <summary>
    /// Creates the agent record of a gap.
    /// </summary>
    /// <param name="seq">The sequence number</param>
    /// <param name="captured">The capture time</param>
    /// <param name="from">The start of the gap</param>
    /// <param name="to">The end of the gap</param>
    /// <returns>The record</returns>
    private static DataRecord AgentGap(ulong seq, DateTimeOffset captured, DateTimeOffset from, DateTimeOffset to)
    {
        return new DataRecord
               {
                   Origin = RecordOrigin.Agent,
                   Source = "agent",
                   Seq = seq,
                   CapturedAt = captured,
                   Data = new Gap
                          {
                              From = from,
                              To = to,
                              Cause = GapCause.AgentNotRunning
                          }
               };
    }

    /// <summary>
    /// Creates the agent record of the kernel event of an OOM kill.
    /// </summary>
    /// <param name="seq">The sequence number</param>
    /// <param name="seconds">Seconds after the base time</param>
    /// <returns>The record</returns>
    private static DataRecord KernelKill(ulong seq, int seconds)
    {
        return new DataRecord
               {
                   Origin = RecordOrigin.Agent,
                   Source = "kernel",
                   Seq = seq,
                   CapturedAt = Samples.Base.AddSeconds(seconds),
                   Data = new KernelEvent
                          {
                              Type = KernelEvent.TypeOomKill,
                              OomKill = new OomKill
                                        {
                                            VictimPid = 4242,
                                            VictimCommand = "mariadbd",
                                            AnonRssBytes = 7577600000UL
                                        }
                          }
               };
    }

    /// <summary>
    /// Creates the agent record of the kernel event of a boot.
    /// </summary>
    /// <param name="seq">The sequence number</param>
    /// <returns>The record</returns>
    private static DataRecord KernelBoot(ulong seq)
    {
        return new DataRecord
               {
                   Origin = RecordOrigin.Agent,
                   Source = "kernel",
                   Seq = seq,
                   CapturedAt = Samples.Base,
                   Data = new KernelEvent
                          {
                              Type = KernelEvent.TypeBoot,
                              Boot = new Boot
                                     {
                                         BootId = "0123abcd-0123-0123-0123-0123456789ab",
                                         BootedAt = Samples.Base
                                     }
                          }
               };
    }

    /// <summary>
    /// Creates a small incident whose window runs between two hours.
    /// </summary>
    /// <param name="startHour">The hour of the start</param>
    /// <param name="endHour">The hour of the end</param>
    /// <returns>The incident</returns>
    private static Incident Sample(int startHour, int endHour)
    {
        return new Incident
               {
                   Start = Hour(startHour),
                   End = Hour(endHour),
                   WindowBeforeSeconds = 3600,
                   WindowAfterSeconds = 1800,
                   FirstKillAt = Hour(startHour).AddMinutes(30),
                   LastKillAt = Hour(startHour).AddMinutes(30),
                   KillCount = 1,
                   Hypothesis = new IncidentHypothesis()
               };
    }

    /// <summary>
    /// Returns an hour after the base time.
    /// </summary>
    /// <param name="hours">The hours</param>
    /// <returns>The time</returns>
    private static DateTimeOffset Hour(int hours)
    {
        return Samples.Base.AddHours(hours);
    }

    /// <summary>
    /// Writes records in one batch, an agent batch when the first one is an agent record.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="records">The records</param>
    /// <returns>A task that completes when the batch is stored</returns>
    private async Task WriteAsync(SqliteStore store, params DataRecord[] records)
    {
        var batch = Samples.Batch(records);

        if (records[0].Origin == RecordOrigin.Agent)
        {
            batch.AgentId = "agent-1";
            batch.BootId = "0123abcd-0123-0123-0123-0123456789ab";
        }

        var result = await store.WriteBatchAsync(batch, TestContext.CancellationToken);

        Assert.AreEqual(records.Length, result.Stored, "every record of the fixture is stored");
    }

    /// <summary>
    /// Runs a statement on the database file through its own connection.
    /// </summary>
    /// <param name="path">The database file</param>
    /// <param name="sql">The statement</param>
    /// <returns>A task that completes when the statement ran</returns>
    private async Task ExecuteAsync(string path, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");

        await connection.OpenAsync(TestContext.CancellationToken);

        using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statement is a test-owned literal passed by the calling test
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
    }

    #endregion // Methods
}