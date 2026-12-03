namespace Vandox.Storage;

/// <summary>
/// The result of copying the database for a backup.
/// </summary>
public enum BackupCopyOutcome
{
    /// <summary>
    /// The copy was written and passed the integrity check.
    /// </summary>
    Passed,

    /// <summary>
    /// The integrity check of the copy failed.
    /// </summary>
    CheckFailed
}