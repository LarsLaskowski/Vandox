using Microsoft.Data.Sqlite;

using SQLitePCL;

using Vandox.Core.IO;

namespace Vandox.Storage;

/// <summary>
/// Writes a checked copy of the database into a staging file, for the backup and for <c>compact</c>. The staging file lies in
/// the storage directory, the one directory SQLite opens a path in (record 0234).
/// </summary>
internal static class DatabaseCopy
{
    #region Constants

    /// <summary>
    /// The suffix of SQLite's rollback journal.
    /// </summary>
    private const string JournalSuffix = "-journal";

    #endregion // Constants

    #region Methods

    /// <summary>
    /// Writes a copy with <c>VACUUM INTO</c> into a new staging file and checks it.
    /// </summary>
    /// <param name="source">The open connection to copy from</param>
    /// <param name="stagingPath">The path of the staging file, in the storage directory</param>
    /// <param name="firstStep">Called once from the progress handler of the source; a test hook that must not throw</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns whether the copy passed the integrity check; a passed copy stays in place</returns>
    /// <exception cref="IOException">An entry that is not a regular file is in the way of the staging file</exception>
    /// <exception cref="SqliteException">SQLite fails to write the copy or to check it</exception>
    internal static async Task<BackupCopyOutcome> WriteAsync(SqliteConnection source, string stagingPath, Action? firstStep, CancellationToken cancellationToken)
    {
        RemoveStaging(stagingPath);

        try
        {
            CreateStaging(stagingPath);

            var pending = firstStep;

            raw.sqlite3_progress_handler(source.Handle,
                                         ReaderQuery.ProgressInstructions,
                                         _ =>
                                         {
                                             var hook = pending;

                                             pending = null;
                                             hook?.Invoke();

                                             return cancellationToken.IsCancellationRequested ? 1 : 0;
                                         },
                                         null);

            try
            {
                using var command = source.CreateCommand();

                command.CommandText = "VACUUM INTO $path";
                command.Parameters.AddWithValue("$path", stagingPath);

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                raw.sqlite3_progress_handler(source.Handle, 0, null, null);
            }

            if (await CheckAsync(stagingPath, cancellationToken).ConfigureAwait(false))
            {
                return BackupCopyOutcome.Passed;
            }

            RemoveStaging(stagingPath);

            return BackupCopyOutcome.CheckFailed;
        }
        catch (Exception)
        {
            RemoveAfterFailure(stagingPath);

            throw;
        }
    }

    /// <summary>
    /// Runs the integrity check on a copy.
    /// </summary>
    /// <param name="databasePath">The path of the copy</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns <c>true</c> when the check passed</returns>
    /// <exception cref="SqliteException">The check cannot run, or was cancelled</exception>
    internal static async Task<bool> CheckAsync(string databasePath, CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
                               {
                                   DataSource = databasePath,
                                   Mode = SqliteOpenMode.ReadWrite,
                                   Pooling = false
                               }.ToString();
        var connection = new SqliteConnection(connectionString);

        await using var connectionDisposal = connection.ConfigureAwait(false);

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        ReaderQuery.Attach(connection, cancellationToken);

        try
        {
            using var guard = connection.CreateCommand();

            // A read-only connection skips the CHECK constraints in the integrity check; query_only keeps the connection from writing.
            guard.CommandText = "PRAGMA query_only=1";

            await guard.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            using var command = connection.CreateCommand();

            command.CommandText = "PRAGMA integrity_check(1)";

            return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is "ok";
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode is raw.SQLITE_CORRUPT or raw.SQLITE_NOTADB)
        {
            return false;
        }
    }

    /// <summary>
    /// Removes a stale staging file and its <c>-journal</c>; only regular files, never a link.
    /// </summary>
    /// <param name="stagingPath">The path of the staging file</param>
    /// <exception cref="IOException">An entry that is not a regular file is in the way</exception>
    internal static void RemoveStaging(string stagingPath)
    {
        string[] paths = [stagingPath, stagingPath + JournalSuffix];

        foreach (var path in paths)
        {
            RequireRegularIfPresent(path);
        }

        foreach (var path in paths)
        {
            if (FileProbe.GetKind(path, followLinks: false) == FileKind.Regular)
            {
                File.Delete(path);
            }
        }
    }

    /// <summary>
    /// Creates the staging file exclusively with mode 0600 and closes it.
    /// </summary>
    /// <param name="stagingPath">The path of the staging file</param>
    private static void CreateStaging(string stagingPath)
    {
        var options = new FileStreamOptions
                      {
                          Mode = FileMode.CreateNew,
                          Access = FileAccess.Write,
                          Share = FileShare.None
                      };

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        using var stream = new FileStream(stagingPath, options);
    }

    /// <summary>
    /// Refuses an entry that exists and is not a regular file.
    /// </summary>
    /// <param name="path">The path</param>
    /// <exception cref="IOException">The entry is a link, a directory or another kind</exception>
    private static void RequireRegularIfPresent(string path)
    {
        var kind = FileProbe.GetKind(path, followLinks: false);

        if (kind is not (FileKind.Missing or FileKind.Regular))
        {
            throw new IOException($"{path} is not a regular file ({kind.ToString().ToLowerInvariant()})");
        }
    }

    /// <summary>
    /// Removes the staging files after a failure without replacing the failure being reported.
    /// </summary>
    /// <param name="stagingPath">The path of the staging file</param>
    private static void RemoveAfterFailure(string stagingPath)
    {
        try
        {
            RemoveStaging(stagingPath);
        }
        catch (IOException)
        {
            // An entry in the way stays; the failure being reported is the first one.
        }
    }

    #endregion // Methods
}