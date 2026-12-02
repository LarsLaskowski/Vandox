namespace Vandox.Backend.Maintenance;

/// <summary>
/// Why a backup failed.
/// </summary>
public enum BackupCause
{
    /// <summary>
    /// The backup directory is missing or not a directory.
    /// </summary>
    DirectoryMissing,

    /// <summary>
    /// The backup directory is not writable.
    /// </summary>
    DirectoryNotWritable,

    /// <summary>
    /// There is not enough free space.
    /// </summary>
    NotEnoughSpace,

    /// <summary>
    /// A volume ran full: the backup folder's or the storage directory's.
    /// </summary>
    VolumeFull,

    /// <summary>
    /// The integrity check of the copy failed.
    /// </summary>
    CheckFailed,

    /// <summary>
    /// A link or another entry is in the way of a backup file.
    /// </summary>
    InTheWay,

    /// <summary>
    /// The service was stopped.
    /// </summary>
    Interrupted,

    /// <summary>
    /// The database could not be read.
    /// </summary>
    DatabaseError,

    /// <summary>
    /// The backup file could not be written.
    /// </summary>
    WriteError
}