namespace Vandox.Backend.Maintenance;

/// <summary>
/// The state of the backups at one moment, as the overview shows it.
/// </summary>
public sealed class BackupSnapshot
{
    #region Properties

    /// <summary>
    /// Gets a value indicating whether backups are on.
    /// </summary>
    public bool Enabled { get; init; }

    /// <summary>
    /// Gets the time between two backups.
    /// </summary>
    public TimeSpan Interval { get; init; }

    /// <summary>
    /// Gets the newest backup, if any.
    /// </summary>
    public BackupFile? Newest { get; init; }

    /// <summary>
    /// Gets the time of the last failed attempt, if any.
    /// </summary>
    public DateTimeOffset? FailedAt { get; init; }

    /// <summary>
    /// Gets the cause of the last failed attempt, if any.
    /// </summary>
    public BackupCause? FailedCause { get; init; }

    /// <summary>
    /// Gets the time of the last failed integrity check, if any.
    /// </summary>
    public DateTimeOffset? CheckFailedAt { get; init; }

    #endregion // Properties
}