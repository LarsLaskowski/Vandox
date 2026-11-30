using System.Text.Json;

using Vandox.Backend.Incidents;
using Vandox.Core.Incidents;
using Vandox.Core.Model;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="LiveIncidentPass"/> over a real store
/// </summary>
[TestClass]
public class LiveIncidentPassTests
{
    #region Constants

    private const string SkippedLine = "incident skipped";

    private static readonly DateTimeOffset _base = IncidentSamples.Base;

    private static readonly DateTimeOffset _now = IncidentSamples.Base.AddDays(1);

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A live kernel kill stored after the start gives an incident with the kill, the other events of its window and the hypothesis.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    public async Task LiveIncidentPassLiveKernelKillCreatesIncidentWithTimeline()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base), IncidentSamples.Line(_base.AddMinutes(-10), "systemd", "Started mariadb.service - MariaDB database server."));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();

        // Assert
        Assert.IsFalse(result.Started, "the start pass is over");
        Assert.AreEqual(2L, result.Records, "both records are touches");
        Assert.AreEqual(1L, result.Incidents.Created, "one incident is created");
        Assert.HasCount(1, stored, "one stored incident");
        Assert.AreEqual(1L, stored[0].Incident.KillCount, "the kill");
        Assert.AreEqual(4242L, stored[0].Incident.Kills[0].VictimPid, "the victim of the kernel event");
        Assert.AreEqual(_base, stored[0].Incident.FirstKillAt, "time of the kill");
        Assert.IsTrue(stored[0].Incident.DetectedLive, "stored live");
        Assert.AreSequenceEqual([IncidentSignatures.ServiceStart, IncidentSignatures.OomKill], stored[0].Incident.Timeline.Select(entry => entry.Type), "the timeline holds the kill and the other event of the window");
        Assert.IsNotNull(stored[0].Incident.Hypothesis, "the hypothesis");
    }

    /// <summary>
    /// A kill dated in the future is built.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    public async Task LiveIncidentPassFutureKillCreatesIncident()
    {
        // Arrange
        var future = _now.AddDays(3);

        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(future));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();

        // Assert
        Assert.AreEqual(1L, result.Incidents.Created, "one incident is created");
        Assert.AreEqual(future, stored.Single().Incident.FirstKillAt, "the kill keeps its future time");
    }

    /// <summary>
    /// A snapshot that arrives later as backfill and lies in the window of an incident updates it, with the same number and its note.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task LiveIncidentPassBackfilledSnapshotInWindowUpdatesIncident()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));
        await rig.Pass.RunAsync(TestContext.CancellationToken);

        var first = (await rig.IncidentsAsync()).Single();

        await SaveNoteAsync(rig, first.Id);
        await rig.WriteBackfilledAsync(IncidentSamples.Processes(_base.AddMinutes(-20), ("mariadbd", 300)));
        rig.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();
        var notes = await rig.Store.IncidentNotesAsync(first.Id, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1L, result.Incidents.Updated, "the incident is updated");
        Assert.AreEqual(0L, result.Incidents.Created, "none is created");
        Assert.HasCount(1, stored, "still one incident");
        Assert.AreEqual(first.Id, stored[0].Id, "the same number");
        Assert.AreEqual(0L, first.Incident.Hypothesis.SnapshotCount, "no snapshot before");
        Assert.AreEqual(1L, stored[0].Incident.Hypothesis.SnapshotCount, "the snapshot is in the rebuilt incident");
        Assert.AreEqual(rig.Clock.GetUtcNow(), stored[0].UpdatedAt, "a newer last changed time");
        Assert.AreEqual("a note", notes.Notes.Single().Text, "the note is kept");
    }

    /// <summary>
    /// A backfilled kill whose window overlaps an incident joins it: one incident, still live, with its number and note.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task LiveIncidentPassOverlappingKillJoinsIncidentKeepsNote()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));
        await rig.Pass.RunAsync(TestContext.CancellationToken);

        var first = (await rig.IncidentsAsync()).Single();

        await SaveNoteAsync(rig, first.Id);
        await rig.WriteBackfilledAsync(AgentRecords.OomKill(_base.AddMinutes(10)));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();
        var notes = await rig.Store.IncidentNotesAsync(first.Id, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1L, result.Incidents.Updated, "the incident is updated");
        Assert.HasCount(1, stored, "one incident");
        Assert.AreEqual(first.Id, stored[0].Id, "the same number");
        Assert.AreEqual(2L, stored[0].Incident.KillCount, "both kills");
        Assert.IsTrue(stored[0].Incident.DetectedLive, "the incident stays live");
        Assert.AreEqual("a note", notes.Notes.Single().Text, "the note is kept");
    }

    /// <summary>
    /// A backfilled kill between two incidents whose windows it overlaps merges them into one.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task LiveIncidentPassBackfilledKillBridgingTwoIncidentsMergesThem()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base), AgentRecords.OomKill(_base.AddHours(2)));
        await rig.Pass.RunAsync(TestContext.CancellationToken);

        var before = await rig.IncidentsAsync();

        await rig.WriteBackfilledAsync(AgentRecords.OomKill(_base.AddMinutes(45)));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();

        // Assert
        Assert.HasCount(2, before, "two incidents before the bridge");
        Assert.HasCount(1, stored, "one incident after it");
        Assert.AreEqual(3L, stored[0].Incident.KillCount, "all three kills");
        Assert.IsGreaterThanOrEqualTo(1L, result.Incidents.Merged, "an incident was merged away");
        Assert.IsTrue(stored[0].Incident.DetectedLive, "live");
    }

    /// <summary>
    /// A gap captured after the window whose span overlaps it updates the incident, which then holds the gap in its timeline.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task LiveIncidentPassGapCapturedAfterWindowUpdatesIncident()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));
        await rig.Pass.RunAsync(TestContext.CancellationToken);
        await rig.WriteLiveAsync(AgentGap(_base.AddDays(2), _base.AddMinutes(-10), _base.AddMinutes(-5)));
        rig.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();

        // Assert
        Assert.AreEqual(1L, result.Incidents.Updated, "the incident is updated");
        Assert.HasCount(1, stored, "one incident");
        Assert.AreEqual(GapCause.AgentNotRunning, stored[0].Incident.Timeline.Single(entry => entry.Type == IncidentSignatures.Gap).Texts["cause"], "the gap is in the timeline");
    }

    /// <summary>
    /// A record that lies in no stored window builds nothing and leaves the incidents as they are, and the cursor moves past it.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task LiveIncidentPassRecordOutsideEveryWindowBuildsNothing()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));
        await rig.Pass.RunAsync(TestContext.CancellationToken);

        var before = (await rig.IncidentsAsync()).Single();

        await rig.WriteLiveAsync(IncidentSamples.Line(_base.AddDays(10), "cron", "heartbeat ok"));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var after = (await rig.IncidentsAsync()).Single();
        var progress = await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1L, result.Records, "one record was read");
        Assert.AreEqual(0L, result.Incidents.Created + result.Incidents.Updated + result.Incidents.Unchanged, "no incident was built");
        Assert.AreEqual(before.UpdatedAt, after.UpdatedAt, "the incident was not touched");
        Assert.AreEqual(progress.HighestId, progress.AfterId, "the cursor moved past the record");
    }

    /// <summary>
    /// What the pass built is what a full run builds from the same data: kernel kills, copies, boots, snapshots and gaps, and every incident is unchanged.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task LiveIncidentPassIncidentEqualsFullRun()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(KernelBoot(_base.AddMinutes(-40)),
                                 IncidentSamples.Line(_base.AddMinutes(-30), "systemd", "Started mariadb.service - MariaDB database server."),
                                 IncidentSamples.Processes(_base.AddMinutes(-20), ("mariadbd", 300), ("pzstd", 100)),
                                 IncidentSamples.Processes(_base.AddMinutes(-10), ("mariadbd", 900), ("pzstd", 200)),
                                 AgentRecords.OomKill(_base),
                                 AgentRecords.KillLine(_base.AddSeconds(1)),
                                 AgentGap(_base.AddHours(1), _base.AddMinutes(-5), _base.AddMinutes(-2)));
        await rig.Pass.RunAsync(TestContext.CancellationToken);

        var built = await rig.IncidentsAsync();

        // Act
        var full = await rig.NewReconstructor().RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);
        var after = await rig.IncidentsAsync();

        // Assert
        Assert.HasCount(1, built, "the pass built one incident");
        Assert.AreEqual(1L, built[0].Incident.KillCount, "the kernel event and its copy are one kill");
        Assert.AreEqual(1L, full.Unchanged, "the full run finds the incident as it is");
        Assert.AreEqual(0L, full.Created + full.Updated, "and builds nothing new");
        Assert.AreEqual(built[0].UpdatedAt, after[0].UpdatedAt, "the stored incident was not touched");
    }

    /// <summary>
    /// A backfilled agent kill whose window starts before the log period follows the re-run rule: neither the pass nor a full run builds it.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task LiveIncidentPassOldWindowFollowsRerunRule()
    {
        // Arrange
        var now = _base.AddDays(100);

        await using var rig = await LiveRig.CreateAsync(now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteBatchAsync(now, AgentRecords.OomKill(_base));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var full = await rig.NewReconstructor().RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();

        // Assert
        Assert.AreEqual(1L, result.Records, "the kill is a touch");
        Assert.AreEqual(0L, result.Incidents.Created, "the pass builds nothing");
        Assert.AreEqual(1L, result.Incidents.Unchanged, "the cluster counts as unchanged, as in a full run");
        Assert.AreEqual(1L, full.Unchanged, "so does the full run");
        Assert.IsEmpty(stored, "no incident is stored");
    }

    /// <summary>
    /// A pass after a full run that built the same incident stores no duplicate and changes nothing.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task LiveIncidentPassAfterFullRunStoresNoDuplicate()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));

        var full = await rig.NewReconstructor().RunAsync(_ => Task.CompletedTask, TestContext.CancellationToken);

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var stored = await rig.IncidentsAsync();

        // Assert
        Assert.AreEqual(1L, full.Created, "the full run created the incident");
        Assert.AreEqual(1L, result.Incidents.Unchanged, "the pass finds it as it is");
        Assert.AreEqual(0L, result.Incidents.Created + result.Incidents.Updated, "and builds nothing new");
        Assert.HasCount(1, stored, "one incident");
    }

    /// <summary>
    /// A refused incident is skipped and logged once for each pass that builds it, and the pass goes on; a record that is no kill builds nothing.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentPassRefusedIncidentLogsOncePerPass()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        rig.Incidents.RefuseAll = true;

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base), IncidentSamples.Line(_base.AddMinutes(-5), "systemd", "Started mariadb.service - MariaDB database server."));

        // Act
        var first = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var afterFirst = SkippedLines(rig);
        var idle = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var afterIdle = SkippedLines(rig);

        await rig.WriteLiveAsync(IncidentSamples.Line(_base.AddMinutes(-4), "systemd", "Stopped mariadb.service - MariaDB database server."));

        var nonKill = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var afterNonKill = SkippedLines(rig);

        await rig.WriteLiveAsync(AgentRecords.OomKill(_base.AddSeconds(20)));

        var third = await rig.Pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1L, first.Incidents.Skipped, "the incident is skipped");
        Assert.AreEqual(1, afterFirst, "logged once, although two records touch it");
        Assert.AreEqual(0L, idle.Records, "an idle pass reads nothing");
        Assert.AreEqual(1, afterIdle, "and logs nothing");
        Assert.AreEqual(0L, nonKill.Incidents.Skipped, "a record that is no kill builds nothing");
        Assert.AreEqual(1, afterNonKill, "and logs nothing");
        Assert.AreEqual(1L, third.Incidents.Skipped, "a pass with a kill record in its window builds it again");
        Assert.AreEqual(2, SkippedLines(rig), "and logs it once more");
        Assert.IsEmpty(await rig.IncidentsAsync(), "nothing is stored");
    }

    /// <summary>
    /// Two groups of touches whose ranges overlap are built as one range: each cluster is built once.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentPassOverlappingGroupRangesBuildOnce()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        rig.Incidents.RefuseAll = true;

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base), AgentRecords.OomKill(_base.AddHours(2)));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(2, rig.Incidents.Saves, "one save for each cluster, none twice");
        Assert.AreEqual(2L, result.Incidents.Skipped, "both are refused");
        Assert.AreEqual(2, SkippedLines(rig), "one line for each");
    }

    /// <summary>
    /// When the second group fails with a busy store the pass ends without saving the cursor, and the next pass rebuilds the second group.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentPassSecondGroupBusyKeepsCursor()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();

        var start = (await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken)).AfterId;

        await rig.WriteLiveAsync(AgentRecords.OomKill(_base), AgentRecords.OomKill(_base.AddHours(10)), IncidentSamples.Line(_base.AddMinutes(1), "cron", "heartbeat ok"));

        rig.Incidents.BusyAtSave = 2;

        // Act
        await Assert.ThrowsExactlyAsync<StoreException>(() => rig.Pass.RunAsync(TestContext.CancellationToken), "the busy store ends the pass");

        var kept = (await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken)).AfterId;
        var afterFailure = await rig.IncidentsAsync();

        rig.Incidents.BusyAtSave = 0;

        var next = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var afterNext = await rig.IncidentsAsync();
        var progress = await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(start, kept, "the cursor did not move");
        Assert.HasCount(1, afterFailure, "only the first group was saved");
        Assert.AreEqual(1L, next.Incidents.Created, "the next pass builds the second group");
        Assert.AreEqual(1L, next.Incidents.Unchanged, "and finds the first as it is");
        Assert.HasCount(2, afterNext, "both incidents are stored");
        Assert.AreEqual(progress.HighestId, progress.AfterId, "the cursor moved");
    }

    /// <summary>
    /// A kill stored before the service stopped is built by the first pass after the restart.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentPassRestartBuildsKillStoredBeforeStop()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));
        await rig.ReopenAsync();

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.IsFalse(result.Started, "the cursor survived the restart");
        Assert.AreEqual(1L, result.Incidents.Created, "the kill is built");
    }

    /// <summary>
    /// A record stored after the retention removed older ones gets a higher ID and is caught by the next pass.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentPassCatchesRecordAfterRetentionRemoval()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.WriteLiveAsync(IncidentSamples.Line(_base.AddDays(-30), "cron", "one"), IncidentSamples.Line(_base.AddDays(-30), "cron", "two"), IncidentSamples.Line(_base.AddDays(-30), "cron", "three"));
        await rig.StartAsync();
        await rig.ExecuteAsync("PRAGMA foreign_keys = OFF; DELETE FROM records WHERE id IN (1, 2)");
        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1L, result.Records, "the new record is read");
        Assert.AreEqual(1L, result.Incidents.Created, "and built");
    }

    /// <summary>
    /// Imported records are no touches: nothing is built for them, and the cursor moves past them.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassImportedRecordsTriggerNothing()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await IncidentSamples.WriteAsync(rig.Store, TestContext.CancellationToken, IncidentSamples.Kill(_base), IncidentSamples.Line(_base.AddMinutes(-5), "cron", "heartbeat ok"));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var progress = await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(0L, result.Records, "no touch");
        Assert.AreEqual(0L, result.Incidents.Created + result.Incidents.Updated + result.Incidents.Unchanged, "nothing is built");
        Assert.IsEmpty(await rig.IncidentsAsync(), "no incident");
        Assert.AreEqual(progress.HighestId, progress.AfterId, "the cursor moved past the imported rows");
    }

    /// <summary>
    /// After rows of other origins the cursor is the highest ID, and the next pass starts from it instead of reading them again.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassImportOnlyMovesCursorToHighestId()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        var recording = new RecordingLiveIncidentStore(rig.Store);
        var pass = rig.NewPass(recording);

        await pass.RunAsync(TestContext.CancellationToken);
        await IncidentSamples.WriteAsync(rig.Store, TestContext.CancellationToken, IncidentSamples.Kill(_base), IncidentSamples.Line(_base.AddMinutes(-5), "cron", "heartbeat ok"));

        // Act
        var first = await pass.RunAsync(TestContext.CancellationToken);

        var highest = (await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken)).HighestId;
        var read = recording.Queries.Count;
        var second = await pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(0L, first.Records, "the first pass read no touch");
        Assert.AreEqual(highest, recording.Saved[^1], "it saved the highest ID");
        Assert.AreEqual(0L, second.Records, "the second pass read none");
        Assert.IsTrue(recording.Queries.Skip(read).All(query => query.AboveId == highest), "and started from the highest ID");
    }

    /// <summary>
    /// The first pass of a database sets the cursor at the highest ID and builds nothing of the records stored before.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassFirstPassStartsAtHighestId()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.WriteLiveAsync(AgentRecords.OomKill(_base));

        // Act
        var first = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var progress = await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken);
        var second = await rig.Pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.IsTrue(first.Started, "the first pass starts");
        Assert.AreEqual(1L, progress.AfterId, "the cursor is the highest ID");
        Assert.AreEqual(0L, first.Incidents.Created, "the kill stored before is left to the sub-command");
        Assert.IsFalse(second.Started, "the second pass is no start");
        Assert.IsEmpty(await rig.IncidentsAsync(), "no incident");
    }

    /// <summary>
    /// A pass reads at most 10,000 records and says that more are left; the next pass reads the rest.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassReadsAtMostTenThousandRecords()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();

        for (var chunk = 0; chunk < 21; chunk++)
        {
            await rig.WriteBatchAsync(_now, [.. Enumerable.Range(0, 500).Select(index => IncidentSamples.Line(_base.AddDays(30).AddSeconds((chunk * 500) + index), "cron", "heartbeat ok"))]);
        }

        // Act
        var first = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var second = await rig.Pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual((long)LiveIncidentPass.MaxRecordsPerPass, first.Records, "the first pass reads 10,000");
        Assert.IsTrue(first.More, "and says more are left");
        Assert.AreEqual(500L, second.Records, "the second pass reads the rest");
        Assert.IsFalse(second.More, "and no more are left");
    }

    /// <summary>
    /// A flood of kills is built one incident at a time.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassFloodBuildsOneIncidentAtATime()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteBatchAsync(_now, [.. Enumerable.Range(0, 30).Select(index => AgentRecords.OomKill(_base.AddHours(index * 3)))]);

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(30L, result.Incidents.Created, "every kill gets its incident");
        Assert.AreEqual(30, rig.Incidents.Saves, "one save each");
        Assert.AreEqual(1, rig.Incidents.MaxInFlight, "never two saves at once");
    }

    /// <summary>
    /// A flood of incidents with large timelines leaves nothing behind after the pass: the memory of the pass does not grow with the incidents it built.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassFloodRetainsBoundedMemory()
    {
        // Arrange
        var description = new string('d', 1000);

        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();

        for (var kill = 0; kill < 100; kill++)
        {
            var at = _base.AddHours(kill * 3);
            var records = new List<DataRecord>();

            records.AddRange(Enumerable.Range(0, 30).Select(line => IncidentSamples.Line(at.AddMinutes(-20).AddSeconds(line), "systemd", $"Started u{kill}x{line}.service - {description}.")));
            records.Add(AgentRecords.OomKill(at));
            await rig.WriteBatchAsync(_now, [.. records]);
        }

        var before = RetainedBytes();

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var retained = RetainedBytes() - before;

        GC.KeepAlive(rig);

        // Assert
        Assert.AreEqual(100L, result.Incidents.Created, "every kill gets its incident");
        Assert.IsLessThan(3 * 1024 * 1024, retained, "retained bytes after the pass; keeping the 100 built incidents, with 30 texts of 1,000 characters each, would be about 6 MiB");
    }

    /// <summary>
    /// A gap of 30 days rebuilds only the incidents inside the band of 7 days before its capture, not the older ones that its span also covers.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassLongGapRebuildsOnlyWithinBand()
    {
        // Arrange
        var captured = _base.AddDays(40);
        var inside = captured.AddDays(-3);
        var outside = captured.AddDays(-20);

        await using var rig = await LiveRig.CreateAsync(captured.AddDays(1), TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(outside), AgentRecords.OomKill(inside));
        await rig.Pass.RunAsync(TestContext.CancellationToken);

        var before = await rig.IncidentsAsync();

        await rig.WriteLiveAsync(AgentGap(captured, captured.AddDays(-30), captured));
        rig.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var after = await rig.IncidentsAsync();

        // Assert
        Assert.HasCount(2, before, "two incidents before the gap");
        Assert.AreEqual(1L, result.Incidents.Updated, "only the incident inside the band is rebuilt");
        Assert.Contains(entry => entry.Type == IncidentSignatures.Gap, after.Single(row => row.Incident.FirstKillAt == inside).Incident.Timeline, "the incident inside the band holds the gap");
        Assert.DoesNotContain(entry => entry.Type == IncidentSignatures.Gap, after.Single(row => row.Incident.FirstKillAt == outside).Incident.Timeline, "the older one is not touched");
        Assert.AreEqual(before.Single(row => row.Incident.FirstKillAt == outside).UpdatedAt, after.Single(row => row.Incident.FirstKillAt == outside).UpdatedAt, "its last changed time stays");
    }

    /// <summary>
    /// Gaps whose spans run from year 1 to year 9999 and over the whole storable range complete the pass; the cursor moves and only the incident in the band is rebuilt.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassExtremeGapSpansComplete()
    {
        // Arrange
        var captured = _base.AddHours(1);
        var far = _base.AddDays(-20);

        await using var rig = await LiveRig.CreateAsync(_now.AddDays(30), TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteLiveAsync(AgentRecords.OomKill(far), AgentRecords.OomKill(_base));
        await rig.Pass.RunAsync(TestContext.CancellationToken);

        var before = await rig.IncidentsAsync();

        await rig.WriteLiveAsync(AgentGap(captured, _base.AddMinutes(-5), _base.AddMinutes(-2)));
        await rig.ExecuteAsync($"UPDATE records SET data = '{JsonSerializer.Serialize(new Gap
                                                                                      {
                                                                                          From = DateTimeOffset.MinValue,
                                                                                          To = DateTimeOffset.MaxValue,
                                                                                          Cause = GapCause.AgentNotRunning
                                                                                      })}' WHERE kind = 'gap'");
        await rig.WriteLiveAsync(AgentGap(captured, _base.AddMinutes(-5), _base.AddMinutes(-2)));
        await rig.ExecuteAsync($"UPDATE records SET data = '{JsonSerializer.Serialize(new Gap
                                                                                      {
                                                                                          From = StorableTime.Min,
                                                                                          To = StorableTime.Max,
                                                                                          Cause = GapCause.AgentNotRunning
                                                                                      })}' WHERE kind = 'gap' AND data NOT LIKE '%0001-01-01%'");
        rig.Clock.Advance(TimeSpan.FromMinutes(1));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var after = await rig.IncidentsAsync();
        var progress = await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(2L, result.Records, "both gaps are touches");
        Assert.AreEqual(1L, result.Incidents.Updated, "the incident inside the band is rebuilt once");
        Assert.Contains(entry => entry.Type == IncidentSignatures.Gap, after.Single(row => row.Incident.FirstKillAt == _base).Incident.Timeline, "it holds a gap");
        Assert.AreEqual(before.Single(row => row.Incident.FirstKillAt == far).UpdatedAt, after.Single(row => row.Incident.FirstKillAt == far).UpdatedAt, "the incident outside the band is not touched");
        Assert.AreEqual(progress.HighestId, progress.AfterId, "the cursor moved");
    }

    /// <summary>
    /// Lines captured at the latest storable time, one of them a kernel kill report, complete the pass.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentPassLineAtStorableMaxCompletes()
    {
        // Arrange
        await using var rig = await LiveRig.CreateAsync(_now, TestContext.CancellationToken);

        await rig.StartAsync();
        await rig.WriteBatchAsync(StorableTime.Max, IncidentSamples.Line(StorableTime.Max, "cron", "heartbeat ok"), AgentRecords.KillLine(StorableTime.Max));

        // Act
        var result = await rig.Pass.RunAsync(TestContext.CancellationToken);
        var progress = await rig.Store.LiveIncidentProgressAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(2L, result.Records, "both lines are touches");
        Assert.AreEqual(progress.HighestId, progress.AfterId, "the cursor moved");
    }

    /// <summary>
    /// Counts the lines that report a skipped incident.
    /// </summary>
    /// <param name="rig">The rig</param>
    /// <returns>The number of lines</returns>
    private static int SkippedLines(LiveRig rig)
    {
        return rig.Logger.Messages.Count(message => message.StartsWith(SkippedLine, StringComparison.Ordinal));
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
    /// Creates the agent record of the kernel event of a boot with its boot time.
    /// </summary>
    /// <param name="bootedAt">The boot time, which is the capture time</param>
    /// <returns>The record</returns>
    private static DataRecord KernelBoot(DateTimeOffset bootedAt)
    {
        return new DataRecord
               {
                   Source = "kernel",
                   CapturedAt = bootedAt,
                   Data = new KernelEvent
                          {
                              Type = KernelEvent.TypeBoot,
                              Boot = new Boot
                                     {
                                         BootId = "0123abcd-0123-0123-0123-0123456789ab",
                                         BootedAt = bootedAt
                                     }
                          }
               };
    }

    /// <summary>
    /// Returns the bytes the process retains after a full collection, which is how the heap-bound claims are measured.
    /// </summary>
    /// <returns>The number of bytes</returns>
    private static long RetainedBytes()
    {
#pragma warning disable S1215
        return GC.GetTotalMemory(true);
#pragma warning restore S1215
    }

    /// <summary>
    /// Saves a note for an incident.
    /// </summary>
    /// <param name="rig">The rig</param>
    /// <param name="incidentId">The incident</param>
    /// <returns>A task that completes when the note is saved</returns>
    private async Task SaveNoteAsync(LiveRig rig, long incidentId)
    {
        var outcome = await rig.Store.SaveIncidentNoteAsync(new IncidentNoteEdit
                                                            {
                                                                IncidentId = incidentId,
                                                                WrittenFor = incidentId,
                                                                Text = "a note",
                                                                SavedAt = _now
                                                            },
                                                            TestContext.CancellationToken);

        Assert.AreEqual(IncidentNoteOutcome.Saved, outcome, "the note is saved");
    }

    #endregion // Methods
}