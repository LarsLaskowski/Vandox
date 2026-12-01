using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;

using Microsoft.Data.Sqlite;

namespace Vandox.Storage.Tests;

/// <summary>
/// Builds databases and reads files directly for the backup, vacuum and compact tests.
/// </summary>
internal static class MaintenanceSamples
{
    #region Constants

    /// <summary>
    /// The name of the staging file of a backup copy in the storage directory.
    /// </summary>
    internal const string BackupStaging = StorageLimits.FileName + ".backup";

    /// <summary>
    /// The name of the staging file of <c>compact</c> in the storage directory.
    /// </summary>
    internal const string CompactStaging = StorageLimits.FileName + ".compact";

    /// <summary>
    /// The suffix of SQLite's rollback journal.
    /// </summary>
    internal const string JournalSuffix = "-journal";

    /// <summary>
    /// The number of agent records that makes the copy of one table run past the 1,000 instructions of the progress handler (fact 22: 500 do).
    /// </summary>
    internal const int ManyRecords = 2000;

    #endregion // Constants

    #region Methods

    /// <summary>
    /// Writes consecutive agent records numbered from 1.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="count">The number of records</param>
    /// <param name="cancellationToken">Cancels the write</param>
    /// <returns>A task that completes when the batch is stored</returns>
    internal static Task WriteRecordsAsync(SqliteStore store, int count, CancellationToken cancellationToken)
    {
        return store.WriteBatchAsync(TimelineSamples.Run(1, count, Samples.Base.AddSeconds(count + 60)), cancellationToken);
    }

    /// <summary>
    /// Creates a table of about one page per row in the database and drops it again, so its pages are free.
    /// </summary>
    /// <param name="path">The database file</param>
    /// <param name="rows">The number of rows of 3,000 bytes, about one page each</param>
    /// <param name="cancellationToken">Cancels the statements</param>
    /// <returns>A task that completes when the table is dropped</returns>
    internal static Task FreePagesAsync(string path, int rows, CancellationToken cancellationToken)
    {
        var count = rows.ToString(CultureInfo.InvariantCulture);
        var sql = $"CREATE TABLE filler(x BLOB); WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {count}) INSERT INTO filler SELECT randomblob(3000) FROM n; DROP TABLE filler;";

        return ExecuteAsync(path, sql, cancellationToken);
    }

    /// <summary>
    /// Adds a table whose rows break a CHECK constraint written into the schema afterwards, so the integrity check of the database and of every copy fails.
    /// </summary>
    /// <param name="path">The database file, closed by every other connection</param>
    /// <param name="cancellationToken">Cancels the statements</param>
    /// <returns>A task that completes when the schema is changed</returns>
    internal static async Task BreakIntegrityAsync(string path, CancellationToken cancellationToken)
    {
        await ExecuteAsync(path, "CREATE TABLE broken(x INTEGER); INSERT INTO broken VALUES (1), (2), (3);", cancellationToken).ConfigureAwait(false);

        var version = long.Parse(await ScalarAsync(path, "PRAGMA schema_version", cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        var bumped = (version + 1).ToString(CultureInfo.InvariantCulture);

        await ExecuteAsync(path, $"PRAGMA writable_schema=1; UPDATE sqlite_master SET sql = 'CREATE TABLE broken(x INTEGER CHECK (x < 0))' WHERE name = 'broken'; PRAGMA schema_version={bumped}; PRAGMA writable_schema=0;", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the integrity check on a database file, read-only.
    /// </summary>
    /// <param name="path">The database file</param>
    /// <param name="cancellationToken">Cancels the check</param>
    /// <returns>A task that returns the first row of the check</returns>
    internal static async Task<string> IntegrityAsync(string path, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        using var command = connection.CreateCommand();

        command.CommandText = "PRAGMA integrity_check(1)";

        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture)!;
    }

    /// <summary>
    /// Reads the first value of a query as text.
    /// </summary>
    /// <param name="path">The database file</param>
    /// <param name="sql">The query</param>
    /// <param name="cancellationToken">Cancels the query</param>
    /// <returns>A task that returns the value</returns>
    internal static async Task<string> ScalarAsync(string path, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statement is a test-owned literal passed by the calling test
        command.CommandText = sql;
#pragma warning restore CA2100

        return Convert.ToString(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture)!;
    }

    /// <summary>
    /// Runs statements on a database file.
    /// </summary>
    /// <param name="path">The database file</param>
    /// <param name="sql">The statements</param>
    /// <param name="cancellationToken">Cancels the statements</param>
    /// <returns>A task that completes when the statements ran</returns>
    internal static async Task ExecuteAsync(string path, string sql, CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");

        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statement is a test-owned literal passed by the calling test
        command.CommandText = sql;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a database file the way an older build did: WAL set before the store first opens it, so the file is not in incremental vacuum mode.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="cancellationToken">Cancels the statements</param>
    /// <returns>A task that completes when the file exists</returns>
    internal static Task CreateLegacyAsync(string directory, CancellationToken cancellationToken)
    {
        return ExecuteAsync(Path.Combine(directory, StorageLimits.FileName), "PRAGMA journal_mode=WAL; CREATE TABLE legacy_marker(x INTEGER); DROP TABLE legacy_marker;", cancellationToken);
    }

    /// <summary>
    /// Creates a file exclusively with mode 0600, as the backup runner creates its temporary file.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns>The open stream</returns>
    [SupportedOSPlatform("linux")]
    internal static FileStream CreateTarget(string path)
    {
        return new FileStream(path,
                              new FileStreamOptions
                              {
                                  Mode = FileMode.CreateNew,
                                  Access = FileAccess.ReadWrite,
                                  Share = FileShare.None,
                                  UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                              });
    }

    /// <summary>
    /// Writes the bytes of an open stream, from its start, into a new file.
    /// </summary>
    /// <param name="stream">The stream</param>
    /// <param name="path">The new file</param>
    /// <param name="cancellationToken">Cancels the copy</param>
    /// <returns>A task that completes when the file is written</returns>
    internal static async Task SaveAsync(Stream stream, string path, CancellationToken cancellationToken)
    {
        stream.Position = 0;

        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);

        await stream.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the SHA-256 of a file as hexadecimal text.
    /// </summary>
    /// <param name="path">The file</param>
    /// <returns>The hash</returns>
    internal static string Hash(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    /// <summary>
    /// Returns the size of the database file and its write-ahead log.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <returns>The size in bytes</returns>
    internal static long DatabaseBytes(string directory)
    {
        var path = Path.Combine(directory, StorageLimits.FileName);
        var wal = new FileInfo($"{path}-wal");

        return new FileInfo(path).Length + (wal.Exists ? wal.Length : 0);
    }

    /// <summary>
    /// Lists the names of the entries of a directory, sorted.
    /// </summary>
    /// <param name="directory">The directory</param>
    /// <returns>The names</returns>
    internal static List<string> Names(string directory)
    {
        return [.. Directory.EnumerateFileSystemEntries(directory).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Lists the regular files of a directory, not following links, that a group or other users may read or write.
    /// </summary>
    /// <param name="directory">The directory</param>
    /// <returns>The names of the files</returns>
    [SupportedOSPlatform("linux")]
    internal static List<string> OpenToOthers(string directory)
    {
        const UnixFileMode others = UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite;

        return [
                   .. Directory.EnumerateFiles(directory)
                               .Where(file => Vandox.Core.IO.FileProbe.GetKind(file, followLinks: false) == Vandox.Core.IO.FileKind.Regular)
                               .Where(file => (File.GetUnixFileMode(file) & others) != 0)
                               .Select(file => Path.GetFileName(file))
               ];
    }

    #endregion // Methods
}