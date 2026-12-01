namespace Vandox.Storage;

/// <summary>
/// Rewrites a database in incremental vacuum mode while the service is stopped.
/// </summary>
public static class DatabaseCompactor
{
    #region Methods

    // Skeleton: removed with the implementation
#pragma warning disable RH2003
    /// <summary>
    /// Rewrites <c>vandox.db</c> in a directory in incremental vacuum mode.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="freeSpace">Returns the free bytes of the volume of a directory, or <c>null</c> when unknown</param>
    /// <param name="ownedByProcess">Returns whether a file belongs to the user of the process, or <c>null</c> when unknown</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the result</returns>
    /// <exception cref="StoreException">The database cannot be compacted</exception>
    public static Task<CompactResult> CompactAsync(string directory, Func<string, long?> freeSpace, Func<string, bool?> ownedByProcess, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Returns the free space the compaction needs: the size before and the pointer-map pages the copy adds.
    /// </summary>
    /// <param name="bytesBefore">The size of the database file and its write-ahead log</param>
    /// <param name="pageSize">The size of a page</param>
    /// <returns>The bytes needed</returns>
    internal static long NeededBytes(long bytesBefore, long pageSize)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Returns whether a <c>TRUNCATE</c> checkpoint emptied the write-ahead log.
    /// </summary>
    /// <param name="busy">The first column of the checkpoint result</param>
    /// <param name="walBytes">The size of the <c>-wal</c> file, or <c>null</c> when it is absent</param>
    /// <returns><c>true</c> only when the column is 0 and the file is absent or empty</returns>
    internal static bool CheckpointCompleted(long busy, long? walBytes)
    {
        throw new NotImplementedException();
    }

#pragma warning restore RH2003

    #endregion // Methods
}