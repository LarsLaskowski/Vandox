namespace Vandox.Backend.Maintenance;

/// <summary>
/// The texts of the causes of a failed backup.
/// </summary>
public static class BackupCauseText
{
    #region Methods

    /// <summary>
    /// Returns the text of a cause.
    /// </summary>
    /// <param name="cause">The cause</param>
    /// <returns>The text</returns>
    public static string Of(BackupCause cause)
    {
        return cause switch
               {
                   BackupCause.DirectoryMissing => "the backup directory is missing or not a directory",
                   BackupCause.DirectoryNotWritable => "the backup directory is not writable",
                   BackupCause.NotEnoughSpace => "not enough free space for a backup",
                   BackupCause.VolumeFull => "a volume ran full (the backup folder's volume or the storage directory's volume)",
                   BackupCause.CheckFailed => "the integrity check failed: the database may be damaged",
                   BackupCause.InTheWay => "a link or another entry is in the way of a backup file",
                   BackupCause.Interrupted => "interrupted by the service's stop",
                   BackupCause.DatabaseError => "the database could not be read",
                   BackupCause.WriteError => "the backup file could not be written",
                   _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "unknown cause")
               };
    }

    #endregion // Methods
}