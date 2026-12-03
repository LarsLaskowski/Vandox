namespace Vandox.Backend.Maintenance;

/// <summary>
/// One backup file of the backup directory.
/// </summary>
public sealed class BackupFile
{
    #region Properties

    /// <summary>
    /// Gets the file name.
    /// </summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>
    /// Gets the time in the file name.
    /// </summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Gets the size of the file in bytes.
    /// </summary>
    public long Bytes { get; init; }

    #endregion // Properties
}