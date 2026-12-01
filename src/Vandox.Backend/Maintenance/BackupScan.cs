namespace Vandox.Backend.Maintenance;

/// <summary>
/// What a scan of the backup directory found.
/// </summary>
public sealed class BackupScan
{
    #region Properties

    /// <summary>
    /// Gets the backup files that are not dated in the future.
    /// </summary>
    public IReadOnlyList<BackupFile> Backups { get; init; } = [];

    /// <summary>
    /// Gets the names of the backup files dated in the future.
    /// </summary>
    public IReadOnlyList<string> Future { get; init; } = [];

    /// <summary>
    /// Gets the names of stale temporary files.
    /// </summary>
    public IReadOnlyList<string> Stale { get; init; } = [];

#pragma warning disable S2325 // Skeleton: removed with the implementation
    /// <summary>
    /// Gets the newest backup, if any.
    /// </summary>
    public BackupFile? Newest => null;
#pragma warning restore S2325 // Skeleton: removed with the implementation

    #endregion // Properties
}