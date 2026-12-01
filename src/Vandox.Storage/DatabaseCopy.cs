using Microsoft.Data.Sqlite;

namespace Vandox.Storage;

/// <summary>
/// Writes a checked copy of the database into a staging file, for the backup and for <c>compact</c>.
/// </summary>
internal static class DatabaseCopy
{
    #region Methods

    // Skeleton: removed with the implementation
#pragma warning disable RH2003
    /// <summary>
    /// Writes a copy with <c>VACUUM INTO</c> into a new staging file and checks it.
    /// </summary>
    /// <param name="source">The open connection to copy from</param>
    /// <param name="stagingPath">The path of the staging file, in the storage directory</param>
    /// <param name="firstStep">Called once from the progress handler of the source; a test hook</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns whether the copy passed the integrity check</returns>
    internal static Task<BackupCopyOutcome> WriteAsync(SqliteConnection source, string stagingPath, Action? firstStep, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Runs the integrity check on a copy.
    /// </summary>
    /// <param name="databasePath">The path of the copy</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns <c>true</c> when the check passed</returns>
    internal static Task<bool> CheckAsync(string databasePath, CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Removes a stale staging file and its <c>-journal</c>; only regular files, never a link.
    /// </summary>
    /// <param name="stagingPath">The path of the staging file</param>
    /// <exception cref="IOException">An entry that is not a regular file is in the way</exception>
    internal static void RemoveStaging(string stagingPath)
    {
        throw new NotImplementedException();
    }

#pragma warning restore RH2003

    #endregion // Methods
}