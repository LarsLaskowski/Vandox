using Microsoft.Data.Sqlite;

using Vandox.Core.IO;

namespace Vandox.Storage;

/// <summary>
/// Rewrites a database in incremental vacuum mode while the service is stopped.
/// </summary>
public static class DatabaseCompactor
{
    #region Constants

    /// <summary>
    /// The suffix of the staging file next to the database file.
    /// </summary>
    private const string StagingSuffix = ".compact";

    /// <summary>
    /// The suffix of the write-ahead log next to the database file.
    /// </summary>
    private const string WalSuffix = "-wal";

    /// <summary>
    /// The operation named in the error of the compaction.
    /// </summary>
    private const string CompactContext = "store: compact";

    /// <summary>
    /// The seconds the compaction waits for the exclusive lock.
    /// </summary>
    private const int BusyTimeoutSeconds = 2;

    /// <summary>
    /// The value of <c>auto_vacuum</c> for incremental vacuum mode.
    /// </summary>
    private const long IncrementalMode = 2;

    /// <summary>
    /// A pointer-map page covers one fifth of a page size in pages.
    /// </summary>
    private const long PagesPerMapDivisor = 5;

    #endregion // Constants

    #region Methods

    /// <summary>
    /// Rewrites <c>vandox.db</c> in a directory in incremental vacuum mode.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="freeSpace">Returns the free bytes of the volume of a directory, or <c>null</c> when unknown</param>
    /// <param name="ownedByProcess">Returns whether a file belongs to the user of the process, or <c>null</c> when unknown</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the result</returns>
    /// <exception cref="StoreException">The database cannot be compacted</exception>
    public static async Task<CompactResult> CompactAsync(string directory, Func<string, long?> freeSpace, Func<string, bool?> ownedByProcess, CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, StorageLimits.FileName);

        DatabaseFile.RequireExisting(path);

        if (ownedByProcess(path) == false)
        {
            return new CompactResult
                   {
                       Outcome = CompactOutcome.WrongOwner
                   };
        }

        try
        {
            var connection = new SqliteConnection(ConnectionString(path));

            await using var connectionDisposal = connection.ConfigureAwait(false);

            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await LockExclusivelyAsync(connection, cancellationToken).ConfigureAwait(false);

            return await CompactLockedAsync(connection, path, directory, freeSpace, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw ReaderQuery.Translate(exception, CompactContext, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StoreException($"{CompactContext}: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Returns the free space the compaction needs: the size before and the pointer-map pages the copy adds.
    /// </summary>
    /// <param name="bytesBefore">The size of the database file and its write-ahead log</param>
    /// <param name="pageSize">The size of a page</param>
    /// <returns>The bytes needed</returns>
    internal static long NeededBytes(long bytesBefore, long pageSize)
    {
        var pagesPerMap = Math.Max(1, pageSize / PagesPerMapDivisor);
        var pages = bytesBefore / pageSize;
        var mapPages = (pages + pagesPerMap - 1) / pagesPerMap;

        return bytesBefore + (pageSize * (mapPages + 1));
    }

    /// <summary>
    /// Returns whether a <c>TRUNCATE</c> checkpoint emptied the write-ahead log.
    /// </summary>
    /// <param name="busy">The first column of the checkpoint result</param>
    /// <param name="walBytes">The size of the <c>-wal</c> file, or <c>null</c> when it is absent</param>
    /// <returns><c>true</c> only when the column is 0 and the file is absent or empty</returns>
    internal static bool CheckpointCompleted(long busy, long? walBytes)
    {
        return busy == 0 && (walBytes ?? 0) == 0;
    }

    /// <summary>
    /// Creates the connection string of the database file; the path goes in as a file name, never as a URI.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns>The connection string</returns>
    private static string ConnectionString(string path)
    {
        return new SqliteConnectionStringBuilder
               {
                   DataSource = path,
                   Mode = SqliteOpenMode.ReadWrite,
                   Pooling = false,
                   DefaultTimeout = BusyTimeoutSeconds
               }.ToString();
    }

    /// <summary>
    /// Takes the exclusive lock and keeps it until the connection closes; fails as busy while another connection is open.
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that completes when the lock is held</returns>
    private static async Task LockExclusivelyAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, "PRAGMA locking_mode=EXCLUSIVE", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "BEGIN EXCLUSIVE", cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, "COMMIT", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Compacts the database while the exclusive lock is held.
    /// </summary>
    /// <param name="connection">The open connection with the exclusive lock</param>
    /// <param name="path">The path of the database file</param>
    /// <param name="directory">The storage directory</param>
    /// <param name="freeSpace">Returns the free bytes of the volume of a directory, or <c>null</c> when unknown</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the result</returns>
    private static async Task<CompactResult> CompactLockedAsync(SqliteConnection connection, string path, string directory, Func<string, long?> freeSpace, CancellationToken cancellationToken)
    {
        var staging = path + StagingSuffix;

        DatabaseCopy.RemoveStaging(staging);

        if (await ScalarAsync(connection, "PRAGMA auto_vacuum", cancellationToken).ConfigureAwait(false) == IncrementalMode)
        {
            return new CompactResult
                   {
                       Outcome = CompactOutcome.AlreadyIncremental,
                       BytesBefore = DatabaseBytes(path)
                   };
        }

        var bytesBefore = DatabaseBytes(path);
        var pageSize = await ScalarAsync(connection, "PRAGMA page_size", cancellationToken).ConfigureAwait(false);
        var needed = NeededBytes(bytesBefore, pageSize);
        var available = freeSpace(directory);

        if (available is null || available < needed)
        {
            return Refused(CompactOutcome.NotEnoughSpace, bytesBefore, needed, available);
        }

        if (await CheckpointAsync(connection, path, cancellationToken).ConfigureAwait(false) == false)
        {
            return Refused(CompactOutcome.WalNotEmpty, bytesBefore, needed, available);
        }

        await ExecuteAsync(connection, "PRAGMA auto_vacuum=INCREMENTAL", cancellationToken).ConfigureAwait(false);

        if (await DatabaseCopy.WriteAsync(connection, staging, null, cancellationToken).ConfigureAwait(false) == BackupCopyOutcome.CheckFailed)
        {
            return Refused(CompactOutcome.CheckFailed, bytesBefore, needed, available);
        }

        return await ReplaceAsync(connection, path, staging, bytesBefore, needed, available, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Puts the checked copy in place of the database, once the write-ahead log is still empty.
    /// </summary>
    /// <param name="connection">The open connection with the exclusive lock</param>
    /// <param name="path">The path of the database file</param>
    /// <param name="staging">The path of the checked copy</param>
    /// <param name="bytesBefore">The size of the database file and its write-ahead log before</param>
    /// <param name="needed">The free space the compaction needs</param>
    /// <param name="available">The free space of the volume</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the result</returns>
    private static async Task<CompactResult> ReplaceAsync(SqliteConnection connection, string path, string staging, long bytesBefore, long needed, long? available, CancellationToken cancellationToken)
    {
        try
        {
            if (await CheckpointAsync(connection, path, cancellationToken).ConfigureAwait(false) == false)
            {
                DatabaseCopy.RemoveStaging(staging);

                return Refused(CompactOutcome.WalNotEmpty, bytesBefore, needed, available);
            }

            File.Move(staging, path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            DatabaseCopy.RemoveStaging(staging);

            throw;
        }

        return new CompactResult
               {
                   Outcome = CompactOutcome.Compacted,
                   BytesBefore = bytesBefore,
                   BytesAfter = new FileInfo(path).Length,
                   BytesNeeded = needed,
                   BytesAvailable = available
               };
    }

    /// <summary>
    /// Creates the result of a compaction that was refused and left the database unchanged.
    /// </summary>
    /// <param name="outcome">The outcome</param>
    /// <param name="bytesBefore">The size of the database file and its write-ahead log</param>
    /// <param name="needed">The free space the compaction needs</param>
    /// <param name="available">The free space of the volume, or <c>null</c> when unknown</param>
    /// <returns>The result</returns>
    private static CompactResult Refused(CompactOutcome outcome, long bytesBefore, long needed, long? available)
    {
        return new CompactResult
               {
                   Outcome = outcome,
                   BytesBefore = bytesBefore,
                   BytesNeeded = needed,
                   BytesAvailable = available
               };
    }

    /// <summary>
    /// Truncates the write-ahead log and tells whether it is empty.
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="path">The path of the database file</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns <c>true</c> when the checkpoint completed and the <c>-wal</c> is absent or empty</returns>
    private static async Task<bool> CheckpointAsync(SqliteConnection connection, string path, CancellationToken cancellationToken)
    {
        var busy = await ScalarAsync(connection, "PRAGMA wal_checkpoint(TRUNCATE)", cancellationToken).ConfigureAwait(false);
        var wal = new FileInfo(path + WalSuffix);

        return CheckpointCompleted(busy, wal.Exists ? wal.Length : null);
    }

    /// <summary>
    /// Returns the size of the database file and its write-ahead log.
    /// </summary>
    /// <param name="path">The path of the database file</param>
    /// <returns>The size in bytes</returns>
    private static long DatabaseBytes(string path)
    {
        var wal = new FileInfo(path + WalSuffix);

        return new FileInfo(path).Length + (wal.Exists ? wal.Length : 0);
    }

    /// <summary>
    /// Runs a statement and reads the first column of its first row as a number.
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="sql">The statement, a constant of this class</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the number</returns>
    private static async Task<long> ScalarAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statements are constants of this class
        command.CommandText = sql;
#pragma warning restore CA2100

        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Runs a statement without a result.
    /// </summary>
    /// <param name="connection">The open connection</param>
    /// <param name="sql">The statement, a constant of this class</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that completes when the statement ran</returns>
    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statements are constants of this class
        command.CommandText = sql;
#pragma warning restore CA2100

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    #endregion // Methods
}