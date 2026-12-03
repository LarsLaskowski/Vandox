using Vandox.Core.Configuration;

namespace Vandox.Backend.Maintenance;

/// <summary>
/// The settings of the backups: where, how often and how many, and the free space that stays on the storage volume.
/// </summary>
public sealed class BackupSettings
{
    #region Properties

    /// <summary>
    /// Gets the backup directory.
    /// </summary>
    public string Directory { get; init; } = string.Empty;

    /// <summary>
    /// Gets the storage directory.
    /// </summary>
    public string StorageDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Gets the time between two backups.
    /// </summary>
    public TimeSpan Interval { get; init; }

    /// <summary>
    /// Gets the number of backups to keep.
    /// </summary>
    public int Keep { get; init; }

    /// <summary>
    /// Gets the free bytes that stay on the storage volume.
    /// </summary>
    public long MinFreeBytes { get; init; }

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Reads the backup settings from the configuration.
    /// </summary>
    /// <param name="config">The configuration</param>
    /// <returns>The settings; <c>null</c> when no backup directory is configured</returns>
    public static BackupSettings? FromConfig(BackendConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (string.IsNullOrEmpty(config.Backup.Directory))
        {
            return null;
        }

        return new BackupSettings
               {
                   Directory = config.Backup.Directory,
                   StorageDirectory = config.Storage.Directory,
                   Interval = config.Backup.GetInterval(),
                   Keep = config.Backup.GetKeep(),
                   MinFreeBytes = config.Ingest.GetMinFreeBytes()
               };
    }

    #endregion // Methods
}