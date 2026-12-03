using Vandox.Backend.Logs;
using Vandox.Backend.Maintenance;

namespace Vandox.Backend.Overview;

/// <summary>
/// Builds the backup section of the overview page from the state of the backups.
/// </summary>
public static class OverviewBackupView
{
    #region Constants

    /// <summary>
    /// The heading of the section.
    /// </summary>
    public const string Heading = "Backup";

    /// <summary>
    /// The label of the last backup.
    /// </summary>
    public const string LastBackupLabel = "Last backup";

    /// <summary>
    /// The label of the integrity check.
    /// </summary>
    public const string IntegrityLabel = "Integrity check";

    private const string OffText = "Backups are off: set backup.directory to enable them.";

    private const string NoBackup = "No backup has been made yet.";

    private const string CheckNotRun = "not run yet";

    private const string CheckDamaged = "the database may be damaged. See the restore guide.";

    #endregion // Constants

    #region Methods

    /// <summary>
    /// Builds the section.
    /// </summary>
    /// <param name="snapshot">The state of the backups</param>
    /// <param name="now">The current time</param>
    /// <returns>The texts of the section</returns>
    public static OverviewBackup Build(BackupSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (snapshot.Enabled == false)
        {
            return new OverviewBackup
                   {
                       Off = OffText
                   };
        }

        var newest = snapshot.Newest;

        return new OverviewBackup
               {
                   LastBackup = newest is null ? NoBackup : $"{LogsView.ShowSeconds(newest.CreatedAt)} ({OverviewText.Age(now - newest.CreatedAt)} ago), {newest.Name}, {OverviewText.Size(newest.Bytes)}",
                   Overdue = newest is not null && now - newest.CreatedAt > snapshot.Interval * 2,
                   Integrity = IntegrityText(snapshot),
                   LastAttempt = snapshot.FailedAt is { } failedAt && snapshot.FailedCause is { } cause && (newest is null || failedAt > newest.CreatedAt) ? $"Last attempt failed at {LogsView.ShowSeconds(failedAt)}: {BackupCauseText.Of(cause)}" : string.Empty
               };
    }

    /// <summary>
    /// Describes the integrity check: failed when the latest check failed after the newest backup, else passed at the time in the name of the newest backup.
    /// </summary>
    /// <param name="snapshot">The state of the backups</param>
    /// <returns>The text</returns>
    private static string IntegrityText(BackupSnapshot snapshot)
    {
        if (snapshot.CheckFailedAt is { } failedAt && (snapshot.Newest is null || failedAt > snapshot.Newest.CreatedAt))
        {
            return $"failed at {LogsView.ShowSeconds(failedAt)}: {CheckDamaged}";
        }

        return snapshot.Newest is null ? CheckNotRun : $"passed at {LogsView.ShowSeconds(snapshot.Newest.CreatedAt)}";
    }

    #endregion // Methods
}