using System.Globalization;

using Microsoft.Data.Sqlite;

using Vandox.Core.Incidents;
using Vandox.Core.IO;
using Vandox.Core.Model;
using Vandox.Core.Templates;

namespace Vandox.Storage;

/// <summary>
/// The backend's SQLite database in WAL mode: one writer connection that runs one batch per immediate transaction, and a
/// bounded number of query-only readers, so a committed batch is durable and reads (and the health check) do not wait for
/// a write.
/// </summary>
public sealed class SqliteStore : IRecordWriter, IRecordReader, ILogSearcher, ILogTemplateReader, ILogExplorer, IIncidentStore, ILiveIncidentStore, IIncidentBrowser, IListenerHistoryReader, IAgentTimelineReader, IImportTracker, IRetentionStore, IMaintenanceStore, IRollupReader, IProgramRollupReader, IConnectionRollupReader, ITimeSeriesReader, IOverviewReader, IHistoryReader, IServiceHistoryReader, IMariaDbHistoryReader, IAsyncDisposable
{
    #region Constants

    private const int MaxReaders = 4;

    /// <summary>
    /// The operation named in the error of a record read.
    /// </summary>
    private const string RecordsContext = "store: reading records";

    /// <summary>
    /// The operation named in the error of a template read.
    /// </summary>
    private const string TemplatesContext = "store: reading templates";

    /// <summary>
    /// The operation named in the error of a log read.
    /// </summary>
    private const string LogsContext = "store: reading logs";

    private const string LogsCollector = "logs";

    /// <summary>
    /// The operation named in the error of an incident read.
    /// </summary>
    private const string IncidentsContext = "store: reading incidents";

    /// <summary>
    /// The operation named in the error of a listener read.
    /// </summary>
    private const string ListenersContext = "store: reading listener findings";

    /// <summary>
    /// The operation named in the error of a gap or clock read.
    /// </summary>
    private const string TimelineContext = "store: reading agent timeline";

    /// <summary>
    /// The operation named in the error of a retention read or of saving the kill scan.
    /// </summary>
    private const string RetentionContext = "store: retention";

    /// <summary>
    /// The operation named in the error of a rollup fold.
    /// </summary>
    private const string RollupContext = "store: folding rollups";

    /// <summary>
    /// The operation named in the error of a removal step.
    /// </summary>
    private const string RemovalContext = "store: removing expired data";

    /// <summary>
    /// The operation named in the error of a backup copy.
    /// </summary>
    private const string BackupContext = "store: backup";

    /// <summary>
    /// The operation named in the error of a vacuum step or of reading the vacuum state.
    /// </summary>
    private const string VacuumContext = "store: vacuum";

    /// <summary>
    /// The operation named in the error of a checkpoint.
    /// </summary>
    private const string CheckpointContext = "store: checkpoint";

    /// <summary>
    /// The statement that reads the number of free pages.
    /// </summary>
    private const string FreelistCount = "PRAGMA freelist_count";

    /// <summary>
    /// The value of <c>auto_vacuum</c> in incremental vacuum mode.
    /// </summary>
    private const long IncrementalVacuumMode = 2;

    /// <summary>
    /// The size of the blocks the staging file is copied in: memory does not grow with the database.
    /// </summary>
    private const int CopyBufferBytes = 1024 * 1024;

    /// <summary>
    /// The seconds a connection waits for a lock another connection holds, the whole wait (<c>DefaultTimeout</c> retries on top of the busy timeout pragma).
    /// </summary>
    private const int BusyTimeoutSeconds = 5;

    private const string CommonPragmas = "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=1; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL;";

    // The writer connection holds up to 16 MiB of pages (the default is 2 MiB), so a large transaction does not spill pages to the
    // file system before the commit; the readers keep the default (record 0083).
    // auto_vacuum is set first: it takes effect only on a file without content, and WAL writes the header (record 0235).
    private const string WriterPragmas = "PRAGMA auto_vacuum=INCREMENTAL; " + CommonPragmas + " PRAGMA cache_size=-16384;";

    // The readers are query-only.
    private const string ReaderPragmas = CommonPragmas + " PRAGMA query_only=1;";

    #endregion // Constants

    #region Fields

    private readonly string _path;
    private readonly SqliteConnection _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _readers = new(MaxReaders, MaxReaders);
    private readonly HashSet<string> _writtenAgents = [with(StringComparer.Ordinal)];
    private bool _disposed;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteStore"/> class.
    /// </summary>
    /// <param name="path">The path of the database file</param>
    /// <param name="writer">The open writer connection</param>
    /// <param name="created">Whether the file was created</param>
    private SqliteStore(string path, SqliteConnection writer, bool created)
    {
        _path = path;
        _writer = writer;
        Created = created;
    }

    #endregion // Constructors

    #region Properties

    /// <summary>
    /// Gets a value indicating whether opening created the database file.
    /// </summary>
    public bool Created { get; }

    /// <summary>
    /// Gets or sets a test hook called at the start of each retention step with the writer lock held.
    /// </summary>
    internal Func<Task>? RetentionStepStarted { get; set; }

    /// <summary>
    /// Gets or sets a test hook called once from the progress handler of the backup copy.
    /// </summary>
    internal Action? CopyStepTaken { get; set; }

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Opens the database <see cref="StorageLimits.FileName"/> in the existing directory, creating the file (mode 0600) when
    /// it does not exist, in WAL mode, and migrates its schema to <see cref="StorageLimits.SchemaVersion"/>.
    /// </summary>
    /// <param name="directory">The existing storage directory; it is never created, so a missing mount is not hidden</param>
    /// <param name="cancellationToken">Cancels the open</param>
    /// <returns>A task that returns the open store</returns>
    /// <exception cref="StoreException">The directory or the file is unusable, or the schema cannot be migrated</exception>
    public static async Task<SqliteStore> OpenAsync(string directory, CancellationToken cancellationToken)
    {
        if (Directory.Exists(directory))
        {
            return await OpenInAsync(directory, cancellationToken).ConfigureAwait(false);
        }

        throw new StoreException($"store: checking storage directory: {directory} is not a directory");
    }

    /// <summary>
    /// Reads the schema version and fails when the database cannot be read.
    /// </summary>
    /// <param name="cancellationToken">Cancels the check</param>
    /// <returns>A task that completes when the database answered</returns>
    /// <exception cref="StoreException">The database cannot be read</exception>
    public async Task PingAsync(CancellationToken cancellationToken)
    {
        try
        {
            var lease = await LeaseReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var leaseDisposal = lease.ConfigureAwait(false);

            await SchemaMigrator.ReadVersionAsync(lease.Connection, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw ReaderQuery.Translate(exception, "store: reading schema version", cancellationToken);
        }
    }

    /// <summary>
    /// Rebuilds the template statistics like <see cref="RebuildTemplatesAsync(int, Func{long, CancellationToken, Task}?, CancellationToken)"/>,
    /// but keeps the statistics of hours that end before <paramref name="keepBefore"/> and counts only the lines from that time on.
    /// </summary>
    /// <param name="batchLines">The most log lines one transaction counts, 1 to <see cref="StorageLimits.MaxBatchRecords"/></param>
    /// <param name="keepBefore">The start of the log period, a full hour; statistics of earlier hours stay; <c>null</c> recounts all</param>
    /// <param name="afterBatch">Called outside the writer lock after each committed batch with the lines counted so far; may be <c>null</c></param>
    /// <param name="cancellationToken">Cancels the rebuild</param>
    /// <returns>A task that returns the result of the rebuild</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="batchLines"/> is outside 1 to <see cref="StorageLimits.MaxBatchRecords"/></exception>
    /// <exception cref="StoreException">The database fails, or another rebuild superseded this one</exception>
    public async Task<TemplateRebuildResult> RebuildTemplatesAsync(int batchLines, DateTimeOffset? keepBefore, Func<long, CancellationToken, Task>? afterBatch, CancellationToken cancellationToken)
    {
        if (batchLines < 1 || batchLines > StorageLimits.MaxBatchRecords)
        {
            throw new ArgumentOutOfRangeException(nameof(batchLines), batchLines, $"batchLines must be 1 to {StorageLimits.MaxBatchRecords}");
        }

        long? keep = keepBefore is null ? null : StorageTime.ToNanoseconds(keepBefore.Value);

        try
        {
            var marker = TemplateRebuilder.NewMarker();
            var highId = await RunWriteAsync(async (transaction, token) => await TemplateRebuilder.ClearAsync(_writer, transaction, marker, keep, token).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            var after = 0L;
            var lines = 0L;
            var batches = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var (lastId, counted) = await RunWriteAsync(async (transaction, token) =>
                                                            {
                                                                await RequireMarkerAsync(transaction, marker, token).ConfigureAwait(false);

                                                                return await TemplateRebuilder.CountBatchAsync(_writer, transaction, after, highId, batchLines, keep, token).ConfigureAwait(false);
                                                            },
                                                            cancellationToken).ConfigureAwait(false);

                if (counted == 0)
                {
                    break;
                }

                after = lastId;
                lines += counted;
                batches++;

                if (afterBatch is not null)
                {
                    await afterBatch(lines, cancellationToken).ConfigureAwait(false);
                }

                if (counted < batchLines)
                {
                    break;
                }
            }

            var templates = await RunWriteAsync(async (transaction, token) =>
                                                {
                                                    await RequireMarkerAsync(transaction, marker, token).ConfigureAwait(false);

                                                    return await TemplateRebuilder.FinishAsync(_writer, transaction, token).ConfigureAwait(false);
                                                },
                                                cancellationToken).ConfigureAwait(false);

            return new TemplateRebuildResult
                   {
                       Lines = lines,
                       Batches = batches,
                       Templates = templates
                   };
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"store: rebuilding templates: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Rebuilds the template statistics from the stored log lines: empties the three tables, writes the run marker and fixes the
    /// high-water record ID in one transaction, then counts the lines up to it in batches of at most <paramref name="batchLines"/>,
    /// one transaction each, and removes the marker; a run whose marker was replaced by another rebuild fails.
    /// </summary>
    /// <param name="batchLines">The most log lines one transaction counts, 1 to <see cref="StorageLimits.MaxBatchRecords"/></param>
    /// <param name="afterBatch">Called outside the writer lock after each committed batch with the lines counted so far; may be <c>null</c></param>
    /// <param name="cancellationToken">Cancels the rebuild</param>
    /// <returns>A task that returns the result of the rebuild</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="batchLines"/> is outside 1 to <see cref="StorageLimits.MaxBatchRecords"/></exception>
    /// <exception cref="StoreException">The database fails, or another rebuild superseded this one</exception>
    public Task<TemplateRebuildResult> RebuildTemplatesAsync(int batchLines, Func<long, CancellationToken, Task>? afterBatch, CancellationToken cancellationToken)
    {
        return RebuildTemplatesAsync(batchLines, null, afterBatch, cancellationToken);
    }

    /// <summary>
    /// Opens a query-only reader connection, waiting for one of the <see cref="MaxReaders"/> slots.
    /// </summary>
    /// <param name="cancellationToken">Cancels the wait</param>
    /// <returns>A task that returns the lease</returns>
    internal async Task<ReaderLease> LeaseReaderAsync(CancellationToken cancellationToken)
    {
        await _readers.WaitAsync(cancellationToken).ConfigureAwait(false);

        var connection = new SqliteConnection(ConnectionString(_path));

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            using (var pragmas = connection.CreateCommand())
            {
                pragmas.CommandText = ReaderPragmas;
                await pragmas.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            ReaderQuery.Attach(connection, cancellationToken);

            return new ReaderLease(connection, _readers);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            _readers.Release();

            throw;
        }
    }

    /// <summary>
    /// Opens the database file in a directory that exists.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="cancellationToken">Cancels the open</param>
    /// <returns>A task that returns the open store</returns>
    private static async Task<SqliteStore> OpenInAsync(string directory, CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, StorageLimits.FileName);
        var created = DatabaseFile.Prepare(path);
        var writer = new SqliteConnection(ConnectionString(path));

        try
        {
            await writer.OpenAsync(cancellationToken).ConfigureAwait(false);

            using (var pragmas = writer.CreateCommand())
            {
                pragmas.CommandText = WriterPragmas;
                await pragmas.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await RequireWalAsync(writer, cancellationToken).ConfigureAwait(false);
            await SchemaMigrator.MigrateAsync(writer, cancellationToken).ConfigureAwait(false);

            var store = new SqliteStore(path, writer, created);

            await store.CheckReaderAsync(cancellationToken).ConfigureAwait(false);

            return store;
        }
        catch (Exception exception) when (exception is SqliteException)
        {
            await writer.DisposeAsync().ConfigureAwait(false);

            throw new StoreException($"store: opening database: {exception.Message}", exception);
        }
        catch
        {
            await writer.DisposeAsync().ConfigureAwait(false);

            throw;
        }
    }

    /// <summary>
    /// Creates the connection string of the database file. The path goes in as a file name, never as a URI, so characters
    /// such as <c>?</c>, <c>#</c> and <c>%</c> cannot add parameters or cut the path.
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
    /// Combines the results of the metric fold, the program fold and the connection fold of one step.
    /// </summary>
    /// <param name="metrics">The result of the metric fold</param>
    /// <param name="programs">The result of the program fold</param>
    /// <param name="connections">The result of the connection fold</param>
    /// <returns>The combined result, with more to fold when any has more</returns>
    private static RollupStepResult Combine(RollupStepResult metrics, RollupStepResult programs, RollupStepResult connections)
    {
        return new RollupStepResult
               {
                   Values = metrics.Values,
                   Buckets = metrics.Buckets,
                   Snapshots = programs.Snapshots,
                   SkippedSnapshots = programs.SkippedSnapshots,
                   ProgramBuckets = programs.ProgramBuckets,
                   ConnectionSnapshots = connections.ConnectionSnapshots,
                   SkippedConnectionSnapshots = connections.SkippedConnectionSnapshots,
                   ConnectionBuckets = connections.ConnectionBuckets,
                   TrimmedAddresses = connections.TrimmedAddresses,
                   More = metrics.More || programs.More || connections.More
               };
    }

    /// <summary>
    /// Copies a checked staging file into the open target from its start in blocks; the staging file is opened without following a
    /// link and is removed afterwards.
    /// </summary>
    /// <param name="staging">The path of the staging file</param>
    /// <param name="target">The file to write</param>
    /// <param name="cancellationToken">Cancels the copy between two blocks</param>
    /// <returns>A task that completes when the target holds the copy</returns>
    /// <exception cref="StoreException">The staging file cannot be opened, read or removed</exception>
    /// <exception cref="IOException">The target cannot be written, or differs in length from the staging file afterwards</exception>
    private static async Task CopyStagingAsync(string staging, FileStream target, CancellationToken cancellationToken)
    {
        try
        {
            var source = OpenStaging(staging);

            await using var sourceDisposal = source.ConfigureAwait(false);

            target.Position = 0;

            var buffer = new byte[CopyBufferBytes];
            int read;

            while ((read = await ReadStagingAsync(source, buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }

            await target.FlushAsync(cancellationToken).ConfigureAwait(false);

            if (target.Length != source.Length)
            {
                throw new IOException($"the copy is {target.Length.ToString(CultureInfo.InvariantCulture)} bytes, the staging file {source.Length.ToString(CultureInfo.InvariantCulture)}");
            }
        }
        finally
        {
            RemoveStagingWrapped(staging);
        }
    }

    /// <summary>
    /// Opens the staging file without following a link.
    /// </summary>
    /// <param name="staging">The path of the staging file</param>
    /// <returns>The stream</returns>
    /// <exception cref="StoreException">The file cannot be opened</exception>
    private static FileStream OpenStaging(string staging)
    {
        try
        {
            return FileProbe.OpenRegular(staging, followLinks: false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StoreException($"{BackupContext}: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Reads the next block of the staging file.
    /// </summary>
    /// <param name="source">The staging file</param>
    /// <param name="buffer">The block</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>The number of bytes read, zero at the end</returns>
    /// <exception cref="StoreException">The file cannot be read</exception>
    private static async Task<int> ReadStagingAsync(FileStream source, byte[] buffer, CancellationToken cancellationToken)
    {
        try
        {
            return await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StoreException($"{BackupContext}: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Removes the staging file.
    /// </summary>
    /// <param name="staging">The path of the staging file</param>
    /// <exception cref="StoreException">The file cannot be removed</exception>
    private static void RemoveStagingWrapped(string staging)
    {
        try
        {
            DatabaseCopy.RemoveStaging(staging);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StoreException($"{BackupContext}: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Writes the checked copy into the staging file.
    /// </summary>
    /// <param name="source">The open connection to the database</param>
    /// <param name="staging">The path of the staging file</param>
    /// <param name="stepTaken">Called after each step of the copy, or <c>null</c></param>
    /// <param name="cancellationToken">Cancels the copy</param>
    /// <returns>The outcome of the check</returns>
    /// <exception cref="StoreException">The staging file cannot be written</exception>
    private static async Task<BackupCopyOutcome> WriteStagingAsync(SqliteConnection source, string staging, Action? stepTaken, CancellationToken cancellationToken)
    {
        try
        {
            return await DatabaseCopy.WriteAsync(source, staging, stepTaken, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StoreException($"{BackupContext}: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Verifies WAL mode.
    /// </summary>
    /// <param name="connection">The writer connection</param>
    /// <param name="cancellationToken">Cancels the check</param>
    /// <returns>A task that completes when the mode is WAL</returns>
    private static async Task RequireWalAsync(SqliteConnection connection, CancellationToken cancellationToken)
    {
        using var command = connection.CreateCommand();

        command.CommandText = "PRAGMA journal_mode";

        var mode = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;

        if (mode != "wal")
        {
            throw new StoreException($"store: journal mode is \"{mode}\", want wal (the file system must support shared memory)");
        }
    }

    /// <summary>
    /// Checks that the readers read the migrated database.
    /// </summary>
    /// <param name="cancellationToken">Cancels the check</param>
    /// <returns>A task that completes when a reader read the schema version</returns>
    private async Task CheckReaderAsync(CancellationToken cancellationToken)
    {
        try
        {
            await PingAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await DisposeAsync().ConfigureAwait(false);

            throw;
        }
    }

    /// <summary>
    /// Runs a query on a reader connection and maps the rows.
    /// </summary>
    /// <typeparam name="T">The type of the result rows</typeparam>
    /// <param name="sql">The SQL</param>
    /// <param name="parameters">The parameters</param>
    /// <param name="map">Maps the current row</param>
    /// <param name="context">The operation named in an error message</param>
    /// <param name="cancellationToken">Cancels the query</param>
    /// <returns>A task that returns the rows</returns>
    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, Dictionary<string, object> parameters, Func<SqliteDataReader, T> map, string context, CancellationToken cancellationToken)
    {
        try
        {
            var lease = await LeaseReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var leaseDisposal = lease.ConfigureAwait(false);

            return await ReaderQuery.ReadAsync(lease.Connection, sql, parameters, map, context, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw ReaderQuery.Translate(exception, context, cancellationToken);
        }
    }

    /// <summary>
    /// Runs an action on a leased reader connection; a SQLite error ends in the exception the store throws.
    /// </summary>
    /// <typeparam name="T">The type of the result</typeparam>
    /// <param name="action">The action</param>
    /// <param name="context">The operation named in an error message</param>
    /// <param name="cancellationToken">Cancels the wait for a reader</param>
    /// <returns>A task that returns the result of the action</returns>
    private async Task<T> ReadAsync<T>(Func<SqliteConnection, Task<T>> action, string context, CancellationToken cancellationToken)
    {
        try
        {
            var lease = await LeaseReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var leaseDisposal = lease.ConfigureAwait(false);

            return await action(lease.Connection).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw ReaderQuery.Translate(exception, context, cancellationToken);
        }
    }

    /// <summary>
    /// Runs a template lookup and returns its first row.
    /// </summary>
    /// <param name="sql">The SQL</param>
    /// <param name="parameters">The parameters</param>
    /// <param name="cancellationToken">Cancels the query</param>
    /// <returns>A task that returns the template, or <c>null</c> when there is none</returns>
    private async Task<LogTemplate?> FindFirstAsync(string sql, Dictionary<string, object> parameters, CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(sql, parameters, TemplateQueries.ReadTemplate, TemplatesContext, cancellationToken).ConfigureAwait(false);

        return rows.Count > 0 ? rows[0] : null;
    }

    /// <summary>
    /// Gets a value indicating whether no batch of an agent has been committed since the store was opened.
    /// </summary>
    /// <param name="agentId">The agent ID</param>
    /// <returns><see langword="true"/> when this is the agent's first batch since the start</returns>
    private bool IsFirstBatchOf(string agentId)
    {
        if (_writtenAgents.Contains(agentId))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Runs an action in one committed writer transaction under the writer lock.
    /// </summary>
    /// <typeparam name="TResult">The type of the result</typeparam>
    /// <param name="action">The action</param>
    /// <param name="cancellationToken">Cancels the transaction</param>
    /// <returns>A task that returns the result of the action</returns>
    private async Task<TResult> RunWriteAsync<TResult>(Func<SqliteTransaction, CancellationToken, Task<TResult>> action, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var transaction = (SqliteTransaction)await _writer.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            await using var transactionDisposal = transaction.ConfigureAwait(false);
            var result = await action(transaction, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return result;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Runs one retention step in one committed writer transaction under the writer lock; a SQLite error, a busy database
    /// included, ends in a <see cref="StoreException"/> and the transaction is rolled back.
    /// </summary>
    /// <typeparam name="TResult">The type of the result</typeparam>
    /// <param name="context">The operation named in an error message</param>
    /// <param name="announce">Whether the step calls <see cref="RetentionStepStarted"/></param>
    /// <param name="action">The work of the step</param>
    /// <param name="cancellationToken">Cancels the wait for the lock and the work between rows</param>
    /// <returns>A task that returns the result of the step</returns>
    private async Task<TResult> RunRetentionAsync<TResult>(string context, bool announce, Func<RetentionSession, CancellationToken, TResult> action, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (announce && RetentionStepStarted is { } hook)
            {
                await hook().ConfigureAwait(false);
            }

            var transaction = (SqliteTransaction)await _writer.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            await using var transactionDisposal = transaction.ConfigureAwait(false);
            using var session = new RetentionSession(_writer, transaction);
            var result = action(session, cancellationToken);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return result;
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"{context}: {exception.Message}", exception);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Returns the path of the staging file of a backup copy, in the storage directory.
    /// </summary>
    /// <returns>The path</returns>
    private string StagingPath()
    {
        return $"{_path}.backup";
    }

    /// <summary>
    /// Runs a statement in a writer transaction and reads the first column of its first row as a number.
    /// </summary>
    /// <param name="transaction">The open transaction</param>
    /// <param name="sql">The statement</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the number</returns>
    private async Task<long> ScalarAsync(SqliteTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        using var command = _writer.CreateCommand();

        command.Transaction = transaction;
#pragma warning disable CA2100 // constant statements and a statement with a validated integer
        command.CommandText = sql;
#pragma warning restore CA2100

        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Runs a statement in a writer transaction; <c>ExecuteNonQuery</c> steps it until it is done, so <c>incremental_vacuum</c> releases all its pages.
    /// </summary>
    /// <param name="transaction">The open transaction</param>
    /// <param name="sql">The statement</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that completes when the statement is done</returns>
    private async Task ExecuteAsync(SqliteTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        using var command = _writer.CreateCommand();

        command.Transaction = transaction;
#pragma warning disable CA2100 // a statement with a validated integer
        command.CommandText = sql;
#pragma warning restore CA2100

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the busy timeout of the writer connection.
    /// </summary>
    /// <param name="wait"><c>true</c> for the busy timeout of the connections, <c>false</c> for none</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that completes when the timeout is set</returns>
    private async Task SetBusyTimeoutAsync(bool wait, CancellationToken cancellationToken)
    {
        using var command = _writer.CreateCommand();

#pragma warning disable CA2100 // one of two constant statements
        command.CommandText = wait ? "PRAGMA busy_timeout=5000" : "PRAGMA busy_timeout=0";
#pragma warning restore CA2100

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Fails when the run marker of a template rebuild was replaced or removed.
    /// </summary>
    /// <param name="transaction">The open transaction</param>
    /// <param name="marker">The marker of this run</param>
    /// <param name="cancellationToken">Cancels the check</param>
    /// <returns>A task that completes when the marker is this run's</returns>
    /// <exception cref="StoreException">Another rebuild superseded this one</exception>
    private async Task RequireMarkerAsync(SqliteTransaction transaction, string marker, CancellationToken cancellationToken)
    {
        if (await TemplateRebuilder.HoldsMarkerAsync(_writer, transaction, marker, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        throw new StoreException("store: rebuilding templates: superseded by another rebuild");
    }

    #endregion // Methods

    #region IRecordWriter

    /// <inheritdoc />
    public async Task<WriteResult> WriteBatchAsync(RecordBatch batch, CancellationToken cancellationToken)
    {
        BatchValidator.Validate(batch);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var transaction = (SqliteTransaction)await _writer.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            await using var transactionDisposal = transaction.ConfigureAwait(false);
            using var writer = new BatchWriter(_writer, transaction);

            if (batch.Import is not null)
            {
                await ImportRepository.AdvanceAsync(_writer, transaction, batch.Import, batch.Records.Count, batch.ReceivedAt, cancellationToken).ConfigureAwait(false);
            }

            using var timeline = batch.AgentId.Length > 0 ? AgentTimeline.Load(_writer, transaction, batch.AgentId) : null;

            var resent = new HashSet<DataRecord>(timeline is null ? [] : batch.Records.Where(record => record.Origin == RecordOrigin.Agent && timeline.WasReceived((long)record.Seq)), ReferenceEqualityComparer.Instance);

            timeline?.Prepare(batch, IsFirstBatchOf(batch.AgentId), cancellationToken);

            var stored = batch.Records.Where(record => resent.Contains(record) == false && writer.Write(batch, record, timeline?.IsLive(record) ?? false, cancellationToken)).ToList();

            writer.WriteTemplates(cancellationToken);
            writer.WriteListenerComparisons(cancellationToken);
            timeline?.WriteSampleTimes(batch, stored, cancellationToken);

            var change = timeline?.Finish(cancellationToken);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            if (timeline is not null)
            {
                _writtenAgents.Add(batch.AgentId);
            }

            return new WriteResult(stored.Count, batch.Records.Count - stored.Count)
                   {
                       Timeline = change
                   };
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"store: writing batch: {exception.Message}", exception);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    #endregion // IRecordWriter

    #region IRecordReader

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredRecord>> RecordsAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        RecordQueries.Validate(query);

        var (sql, parameters) = RecordQueries.Build(query);

        return QueryAsync(sql, parameters, RecordQueries.Read, RecordsContext, cancellationToken);
    }

    #endregion // IRecordReader

    #region ILogSearcher

    /// <inheritdoc />
    public Task<IReadOnlyList<StoredRecord>> SearchLogsAsync(LogSearch search, CancellationToken cancellationToken)
    {
        RecordQueries.ValidateWindow(search.From, search.To, search.Limit);

        var (sql, parameters) = RecordQueries.Build(search);

        return QueryAsync(sql, parameters, RecordQueries.Read, RecordsContext, cancellationToken);
    }

    #endregion // ILogSearcher

    #region ILogTemplateReader

    /// <inheritdoc />
    public Task<LogTemplate?> FindTemplateAsync(string source, string program, string message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(program);
        TemplateQueries.ValidateMessage(message);

        var (sql, parameters) = TemplateQueries.BuildFind(source, program, LogTemplateNormalizer.Normalize(message));

        return FindFirstAsync(sql, parameters, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TemplateHour>> TemplateHoursAsync(TemplateHourQuery query, CancellationToken cancellationToken)
    {
        TemplateQueries.Validate(query);

        var (sql, parameters) = TemplateQueries.Build(query);

        return QueryAsync(sql, parameters, TemplateQueries.ReadHour, TemplatesContext, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<LogTemplate>> NewTemplatesAsync(NewTemplateQuery query, CancellationToken cancellationToken)
    {
        TemplateQueries.Validate(query);

        var (sql, parameters) = TemplateQueries.Build(query);

        return QueryAsync(sql, parameters, TemplateQueries.ReadTemplate, TemplatesContext, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TemplateSpike>> TemplateSpikesAsync(TemplateSpikeQuery query, CancellationToken cancellationToken)
    {
        TemplateQueries.Validate(query);

        var (sql, parameters) = TemplateQueries.Build(query);

        return QueryAsync(sql, parameters, TemplateQueries.ReadSpike, TemplatesContext, cancellationToken);
    }

    #endregion // ILogTemplateReader

    #region ILogExplorer

    /// <inheritdoc />
    public Task<LogPage> FindLogsAsync(LogFilter filter, CancellationToken cancellationToken)
    {
        return FindLogsAsync(filter, LogFinder.SelectiveMatches, LogFinder.ProbeBudget, LogFinder.PageBudget, TimeProvider.System, cancellationToken);
    }

    /// <inheritdoc />
    public Task<LogContext> LogContextAsync(LogContextQuery query, CancellationToken cancellationToken)
    {
        LogFilterRules.Validate(query);

        return ReadAsync(connection => LogExplorerQueries.ContextAsync(connection, query, cancellationToken), LogsContext, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> LogSourcesAsync(CancellationToken cancellationToken)
    {
        var (sql, parameters) = LogExplorerQueries.BuildSources();

        return QueryAsync(sql, parameters, reader => reader.GetString(0), LogsContext, cancellationToken);
    }

    /// <inheritdoc />
    public Task<LogTemplate?> TemplateAsync(long id, CancellationToken cancellationToken)
    {
        RecordQueries.Require(id > 0, "template ID must be positive");

        var (sql, parameters) = TemplateQueries.BuildById(id);

        return FindFirstAsync(sql, parameters, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TemplateCount>> TemplatesAsync(TemplateListQuery query, CancellationToken cancellationToken)
    {
        LogFilterRules.Validate(query);

        var (sql, parameters) = LogExplorerQueries.Build(query);

        return QueryAsync(sql, parameters, LogExplorerQueries.ReadTemplateCount, TemplatesContext, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DateTimeOffset>> SourceHoursAsync(SourceHourQuery query, CancellationToken cancellationToken)
    {
        LogFilterRules.Validate(query);

        var (sql, parameters) = LogExplorerQueries.Build(query);

        return QueryAsync(sql, parameters, reader => StorageTime.FromNanoseconds(reader.GetInt64(0)), LogsContext, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<LogGapList> LogGapsAsync(LogGapQuery query, CancellationToken cancellationToken)
    {
        LogFilterRules.Validate(query);

        var gaps = await ReadAsync(connection => CollectorGapReader.ReadLossAsync(connection, LogsCollector, query.From, query.To, cancellationToken), LogsContext, cancellationToken).ConfigureAwait(false);

        return new LogGapList
               {
                   Spans = [
                               .. gaps.Spans.Select(span => new LogGapSpan
                                                            {
                                                                From = span.From,
                                                                To = span.To
                                                            })
                           ],
                   CompleteUntil = gaps.CompleteUntil
               };
    }

    /// <summary>
    /// Returns one page of the log lines matching every filter with an explicit selectivity bound.
    /// </summary>
    /// <param name="filter">The filters</param>
    /// <param name="selectiveMatches">The index match count below which a text search runs from the index</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the page</returns>
    /// <exception cref="InvalidQueryException">A filter breaks a rule</exception>
    internal Task<LogPage> FindLogsAsync(LogFilter filter, int selectiveMatches, CancellationToken cancellationToken)
    {
        return FindLogsAsync(filter, selectiveMatches, LogFinder.ProbeBudget, Timeout.InfiniteTimeSpan, TimeProvider.System, cancellationToken);
    }

    /// <summary>
    /// Returns one page of the log lines matching every filter with explicit bounds of the index check.
    /// </summary>
    /// <param name="filter">The filters</param>
    /// <param name="selectiveMatches">The index match count below which a text search runs from the index</param>
    /// <param name="probeBudget">The time the index check may take</param>
    /// <param name="timeProvider">The clock of the budget</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the page</returns>
    /// <exception cref="InvalidQueryException">A filter breaks a rule</exception>
    internal Task<LogPage> FindLogsAsync(LogFilter filter, int selectiveMatches, TimeSpan probeBudget, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        return FindLogsAsync(filter, selectiveMatches, probeBudget, Timeout.InfiniteTimeSpan, timeProvider, cancellationToken);
    }

    /// <summary>
    /// Returns one page of the log lines matching every filter with explicit bounds of the index check and of the page.
    /// </summary>
    /// <param name="filter">The filters</param>
    /// <param name="selectiveMatches">The index match count below which a text search runs from the index</param>
    /// <param name="probeBudget">The time the index check may take</param>
    /// <param name="pageBudget">The time a scan page may take; <see cref="Timeout.InfiniteTimeSpan"/> for no limit</param>
    /// <param name="timeProvider">The clock of the budgets</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the page</returns>
    /// <exception cref="InvalidQueryException">A filter breaks a rule</exception>
    internal Task<LogPage> FindLogsAsync(LogFilter filter, int selectiveMatches, TimeSpan probeBudget, TimeSpan pageBudget, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        LogFilterRules.Validate(filter);

        var options = new LogFindOptions
                      {
                          SelectiveMatches = selectiveMatches,
                          ProbeBudget = probeBudget,
                          PageBudget = pageBudget,
                          TimeProvider = timeProvider
                      };

        return ReadAsync(async connection =>
                         {
                             var template = filter.TemplateId > 0 ? await LogExplorerQueries.TemplateAsync(connection, filter.TemplateId, cancellationToken).ConfigureAwait(false) : null;

                             return await LogFinder.FindAsync(connection, filter, template, options, cancellationToken).ConfigureAwait(false);
                         },
                         LogsContext,
                         cancellationToken);
    }

    #endregion // ILogExplorer

    #region IIncidentStore

    /// <inheritdoc />
    public async Task<IncidentSaveResult> SaveIncidentAsync(Incident incident, DateTimeOffset savedAt, CancellationToken cancellationToken)
    {
        var data = IncidentRepository.Validate(incident, savedAt);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var transaction = (SqliteTransaction)await _writer.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            await using var transactionDisposal = transaction.ConfigureAwait(false);
            var result = await IncidentRepository.SaveAsync(_writer, transaction, incident, data, savedAt, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return result;
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"store: saving incident: {exception.Message}", exception);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<StoredIncident>> IncidentsAsync(IncidentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        RecordQueries.ValidateWindow(query.From, query.To, query.Limit);

        var (sql, parameters) = IncidentRepository.Build(query);

        return await QueryAsync(sql, parameters, IncidentRepository.Read, IncidentsContext, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<long> CountIncidentsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var lease = await LeaseReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var leaseDisposal = lease.ConfigureAwait(false);
            using var command = lease.Connection.CreateCommand();

            command.CommandText = "SELECT count(*) FROM incidents";

            return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (SqliteException exception)
        {
            throw ReaderQuery.Translate(exception, IncidentsContext, cancellationToken);
        }
    }

    #endregion // IIncidentStore

    #region ILiveIncidentStore

    /// <inheritdoc />
    public async Task<LiveIncidentProgress> LiveIncidentProgressAsync(CancellationToken cancellationToken)
    {
        var key = new Dictionary<string, object>
                  {
                      ["$key"] = LiveIncidentQueries.CursorKey
                  };
        var after = await QueryAsync(RetentionQueries.ReadMeta, key, reader => reader.GetString(0), IncidentsContext, cancellationToken).ConfigureAwait(false);
        var highest = await QueryAsync(RetentionQueries.HighestId, [], reader => reader.GetInt64(0), IncidentsContext, cancellationToken).ConfigureAwait(false);
        long? afterId = null;

        if (after.Count > 0 && long.TryParse(after[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            afterId = parsed;
        }

        return new LiveIncidentProgress
               {
                   AfterId = afterId,
                   HighestId = highest.Count > 0 ? highest[0] : 0
               };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IncidentTouch>> IncidentTouchesAsync(IncidentTouchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        LiveIncidentQueries.Validate(query);

        return await QueryAsync(LiveIncidentQueries.ReadTouches, LiveIncidentQueries.TouchParameters(query), LiveIncidentQueries.ReadTouch, IncidentsContext, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task SaveLiveIncidentProgressAsync(long afterId, CancellationToken cancellationToken)
    {
        try
        {
            await RunWriteAsync(async (transaction, token) =>
                                {
                                    using var command = _writer.CreateCommand();

                                    command.Transaction = transaction;
                                    command.CommandText = RetentionQueries.WriteMeta;
                                    command.Parameters.AddWithValue("$key", LiveIncidentQueries.CursorKey);
                                    command.Parameters.AddWithValue("$value", afterId.ToString(System.Globalization.CultureInfo.InvariantCulture));

                                    return await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                                },
                                cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"store: saving live incident progress: {exception.Message}", exception);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<IncidentWindow>> IncidentWindowsAsync(IncidentQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        RecordQueries.ValidateWindow(query.From, query.To, query.Limit);

        return await QueryAsync(LiveIncidentQueries.ReadWindows, LiveIncidentQueries.WindowParameters(query), LiveIncidentQueries.ReadWindow, IncidentsContext, cancellationToken).ConfigureAwait(false);
    }

    #endregion // ILiveIncidentStore

    #region IIncidentBrowser

    /// <inheritdoc />
    public async Task<IReadOnlyList<IncidentSummary>> IncidentSummariesAsync(IncidentListQuery query, CancellationToken cancellationToken)
    {
        IncidentRepository.ValidateList(query);

        var (sql, parameters) = IncidentRepository.BuildList(query);

        return await QueryAsync(sql, parameters, IncidentRepository.ReadSummary, IncidentsContext, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<StoredIncident?> IncidentAsync(long id, CancellationToken cancellationToken)
    {
        IncidentRepository.ValidateId(id);

        var (sql, parameters) = IncidentRepository.BuildOne(id);

        var rows = await QueryAsync(sql, parameters, IncidentRepository.Read, IncidentsContext, cancellationToken).ConfigureAwait(false);

        return rows.Count == 0 ? null : rows[0];
    }

    /// <inheritdoc />
    public async Task<IncidentNotePage> IncidentNotesAsync(long incidentId, CancellationToken cancellationToken)
    {
        IncidentRepository.ValidateId(incidentId);

        var (sql, parameters) = IncidentNoteRepository.BuildRead(incidentId);

        var rows = await QueryAsync(sql, parameters, IncidentNoteRepository.Read, IncidentsContext, cancellationToken).ConfigureAwait(false);

        return new IncidentNotePage
               {
                   Notes = [.. rows.Take(StorageLimits.MaxNotesRead)],
                   More = rows.Count > StorageLimits.MaxNotesRead
               };
    }

    /// <inheritdoc />
    public async Task<IncidentNoteOutcome> SaveIncidentNoteAsync(IncidentNoteEdit edit, CancellationToken cancellationToken)
    {
        IncidentNoteRepository.Validate(edit);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var transaction = (SqliteTransaction)await _writer.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken).ConfigureAwait(false);
            await using var transactionDisposal = transaction.ConfigureAwait(false);
            var outcome = await IncidentNoteRepository.SaveAsync(_writer, transaction, edit, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);

            return outcome;
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"store: saving note: {exception.Message}", exception);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    #endregion // IIncidentBrowser

    #region IListenerHistoryReader

    /// <inheritdoc />
    public Task<ListenerTallyPage> ListenerTalliesAsync(CancellationToken cancellationToken)
    {
        return ReadAsync(connection => ListenerQueries.ReadTalliesAsync(connection, cancellationToken), ListenersContext, cancellationToken);
    }

    /// <inheritdoc />
    public Task<ListenerFindingPage> ListenerFindingsAsync(ListenerFindingQuery query, CancellationToken cancellationToken)
    {
        ListenerQueries.Validate(query);

        return ReadAsync(connection => ListenerQueries.ReadFindingsAsync(connection, query, cancellationToken), ListenersContext, cancellationToken);
    }

    #endregion // IListenerHistoryReader

    #region IAgentTimelineReader

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentGap>> GapsAsync(GapQuery query, CancellationToken cancellationToken)
    {
        AgentTimelineQueries.Validate(query);

        var parameters = new Dictionary<string, object>
                         {
                             ["$agent"] = query.AgentId,
                             ["$after"] = query.AfterId,
                             ["$limit"] = (long)query.Limit
                         };

        if (query.State.Length > 0)
        {
            parameters["$state"] = query.State;
        }

        return QueryAsync(query.State.Length > 0 ? AgentTimelineQueries.ReadGapsInState : AgentTimelineQueries.ReadGaps,
                          parameters,
                          reader => AgentTimelineQueries.ReadGap(query.AgentId, reader),
                          TimelineContext,
                          cancellationToken);
    }

    /// <inheritdoc />
    public async Task<AgentClock?> ClockAsync(string agentId, CancellationToken cancellationToken)
    {
        AgentTimelineQueries.ValidateAgentId(agentId);

        var rows = await QueryAsync(AgentTimelineQueries.ReadClock,
                                    new Dictionary<string, object>
                                    {
                                        ["$agent"] = agentId
                                    },
                                    reader => new AgentClock
                                              {
                                                  AgentId = agentId,
                                                  OffsetNs = reader.IsDBNull(0) ? null : reader.GetInt64(0),
                                                  MeasuredAt = reader.IsDBNull(1) ? null : StorageTime.FromNanoseconds(reader.GetInt64(1))
                                              },
                                    TimelineContext,
                                    cancellationToken).ConfigureAwait(false);

        return rows.Count > 0 ? rows[0] : null;
    }

    #endregion // IAgentTimelineReader

    #region IImportTracker

    /// <inheritdoc />
    public async Task<ImportFile> BeginImportAsync(ImportFileStart start, CancellationToken cancellationToken)
    {
        ImportRepository.Validate(start);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            return await ImportRepository.BeginAsync(_writer, start, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"store: beginning import: {exception.Message}", exception);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ImportBase>> FindImportBasesAsync(byte[] headSha256, string sourceType, CancellationToken cancellationToken)
    {
        ImportRepository.ValidateLookup(headSha256, sourceType);

        try
        {
            var lease = await LeaseReaderAsync(cancellationToken).ConfigureAwait(false);
            await using var leaseDisposal = lease.ConfigureAwait(false);

            return await ImportRepository.FindBasesAsync(lease.Connection, headSha256, sourceType, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw ReaderQuery.Translate(exception, "store: finding import bases", cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task AddLineHashesAsync(ImportLineHashes hashes, CancellationToken cancellationToken)
    {
        ImportRepository.ValidateLineHashes(hashes);

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await ImportRepository.AddLineHashesAsync(_writer, hashes, cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"store: adding line hashes: {exception.Message}", exception);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    #endregion // IImportTracker

    #region IRetentionStore

    /// <inheritdoc/>
    public Task<RollupStepResult> FoldRollupsAsync(RetentionPolicy policy, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);

        return RunRetentionAsync(RollupContext, true, (session, token) => Combine(RollupFolder.Fold(session, policy, now, token), ProgramRollupFolder.Fold(session, policy, now, token), ConnectionRollupFolder.Fold(session, policy, now, token)), cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<KillScanProgress> KillScanProgressAsync(CancellationToken cancellationToken)
    {
        var key = new Dictionary<string, object>
                  {
                      ["$key"] = RetentionQueries.KillScanKey
                  };
        var scanned = await QueryAsync(RetentionQueries.ReadMeta, key, reader => reader.GetString(0), RetentionContext, cancellationToken).ConfigureAwait(false);
        var highest = await QueryAsync(RetentionQueries.HighestId, [], reader => reader.GetInt64(0), RetentionContext, cancellationToken).ConfigureAwait(false);
        var scannedId = 0L;

        if (scanned.Count > 0)
        {
            _ = long.TryParse(scanned[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out scannedId);
        }

        return new KillScanProgress
               {
                   ScannedId = scannedId,
                   HighestId = highest.Count > 0 ? highest[0] : 0
               };
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<StoredRecord>> ScanRecordsAsync(KillScanQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        RecordQueries.Require(query.AboveId >= 0, "after id must not be negative");
        RecordQueries.Require(query.Limit >= 1 && query.Limit <= StorageLimits.MaxQueryLimit, $"limit must be between 1 and {StorageLimits.MaxQueryLimit}");

        var parameters = new Dictionary<string, object>
                         {
                             ["$after"] = query.AboveId,
                             ["$limit"] = (long)query.Limit
                         };

        return QueryAsync(RetentionQueries.ScanKernelEvents, parameters, RecordQueries.Read, RecordsContext, cancellationToken);
    }

    /// <inheritdoc/>
    public Task SaveKillScanAsync(IReadOnlyList<RetentionHold> holds, KillScanProgress progress, CancellationToken cancellationToken)
    {
        RetentionHolds.Validate(holds, progress);

        return RunRetentionAsync(RetentionContext,
                                 false,
                                 (session, token) =>
                                 {
                                     RetentionHolds.Save(session, holds, progress, token);

                                     return true;
                                 },
                                 cancellationToken);
    }

    /// <inheritdoc/>
    public Task<RemovalStepResult> RemoveExpiredAsync(RetentionPolicy policy, DateTimeOffset now, RemovalCursor? cursor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);

        return RunRetentionAsync(RemovalContext, true, (session, token) => RetentionRemover.Step(session, policy, now, cursor, token), cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<RetentionHold>> HoldsAsync(DateTimeOffset rangeStart, DateTimeOffset rangeEnd, CancellationToken cancellationToken)
    {
        RecordQueries.Require(StorageTime.InStorableRange(rangeStart) && StorageTime.InStorableRange(rangeEnd), "range must be within the storable range");
        RecordQueries.Require(rangeStart <= rangeEnd, "range start must not be after its end");

        var parameters = new Dictionary<string, object>
                         {
                             ["$start"] = StorageTime.ToNanoseconds(rangeStart),
                             ["$end"] = StorageTime.ToNanoseconds(rangeEnd)
                         };

        return QueryAsync(RetentionQueries.ReadHolds,
                          parameters,
                          reader => new RetentionHold
                                    {
                                        Start = StorageTime.FromNanoseconds(reader.GetInt64(0)),
                                        End = StorageTime.FromNanoseconds(reader.GetInt64(1))
                                    },
                          RetentionContext,
                          cancellationToken);
    }

    #endregion // IRetentionStore

    #region IMaintenanceStore

    /// <inheritdoc/>
    public long GetDatabaseBytes()
    {
        var wal = new FileInfo($"{_path}-wal");

        return new FileInfo(_path).Length + (wal.Exists ? wal.Length : 0);
    }

    /// <inheritdoc/>
    public async Task<BackupCopyOutcome> CopyToAsync(FileStream target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);

        var staging = StagingPath();

        // The statements of Microsoft.Data.Sqlite run on the calling thread; the copy of a large database must not hold the caller.
        await Task.Yield();

        try
        {
            var source = new SqliteConnection(ConnectionString(_path));

            await using var sourceDisposal = source.ConfigureAwait(false);

            await source.OpenAsync(cancellationToken).ConfigureAwait(false);

            var outcome = await WriteStagingAsync(source, staging, CopyStepTaken, cancellationToken).ConfigureAwait(false);

            if (outcome == BackupCopyOutcome.Passed)
            {
                await CopyStagingAsync(staging, target, cancellationToken).ConfigureAwait(false);
            }

            return outcome;
        }
        catch (SqliteException exception)
        {
            throw ReaderQuery.Translate(exception, BackupContext, cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task<VacuumState> VacuumStateAsync(CancellationToken cancellationToken)
    {
        var rows = await QueryAsync("SELECT (SELECT auto_vacuum FROM pragma_auto_vacuum), (SELECT page_size FROM pragma_page_size), (SELECT freelist_count FROM pragma_freelist_count)",
                                    [],
                                    reader => new VacuumState
                                              {
                                                  Incremental = reader.GetInt64(0) == IncrementalVacuumMode,
                                                  PageSize = reader.GetInt64(1),
                                                  FreePages = reader.GetInt64(2)
                                              },
                                    VacuumContext,
                                    cancellationToken).ConfigureAwait(false);

        return rows[0];
    }

    /// <inheritdoc/>
    public async Task<long> VacuumStepAsync(int pages, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(pages, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(pages, StorageLimits.MaxVacuumStepPages);

        try
        {
            return await RunWriteAsync(async (transaction, token) =>
                                       {
                                           var before = await ScalarAsync(transaction, FreelistCount, token).ConfigureAwait(false);

                                           await ExecuteAsync(transaction, $"PRAGMA incremental_vacuum({pages.ToString(CultureInfo.InvariantCulture)})", token).ConfigureAwait(false);

                                           return before - await ScalarAsync(transaction, FreelistCount, token).ConfigureAwait(false);
                                       },
                                       cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"{VacuumContext}: {exception.Message}", exception);
        }
    }

    /// <inheritdoc/>
    public async Task<bool> CheckpointAsync(CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await SetBusyTimeoutAsync(false, cancellationToken).ConfigureAwait(false);

            try
            {
                using var command = _writer.CreateCommand();

                command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";

                return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) == 0;
            }
            finally
            {
                await SetBusyTimeoutAsync(true, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (SqliteException exception)
        {
            throw new StoreException($"{CheckpointContext}: {exception.Message}", exception);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <inheritdoc/>
    public void RemoveStaleStaging()
    {
        try
        {
            DatabaseCopy.RemoveStaging(StagingPath());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new StoreException($"{BackupContext}: {exception.Message}", exception);
        }
    }

    #endregion // IMaintenanceStore

    #region IRollupReader

    /// <inheritdoc/>
    public Task<IReadOnlyList<RollupBucket>> RollupsAsync(RollupQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        RecordQueries.ValidateWindow(query.From, query.To, query.Limit);
        RecordQueries.Require(Enum.IsDefined(query.Tier), "unknown tier");
        RecordQueries.Require(query.Source.Length > 0 && query.Name.Length > 0, "source and name are required");

        var tier = query.Tier;
        var parameters = new Dictionary<string, object>
                         {
                             ["$source"] = query.Source,
                             ["$name"] = query.Name,
                             ["$from"] = StorageTime.ToNanoseconds(query.From),
                             ["$to"] = StorageTime.ToNanoseconds(query.To),
                             ["$limit"] = (long)query.Limit
                         };

        return QueryAsync(tier == RollupTier.FiveMinutes ? RetentionQueries.ReadFiveMinutes : RetentionQueries.ReadHourly,
                          parameters,
                          reader =>
                          {
                              var count = reader.GetInt64(7);

                              return new RollupBucket
                                     {
                                         Tier = tier,
                                         Source = reader.GetString(0),
                                         Name = reader.GetString(1),
                                         Labels = reader.GetString(2),
                                         Start = StorageTime.FromNanoseconds(reader.GetInt64(3)),
                                         Minimum = reader.GetDouble(4),
                                         Average = reader.GetDouble(6) / count,
                                         Maximum = reader.GetDouble(5),
                                         Last = reader.GetDouble(8),
                                         LastAt = StorageTime.FromNanoseconds(reader.GetInt64(9)),
                                         Count = count
                                     };
                          },
                          RetentionContext,
                          cancellationToken);
    }

    #endregion // IRollupReader

    #region IProgramRollupReader

    /// <inheritdoc/>
    public Task<ProgramRollupResult> ProgramRollupsAsync(ProgramRollupQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ProgramRollupQueries.Validate(query);

        return ReadAsync(connection => ProgramRollupQueries.ReadAsync(connection, query, cancellationToken), ProgramRollupQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ProgramSourceList> ProgramSourcesAsync(ProgramSourceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        ProgramRollupQueries.ValidateSources(query);

        return ReadAsync(connection => ProgramRollupQueries.ReadSourcesAsync(connection, query, cancellationToken), ProgramRollupQueries.Context, cancellationToken);
    }

    #endregion // IProgramRollupReader

    #region IConnectionRollupReader

    /// <inheritdoc/>
    public Task<ConnectionRollupResult> ConnectionRollupsAsync(ConnectionRollupQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return ReadAsync(connection => ConnectionRollupQueries.ReadAsync(connection, query, cancellationToken), ConnectionRollupQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ConnectionAddressResult> ConnectionAddressesAsync(ConnectionRollupQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return ReadAsync(connection => ConnectionRollupQueries.ReadAddressesAsync(connection, query, cancellationToken), ConnectionRollupQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ProgramSourceList> ConnectionSourcesAsync(ProgramSourceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        return ReadAsync(connection => ConnectionRollupQueries.ReadSourcesAsync(connection, query, cancellationToken), ConnectionRollupQueries.Context, cancellationToken);
    }

    #endregion // IConnectionRollupReader

    #region ITimeSeriesReader

    /// <inheritdoc/>
    public Task<LinePage> RawValuesAsync(RawValueQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateRaw(query);

        return ReadAsync(connection => TimeSeriesQueries.ReadRawAsync(connection, query, cancellationToken), TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<LinePage> RollupStepsAsync(RollupStepQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateSteps(query);

        return ReadAsync(connection => TimeSeriesQueries.ReadStepsAsync(connection, query, cancellationToken), TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<AgentGap>> GapsInRangeAsync(TimeRangeQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateWindow(query, TimeSeriesQueries.MaxEventLimit, "gap rows");

        return QueryAsync(TimeSeriesQueries.GapsInRange, TimeSeriesQueries.WindowParameters(query), TimeSeriesQueries.ReadGap, TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<DateTimeOffset?> EarliestUnfoldedAsync(CancellationToken cancellationToken)
    {
        var rows = await QueryAsync(TimeSeriesQueries.EarliestUnfolded, [], TimeSeriesQueries.ReadEarliest, TimeSeriesQueries.Context, cancellationToken).ConfigureAwait(false);

        return rows.Count > 0 ? rows[0] : null;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<ServiceStateRow>> ServiceChangesAsync(TimeRangeQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateWindow(query, TimeSeriesQueries.MaxServiceLimit, "service changes");

        return ReadAsync(connection => TimeSeriesQueries.ReadServiceChangesAsync(connection, query, cancellationToken), TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<ServiceStateRow>> PreviousServiceStatesAsync(IReadOnlyList<string> units, DateTimeOffset before, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateUnits(units, before);

        if (units.Count == 0)
        {
            return Task.FromResult<IReadOnlyList<ServiceStateRow>>([]);
        }

        return QueryAsync(TimeSeriesQueries.PreviousServiceStates, TimeSeriesQueries.UnitParameters(units, before), reader => TimeSeriesQueries.ReadServiceState(reader, null), TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<BootTime>> BootTimesAsync(TimeRangeQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateBoots(query);

        return QueryAsync(TimeSeriesQueries.BootTimes, TimeSeriesQueries.BootParameters(query), TimeSeriesQueries.ReadBoot, TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<GapRecordRow>> GapRecordsAsync(TimeRangeQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateRange(query, TimeSeriesQueries.MaxEventLimit);

        return QueryAsync(TimeSeriesQueries.GapRecords, TimeSeriesQueries.RangeParameters(query), TimeSeriesQueries.ReadGapRecord, TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<KernelEventRow>> KernelEventsAsync(TimeRangeQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateRange(query, TimeSeriesQueries.MaxEventLimit);

        return QueryAsync(TimeSeriesQueries.KernelEvents, TimeSeriesQueries.RangeParameters(query), TimeSeriesQueries.ReadKernelEvent, TimeSeriesQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<BackupRunRow>> BackupRunsAsync(TimeRangeQuery query, CancellationToken cancellationToken)
    {
        TimeSeriesQueries.ValidateRange(query, TimeSeriesQueries.MaxEventLimit);

        return QueryAsync(TimeSeriesQueries.BackupRuns, TimeSeriesQueries.RangeParameters(query), TimeSeriesQueries.ReadBackupRun, TimeSeriesQueries.Context, cancellationToken);
    }

    #endregion // ITimeSeriesReader

    #region IOverviewReader

    /// <inheritdoc/>
    public Task<AgentFreshness> FreshnessAsync(int liveScanLimit, DateTimeOffset until, CancellationToken cancellationToken)
    {
        OverviewQueries.ValidateFreshness(liveScanLimit);

        return ReadAsync(connection => OverviewQueries.ReadFreshnessAsync(connection, liveScanLimit, until, cancellationToken), OverviewQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<LatestSeries>> LatestValuesAsync(LatestValueQuery query, CancellationToken cancellationToken)
    {
        OverviewQueries.ValidateValues(query);

        return ReadAsync(connection => OverviewQueries.ReadValuesAsync(connection, query, cancellationToken), OverviewQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<MariaDbLatest?> LatestMariaDbStatusAsync(DateTimeOffset until, CancellationToken cancellationToken)
    {
        return ReadAsync(connection => OverviewQueries.ReadMariaDbAsync(connection, until, cancellationToken), OverviewQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ServiceStatePage> LatestServiceStatesAsync(LatestServiceQuery query, CancellationToken cancellationToken)
    {
        OverviewQueries.ValidateServices(query);

        return ReadAsync(connection => OverviewQueries.ReadServicesAsync(connection, query, cancellationToken), OverviewQueries.Context, cancellationToken);
    }

    #endregion // IOverviewReader

    #region IHistoryReader

    /// <inheritdoc/>
    public Task<StoredMetricList> StoredMetricsAsync(int limit, CancellationToken cancellationToken)
    {
        HistoryQueries.ValidateLimit(limit);

        return ReadAsync(connection => HistoryQueries.ReadMetricsAsync(connection, limit, cancellationToken), HistoryQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<SnapshotStamp?> SnapshotStampAsync(SnapshotQuery query, CancellationToken cancellationToken)
    {
        HistoryQueries.ValidateStamp(query);

        return ReadAsync(connection => HistoryQueries.ReadStampAsync(connection, query, cancellationToken), HistoryQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<SnapshotStamp?> LatestSnapshotStampAsync(LatestSnapshotQuery query, CancellationToken cancellationToken)
    {
        HistoryQueries.ValidateLatest(query);

        return ReadAsync(connection => HistoryQueries.ReadLatestStampAsync(connection, query, cancellationToken), HistoryQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<StoredRecord?> SnapshotAsync(SnapshotStamp stamp, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        HistoryQueries.ValidateKind(stamp.Kind);

        return ReadAsync(connection => HistoryQueries.ReadSnapshotAsync(connection, stamp, cancellationToken), HistoryQueries.Context, cancellationToken);
    }

    #endregion // IHistoryReader

    #region IServiceHistoryReader

    /// <inheritdoc/>
    public Task<ServiceAvailabilityResult> ServiceAvailabilityAsync(ServiceAvailabilityQuery query, CancellationToken cancellationToken)
    {
        ServiceHistoryQueries.Validate(query);

        return ReadAsync(connection => ServiceHistoryQueries.ReadAsync(connection, query, cancellationToken), ServiceHistoryQueries.Context, cancellationToken);
    }

    #endregion // IServiceHistoryReader

    #region IMariaDbHistoryReader

    /// <inheritdoc/>
    public Task<MariaDbStatusResult> MariaDbStatusAsync(MariaDbStatusQuery query, CancellationToken cancellationToken)
    {
        MariaDbHistoryQueries.ValidateStatus(query);

        return ReadAsync(connection => MariaDbHistoryQueries.ReadStatusAsync(connection, query, cancellationToken), MariaDbHistoryQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<ThreadSnapshotStamp>> ThreadSnapshotsAsync(ThreadSnapshotQuery query, CancellationToken cancellationToken)
    {
        MariaDbHistoryQueries.ValidateSnapshots(query);

        return ReadAsync(connection => MariaDbHistoryQueries.ReadStampsAsync(connection, query, cancellationToken), MariaDbHistoryQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ThreadSnapshotStamp?> ClosestThreadSnapshotAsync(DateTimeOffset at, TimeSpan window, CancellationToken cancellationToken)
    {
        MariaDbHistoryQueries.ValidateClosest(at, window);

        return ReadAsync(connection => MariaDbHistoryQueries.ReadClosestAsync(connection, at, window, cancellationToken), MariaDbHistoryQueries.Context, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<ThreadSnapshot?> ThreadSnapshotAsync(long recordId, CancellationToken cancellationToken)
    {
        return ReadAsync(connection => MariaDbHistoryQueries.ReadSnapshotAsync(connection, recordId, cancellationToken), MariaDbHistoryQueries.Context, cancellationToken);
    }

    #endregion // IMariaDbHistoryReader

    #region IAsyncDisposable

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _writer.DisposeAsync().ConfigureAwait(false);
        _writeLock.Dispose();
        _readers.Dispose();
    }

    #endregion // IAsyncDisposable
}