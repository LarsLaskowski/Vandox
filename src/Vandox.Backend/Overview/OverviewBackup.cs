namespace Vandox.Backend.Overview;

/// <summary>
/// The texts of the backup section of the overview page.
/// </summary>
public sealed class OverviewBackup
{
    #region Properties

    /// <summary>
    /// Gets or sets the text shown when backups are off, empty when they are on.
    /// </summary>
    public string Off { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the text of the last backup.
    /// </summary>
    public string LastBackup { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the last backup is overdue.
    /// </summary>
    public bool Overdue { get; set; }

    /// <summary>
    /// Gets or sets the text of the integrity check.
    /// </summary>
    public string Integrity { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the text of the last failed attempt, empty when there is none.
    /// </summary>
    public string LastAttempt { get; set; } = string.Empty;

    #endregion // Properties
}