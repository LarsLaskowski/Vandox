namespace Vandox.Backend.Maintenance;

#pragma warning disable RH2003 // Skeleton: removed with the implementation
/// <summary>
/// The backup directory: names, scan, stale files, rotation and the temporary file.
/// </summary>
internal static class BackupFolder
{
    #region Methods

    /// <summary>
    /// Scans the backup directory, without recursion.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="now">The current time</param>
    /// <returns>The scan</returns>
    internal static BackupScan Scan(string directory, DateTimeOffset now)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Builds the name of a backup file.
    /// </summary>
    /// <param name="createdAt">The time of the backup</param>
    /// <returns>The name</returns>
    internal static string FileName(DateTimeOffset createdAt)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Builds the name of the temporary file of a backup.
    /// </summary>
    /// <param name="createdAt">The time of the backup</param>
    /// <returns>The name</returns>
    internal static string TemporaryName(DateTimeOffset createdAt)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Parses the name of a backup file.
    /// </summary>
    /// <param name="name">The file name</param>
    /// <param name="createdAt">Receives the time in the name</param>
    /// <returns><c>true</c> when the name is a backup name</returns>
    internal static bool TryParseName(string name, out DateTimeOffset createdAt)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Removes the stale temporary files of a scan; regular files only.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="scan">The scan</param>
    internal static void RemoveStale(string directory, BackupScan scan)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Deletes the oldest backups beyond the number to keep.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="scan">The scan</param>
    /// <param name="keep">The number of backups to keep</param>
    /// <returns>The number of deleted files</returns>
    internal static int Rotate(string directory, BackupScan scan, int keep)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Creates the temporary file exclusively, with mode <c>0600</c>.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="name">The name of the temporary file</param>
    /// <returns>The open stream</returns>
    internal static FileStream CreateTemporary(string directory, string name)
    {
        throw new NotImplementedException();
    }

    #endregion // Methods
}
#pragma warning restore RH2003 // Skeleton: removed with the implementation