using Vandox.Backend.Maintenance;
using Vandox.Backend.Overview;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="OverviewBackupView"/>
/// </summary>
[TestClass]
public class OverviewBackupViewTests
{
    #region Constants

    /// <summary>
    /// The size of the backups: 1.5 MiB.
    /// </summary>
    private const long Bytes = 1_572_864;

    /// <summary>
    /// The time the section is built at.
    /// </summary>
    private static readonly DateTimeOffset _now = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The interval of the backups.
    /// </summary>
    private static readonly TimeSpan _interval = TimeSpan.FromHours(24);

    #endregion // Constants

    #region Methods

    /// <summary>
    /// The section shows exactly the lines of each state: backups off, none yet, a backup, overdue beyond twice the interval, the check passed, the check
    /// failed, and a failed attempt only when it came after the newest backup.
    /// </summary>
    /// <param name="state">The state to arrange</param>
    /// <param name="off">The expected text when backups are off</param>
    /// <param name="lastBackup">The expected text of the last backup</param>
    /// <param name="overdue">Whether the last backup is expected to be marked overdue</param>
    /// <param name="integrity">The expected text of the integrity check</param>
    /// <param name="lastAttempt">The expected text of the last failed attempt</param>
    [TestMethod]
    [TestCategory("AC8")]
    [DataRow("off", "Backups are off: set backup.directory to enable them.", "", false, "", "")]
    [DataRow("none", "", "No backup has been made yet.", false, "not run yet", "")]
    [DataRow("backup", "", "2026-10-01 08:00:00 (2 h 0 min ago), vandox-20261001T080000Z.db, 1.5 MiB", false, "passed at 2026-10-01 08:00:00", "")]
    [DataRow("twice-interval", "", "2026-09-29 10:00:00 (2 d 0 h ago), vandox-20260929T100000Z.db, 1.5 MiB", false, "passed at 2026-09-29 10:00:00", "")]
    [DataRow("overdue", "", "2026-09-29 09:59:59 (2 d 0 h ago), vandox-20260929T095959Z.db, 1.5 MiB", true, "passed at 2026-09-29 09:59:59", "")]
    [DataRow("check-failed", "", "2026-10-01 08:00:00 (2 h 0 min ago), vandox-20261001T080000Z.db, 1.5 MiB", false, "failed at 2026-10-01 09:50:00: the database may be damaged. See the restore guide.", "Last attempt failed at 2026-10-01 09:50:00: the integrity check failed: the database may be damaged")]
    [DataRow("check-failed-before-backup", "", "2026-10-01 08:00:00 (2 h 0 min ago), vandox-20261001T080000Z.db, 1.5 MiB", false, "passed at 2026-10-01 08:00:00", "")]
    [DataRow("attempt-failed", "", "2026-10-01 08:00:00 (2 h 0 min ago), vandox-20261001T080000Z.db, 1.5 MiB", false, "passed at 2026-10-01 08:00:00", "Last attempt failed at 2026-10-01 09:55:00: not enough free space for a backup")]
    [DataRow("attempt-failed-no-backup", "", "No backup has been made yet.", false, "not run yet", "Last attempt failed at 2026-10-01 09:55:00: the backup directory is missing or not a directory")]
    public void OverviewBackupViewDescribesEachState(string state, string off, string lastBackup, bool overdue, string integrity, string lastAttempt)
    {
        // Arrange
        var snapshot = Snapshot(state);

        // Act
        var section = OverviewBackupView.Build(snapshot, _now);

        // Assert
        Assert.AreEqual(off, section.Off, "the text when backups are off");
        Assert.AreEqual(lastBackup, section.LastBackup, "the text of the last backup");
        Assert.AreEqual(overdue, section.Overdue, "the overdue mark");
        Assert.AreEqual(integrity, section.Integrity, "the text of the integrity check");
        Assert.AreEqual(lastAttempt, section.LastAttempt, "the text of the last failed attempt");
    }

    /// <summary>
    /// A failed attempt shows the fixed text of its cause.
    /// </summary>
    /// <param name="cause">The cause</param>
    /// <param name="text">The expected text</param>
    [TestMethod]
    [TestCategory("AC4")]
    [TestCategory("AC8")]
    [DataRow(BackupCause.DirectoryMissing, "the backup directory is missing or not a directory")]
    [DataRow(BackupCause.DirectoryNotWritable, "the backup directory is not writable")]
    [DataRow(BackupCause.NotEnoughSpace, "not enough free space for a backup")]
    [DataRow(BackupCause.VolumeFull, "a volume ran full (the backup folder's volume or the storage directory's volume)")]
    [DataRow(BackupCause.CheckFailed, "the integrity check failed: the database may be damaged")]
    [DataRow(BackupCause.InTheWay, "a link or another entry is in the way of a backup file")]
    [DataRow(BackupCause.Interrupted, "interrupted by the service's stop")]
    [DataRow(BackupCause.DatabaseError, "the database could not be read")]
    [DataRow(BackupCause.WriteError, "the backup file could not be written")]
    public void OverviewBackupViewNamesEachCauseWithItsText(BackupCause cause, string text)
    {
        // Arrange
        var snapshot = new BackupSnapshot
                       {
                           Enabled = true,
                           Interval = _interval,
                           FailedAt = _now.AddMinutes(-1),
                           FailedCause = cause
                       };

        // Act
        var section = OverviewBackupView.Build(snapshot, _now);

        // Assert
        Assert.AreEqual(text, BackupCauseText.Of(cause), "the text of the cause");
        Assert.AreEqual($"Last attempt failed at 2026-10-01 09:59:00: {text}", section.LastAttempt, "the line of the failed attempt");
    }

    /// <summary>
    /// Creates the snapshot of a state.
    /// </summary>
    /// <param name="state">The state</param>
    /// <returns>The snapshot</returns>
    private static BackupSnapshot Snapshot(string state)
    {
        return state switch
               {
                   "off" => new BackupSnapshot
                            {
                                Enabled = false
                            },
                   "none" => On(null, null, null, null),
                   "backup" => On(Backup(_now.AddHours(-2)), null, null, null),
                   "twice-interval" => On(Backup(_now.AddHours(-48)), null, null, null),
                   "overdue" => On(Backup(_now.AddHours(-48).AddSeconds(-1)), null, null, null),
                   "check-failed" => On(Backup(_now.AddHours(-2)), _now.AddMinutes(-10), BackupCause.CheckFailed, _now.AddMinutes(-10)),
                   "check-failed-before-backup" => On(Backup(_now.AddHours(-2)), _now.AddHours(-3), BackupCause.CheckFailed, _now.AddHours(-3)),
                   "attempt-failed" => On(Backup(_now.AddHours(-2)), _now.AddMinutes(-5), BackupCause.NotEnoughSpace, null),
                   "attempt-failed-no-backup" => On(null, _now.AddMinutes(-5), BackupCause.DirectoryMissing, null),
                   _ => throw new ArgumentOutOfRangeException(nameof(state), state, "unknown state")
               };
    }

    /// <summary>
    /// Creates the snapshot of backups that are on.
    /// </summary>
    /// <param name="newest">The newest backup</param>
    /// <param name="failedAt">The time of the last failed attempt</param>
    /// <param name="cause">Its cause</param>
    /// <param name="checkFailedAt">The time of the last failed check</param>
    /// <returns>The snapshot</returns>
    private static BackupSnapshot On(BackupFile? newest, DateTimeOffset? failedAt, BackupCause? cause, DateTimeOffset? checkFailedAt)
    {
        return new BackupSnapshot
               {
                   Enabled = true,
                   Interval = _interval,
                   Newest = newest,
                   FailedAt = failedAt,
                   FailedCause = cause,
                   CheckFailedAt = checkFailedAt
               };
    }

    /// <summary>
    /// Creates a backup file of 1.5 MiB named after its time.
    /// </summary>
    /// <param name="createdAt">The time</param>
    /// <returns>The file</returns>
    private static BackupFile Backup(DateTimeOffset createdAt)
    {
        return new BackupFile
               {
                   Name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"vandox-{createdAt.UtcDateTime:yyyyMMdd'T'HHmmss}Z.db"),
                   CreatedAt = createdAt,
                   Bytes = Bytes
               };
    }

    #endregion // Methods
}