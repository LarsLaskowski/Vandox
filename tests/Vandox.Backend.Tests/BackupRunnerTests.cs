using System.Globalization;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Vandox.Backend.Maintenance;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="BackupRunner"/>
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public class BackupRunnerTests
{
    #region Constants

    /// <summary>
    /// The event id of the line that backups are on.
    /// </summary>
    private const int BackupsOnEventId = 88;

    /// <summary>
    /// The event id of the line of a written backup.
    /// </summary>
    private const int WrittenEventId = 89;

    /// <summary>
    /// The event id of the line of a failed backup.
    /// </summary>
    private const int FailedEventId = 90;

    /// <summary>
    /// The event id of the line of a rotation.
    /// </summary>
    private const int RotatedEventId = 91;

    /// <summary>
    /// The event id of the line of a backup named in the future.
    /// </summary>
    private const int FutureEventId = 92;

    /// <summary>
    /// The size of the database the scripted store reports.
    /// </summary>
    private const long DatabaseBytes = 1000;

    /// <summary>
    /// The free space that stays on the storage volume.
    /// </summary>
    private const long MinFreeBytes = 500;

    /// <summary>
    /// The content of the file outside the backup directory that links point at.
    /// </summary>
    private const string OutsideContent = "outside";

    /// <summary>
    /// The content of a backup placed before the run.
    /// </summary>
    private const string OldContent = "old backup";

    /// <summary>
    /// The time of the runs: a whole second.
    /// </summary>
    private static readonly DateTimeOffset _now = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The interval of the backups.
    /// </summary>
    private static readonly TimeSpan _interval = TimeSpan.FromHours(24);

    #endregion // Constants

    #region Fields

    /// <summary>
    /// The free bytes the probe reports per directory; a missing entry is unknown.
    /// </summary>
    private readonly Dictionary<string, long?> _free = [];

    /// <summary>
    /// The device the probe reports per directory; a missing entry is unknown.
    /// </summary>
    private readonly Dictionary<string, long?> _devices = [];

    /// <summary>
    /// The total bytes the probe reports per directory; a missing entry is unknown.
    /// </summary>
    private readonly Dictionary<string, long?> _totals = [];

    /// <summary>
    /// The scripted store.
    /// </summary>
    private readonly ScriptedMaintenanceStore _store = new();

    /// <summary>
    /// The state of the backups.
    /// </summary>
    private readonly BackupStatus _status = new(true, _interval);

    /// <summary>
    /// The clock.
    /// </summary>
    private readonly FakeTimeProvider _clock = new(_now);

    /// <summary>
    /// The logger.
    /// </summary>
    private readonly ListLogger _logger = new();

    /// <summary>
    /// The temporary folder of the test.
    /// </summary>
    private string _root = string.Empty;

    #endregion // Fields

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    /// <summary>
    /// Gets the backup directory.
    /// </summary>
    private string Backups => Path.Combine(_root, "backups");

    /// <summary>
    /// Gets the storage directory.
    /// </summary>
    private string Storage => Path.Combine(_root, "data");

    /// <summary>
    /// Gets the file outside the backup directory that links point at.
    /// </summary>
    private string Outside => Path.Combine(_root, "outside.txt");

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Creates the folders, the outside file and probes that report one large file system.
    /// </summary>
    [TestInitialize]
    public void Initialize()
    {
        _root = Path.Combine(Path.GetTempPath(), $"vandox-backup-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Backups);
        Directory.CreateDirectory(Storage);
        File.WriteAllText(Outside, OutsideContent);
        _store.DatabaseBytes = DatabaseBytes;
        SetProbes(Storage, 1, 10_000_000, 1_000_000);
        SetProbes(Backups, 1, 10_000_000, 1_000_000);
    }

    /// <summary>
    /// Deletes the folders.
    /// </summary>
    [TestCleanup]
    public void Cleanup()
    {
        Directory.Delete(_root, true);
    }

    /// <summary>
    /// A due backup is written under the name of the run's time truncated to the second (UTC), with mode 0600 and the bytes of the copy, no temporary
    /// file stays, and the status holds the new backup.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    [SupportedOSPlatform("linux")]
    public async Task BackupRunnerWritesDueBackupUnderItsName()
    {
        // Arrange
        _clock.SetUtcNow(_now.AddMilliseconds(500));

        var runner = Runner();

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        var path = Path.Combine(Backups, "vandox-20261001T100000Z.db");
        var newest = _status.Current.Newest;

        Assert.AreSequenceEqual(["vandox-20261001T100000Z.db"], Names(Backups), "only the backup is in the directory, no temporary file");
        Assert.AreSequenceEqual(ScriptedMaintenanceStore.CopyContent, await File.ReadAllBytesAsync(path, TestContext.CancellationToken), "the backup holds the bytes of the copy");
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "mode 0600");
        Assert.IsNotNull(newest, "the status holds the new backup");
        Assert.AreEqual("vandox-20261001T100000Z.db", newest.Name, "the name in the status");
        Assert.AreEqual(_now, newest.CreatedAt, "the time in the status is the time in the name");
        Assert.AreEqual((long)ScriptedMaintenanceStore.CopyContent.Length, newest.Bytes, "the size in the status");
        Assert.IsNull(_status.Current.FailedAt, "no failed attempt");
        Assert.ContainsSingle(call => call == ScriptedMaintenanceStore.Copy, _store.Calls, "one copy");
    }

    /// <summary>
    /// A backup is due when the newest backup is older than the interval or there is none; a backup named at most 5 minutes ahead counts, one named later
    /// does not. The status holds the newest backup in either case.
    /// </summary>
    /// <param name="hasBackup">Whether a backup lies in the directory</param>
    /// <param name="ageSeconds">The age of that backup in seconds; negative for a name ahead of the clock</param>
    /// <param name="due">Whether a backup is expected to be written</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    [DataRow(false, 0, true)]
    [DataRow(true, 86_399, false)]
    [DataRow(true, 86_401, true)]
    [DataRow(true, -300, false)]
    [DataRow(true, -301, true)]
    public async Task BackupRunnerIsDueAfterIntervalAndNotBefore(bool hasBackup, int ageSeconds, bool due)
    {
        // Arrange
        var existing = Name(_now.AddSeconds(-ageSeconds));

        PlaceIf(hasBackup, existing);

        var runner = Runner();

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(due ? 1 : 0, _store.Calls.Count(call => call == ScriptedMaintenanceStore.Copy), "a copy only when a backup is due");
        Assert.AreEqual(due ? Name(_now) : existing, _status.Current.Newest?.Name, "the status holds the newest backup that counts");
    }

    /// <summary>
    /// A backup that passed its check rotates the oldest backups beyond <c>backup.keep</c> away and logs the count; a failed check writes nothing and
    /// rotates nothing.
    /// </summary>
    /// <param name="outcome">The outcome of the copy</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    [DataRow(BackupCopyOutcome.Passed)]
    [DataRow(BackupCopyOutcome.CheckFailed)]
    public async Task BackupRunnerRotatesOnlyAfterPassedCheck(BackupCopyOutcome outcome)
    {
        // Arrange
        string[] old = [Name(_now.AddHours(-30)), Name(_now.AddHours(-54)), Name(_now.AddHours(-78)), Name(_now.AddHours(-102))];

        foreach (var name in old)
        {
            Place(name);
        }

        _store.AddCopy(outcome);

        var runner = Runner();
        var passed = outcome == BackupCopyOutcome.Passed;

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        List<string> expected = passed ? [Name(_now), old[0], old[1]] : [.. old];
        List<string> rotation = passed ? ["backups rotated 2"] : [];

        Assert.AreSequenceEqual(expected.Order(StringComparer.Ordinal).ToList(), Names(Backups), "the three newest after a passed check, every old backup after a failed one");
        Assert.AreSequenceEqual(rotation, Messages(RotatedEventId), "the rotation line only after a passed check");
    }

    /// <summary>
    /// Each failure is recorded with its cause and time, logged as an error, leaves no regular file under a backup or temporary name but the older backup,
    /// keeps the older backup and never writes through a link.
    /// </summary>
    /// <param name="scenario">The failure to arrange</param>
    /// <param name="cause">The expected cause</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow("missing-directory", BackupCause.DirectoryMissing)]
    [DataRow("directory-is-file", BackupCause.DirectoryMissing)]
    [DataRow("not-writable", BackupCause.DirectoryNotWritable)]
    [DataRow("volume-full", BackupCause.VolumeFull)]
    [DataRow("io-no-space", BackupCause.VolumeFull)]
    [DataRow("io-quota", BackupCause.VolumeFull)]
    [DataRow("staging-io-no-space", BackupCause.VolumeFull)]
    [DataRow("database-error", BackupCause.DatabaseError)]
    [DataRow("staging-removal-fails", BackupCause.DatabaseError)]
    [DataRow("write-error", BackupCause.WriteError)]
    [DataRow("check-failed", BackupCause.CheckFailed)]
    [DataRow("link-at-temporary", BackupCause.InTheWay)]
    [DataRow("directory-at-temporary", BackupCause.InTheWay)]
    [DataRow("directory-at-final", BackupCause.InTheWay)]
    [DataRow("link-at-final", BackupCause.InTheWay)]
    [DataRow("interrupted", BackupCause.Interrupted)]
    public async Task BackupRunnerMapsEachFailureToItsCause(string scenario, BackupCause cause)
    {
        // Arrange
        var old = Name(_now.AddHours(-48));

        Place(old);

        using var stop = new CancellationTokenSource();

        Arrange(scenario, stop);

        var runner = Runner();

        // Act
        await RunAllowingCancelAsync(runner, stop.Token);

        // Assert
        var snapshot = _status.Current;

        Assert.AreEqual(cause, snapshot.FailedCause, "the cause of the failure");
        Assert.AreEqual(_now, snapshot.FailedAt, "the time of the failure");
        Assert.AreSequenceEqual(ExpectedRegular(scenario, old), RegularEntries(Backups), "no regular file under a backup or temporary name but the older backup");
        Assert.AreEqual(OutsideContent, await File.ReadAllTextAsync(Outside, TestContext.CancellationToken), "nothing is written through a link");
        Assert.HasCount(1, Entries(FailedEventId, LogLevel.Error), "one error line");
        Assert.IsEmpty(Messages(WrittenEventId), "no written line");
    }

    /// <summary>
    /// A rescan or rotation that fails after the rename leaves the written backup in place with its written line, and is a failed attempt with cause
    /// <see cref="BackupCause.DirectoryNotWritable"/> and the exception's message.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    [TestCategory("AC10")]
    public async Task BackupRunnerFailedRotationKeepsWrittenBackup()
    {
        // Arrange
        var moved = Backups + ".moved";
        var final = Path.Combine(Backups, Name(_now));
        var clock = new ReadHookClock(_now, () => MoveAwayAfterRename(final, moved));
        var runner = new BackupRunner(_store, Settings(), _status, Probes(), clock, _logger);

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        var snapshot = _status.Current;

        Assert.AreEqual(BackupCause.DirectoryNotWritable, snapshot.FailedCause, "a failed rotation is a failed attempt of its own cause");
        Assert.AreEqual(Name(_now), snapshot.Newest?.Name, "the written backup stays the newest");
        Assert.AreSequenceEqual([Name(_now)], RegularEntries(moved), "the written backup is left in place");
        Assert.HasCount(1, Messages(WrittenEventId), "the written line stays");
        Assert.AreSequenceEqual(["backup failed DirectoryNotWritable the backup directory is missing or not a directory"], Messages(FailedEventId), "the cause and the exception's message");
    }

    /// <summary>
    /// On Linux a write to a full volume raises an <see cref="IOException"/> whose <see cref="Exception.HResult"/> is the errno <c>ENOSPC</c> (28),
    /// which the runner maps to <see cref="BackupCause.VolumeFull"/> (plan fact 25).
    /// </summary>
    [TestMethod]
    [TestCategory("AC4")]
    public void BackupRunnerFullVolumeWriteRaisesNoSpaceErrno()
    {
        // Arrange
        using var full = new FileStream("/dev/full", FileMode.Open, FileAccess.Write, FileShare.ReadWrite, bufferSize: 0);
        var bytes = new byte[4096];

        // Act
        var exception = Assert.ThrowsExactly<IOException>(() => full.Write(bytes), "an unbuffered write to /dev/full");

        // Assert
        Assert.AreEqual(28, exception.HResult, "the errno ENOSPC");
    }

    /// <summary>
    /// After a failed attempt the next attempt of the same run starts no sooner than one hour later, and then writes the backup.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task BackupRunnerRetriesAfterOneHourWithinRun()
    {
        // Arrange
        _store.AddCopy(ScriptedMaintenanceStore.Failed("store: backup"));

        var runner = Runner();

        await runner.RunIfDueAsync(TestContext.CancellationToken);

        _clock.Advance(TimeSpan.FromMinutes(59));
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        var copiesWithinHour = _store.Calls.Count(call => call == ScriptedMaintenanceStore.Copy);

        _clock.Advance(TimeSpan.FromMinutes(2));

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1, copiesWithinHour, "no attempt within the hour after the failure");
        Assert.AreEqual(2, _store.Calls.Count(call => call == ScriptedMaintenanceStore.Copy), "an attempt after the hour");
        Assert.AreSequenceEqual([Name(_now.AddMinutes(61))], Names(Backups), "the backup of the later attempt");
    }

    /// <summary>
    /// A new runner, as after a restart, forgets the failure of the one before and attempts at once.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task BackupRunnerRetriesAtOnceAfterRestart()
    {
        // Arrange
        _store.AddCopy(ScriptedMaintenanceStore.Failed("store: backup"));

        await Runner().RunIfDueAsync(TestContext.CancellationToken);

        var restarted = Runner();

        // Act
        await restarted.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(2, _store.Calls.Count(call => call == ScriptedMaintenanceStore.Copy), "the restarted runner attempts at once");
        Assert.AreSequenceEqual([Name(_now)], Names(Backups), "the backup of the restarted runner");
    }

    /// <summary>
    /// Stale temporary files of the backup directory and the store's stale staging file are removed before the space check, so a leftover never
    /// counts against it; a refused attempt removes them too.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task BackupRunnerRemovesStaleStagingBeforeSpaceCheck()
    {
        // Arrange
        var stale = Path.Combine(Backups, "vandox-20260930T100000Z.db.tmp");
        var callsAtProbe = new List<string>();
        var staleAtProbe = new List<bool>();

        await File.WriteAllTextAsync(stale, "partial", TestContext.CancellationToken);

        var probes = new BackupProbes
                     {
                         FreeSpace = _ =>
                                     {
                                         callsAtProbe.AddRange(_store.Calls);
                                         staleAtProbe.Add(File.Exists(stale));

                                         return 0;
                                     },
                         Device = _ => 1,
                         TotalSize = _ => 10_000_000
                     };
        var runner = Runner(Settings(), probes);

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        var calls = _store.Calls.ToList();

        Assert.IsNotEmpty(staleAtProbe, "the space was checked");
        Assert.IsFalse(staleAtProbe[0], "the stale temporary file is gone before the space check");
        Assert.Contains(ScriptedMaintenanceStore.RemoveStaging, callsAtProbe, "the stale staging file is removed before the space check");
        Assert.IsLessThan(calls.IndexOf(ScriptedMaintenanceStore.Bytes), calls.IndexOf(ScriptedMaintenanceStore.RemoveStaging), "the staging file is removed before the database size is read");
        Assert.DoesNotContain(ScriptedMaintenanceStore.Copy, calls, "a refused attempt copies nothing");
        Assert.AreEqual(BackupCause.NotEnoughSpace, _status.Current.FailedCause, "refused for space");
        Assert.IsFalse(File.Exists(stale), "the stale temporary file stays removed");
    }

    /// <summary>
    /// The two directories are one file system unless both their devices and their total sizes are known and differ. One file system needs free space of
    /// twice the database and the floor on the storage directory; two need the database and the floor on the storage directory and the database on
    /// the backup directory. Short or unknown free space is refused before writing, and the line that backups are on states which case holds.
    /// </summary>
    /// <param name="devices">The devices of the storage and backup directories, <c>-</c> for unknown</param>
    /// <param name="totals">The total sizes of their file systems, <c>-</c> for unknown</param>
    /// <param name="free">Their free bytes, <c>-</c> for unknown</param>
    /// <param name="written">Whether the backup is expected to be written</param>
    /// <param name="sameVolume">Whether the directories are expected to count as one file system</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC11")]
    [DataRow("1,1", "10000,10000", "2499,2499", false, true)]
    [DataRow("1,1", "10000,10000", "2500,2500", true, true)]
    [DataRow("1,2", "10000,20000", "1499,1000", false, false)]
    [DataRow("1,2", "10000,20000", "1500,999", false, false)]
    [DataRow("1,2", "10000,20000", "1500,1000", true, false)]
    [DataRow("1,2", "10000,10000", "2499,2499", false, true)]
    [DataRow("1,2", "10000,10000", "2500,2500", true, true)]
    [DataRow("-,2", "10000,20000", "2499,2499", false, true)]
    [DataRow("-,2", "10000,20000", "2500,2500", true, true)]
    [DataRow("1,2", "-,20000", "2499,2499", false, true)]
    [DataRow("1,2", "-,20000", "2500,2500", true, true)]
    [DataRow("1,1", "10000,10000", "-,-", false, true)]
    [DataRow("1,2", "10000,20000", "1500,-", false, false)]
    [DataRow("1,2", "10000,20000", "-,1000", false, false)]
    public async Task BackupRunnerRefusesShortSpace(string devices, string totals, string free, bool written, bool sameVolume)
    {
        // Arrange
        var device = Pair(devices);
        var total = Pair(totals);
        var space = Pair(free);

        SetProbes(Storage, device.Storage, total.Storage, space.Storage);
        SetProbes(Backups, device.Backup, total.Backup, space.Backup);

        var runner = Runner();

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        var on = Messages(BackupsOnEventId);

        Assert.AreEqual(written, File.Exists(Path.Combine(Backups, Name(_now))), "written only with the space the case needs");
        Assert.AreEqual(written ? 1 : 0, _store.Calls.Count(call => call == ScriptedMaintenanceStore.Copy), "a refused attempt copies nothing");
        Assert.AreEqual(written ? null : (BackupCause?)BackupCause.NotEnoughSpace, _status.Current.FailedCause, "refused for space");
        Assert.HasCount(1, on, "one line that backups are on");
        Assert.EndsWith(sameVolume ? " True" : " False", on[0], "the line states whether the directories count as one file system");
    }

    /// <summary>
    /// A temporary name that is swapped during the copy, for a link or for another file, is neither renamed nor deleted: no backup appears, the entry at
    /// the temporary name stays as it is and nothing is written through the link.
    /// </summary>
    /// <param name="kind">What the temporary name is swapped for: <c>link</c> or <c>file</c></param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    [TestCategory("AC4")]
    [DataRow("link")]
    [DataRow("file")]
    public async Task BackupRunnerRefusesSwappedTemporaryName(string kind)
    {
        // Arrange
        _store.AddCopy(async (target, cancellationToken) =>
                       {
                           Swap(target.Name, kind);
                           await ScriptedMaintenanceStore.WriteContentAsync(target, cancellationToken);

                           return BackupCopyOutcome.Passed;
                       });

        var runner = Runner();
        var temporary = Path.Combine(Backups, Name(_now) + ".tmp");

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        Assert.IsFalse(Path.Exists(Path.Combine(Backups, Name(_now))), "no backup under the final name");
        Assert.AreEqual(BackupCause.InTheWay, _status.Current.FailedCause, "the cause of a swapped name");
        Assert.AreEqual(kind == "link" ? Outside : null, new FileInfo(temporary).LinkTarget, "the entry at the temporary name stays as it was");
        Assert.AreEqual(kind == "link" ? OutsideContent : "other", await File.ReadAllTextAsync(temporary, TestContext.CancellationToken), "the content behind the temporary name is untouched");
        Assert.AreEqual(OutsideContent, await File.ReadAllTextAsync(Outside, TestContext.CancellationToken), "nothing is written through the link");
    }

    /// <summary>
    /// A backup named more than 5 minutes ahead of the clock does not count for the due rule, the status or the rotation, and the attempt logs one
    /// warning for each such name.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC11")]
    public async Task BackupRunnerWarnsAboutFutureName()
    {
        // Arrange
        string[] future = [Name(_now.AddHours(1)), Name(_now.AddDays(2))];
        var old = Name(_now.AddHours(-30));

        Place(old);
        Place(future[0]);
        Place(future[1]);

        var runner = Runner(Settings(keep: 1), Probes());

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual(new[] { Name(_now), future[0], future[1] }.Order(StringComparer.Ordinal).ToList(), Names(Backups), "the new backup is written, the old one rotated away and the future ones kept");
        Assert.AreEqual(Name(_now), _status.Current.Newest?.Name, "the status holds the new backup, not a future one");
        Assert.AreSequenceEqual(future.Select(name => $"backup named in the future {name}").ToList(), Messages(FutureEventId), "one warning per future name");
        Assert.HasCount(2, Entries(FutureEventId, LogLevel.Warning), "the warnings are warnings");
    }

    /// <summary>
    /// A run logs that backups are on at its first call, a warning for a future name, the written backup with its name, size and duration from the
    /// clock, and the rotation with its count, in that order and at their levels.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC10")]
    public async Task BackupRunnerLogsWrittenRotatedFailedAndFuture()
    {
        // Arrange
        Place(Name(_now.AddHours(-30)));
        Place(Name(_now.AddHours(1)));
        _store.AddCopy(async (target, cancellationToken) =>
                       {
                           _clock.Advance(TimeSpan.FromSeconds(2));
                           await ScriptedMaintenanceStore.WriteContentAsync(target, cancellationToken);

                           return BackupCopyOutcome.Passed;
                       });

        var runner = Runner(Settings(keep: 1), Probes());

        // Act
        await runner.RunIfDueAsync(TestContext.CancellationToken);

        // Assert
        var on = Messages(BackupsOnEventId);

        Assert.AreSequenceEqual([BackupsOnEventId, FutureEventId, WrittenEventId, RotatedEventId], _logger.Entries.Select(entry => entry.EventId.Id).ToList(), "the lines in order");
        Assert.AreSequenceEqual([LogLevel.Information, LogLevel.Warning, LogLevel.Information, LogLevel.Information], _logger.Entries.Select(entry => entry.Level).ToList(), "the levels");
        Assert.HasCount(1, on, "one line that backups are on");
        Assert.MatchesRegex(new Regex($"^backups on {Regex.Escape(Backups)} \\S+ 1 True$"), on[0], "the directory, the interval, the number kept and whether one file system");
        Assert.AreEqual("backup named in the future vandox-20261001T110000Z.db", Messages(FutureEventId).Single(), "the future name");
        Assert.AreEqual(string.Create(CultureInfo.InvariantCulture, $"backup written vandox-20261001T100000Z.db {ScriptedMaintenanceStore.CopyContent.Length} 2"), Messages(WrittenEventId).Single(), "the name, size and seconds of the backup");
        Assert.AreEqual("backups rotated 1", Messages(RotatedEventId).Single(), "the number of deleted backups");
    }

    /// <summary>
    /// A failed backup logs its cause and the message of the exception; a failure without an exception (a failed check, a refusal for space, an entry in
    /// the way, the service's stop) logs the text of its cause instead.
    /// </summary>
    /// <param name="scenario">The failure to arrange</param>
    /// <param name="expected">The expected line</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC10")]
    [DataRow("check-failed", "backup failed CheckFailed the integrity check failed: the database may be damaged")]
    [DataRow("database-error", "backup failed DatabaseError store: backup: disk I/O error")]
    [DataRow("no-space", "backup failed NotEnoughSpace not enough free space for a backup")]
    [DataRow("directory-at-final", "backup failed InTheWay a link or another entry is in the way of a backup file")]
    [DataRow("interrupted", "backup failed Interrupted interrupted by the service's stop")]
    public async Task BackupRunnerLogsFailureWithCauseAndError(string scenario, string expected)
    {
        // Arrange
        using var stop = new CancellationTokenSource();

        Arrange(scenario, stop);

        var runner = Runner();

        // Act
        await RunAllowingCancelAsync(runner, stop.Token);

        // Assert
        Assert.AreSequenceEqual([expected], Messages(FailedEventId), "the cause and the error");
        Assert.HasCount(1, Entries(FailedEventId, LogLevel.Error), "an error line");
    }

    /// <summary>
    /// Builds the name of a backup the way the plan names it: <c>vandox-yyyyMMddTHHmmssZ.db</c> in UTC.
    /// </summary>
    /// <param name="createdAt">The time</param>
    /// <returns>The name</returns>
    private static string Name(DateTimeOffset createdAt)
    {
        return string.Create(CultureInfo.InvariantCulture, $"vandox-{createdAt.UtcDateTime:yyyyMMdd'T'HHmmss}Z.db");
    }

    /// <summary>
    /// Parses a pair of probe values for the storage and backup directories, <c>-</c> for unknown.
    /// </summary>
    /// <param name="text">The pair, separated by a comma</param>
    /// <returns>The values</returns>
    private static (long? Storage, long? Backup) Pair(string text)
    {
        var parts = text.Split(',');

        return (Value(parts[0]), Value(parts[1]));
    }

    /// <summary>
    /// Parses one probe value, <c>-</c> for unknown.
    /// </summary>
    /// <param name="text">The value</param>
    /// <returns>The value, or <c>null</c></returns>
    private static long? Value(string text)
    {
        return text == "-" ? null : long.Parse(text, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Lists the names of the entries of a directory, sorted.
    /// </summary>
    /// <param name="directory">The directory</param>
    /// <returns>The names</returns>
    private static List<string> Names(string directory)
    {
        return [.. Directory.EnumerateFileSystemEntries(directory).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Lists the regular files of the backup directory, not following links, sorted; none when it is not a directory.
    /// </summary>
    /// <param name="directory">The directory</param>
    /// <returns>The names</returns>
    private static List<string> RegularEntries(string directory)
    {
        if (Directory.Exists(directory) == false)
        {
            return [];
        }

        return [
                   .. new DirectoryInfo(directory).EnumerateFiles()
                                                  .Where(file => file.LinkTarget is null)
                                                  .Select(file => file.Name)
                                                  .Order(StringComparer.Ordinal)
               ];
    }

    /// <summary>
    /// Returns the regular files a failure scenario leaves: the older backup, or nothing when the directory is missing or a file.
    /// </summary>
    /// <param name="scenario">The scenario</param>
    /// <param name="old">The name of the older backup</param>
    /// <returns>The names</returns>
    private static List<string> ExpectedRegular(string scenario, string old)
    {
        return scenario is "missing-directory" or "directory-is-file" ? [] : [old];
    }

    /// <summary>
    /// Arranges a failure scenario.
    /// </summary>
    /// <param name="scenario">The scenario</param>
    /// <param name="stop">The source of the stop of the run</param>
    private void Arrange(string scenario, CancellationTokenSource stop)
    {
        var temporary = Path.Combine(Backups, Name(_now) + ".tmp");
        var final = Path.Combine(Backups, Name(_now));

        switch (scenario)
        {
            case "missing-directory":
                {
                    Directory.Delete(Backups, true);
                }
                break;

            case "directory-is-file":
                {
                    Directory.Delete(Backups, true);
                    File.WriteAllText(Backups, "not a directory");
                }
                break;

            case "not-writable":
                {
                    _store.AddCopy(new UnauthorizedAccessException("access denied"));
                }
                break;

            case "volume-full":
                {
                    _store.AddCopy(ScriptedMaintenanceStore.Full("store: backup"));
                }
                break;

            case "staging-io-no-space":
                {
                    _store.AddCopy(new StoreException("store: backup: No space left on device", new IOException("No space left on device", 28)));
                }
                break;

            case "io-no-space":
                {
                    _store.AddCopy(new IOException("No space left on device", 28));
                }
                break;

            case "io-quota":
                {
                    _store.AddCopy(new IOException("Disk quota exceeded", 122));
                }
                break;

            case "database-error":
                {
                    _store.AddCopy(ScriptedMaintenanceStore.Failed("store: backup"));
                }
                break;

            case "staging-removal-fails":
                {
                    _store.RemoveStagingFailure = ScriptedMaintenanceStore.Failed("store: backup");
                }
                break;

            case "write-error":
                {
                    _store.AddCopy(new IOException("input/output error"));
                }
                break;

            case "check-failed":
                {
                    _store.AddCopy(BackupCopyOutcome.CheckFailed);
                }
                break;

            case "link-at-temporary":
                {
                    File.CreateSymbolicLink(temporary, Outside);
                }
                break;

            case "directory-at-temporary":
                {
                    Directory.CreateDirectory(temporary);
                }
                break;

            case "directory-at-final":
                {
                    Directory.CreateDirectory(final);
                }
                break;

            case "link-at-final":
                {
                    File.CreateSymbolicLink(final, Outside);
                }
                break;

            case "interrupted":
                {
                    _store.AddCopy(async (target, cancellationToken) =>
                                   {
                                       await ScriptedMaintenanceStore.WriteContentAsync(target, cancellationToken);
                                       await stop.CancelAsync();
                                       stop.Token.ThrowIfCancellationRequested();

                                       return BackupCopyOutcome.Passed;
                                   });
                }
                break;

            case "no-space":
                {
                    SetProbes(Storage, 1, 10_000_000, 0);
                    SetProbes(Backups, 1, 10_000_000, 0);
                }
                break;

            default:
                {
                    Assert.Fail($"unknown scenario {scenario}");
                }
                break;
        }
    }

    /// <summary>
    /// Moves the backup directory away once the backup is renamed to its final name, so the rescan of the rotation fails.
    /// </summary>
    /// <param name="final">The final path of the backup</param>
    /// <param name="moved">The path the directory is moved to</param>
    private void MoveAwayAfterRename(string final, string moved)
    {
        if (File.Exists(final))
        {
            Directory.Move(Backups, moved);
        }
    }

    /// <summary>
    /// Swaps the temporary file for a link to the outside file or for another file.
    /// </summary>
    /// <param name="path">The path of the temporary file</param>
    /// <param name="kind"><c>link</c> or <c>file</c></param>
    private void Swap(string path, string kind)
    {
        File.Delete(path);

        if (kind == "link")
        {
            File.CreateSymbolicLink(path, Outside);
        }
        else
        {
            File.WriteAllText(path, "other");
        }
    }

    /// <summary>
    /// Runs the runner and lets a cancellation of the stop through.
    /// </summary>
    /// <param name="runner">The runner</param>
    /// <param name="stop">The stop</param>
    /// <returns>A task that completes when the run has ended</returns>
    private async Task RunAllowingCancelAsync(BackupRunner runner, CancellationToken stop)
    {
        try
        {
            await runner.RunIfDueAsync(stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            TestContext.WriteLine("the interrupted run ended with its cancellation");
        }
    }

    /// <summary>
    /// Places a backup into the backup directory.
    /// </summary>
    /// <param name="name">The name</param>
    private void Place(string name)
    {
        File.WriteAllText(Path.Combine(Backups, name), OldContent);
    }

    /// <summary>
    /// Places a backup into the backup directory when asked to.
    /// </summary>
    /// <param name="place">Whether to place it</param>
    /// <param name="name">The name</param>
    private void PlaceIf(bool place, string name)
    {
        if (place)
        {
            Place(name);
        }
    }

    /// <summary>
    /// Sets what the probes report for a directory.
    /// </summary>
    /// <param name="directory">The directory</param>
    /// <param name="device">The device</param>
    /// <param name="total">The total size</param>
    /// <param name="free">The free bytes</param>
    private void SetProbes(string directory, long? device, long? total, long? free)
    {
        _devices[directory] = device;
        _totals[directory] = total;
        _free[directory] = free;
    }

    /// <summary>
    /// Creates probes that read the dictionaries of the test.
    /// </summary>
    /// <returns>The probes</returns>
    private BackupProbes Probes()
    {
        return new BackupProbes
               {
                   FreeSpace = directory => _free.GetValueOrDefault(directory),
                   Device = directory => _devices.GetValueOrDefault(directory),
                   TotalSize = directory => _totals.GetValueOrDefault(directory)
               };
    }

    /// <summary>
    /// Creates the settings of the test.
    /// </summary>
    /// <param name="keep">The number of backups to keep</param>
    /// <returns>The settings</returns>
    private BackupSettings Settings(int keep = 3)
    {
        return new BackupSettings
               {
                   Directory = Backups,
                   StorageDirectory = Storage,
                   Interval = _interval,
                   Keep = keep,
                   MinFreeBytes = MinFreeBytes
               };
    }

    /// <summary>
    /// Creates a runner with the settings and probes of the test.
    /// </summary>
    /// <returns>The runner</returns>
    private BackupRunner Runner()
    {
        return Runner(Settings(), Probes());
    }

    /// <summary>
    /// Creates a runner.
    /// </summary>
    /// <param name="settings">The settings</param>
    /// <param name="probes">The probes</param>
    /// <returns>The runner</returns>
    private BackupRunner Runner(BackupSettings settings, BackupProbes probes)
    {
        return new BackupRunner(_store, settings, _status, probes, _clock, _logger);
    }

    /// <summary>
    /// Returns the messages of an event, in order.
    /// </summary>
    /// <param name="eventId">The event id</param>
    /// <returns>The messages</returns>
    private List<string> Messages(int eventId)
    {
        return [.. _logger.Messages.Where((message, index) => _logger.Entries[index].EventId.Id == eventId)];
    }

    /// <summary>
    /// Returns the entries of an event at a level.
    /// </summary>
    /// <param name="eventId">The event id</param>
    /// <param name="level">The level</param>
    /// <returns>The entries</returns>
    private List<(LogLevel Level, EventId EventId)> Entries(int eventId, LogLevel level)
    {
        return [.. _logger.Entries.Where(entry => entry.EventId.Id == eventId && entry.Level == level)];
    }

    #endregion // Methods
}