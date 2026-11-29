using System.Globalization;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Vandox.Backend.Incidents;
using Vandox.Backend.Retention;
using Vandox.Core.Incidents;
using Vandox.Core.Model;
using Vandox.Core.Signatures;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="IncidentReconstructor"/>
/// </summary>
[TestClass]
public class IncidentReconstructorTests
{
    #region Constants

    private static readonly TimeSpan _before = TimeSpan.FromHours(1);

    private static readonly TimeSpan _after = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan _logPeriod = TimeSpan.FromDays(90);

    private static readonly DateTimeOffset _late = IncidentSamples.Base.AddDays(100);

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// The copies of one kill in several logs are one kill, and kills three hours apart are two incidents.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorCreatesOneIncidentPerKill()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddDays(1));
        var saved = new List<SavedIncident>();

        await IncidentSamples.WriteAsync(store,
                                         TestContext.CancellationToken,
                                         IncidentSamples.Kill(IncidentSamples.Base),
                                         IncidentSamples.Kill(IncidentSamples.Base.AddSeconds(1), log: "kern.log"),
                                         IncidentSamples.Kill(IncidentSamples.Base.AddSeconds(2), "journal", "journal"),
                                         IncidentSamples.Kill(IncidentSamples.Base.AddHours(3)));

        // Act
        var result = await RunAsync(store, store, clock, saved);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(4L, result.LinesRead, "lines read");
        Assert.AreEqual(2L, result.Kills, "kills");
        Assert.AreEqual(2L, result.Incidents, "incidents");
        Assert.AreEqual(2L, result.Created, "created");
        Assert.AreEqual(0L, result.Updated + result.Unchanged + result.Merged + result.Kept + result.Skipped, "nothing else happened");
        Assert.HasCount(2, stored, "stored incidents");
        Assert.AreEqual(1L, stored[0].Incident.KillCount, "kills of the first incident");
        Assert.AreEqual(1L, stored[1].Incident.KillCount, "kills of the second incident");
        Assert.AreEqual(IncidentSamples.Base, stored[0].Incident.FirstKillAt, "time of the first kill");
        Assert.AreEqual(3L, stored[0].Incident.Kills[0].LineCount, "the first kill holds its three copies");
        Assert.HasCount(3, stored[0].Incident.Kills[0].RecordIds, "record IDs of the three copies");
        Assert.AreSequenceEqual([IncidentSaveOutcome.Created, IncidentSaveOutcome.Created], saved.Select(item => item.Result.Outcome), "the callback saw both incidents");
        Assert.AreSequenceEqual(stored.Select(row => row.Id), saved.Select(item => item.Result.Id), "the callback saw the stored IDs");
    }

    /// <summary>
    /// The incident of a kill holds the timeline, growth, consumers, backup, boot, metric extremes, connection peak and template findings of its stored data.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorBuildsIncidentFromStoredRecords()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddDays(1));
        var spikeHour = new DateTimeOffset(2026, 10, 2, 4, 0, 0, TimeSpan.Zero);
        var records = new List<DataRecord>
                      {
                          IncidentSamples.Boot(At(-40)),
                          IncidentSamples.Line(At(-30), "systemd", "Started mariadb.service - MariaDB database server."),
                          IncidentSamples.Line(At(-20), "systemd", "Stopped mariadb.service - MariaDB database server."),
                          IncidentSamples.Kill(At(0)),
                          IncidentSamples.Line(At(5), "systemd", "mariadb.service: Failed with result 'oom-kill'."),
                          IncidentSamples.Processes(At(-30), ("mariadbd", 300), ("pzstd", 100), ("php-fpm", 50)),
                          IncidentSamples.Processes(At(-10), ("mariadbd", 900), ("pzstd", 200), ("php-fpm", 60), ("apache2", 400)),
                          IncidentSamples.Connections(At(-15), 12, "apache2"),
                          IncidentSamples.Metric(At(-20), "mem_available_bytes", 800),
                          IncidentSamples.Metric(At(-10), "mem_available_bytes", 300),
                          IncidentSamples.Metric(At(-5), "mem_available_bytes", 500),
                          IncidentSamples.Metric(At(-10), "swap_used_bytes", 900),
                          IncidentSamples.Metric(At(-5), "swap_used_bytes", 100),
                          IncidentSamples.Metric(At(-10), "load1", 9.0)
                      };

        for (var hour = 1; hour <= 25; hour++)
        {
            records.Add(IncidentSamples.Line(spikeHour.AddHours(-hour).AddMinutes(30), "cron", "heartbeat ok"));
        }

        for (var index = 0; index < 12; index++)
        {
            records.Add(IncidentSamples.Line(spikeHour.AddMinutes(10 + index), "cron", "cron job ran"));
        }

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, [.. records]);

        // Act
        var result = await RunAsync(store, store, clock, []);
        var stored = (await ReadAllAsync(store)).Single().Incident;

        // Assert
        Assert.AreEqual(1L, result.Created, "created");
        Assert.AreEqual(At(-60), stored.Start, "start of the window");
        Assert.AreEqual(At(30), stored.End, "end of the window");
        Assert.AreSequenceEqual(["boot", "backup_first_seen", "service_start", "service_stop", "backup_last_seen", "oom_kill", "service_failed"], stored.Timeline.Select(entry => entry.Type), "timeline in order");
        Assert.AreEqual("mariadb.service", stored.Timeline[2].Texts["unit"], "unit of the service start");
        Assert.AreEqual("mariadbd", stored.Kills[0].VictimCommand, "victim");
        Assert.AreEqual(4242L, stored.Kills[0].VictimPid, "victim pid");
        Assert.AreEqual(7577600000L, stored.Kills[0].AnonRssBytes, "anon-RSS in bytes");
        Assert.AreEqual(2L, stored.Hypothesis.SnapshotCount, "snapshots after the boot");
        Assert.IsTrue(stored.Hypothesis.GrowthKnown, "growth is known");
        Assert.AreSequenceEqual(["mariadbd", "apache2", "pzstd"], stored.Hypothesis.Growth.Select(entry => entry.Program), "growth candidates");
        Assert.AreSequenceEqual(["mariadbd", "apache2", "pzstd"], stored.Hypothesis.Consumers.Select(entry => entry.Program), "consumers");
        Assert.IsTrue(stored.Hypothesis.BackupRunning, "the backup ran");
        Assert.AreSequenceEqual(["pzstd"], stored.Hypothesis.BackupPrograms, "backup programs");
        Assert.AreEqual(At(-40), stored.Hypothesis.RecentBootAt, "boot");
        Assert.AreEqual(2L, stored.Hypothesis.ServiceEvents, "service events before the kill");
        Assert.AreSequenceEqual(["mem_available_bytes", "swap_used_bytes", "load1"], stored.Metrics.Select(metric => metric.Name), "metric extremes");
        Assert.AreEqual(300.0, stored.Metrics[0].Value, "lowest available memory");
        Assert.AreEqual(At(-10), stored.Metrics[0].At, "time of the lowest available memory");
        Assert.AreEqual(900.0, stored.Metrics[1].Value, "highest swap use");
        Assert.AreEqual(9.0, stored.Metrics[2].Value, "highest load");
        Assert.IsNotNull(stored.Connections, "connection peak");
        Assert.AreEqual(12L, stored.Connections.Sockets, "sockets of the peak");
        Assert.AreEqual("apache2", stored.Connections.Processes[0].Command, "busiest process");
        Assert.Contains("cron job ran", stored.NewTemplates.Select(template => template.Template).ToList(), "the template first seen in the window");
        Assert.ContainsSingle(spike => spike.Template == "cron job ran", stored.TemplateSpikes, "one spike of the template");

        var spike = stored.TemplateSpikes.Single(entry => entry.Template == "cron job ran");

        Assert.AreEqual(12L, spike.Count, "lines of the spike hour");
        Assert.AreEqual(spikeHour, spike.Hour, "spike hour");
    }

    /// <summary>
    /// A second run without new data changes nothing; new kills update the incident of their window, and a kill that bridges two incidents merges them into the older ID.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorRerunUpdatesInsteadOfDuplicating()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddDays(1));
        var first = new List<SavedIncident>();
        var third = new List<SavedIncident>();

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)), IncidentSamples.Kill(At(180)), IncidentSamples.Kill(At(270)));

        var created = await RunAsync(store, store, clock, first);

        clock.Advance(TimeSpan.FromDays(1));

        var unchanged = await RunAsync(store, store, clock, []);
        var afterUnchanged = await ReadAllAsync(store);

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(20)), IncidentSamples.Kill(At(195)));
        clock.Advance(TimeSpan.FromDays(1));

        // Act
        var updated = await RunAsync(store, store, clock, third);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(3L, created.Created, "the first run creates three incidents");
        Assert.AreEqual(3L, unchanged.Unchanged, "the second run leaves all three unchanged");
        Assert.AreEqual(0L, unchanged.Created + unchanged.Updated + unchanged.Merged + unchanged.Kept, "the second run changes nothing");
        Assert.IsTrue(afterUnchanged.All(row => row.UpdatedAt == IncidentSamples.Base.AddDays(1)), "updated_at is untouched by the second run");
        Assert.AreEqual(2L, updated.Incidents, "two incidents are rebuilt");
        Assert.AreEqual(0L, updated.Created, "no new incident");
        Assert.AreEqual(2L, updated.Updated, "both rebuilt incidents update a stored one");
        Assert.AreEqual(1L, updated.Merged, "the bridged pair is merged");
        Assert.AreEqual(0L, updated.Kept, "no stored incident is left over");
        Assert.AreEqual(first[0].Result.Id, third[0].Result.Id, "the first incident keeps its ID");
        Assert.AreEqual(2L, third[0].Incident.KillCount, "the first incident holds the new kill");
        Assert.AreEqual(first[1].Result.Id, third[1].Result.Id, "the bridged incident takes the older ID");
        Assert.AreEqual(1L, third[1].Result.Merged, "one incident merged away");
        Assert.AreEqual(3L, third[1].Incident.KillCount, "the bridged incident holds all its kills");
        Assert.AreSequenceEqual([first[0].Result.Id, first[1].Result.Id], stored.Select(row => row.Id), "two incidents are stored, the younger ID is gone");
        Assert.AreEqual(At(300), stored[1].Incident.End, "the bridged incident reaches the window end of the last kill");
    }

    /// <summary>
    /// Notes stay with their incident when the run is repeated over the same data, when an incident is updated, and when a later run merges incidents, where the note of the incident that goes moves to the one that stays.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorKeepsNotesAcrossReruns()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddDays(1));
        var first = new List<SavedIncident>();

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)), IncidentSamples.Kill(At(180)), IncidentSamples.Kill(At(270)));
        await RunAsync(store, store, clock, first);

        var ids = first.Select(item => item.Result.Id).ToArray();

        await SaveNoteAsync(store, ids[0], ids[0], "note of the first incident");
        await SaveNoteAsync(store, ids[2], ids[2], "note of the third incident");
        clock.Advance(TimeSpan.FromDays(1));

        // Act
        var unchanged = await RunAsync(store, store, clock, []);
        var firstAfterUnchanged = await store.IncidentNotesAsync(ids[0], TestContext.CancellationToken);
        var thirdAfterUnchanged = await store.IncidentNotesAsync(ids[2], TestContext.CancellationToken);

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(20)), IncidentSamples.Kill(At(195)));
        clock.Advance(TimeSpan.FromDays(1));

        var merged = await RunAsync(store, store, clock, []);
        var firstAfterMerge = await store.IncidentNotesAsync(ids[0], TestContext.CancellationToken);
        var secondAfterMerge = await store.IncidentNotesAsync(ids[1], TestContext.CancellationToken);
        var thirdAfterMerge = await store.IncidentNotesAsync(ids[2], TestContext.CancellationToken);

        clock.Advance(TimeSpan.FromDays(1));

        var repeated = await RunAsync(store, store, clock, []);
        var secondAfterRepeat = await store.IncidentNotesAsync(ids[1], TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(3L, unchanged.Unchanged, "the second run leaves the three incidents unchanged");
        Assert.AreEqual("note of the first incident", firstAfterUnchanged.Notes.Single().Text, "the note of the first incident survives an unchanged run");
        Assert.AreEqual("note of the third incident", thirdAfterUnchanged.Notes.Single().Text, "the note of the third incident survives an unchanged run");
        Assert.AreEqual(1L, merged.Merged, "the third run merges the second and the third incident");
        Assert.AreEqual(2L, merged.Updated, "both rebuilt incidents update a stored one");
        Assert.AreEqual("note of the first incident", firstAfterMerge.Notes.Single().Text, "the note of an updated incident stays");
        Assert.AreEqual(ids[1], secondAfterMerge.Notes.Single().IncidentId, "the note of the merged incident now belongs to the one that stays");
        Assert.AreEqual(ids[2], secondAfterMerge.Notes.Single().WrittenFor, "it keeps the number it was written for");
        Assert.AreEqual("note of the third incident", secondAfterMerge.Notes.Single().Text, "its text is unchanged");
        Assert.IsEmpty(thirdAfterMerge.Notes, "the incident that went holds no note");
        Assert.AreEqual(2L, repeated.Unchanged, "the fourth run changes nothing");
        Assert.AreEqual("note of the third incident", secondAfterRepeat.Notes.Single().Text, "the moved note survives another run");
    }

    /// <summary>
    /// A stored incident that no rebuilt incident overlaps is kept as it is and counted.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorKeepsStoredIncidentsWithoutMatch()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddDays(1));
        var old = new Incident
                  {
                      Start = IncidentSamples.Base.AddYears(-3),
                      End = IncidentSamples.Base.AddYears(-3).AddHours(2),
                      WindowBeforeSeconds = 3600,
                      WindowAfterSeconds = 1800,
                      FirstKillAt = IncidentSamples.Base.AddYears(-3).AddHours(1),
                      LastKillAt = IncidentSamples.Base.AddYears(-3).AddHours(1),
                      KillCount = 1
                  };
        var savedAt = IncidentSamples.Base.AddDays(-1);

        await store.SaveIncidentAsync(old, savedAt, TestContext.CancellationToken);
        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)));

        // Act
        var result = await RunAsync(store, store, clock, []);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Created, "the rebuilt incident is new");
        Assert.AreEqual(1L, result.Kept, "the old incident is kept");
        Assert.HasCount(2, stored, "both incidents are stored");
        Assert.AreEqual(JsonSerializer.Serialize(old), JsonSerializer.Serialize(stored[0].Incident), "the old incident is unchanged");
        Assert.AreEqual(savedAt, stored[0].UpdatedAt, "updated_at of the old incident is untouched");
    }

    /// <summary>
    /// An incident that the store refuses is skipped and counted, and the run goes on with the next one.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorSkipsInvalidIncidentAndContinues()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddDays(1));
        var refusing = new RefusingIncidentStore(store, 2);
        var saved = new List<SavedIncident>();
        var logger = new ListLogger();

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)), IncidentSamples.Kill(At(180)), IncidentSamples.Kill(At(360)));

        // Act
        var result = await RunAsync(store, refusing, clock, saved, logger);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(3, refusing.Saves, "all three incidents were offered to the store");
        Assert.AreEqual(3L, result.Incidents, "built incidents, the skipped one included");
        Assert.AreEqual(3L, result.Kills, "kills");
        Assert.AreEqual(2L, result.Created, "created");
        Assert.AreEqual(1L, result.Skipped, "skipped");
        Assert.AreEqual(0L, result.Kept, "nothing is left over");
        Assert.AreSequenceEqual([At(0), At(360)], saved.Select(item => item.Incident.FirstKillAt), "the first and the third incident were passed on");
        Assert.AreSequenceEqual([At(0), At(360)], stored.Select(row => row.Incident.FirstKillAt), "the first and the third incident are stored");
        Assert.AreSequenceEqual([(LogLevel.Warning, new EventId(33))], logger.Entries, "one warning with the event ID of the skipped incident");
        Assert.AreSequenceEqual([$"incident skipped {At(180).ToString("O", CultureInfo.InvariantCulture)} store: invalid incident: refused by the test double"], logger.Messages, "the warning names the first kill and the store's reason");
    }

    /// <summary>
    /// A reader that returns the same full page again makes the run fail instead of looping.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorFailsWhenPageDoesNotAdvance()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var reader = new RepeatingRecordReader();
        var reconstructor = new IncidentReconstructor(reader, store, store, BuiltInSignatures.Catalog, _before, _after, new FakeTimeProvider(IncidentSamples.Base));

        // Act
        var exception = await Assert.ThrowsExactlyAsync<StoreException>(() => reconstructor.RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken), "the page does not advance");

        // Assert
        Assert.AreEqual("store: reading records: page did not advance", exception.Message, "message");
        Assert.IsLessThan(5, reader.Calls, "the run stops after the page repeated");
    }

    /// <summary>
    /// The spike query of an incident longer than 744 hours covers its first 744 hours, and the query for new templates covers the whole window.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorClipsSpikeRangeToMaxHours()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddYears(1));
        var templates = new RecordingTemplateReader(store);
        var window = TimeSpan.FromHours(24);
        var reconstructor = new IncidentReconstructor(store, templates, store, BuiltInSignatures.Catalog, window, window, clock);
        var kills = Enumerable.Range(0, 20).Select(index => IncidentSamples.Kill(IncidentSamples.Base.AddHours(40 * index))).ToArray();
        var start = IncidentSamples.Base - window;
        var end = IncidentSamples.Base.AddHours(40 * 19) + window;

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, kills);

        // Act
        var result = await reconstructor.RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Incidents, "the chained kills form one incident");
        Assert.HasCount(1, stored, "one stored incident");
        Assert.AreEqual(20L, stored[0].Incident.KillCount, "kills");
        Assert.IsGreaterThan(TimeSpan.FromHours(744), stored[0].Incident.End - stored[0].Incident.Start, "the window is longer than 744 hours");
        Assert.HasCount(1, templates.SpikeQueries, "one spike query");
        Assert.AreEqual(start, templates.SpikeQueries[0].From, "the spike query starts with the incident");
        Assert.AreEqual(start.AddHours(StorageLimits.MaxSpikeRangeHours), templates.SpikeQueries[0].To, "the spike query is clipped to 744 hours");
        Assert.AreEqual(20, templates.SpikeQueries[0].Limit, "spike limit");
        Assert.HasCount(1, templates.NewTemplateQueries, "one query for new templates");
        Assert.AreEqual(start, templates.NewTemplateQueries[0].From, "the new template query starts with the incident");
        Assert.AreEqual(end, templates.NewTemplateQueries[0].To, "the new template query covers the whole window");
        Assert.AreEqual(20, templates.NewTemplateQueries[0].Limit, "new template limit");
    }

    /// <summary>
    /// Snapshots are read one per page, lines and metrics a thousand per page, and every snapshot once per incident window.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task IncidentReconstructorReadsSnapshotsOnePerPage()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var clock = new FakeTimeProvider(IncidentSamples.Base.AddDays(1));
        var recording = new RecordingRecordReader(store);
        var reconstructor = new IncidentReconstructor(recording, store, store, BuiltInSignatures.Catalog, _before, _after, clock);
        var records = new List<DataRecord>();

        foreach (var offset in new[] { 0, 300 })
        {
            records.Add(IncidentSamples.Kill(At(offset)));
            records.Add(IncidentSamples.Processes(At(offset - 30), ("web", 100)));
            records.Add(IncidentSamples.Processes(At(offset - 20), ("web", 200)));
            records.Add(IncidentSamples.Processes(At(offset - 10), ("web", 300)));
            records.Add(IncidentSamples.Connections(At(offset - 20), 5, "web"));
            records.Add(IncidentSamples.Connections(At(offset - 10), 9, "web"));
            records.Add(IncidentSamples.Metric(At(offset - 5), "load1", 1.5));
        }

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, [.. records]);

        // Act
        var result = await reconstructor.RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);

        // Assert
        var processQueries = recording.Queries.Where(query => query.Kind == RecordKind.ProcessSnapshot).ToList();
        var connectionQueries = recording.Queries.Where(query => query.Kind == RecordKind.ConnectionSnapshot).ToList();
        var lineQueries = recording.Queries.Where(query => query.Kind == RecordKind.LogLine).ToList();
        var metricQueries = recording.Queries.Where(query => query.Kind == RecordKind.Metric).ToList();
        var processIds = recording.Returned.Where(row => row.Kind == RecordKind.ProcessSnapshot).Select(row => row.Id).ToList();
        var connectionIds = recording.Returned.Where(row => row.Kind == RecordKind.ConnectionSnapshot).Select(row => row.Id).ToList();

        Assert.AreEqual(2L, result.Created, "two incidents");
        Assert.IsNotEmpty(processQueries, "process snapshots were read");
        Assert.IsNotEmpty(connectionQueries, "connection snapshots were read");
        Assert.IsNotEmpty(lineQueries, "log lines were read");
        Assert.IsNotEmpty(metricQueries, "metrics were read");
        Assert.IsTrue(processQueries.All(query => query.Limit == 1), "process snapshots are read one per page");
        Assert.IsTrue(connectionQueries.All(query => query.Limit == 1), "connection snapshots are read one per page");
        Assert.IsTrue(lineQueries.All(query => query.Limit == 1000), "log lines are read a thousand per page");
        Assert.IsTrue(metricQueries.All(query => query.Limit == 1000), "metrics are read a thousand per page");
        Assert.HasCount(6, processIds, "every process snapshot was returned");
        Assert.HasCount(6, processIds.Distinct().ToList(), "every process snapshot was read exactly once");
        Assert.HasCount(4, connectionIds, "every connection snapshot was returned");
        Assert.HasCount(4, connectionIds.Distinct().ToList(), "every connection snapshot was read exactly once");
    }

    /// <summary>
    /// A stored incident of agent kills whose window starts before the log period stays unchanged, although a new kill in its window would update it, and counts as unchanged.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    public async Task IncidentReconstructorRunLeavesIncidentBeforeLogPeriodUnchanged()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, IncidentSamples.Base.AddDays(1), TestContext.CancellationToken, AgentRecords.KillLine(At(0)));
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);

        var before = (await ReadAllAsync(store)).Single();

        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.KillLine(At(10), 1111));

        // Act
        var result = await RunRetainedAsync(store);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Unchanged, "the cluster before the log period counts as unchanged");
        Assert.AreEqual(0L, result.Created + result.Updated + result.Merged, "nothing is created, updated or merged");
        Assert.HasCount(1, stored, "one incident is stored");
        Assert.AreEqual(before.Id, stored[0].Id, "the incident keeps its ID");
        Assert.AreEqual(JsonSerializer.Serialize(before.Incident), JsonSerializer.Serialize(stored[0].Incident), "the incident is unchanged, without the new kill");
        Assert.AreEqual(before.UpdatedAt, stored[0].UpdatedAt, "updated_at is untouched");
    }

    /// <summary>
    /// A cluster of agent kills whose window starts before the log period is not saved without a hold or with a hold of only part of its window, while a cluster in the log period is.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    public async Task IncidentReconstructorRunSavesNoNewAgentIncidentBeforeLogPeriodOutsideHolds()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();
        var partlyHeld = At(180);
        var recent = _late.AddDays(-1);

        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.KillLine(At(0)), AgentRecords.KillLine(partlyHeld), AgentRecords.KillLine(recent));
        await SaveHoldAsync(store, partlyHeld.AddMinutes(-30), partlyHeld.AddMinutes(30));

        // Act
        var result = await RunRetainedAsync(store);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreSequenceEqual([recent], stored.Select(row => row.Incident.FirstKillAt), "only the incident in the log period is saved");
        Assert.AreEqual(1L, result.Created, "one incident is created");
        Assert.AreEqual(2L, result.Unchanged, "the two clusters before the log period count as unchanged");
    }

    /// <summary>
    /// A cluster of agent kills before the log period whose whole window lies in a hold is built and saved; one without a hold is not.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    public async Task IncidentReconstructorRunBuildsHeldClusterBeforeLogPeriod()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.KillLine(At(0)), AgentRecords.KillLine(At(300)));
        await SaveHoldAsync(store, At(-120), At(60));

        // Act
        var result = await RunRetainedAsync(store);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreSequenceEqual([At(0)], stored.Select(row => row.Incident.FirstKillAt), "only the held cluster is saved");
        Assert.AreEqual(At(-60), stored[0].Incident.Start, "its window starts before the kill");
        Assert.AreEqual(At(30), stored[0].Incident.End, "its window ends after the kill");
        Assert.AreEqual(1L, result.Created, "one incident is created");
    }

    /// <summary>
    /// A cluster before the log period whose kills are all imported is built and saved; one that mixes an imported with an agent kill is not.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    public async Task IncidentReconstructorRunBuildsImportedClusterBeforeLogPeriod()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)), IncidentSamples.Kill(At(300)));
        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.KillLine(At(302), 1111));

        // Act
        var result = await RunRetainedAsync(store);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreSequenceEqual([At(0)], stored.Select(row => row.Incident.FirstKillAt), "only the cluster of imported kills is saved");
        Assert.AreEqual(1L, stored[0].Incident.KillCount, "its kill");
        Assert.AreEqual(1L, result.Created, "one incident is created");
    }

    /// <summary>
    /// A cluster whose window starts before the log period and whose imported kills reach past the log period's start plus the kill window is
    /// built and saved with every kill: the origin of each kill decides, not its capture time.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    public async Task IncidentReconstructorRunBuildsImportedClusterReachingIntoTheLogPeriod()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var start = _late - _logPeriod;
        var kills = new[] { start, start.AddMinutes(80), start.AddMinutes(160) };

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, [.. kills.Select(at => IncidentSamples.Kill(at))]);

        // Act
        var result = await RunRetainedAsync(store);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.IsGreaterThan(start + _before + _after, kills[^1], "the last kill lies past the log period's start plus the kill window");
        Assert.AreSequenceEqual([start], stored.Select(row => row.Incident.FirstKillAt), "the cluster of imported kills is saved");
        Assert.AreEqual(3L, stored[0].Incident.KillCount, "with every kill");
        Assert.AreEqual(start - _before, stored[0].Incident.Start, "its window starts before the log period");
        Assert.AreEqual(1L, result.Created, "one incident is created");
        Assert.AreEqual(0L, result.Unchanged, "nothing is left unchanged");
    }

    /// <summary>
    /// A cluster of an agent kill before the log period whose kernel event is captured 40 seconds after or before the kill's log line is built and
    /// saved with the hold the scanner made from the kernel event; the kill is dated by the earlier of the two records.
    /// </summary>
    /// <param name="offsetSeconds">Seconds from the log line to the kernel event, negative before it</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    [DataRow(40)]
    [DataRow(-40)]
    public async Task IncidentReconstructorRunBuildsHeldClusterWhoseKernelEventIsSecondsApart(int offsetSeconds)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.KillLine(At(0)), AgentRecords.OomKill(At(0).AddSeconds(offsetSeconds)));
        await new KillHoldScanner(store).ScanAsync(Policy(), _late, TestContext.CancellationToken);

        // Act
        var result = await RunRetainedAsync(store);
        var stored = await ReadAllAsync(store);

        // Assert
        var kill = At(0).AddSeconds(Math.Min(0, offsetSeconds));

        Assert.AreSequenceEqual([kill], stored.Select(row => row.Incident.FirstKillAt), "the held cluster is saved, dated by the earlier record");
        Assert.AreEqual(kill.AddMinutes(-60), stored[0].Incident.Start, "its window starts before the kill");
        Assert.AreEqual(kill.AddMinutes(30), stored[0].Incident.End, "its window ends after the kill");
        Assert.AreEqual(1L, result.Created, "one incident is created");
        Assert.AreEqual(0L, result.Unchanged, "nothing is left unchanged");
    }

    /// <summary>
    /// Without a log period, agent kills of any age are built as before: a stored incident takes a new kill in its window, and an old cluster outside every hold is saved.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    public async Task IncidentReconstructorRunWithoutLogPeriodRebuildsAsBefore()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, IncidentSamples.Base.AddDays(1), TestContext.CancellationToken, AgentRecords.KillLine(At(0)));
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);
        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.KillLine(At(10), 1111), AgentRecords.KillLine(At(300)));

        var reconstructor = new IncidentReconstructor(store, store, store, BuiltInSignatures.Catalog, _before, _after, new FakeTimeProvider(_late))
                            {
                                Holds = store
                            };

        // Act
        var result = await reconstructor.RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreSequenceEqual([At(0), At(300)], stored.Select(row => row.Incident.FirstKillAt), "both clusters are stored");
        Assert.AreEqual(2L, stored[0].Incident.KillCount, "the stored incident took the new kill in its window");
        Assert.AreEqual(1L, result.Updated, "the stored incident is updated");
        Assert.AreEqual(1L, result.Created, "the old cluster outside every hold is created");
        Assert.AreEqual(0L, result.Unchanged, "nothing is left unchanged");
    }

    /// <summary>
    /// With a log period but no store of holds, a cluster of agent kills before the log period is left unchanged, as no hold can keep it.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC13")]
    public async Task IncidentReconstructorRunWithoutHoldStoreSavesNoAgentIncidentBeforeLogPeriod()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.KillLine(At(0)));
        await SaveHoldAsync(store, At(-120), At(60));

        var reconstructor = new IncidentReconstructor(store, store, store, BuiltInSignatures.Catalog, _before, _after, new FakeTimeProvider(_late))
                            {
                                LogPeriodStart = _late - _logPeriod
                            };

        // Act
        var result = await reconstructor.RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.IsEmpty(stored, "no incident is saved");
        Assert.AreEqual(1L, result.Unchanged, "the cluster counts as unchanged");
        Assert.AreEqual(0L, result.Created, "nothing is created");
    }

    /// <summary>
    /// A kill that the agent reports only as a backfilled kernel event makes an incident detected after the fact.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task IncidentReconstructorBackfilledKillMarksAfterTheFact()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await new AgentRecords().WriteAsync(store, At(0).AddHours(3), TestContext.CancellationToken, AgentRecords.OomKill(At(0)));

        // Act
        var result = await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Created, "the kernel event makes an incident");
        Assert.IsFalse(stored.Single().Incident.DetectedLive, "no record of the kill was stored live");
    }

    /// <summary>
    /// A kill of an imported log line has no live record, so its incident reads after the fact.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task IncidentReconstructorImportedKillMarksAfterTheFact()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)));

        // Act
        var result = await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Created, "the imported kill makes an incident");
        Assert.IsFalse(stored.Single().Incident.DetectedLive, "an imported kill was never seen live");
    }

    /// <summary>
    /// One live copy of a kill that is otherwise backfilled makes the incident live, and the copies are one kill.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task IncidentReconstructorOneLiveCopyMarksLive()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, At(0).AddSeconds(1), TestContext.CancellationToken, AgentRecords.KillLine(At(0).AddSeconds(1)));
        await agent.WriteAsync(store, At(0).AddHours(3), TestContext.CancellationToken, AgentRecords.OomKill(At(0)));

        // Act
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);

        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, stored.Single().Incident.KillCount, "one kill");
        Assert.AreEqual(2L, stored.Single().Incident.Kills[0].LineCount, "of two records");
        Assert.IsTrue(stored.Single().Incident.DetectedLive, "one live record is enough");
    }

    /// <summary>
    /// A live kill that is the seventeenth of an incident, which keeps 16 kills, still makes it live.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task IncidentReconstructorLiveSeventeenthKillMarksLive()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, At(32), TestContext.CancellationToken, AgentRecords.OomKill(At(32)));
        await agent.WriteAsync(store, At(32).AddHours(3), TestContext.CancellationToken, [.. Enumerable.Range(0, 16).Select(index => AgentRecords.OomKill(At(index * 2)))]);

        // Act
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);

        var stored = await ReadAllAsync(store);

        // Assert
        Assert.HasCount(1, stored, "one incident");
        Assert.AreEqual(17L, stored[0].Incident.KillCount, "17 kills are counted");
        Assert.HasCount(16, stored[0].Incident.Kills, "16 are kept");
        Assert.IsTrue(stored[0].Incident.DetectedLive, "the live kill is counted, kept or not");
    }

    /// <summary>
    /// Many agent lines of the capture time of an imported kill do not make it an agent kill, and an agent kernel kill among them still is one:
    /// before the log period the first is built and the second is left unchanged.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task IncidentReconstructorManyAgentLinesOfOneTimeJudgeKill()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        for (var chunk = 0; chunk < 6; chunk++)
        {
            await agent.WriteAsync(store, _late, TestContext.CancellationToken, [.. Enumerable.Range(0, 500).Select(_ => IncidentSamples.Line(At(0), "cron", "heartbeat ok"))]);
        }

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)));
        await agent.WriteAsync(store, _late, TestContext.CancellationToken, AgentRecords.OomKill(At(300)));

        // Act
        var result = await RunRetainedAsync(store);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(2L, result.Kills, "both kills are counted");
        Assert.AreEqual(1L, result.Created, "the imported kill is built before the log period");
        Assert.AreEqual(1L, result.Unchanged, "the agent kill is left unchanged there");
        Assert.AreEqual(At(0), stored.Single().Incident.FirstKillAt, "the incident is the imported one");
    }

    /// <summary>
    /// A kernel event and its copies from the journal and from a shipped file, stored in three batches, are one kill.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC5")]
    public async Task IncidentReconstructorKernelKillAndCopiesInTwoBatchesCountOneKill()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await agent.WriteAsync(store, At(0), TestContext.CancellationToken, AgentRecords.OomKill(At(0)));
        await agent.WriteAsync(store, At(0).AddSeconds(1), TestContext.CancellationToken, AgentRecords.KillLine(At(0).AddSeconds(1)));
        await agent.WriteAsync(store, At(0).AddSeconds(2), TestContext.CancellationToken, IncidentSamples.Kill(At(0).AddSeconds(2)));

        // Act
        var result = await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Kills, "one kill");
        Assert.AreEqual(1L, stored.Single().Incident.KillCount, "one kill in the incident");
        Assert.AreEqual(3L, stored.Single().Incident.Kills[0].LineCount, "of three records");
        Assert.HasCount(3, stored.Single().Incident.Kills[0].RecordIds, "named by their IDs");
    }

    /// <summary>
    /// A kernel event of a boot with its boot time counts as the last boot: the snapshot period starts there.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task IncidentReconstructorKernelBootSetsSnapshotPeriod()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var boot = new DataRecord
                   {
                       Source = "kernel",
                       CapturedAt = At(-20),
                       Data = new KernelEvent
                              {
                                  Type = KernelEvent.TypeBoot,
                                  Boot = new Boot
                                         {
                                             BootId = "0123abcd-0123-0123-0123-0123456789ab",
                                             BootedAt = At(-20)
                                         }
                              }
                   };

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)), IncidentSamples.Processes(At(-30), ("mariadbd", 300)), IncidentSamples.Processes(At(-10), ("mariadbd", 900)));
        await new AgentRecords().WriteAsync(store, At(-20), TestContext.CancellationToken, boot);

        // Act
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)), []);

        var incident = (await ReadAllAsync(store)).Single().Incident;

        // Assert
        Assert.AreEqual(At(-20), incident.Hypothesis.RecentBootAt, "the last boot");
        Assert.AreEqual(1L, incident.Hypothesis.SnapshotCount, "only the snapshot after the boot counts");
        Assert.ContainsSingle(entry => entry.Type == IncidentSignatures.Boot, incident.Timeline, "the boot is in the timeline");
    }

    /// <summary>
    /// A gap captured after the window whose span overlaps it is an entry of the timeline.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task IncidentReconstructorGapCapturedAfterWindowIsInTimeline()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)));
        await new AgentRecords().WriteAsync(store, At(0).AddDays(2), TestContext.CancellationToken, AgentGap(At(0).AddDays(2), At(-10), At(-5)));

        // Act
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(3)), []);

        var incident = (await ReadAllAsync(store)).Single().Incident;

        // Assert
        var entry = incident.Timeline.Single(candidate => candidate.Type == IncidentSignatures.Gap);

        Assert.AreEqual(At(-10), entry.At, "the entry starts with the gap");
        Assert.AreEqual(GapCause.AgentNotRunning, entry.Texts["cause"], "the cause");
    }

    /// <summary>
    /// A gap whose span lies outside the window is no entry, though it was captured inside the band.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task IncidentReconstructorGapOutsideWindowIsNotInTimeline()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)));
        await new AgentRecords().WriteAsync(store, At(60), TestContext.CancellationToken, AgentGap(At(60), At(-10), At(-5)), AgentGap(At(60), At(-200), At(-100)));

        // Act
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(3)), []);

        var incident = (await ReadAllAsync(store)).Single().Incident;

        // Assert
        Assert.AreSequenceEqual([At(-10)], incident.Timeline.Where(entry => entry.Type == IncidentSignatures.Gap).Select(entry => entry.At), "only the gap that overlaps the window");
    }

    /// <summary>
    /// A gap captured more than 7 days after the window is no entry, though its span overlaps it, and one captured within 7 days is.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task IncidentReconstructorGapCapturedPastSevenDaysIsNotInTimeline()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var agent = new AgentRecords();

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)));
        await agent.WriteAsync(store, At(0).AddDays(6), TestContext.CancellationToken, AgentGap(At(0).AddDays(6), At(-10), At(-5)));
        await agent.WriteAsync(store, At(0).AddDays(8), TestContext.CancellationToken, AgentGap(At(0).AddDays(8), At(-8), At(-3)));

        // Act
        await RunAsync(store, store, new FakeTimeProvider(IncidentSamples.Base.AddDays(9)), []);

        var incident = (await ReadAllAsync(store)).Single().Incident;

        // Assert
        Assert.AreSequenceEqual([At(-10)], incident.Timeline.Where(entry => entry.Type == IncidentSignatures.Gap).Select(entry => entry.At), "only the gap captured within 7 days");
    }

    /// <summary>
    /// A rebuild builds the clusters whose window overlaps a touch of its range and leaves the others, which stay as they are.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task IncidentReconstructorRebuildBuildsOnlyClustersOverlappingATouch()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var saved = new List<SavedIncident>();
        var reconstructor = new IncidentReconstructor(store, store, store, BuiltInSignatures.Catalog, _before, _after, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)));

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(0)), IncidentSamples.Kill(At(300), pid: 4343));

        var range = new ReconstructionRange
                    {
                        Start = At(-600),
                        End = At(600),
                        Touches = [Touch(1, At(0))]
                    };

        // Act
        var result = await reconstructor.RebuildAsync(range,
                                                      item =>
                                                      {
                                                          saved.Add(item);

                                                          return Task.CompletedTask;
                                                      },
                                                      TestContext.CancellationToken);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Created, "the touched cluster is built");
        Assert.AreEqual(1L, result.Incidents, "and no other");
        Assert.AreEqual(0L, result.Kept, "a rebuild keeps no count of other incidents");
        Assert.HasCount(1, stored, "one stored incident");
        Assert.AreEqual(At(0), stored[0].Incident.FirstKillAt, "the touched one");
        Assert.HasCount(1, saved, "the callback saw it");
    }

    /// <summary>
    /// A rebuild reads only the range: a kill before it is not read, and a touch inside it builds the cluster that overlaps it.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task IncidentReconstructorRebuildReadsOnlyItsRange()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        var reconstructor = new IncidentReconstructor(store, store, store, BuiltInSignatures.Catalog, _before, _after, new FakeTimeProvider(IncidentSamples.Base.AddDays(1)));

        await IncidentSamples.WriteAsync(store, TestContext.CancellationToken, IncidentSamples.Kill(At(-300), pid: 4343), IncidentSamples.Kill(At(0)));

        var range = new ReconstructionRange
                    {
                        Start = At(-120),
                        End = At(120),
                        Touches = [Touch(2, At(0))]
                    };

        // Act
        var result = await reconstructor.RebuildAsync(range, _ => Task.CompletedTask, TestContext.CancellationToken);
        var stored = await ReadAllAsync(store);

        // Assert
        Assert.AreEqual(1L, result.Kills, "one kill in the range");
        Assert.AreEqual(1L, result.Created, "one incident");
        Assert.AreEqual(At(0), stored.Single().Incident.FirstKillAt, "the kill inside the range");
    }

    /// <summary>
    /// Returns a time relative to the first kill of the samples.
    /// </summary>
    /// <param name="minutes">Minutes after the first kill, negative before it</param>
    /// <returns>The time</returns>
    private static DateTimeOffset At(int minutes)
    {
        return IncidentSamples.Base.AddMinutes(minutes);
    }

    /// <summary>
    /// Creates the agent record of a gap.
    /// </summary>
    /// <param name="captured">The capture time</param>
    /// <param name="from">The start of the gap</param>
    /// <param name="to">The end of the gap</param>
    /// <returns>The record</returns>
    private static DataRecord AgentGap(DateTimeOffset captured, DateTimeOffset from, DateTimeOffset to)
    {
        return new DataRecord
               {
                   Source = "agent",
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
    /// Creates the touch of a record at a time.
    /// </summary>
    /// <param name="id">The record ID</param>
    /// <param name="at">The capture time</param>
    /// <returns>The touch</returns>
    private static IncidentTouch Touch(long id, DateTimeOffset at)
    {
        return new IncidentTouch
               {
                   Id = id,
                   Start = at,
                   End = at.AddTicks(1)
               };
    }

    /// <summary>
    /// Creates the default retention policy with the reconstructor's kill window.
    /// </summary>
    /// <returns>The policy</returns>
    private static RetentionPolicy Policy()
    {
        return new RetentionPolicy
               {
                   Raw = TimeSpan.FromDays(30),
                   FiveMinuteRollups = TimeSpan.FromDays(365),
                   HourlyRollups = TimeSpan.FromDays(1095),
                   Logs = _logPeriod,
                   Snapshots = TimeSpan.FromDays(30),
                   Events = TimeSpan.FromDays(1095),
                   KillWindowBefore = _before,
                   KillWindowAfter = _after
               };
    }

    /// <summary>
    /// Runs the reconstruction with the built-in catalog and the default windows.
    /// </summary>
    /// <param name="store">The store that is read</param>
    /// <param name="incidents">The store that saves the incidents</param>
    /// <param name="clock">The clock</param>
    /// <param name="saved">Receives every saved incident</param>
    /// <param name="logger">The logger of the reconstructor, or <c>null</c> for none</param>
    /// <returns>A task that returns the result</returns>
    private Task<ReconstructionResult> RunAsync(SqliteStore store, IIncidentStore incidents, FakeTimeProvider clock, List<SavedIncident> saved, ILogger? logger = null)
    {
        var reconstructor = new IncidentReconstructor(store, store, incidents, BuiltInSignatures.Catalog, _before, _after, clock)
                            {
                                Logger = logger
                            };

        return reconstructor.RunAsync(item =>
                                      {
                                          saved.Add(item);

                                          return Task.CompletedTask;
                                      },
                                      TestContext.CancellationToken);
    }

    /// <summary>
    /// Runs the reconstruction 100 days after the first kill with a log period of 90 days and the store's holds.
    /// </summary>
    /// <param name="store">The store that is read and saves the incidents</param>
    /// <returns>A task that returns the result</returns>
    private Task<ReconstructionResult> RunRetainedAsync(SqliteStore store)
    {
        var reconstructor = new IncidentReconstructor(store, store, store, BuiltInSignatures.Catalog, _before, _after, new FakeTimeProvider(_late))
                            {
                                LogPeriodStart = _late - _logPeriod,
                                Holds = store
                            };

        return reconstructor.RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);
    }

    /// <summary>
    /// Saves a hold without moving the scan progress.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="start">The start of the hold</param>
    /// <param name="end">The end of the hold</param>
    /// <returns>A task that completes when the hold is saved</returns>
    private async Task SaveHoldAsync(SqliteStore store, DateTimeOffset start, DateTimeOffset end)
    {
        var progress = await store.KillScanProgressAsync(TestContext.CancellationToken);

        await store.SaveKillScanAsync([
                                          new RetentionHold
                                          {
                                              Start = start,
                                              End = end
                                          }
                                      ],
                                      progress,
                                      TestContext.CancellationToken);
    }

    /// <summary>
    /// Reads every stored incident.
    /// </summary>
    /// <param name="store">The store</param>
    /// <returns>A task that returns the incidents</returns>
    private Task<IReadOnlyList<StoredIncident>> ReadAllAsync(SqliteStore store)
    {
        return store.IncidentsAsync(new IncidentQuery
                                    {
                                        From = StorableTime.Min,
                                        To = StorableTime.Max,
                                        Limit = 100
                                    },
                                    TestContext.CancellationToken);
    }

    /// <summary>
    /// Saves a note.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="incidentId">The incident</param>
    /// <param name="writtenFor">The number the note is written for</param>
    /// <param name="text">The text</param>
    /// <returns>A task that completes when the note is saved</returns>
    private async Task SaveNoteAsync(SqliteStore store, long incidentId, long writtenFor, string text)
    {
        var outcome = await store.SaveIncidentNoteAsync(new IncidentNoteEdit
                                                        {
                                                            IncidentId = incidentId,
                                                            WrittenFor = writtenFor,
                                                            Text = text,
                                                            SavedAt = IncidentSamples.Base.AddDays(1).AddMinutes(1)
                                                        },
                                                        TestContext.CancellationToken);

        Assert.AreEqual(IncidentNoteOutcome.Saved, outcome, "the note is saved");
    }

    #endregion // Methods
}