using Vandox.Core.Model;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for the time span of a sequence gap of <see cref="SqliteStore"/> that backfilled records shrink or split
/// </summary>
[TestClass]
public class SqliteStoreGapSpanTests
{
    #region Fields

    private static readonly DateTimeOffset _t0 = Samples.Base;

    #endregion // Fields

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A run that fills the lower end of an open or final gap moves the start of the rest to the capture time of the run's last metric.
    /// </summary>
    /// <param name="final">Whether the gap is final when the run arrives</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SqliteStoreGapSpanLowerFillMovesStart(bool final)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithGapAsync(directory);
        var state = GapState.Open;

        if (final)
        {
            await WriteAsync(store, 500, Metric(11, 499));
            state = GapState.Final;
        }

        // Act
        await WriteAsync(store, 510, Metric(4, 40), Metric(5, 50));

        // Assert
        Assert.AreSequenceEqual([$"6-9 {state} sequence_missing 50..100"], await RemainingAsync(store), "the rest starts at the last metric of the run");
    }

    /// <summary>
    /// A run that fills the upper end of a gap moves the end of the rest to the capture time of the run's first metric.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task SqliteStoreGapSpanUpperFillMovesEnd()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithGapAsync(directory);

        // Act
        await WriteAsync(store, 200, Metric(7, 70), Metric(8, 80), Metric(9, 90));

        // Assert
        Assert.AreSequenceEqual(["4-6 open sequence_missing 3..70"], await RemainingAsync(store), "the rest ends at the first metric of the run");
    }

    /// <summary>
    /// A run that splits a gap bounds the lower rest by its first metric and the upper rest by its last one, and both keep cause, state and detection time.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task SqliteStoreGapSpanMiddleFillSplitsSpan()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithGapAsync(directory);
        var detected = (await SequenceAsync(store))[0].DetectedAt;

        // Act
        await WriteAsync(store, 200, Metric(6, 60), Metric(7, 70));

        // Assert
        Assert.AreSequenceEqual(["4-5 open sequence_missing 3..60", "8-9 open sequence_missing 70..100"], await RemainingAsync(store), "each rest is bounded by the run");
        Assert.AreSequenceEqual([detected, detected], (await SequenceAsync(store)).Where(gap => gap.State != GapState.Closed).Select(gap => gap.DetectedAt).ToList(), "both rests keep the detection time");
    }

    /// <summary>
    /// The part a gap record made final is narrowed on both sides when the open gaps that touch it fill.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreGapSpanNamedPartFollowsFilledNeighbours()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithNamedPartAsync(directory);

        // Act
        await WriteAsync(store, 210, [.. Metrics(4, 9), .. Metrics(15, 19)]);

        // Assert
        Assert.AreSequenceEqual(["10-14 final spool_dropped 90..150"], await RemainingAsync(store), "the named part lies between the neighbouring metrics");
    }

    /// <summary>
    /// A run across two touching gaps, or one that fills the whole named part, narrows the gaps on both sides of it.
    /// </summary>
    /// <param name="first">The first number of the run</param>
    /// <param name="last">The last number of the run</param>
    /// <param name="expected">The gaps that are not closed afterwards, separated by semicolons</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow(8, 12, "4-7 open sequence_missing 3..80;13-14 final spool_dropped 120..200;15-19 open sequence_missing 3..200")]
    [DataRow(10, 14, "4-9 open sequence_missing 3..100;15-19 open sequence_missing 140..200")]
    public async Task SqliteStoreGapSpanRunAcrossTouchingGapsNarrowsBoth(int first, int last, string expected)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithNamedPartAsync(directory);

        // Act
        await WriteAsync(store, 210, Metrics((ulong)first, (ulong)last));

        // Assert
        Assert.AreSequenceEqual(expected.Split(';'), await RemainingAsync(store), "the gaps on both sides of the run");
    }

    /// <summary>
    /// A gap that does not touch the run keeps its span and its change time.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreGapSpanDistantGapStaysUnchanged()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, 5, Metric(1, 1), Metric(2, 2), Metric(3, 3));

        // The time of number 8 lies inside the span of the gap 4-5 as well, so a wrong narrowing would move its end.
        await WriteAsync(store, 305, Metric(6, 200), Metric(7, 70), Metric(11, 300));

        var before = TimelineSamples.Fingerprint((await SequenceAsync(store)).Where(gap => gap.FirstSeq == 4));

        // Act
        await WriteAsync(store, 310, Metric(8, 100));

        // Assert
        Assert.AreEqual(before, TimelineSamples.Fingerprint((await SequenceAsync(store)).Where(gap => gap.FirstSeq == 4)), "the gap 4-5 does not touch number 8");
    }

    /// <summary>
    /// A number that was not missing, sent twice in a batch or again in a resent batch, changes no span and no change time.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreGapSpanRepeatedNumberChangesNothing()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, 105, Metrics(1, 10));
        await WriteAsync(store, 305, TimelineSamples.AgentGap(30, At(300), GapCause.SpoolDropped, 20, 29));

        DataRecord[] records = [.. Metrics(11, 19), Metric(19, 250)];

        // Act
        await WriteAsync(store, 310, records);

        var written = TimelineSamples.Fingerprint(await GapsAsync(store));
        var remaining = await RemainingAsync(store);

        await WriteAsync(store, 320, records);

        var resent = TimelineSamples.Fingerprint(await GapsAsync(store));

        // Assert
        Assert.AreSequenceEqual(["20-29 final spool_dropped 190..300"], remaining, "the named part starts at the first copy of number 19");
        Assert.AreEqual(written, resent, "the resent batch changes no row");
    }

    /// <summary>
    /// A bound moves only to a time strictly between the start and the end of the gap.
    /// </summary>
    /// <param name="lower">Whether the run fills the lower end of the gap, else the upper end</param>
    /// <param name="seconds">The capture time of the run's metrics</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC5")]
    [DataRow(true, 1)]
    [DataRow(true, 3)]
    [DataRow(true, 100)]
    [DataRow(true, 150)]
    [DataRow(false, 1)]
    [DataRow(false, 3)]
    [DataRow(false, 100)]
    [DataRow(false, 150)]
    public async Task SqliteStoreGapSpanTimeNotInsideKeepsBound(bool lower, int seconds)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithGapAsync(directory);
        var (first, rest) = lower ? (4UL, "6-9") : (8UL, "4-7");

        // Act
        await WriteAsync(store, 200, Metric(first, seconds), Metric(first + 1, seconds));

        // Assert
        Assert.AreSequenceEqual([$"{rest} open sequence_missing 3..100"], await RemainingAsync(store), "neither bound moves");
    }

    /// <summary>
    /// A gap that closes keeps its last span.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task SqliteStoreGapSpanClosedGapKeepsSpan()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithGapAsync(directory);

        // Act
        await WriteAsync(store, 200, Metrics(4, 9));

        // Assert
        Assert.AreSequenceEqual(["4-9 closed sequence_missing 3..100"], (await SequenceAsync(store)).Select(Describe).ToList(), "the closed gap keeps its span");
    }

    /// <summary>
    /// A log line at the end of a run sets no bound, also when its time lies inside the span: the bound goes to the neighbouring metric.
    /// </summary>
    /// <param name="atStart">Whether the log line is the last record of a lower fill, else the first one of an upper fill</param>
    /// <param name="expected">The rest of the gap</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    [DataRow(true, "101-199 open sequence_missing 109..1000")]
    [DataRow(false, "4-100 open sequence_missing 3..602")]
    public async Task SqliteStoreGapSpanLogLineAtRunEndSetsNoBound(bool atStart, string expected)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, 5, Metric(1, 1), Metric(2, 2), Metric(3, 3));
        await WriteAsync(store, 1005, Metric(200, 1000));

        DataRecord[] run = atStart
                               ? [.. Enumerable.Range(4, 96).Select(seq => Metric((ulong)seq, seq + 10)), TimelineSamples.LogLine(100, At(995))]
                               : [TimelineSamples.LogLine(101, At(5)), .. Enumerable.Range(102, 98).Select(seq => Metric((ulong)seq, seq + 500))];

        // Act
        await WriteAsync(store, 1010, run);

        // Assert
        Assert.AreSequenceEqual([expected], await RemainingAsync(store), "the bound is that of the metric next to the log line");
    }

    /// <summary>
    /// A run without a metric splits the numbers and leaves both bounds as they were.
    /// </summary>
    /// <param name="kind">The kind of the run's records</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    [DataRow(RecordKind.LogLine)]
    [DataRow(RecordKind.BackupRun)]
    public async Task SqliteStoreGapSpanRunWithoutMetricKeepsSpan(string kind)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithGapAsync(directory);
        DataRecord[] run = [OtherRecord(kind, 6, 60), OtherRecord(kind, 7, 70)];

        // Act
        await WriteAsync(store, 200, run);

        // Assert
        Assert.AreSequenceEqual(["4-5 open sequence_missing 3..100", "8-9 open sequence_missing 3..100"], await RemainingAsync(store), "both rests keep the span");
    }

    /// <summary>
    /// The second copy of a number within a batch sets no bound, whether it follows the first copy or a gap record between them.
    /// </summary>
    /// <param name="gapRecordFirst">Whether the first copy of number 4 is a gap record, else a metric</param>
    /// <param name="expected">The rest of the gap</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow(false, "6-9 open sequence_missing 40..100")]
    [DataRow(true, "6-9 open sequence_missing 3..100")]
    public async Task SqliteStoreGapSpanSecondCopySetsNoBound(bool gapRecordFirst, string expected)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithGapAsync(directory);
        var firstCopy = gapRecordFirst ? TimelineSamples.AgentGap(4, At(40), GapCause.SpoolDropped, 1, 2) : Metric(4, 40);

        // Act
        await WriteAsync(store, 200, firstCopy, Metric(4, 80), TimelineSamples.LogLine(5, At(50)));

        // Assert
        Assert.AreSequenceEqual([expected], await RemainingAsync(store), "the second copy of number 4 is no record of the run");
    }

    /// <summary>
    /// A stored metric that is resent within a run that fills missing numbers bounds the rest of the gap.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreGapSpanResentMetricInRunSetsBound()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, 55, Metric(2, 50), TimelineSamples.LogLine(3, At(3)));
        await WriteAsync(store, 105, Metric(10, 100));

        // Act
        await WriteAsync(store, 200, Metric(2, 50), TimelineSamples.LogLine(3, At(3)), TimelineSamples.LogLine(4, At(4)), TimelineSamples.LogLine(5, At(5)));

        // Assert
        Assert.AreSequenceEqual(["6-9 open sequence_missing 50..100"], await RemainingAsync(store), "the resent metric is the last metric of the run");
    }

    /// <summary>
    /// A run that ends with a number that was not missing narrows no gap below it.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task SqliteStoreGapSpanResentRunEndKeepsNeighbourGap()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, 5, Metric(3, 3));
        await WriteAsync(store, 95, TimelineSamples.LogLine(6, At(90)));
        await WriteAsync(store, 105, Metric(10, 100));

        var before = TimelineSamples.Fingerprint((await SequenceAsync(store)).Where(gap => gap.FirstSeq == 4));

        // Act
        await WriteAsync(store, 200, TimelineSamples.LogLine(6, At(90)), Metric(7, 40));

        // Assert
        var below = (await SequenceAsync(store)).Where(gap => gap.FirstSeq == 4).ToList();

        Assert.AreSequenceEqual(["4-5 open sequence_missing 3..90"], below.Select(Describe).ToList(), "the gap below the resent number keeps its span");
        Assert.AreEqual(before, TimelineSamples.Fingerprint(below), "the gap below the resent number is not written");
    }

    /// <summary>
    /// A gap that touches the runs but whose bound the run does not move is not written again.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC5")]
    public async Task SqliteStoreGapSpanTouchingGapWithUnmovedBoundStaysUnchanged()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await OpenWithNamedPartAsync(directory);
        var before = TimelineSamples.Fingerprint((await SequenceAsync(store)).Where(gap => gap.FirstSeq == 10));

        // Act
        await WriteAsync(store, 310, Metric(9, 300), Metric(15, 300));

        // Assert
        Assert.AreEqual(before, TimelineSamples.Fingerprint((await SequenceAsync(store)).Where(gap => gap.FirstSeq == 10)), "the named part 10-14 is not written");
    }

    /// <summary>
    /// Gets the instant a number of seconds after the base.
    /// </summary>
    /// <param name="seconds">The seconds</param>
    /// <returns>The instant</returns>
    private static DateTimeOffset At(int seconds)
    {
        return _t0.AddSeconds(seconds);
    }

    /// <summary>
    /// Creates a metric captured a number of seconds after the base.
    /// </summary>
    /// <param name="seq">The number</param>
    /// <param name="seconds">The seconds</param>
    /// <returns>The record</returns>
    private static DataRecord Metric(ulong seq, int seconds)
    {
        return TimelineSamples.Metric(seq, At(seconds));
    }

    /// <summary>
    /// Creates the metrics of consecutive numbers, each captured ten times its number of seconds after the base.
    /// </summary>
    /// <param name="first">The first number</param>
    /// <param name="last">The last number</param>
    /// <returns>The records</returns>
    private static DataRecord[] Metrics(ulong first, ulong last)
    {
        return [.. Enumerable.Range((int)first, (int)(last - first) + 1).Select(seq => Metric((ulong)seq, seq * 10))];
    }

    /// <summary>
    /// Creates a record that is no metric.
    /// </summary>
    /// <param name="kind">The kind, a log line or a backup run</param>
    /// <param name="seq">The number</param>
    /// <param name="seconds">The capture time in seconds after the base</param>
    /// <returns>The record</returns>
    private static DataRecord OtherRecord(string kind, ulong seq, int seconds)
    {
        if (kind == RecordKind.LogLine)
        {
            return TimelineSamples.LogLine(seq, At(seconds));
        }

        var record = TimeSeriesSamples.BackupStart(At(seconds), TimelineSamples.BootId, At(seconds), "pzstd");

        record.Origin = RecordOrigin.Agent;
        record.Seq = seq;

        return record;
    }

    /// <summary>
    /// Describes a sequence gap by numbers, state, cause and span in seconds after the base.
    /// </summary>
    /// <param name="gap">The gap</param>
    /// <returns>The description</returns>
    private static string Describe(AgentGap gap)
    {
        return $"{gap.FirstSeq}-{gap.LastSeq} {gap.State} {gap.Cause} {(gap.From - _t0).TotalSeconds}..{(gap.To - _t0).TotalSeconds}";
    }

    /// <summary>
    /// Opens a store holding the gap of the numbers 4 to 9, from second 3 to second 100.
    /// </summary>
    /// <param name="directory">The directory of the database</param>
    /// <returns>A task that returns the store</returns>
    private async Task<SqliteStore> OpenWithGapAsync(TempDirectory directory)
    {
        var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, 5, Metric(1, 1), Metric(2, 2), Metric(3, 3));
        await WriteAsync(store, 105, Metric(10, 100));

        return store;
    }

    /// <summary>
    /// Opens a store holding the open gaps 4 to 9 and 15 to 19 and the final part 10 to 14, each from second 3 to second 200.
    /// </summary>
    /// <param name="directory">The directory of the database</param>
    /// <returns>A task that returns the store</returns>
    private async Task<SqliteStore> OpenWithNamedPartAsync(TempDirectory directory)
    {
        var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await WriteAsync(store, 5, Metric(1, 1), Metric(2, 2), Metric(3, 3));
        await WriteAsync(store, 205, TimelineSamples.AgentGap(20, At(200), GapCause.SpoolDropped, 10, 14));

        return store;
    }

    /// <summary>
    /// Writes a batch received a number of seconds after the base.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="received">The receive time in seconds after the base</param>
    /// <param name="records">The records</param>
    /// <returns>A task that returns the result</returns>
    private Task<WriteResult> WriteAsync(SqliteStore store, int received, params DataRecord[] records)
    {
        return store.WriteBatchAsync(TimelineSamples.Batch(At(received), records), TestContext.CancellationToken);
    }

    /// <summary>
    /// Reads every gap of the agent.
    /// </summary>
    /// <param name="store">The store</param>
    /// <returns>A task that returns the gaps</returns>
    private Task<List<AgentGap>> GapsAsync(SqliteStore store)
    {
        return TimelineSamples.GapsOfAsync(store, TimelineSamples.AgentId, string.Empty, TestContext.CancellationToken);
    }

    /// <summary>
    /// Reads the sequence gaps of the agent, lowest first.
    /// </summary>
    /// <param name="store">The store</param>
    /// <returns>A task that returns the gaps</returns>
    private async Task<List<AgentGap>> SequenceAsync(SqliteStore store)
    {
        return [.. (await GapsAsync(store)).Where(gap => gap.Kind == GapKind.Sequence).OrderBy(gap => gap.FirstSeq)];
    }

    /// <summary>
    /// Describes the sequence gaps that are not closed, lowest first.
    /// </summary>
    /// <param name="store">The store</param>
    /// <returns>A task that returns the descriptions</returns>
    private async Task<List<string>> RemainingAsync(SqliteStore store)
    {
        return [.. (await SequenceAsync(store)).Where(gap => gap.State != GapState.Closed).Select(Describe)];
    }

    #endregion // Methods
}