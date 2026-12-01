using System.Text;

using Microsoft.Data.Sqlite;

using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// A maintenance store that plays scripted copies, vacuum steps and checkpoints, keeps a count of free pages that its default steps release, records
/// every call in order and signals waiters when a call arrives.
/// </summary>
internal sealed class ScriptedMaintenanceStore : IMaintenanceStore
{
    #region Constants

    /// <summary>
    /// The name of a read of the database size in <see cref="Calls"/>.
    /// </summary>
    internal const string Bytes = "bytes";

    /// <summary>
    /// The name of a copy in <see cref="Calls"/>.
    /// </summary>
    internal const string Copy = "copy";

    /// <summary>
    /// The name of a read of the vacuum state in <see cref="Calls"/>.
    /// </summary>
    internal const string State = "state";

    /// <summary>
    /// The name of a vacuum step in <see cref="Calls"/>.
    /// </summary>
    internal const string Step = "step";

    /// <summary>
    /// The name of a checkpoint in <see cref="Calls"/>.
    /// </summary>
    internal const string Checkpoint = "checkpoint";

    /// <summary>
    /// The name of a removal of a stale staging file in <see cref="Calls"/>.
    /// </summary>
    internal const string RemoveStaging = "remove-staging";

    /// <summary>
    /// The SQLite result code of a busy database.
    /// </summary>
    internal const int SqliteBusy = 5;

    /// <summary>
    /// The SQLite result code of a disk I/O error.
    /// </summary>
    internal const int SqliteIoError = 10;

    /// <summary>
    /// The SQLite result code of a full volume.
    /// </summary>
    internal const int SqliteFull = 13;

    #endregion // Constants

    #region Fields

    private readonly Lock _lock = new();

    private readonly Queue<Func<FileStream, CancellationToken, Task<BackupCopyOutcome>>> _copies = new();

    private readonly Queue<Func<int, Task<long>>> _steps = new();

    private readonly Queue<Func<Task<bool>>> _checkpoints = new();

    private readonly List<string> _calls = [];

    private readonly List<int> _stepPages = [];

    private readonly List<(string Call, int Count, TaskCompletionSource Source)> _waiters = [];

    #endregion // Fields

    #region Properties

    /// <summary>
    /// Gets the bytes a default copy writes into the target.
    /// </summary>
    internal static byte[] CopyContent { get; } = Encoding.ASCII.GetBytes("checked copy");

    /// <summary>
    /// Gets or sets the size of the database that <see cref="GetDatabaseBytes"/> returns.
    /// </summary>
    internal long DatabaseBytes { get; set; } = 1000;

    /// <summary>
    /// Gets or sets a value indicating whether the database is in incremental vacuum mode.
    /// </summary>
    internal bool Incremental { get; set; } = true;

    /// <summary>
    /// Gets or sets the page size of the database.
    /// </summary>
    internal long PageSize { get; set; } = 4096;

    /// <summary>
    /// Gets or sets the number of free pages; a default step releases from it.
    /// </summary>
    internal long FreePages { get; set; }

    /// <summary>
    /// Gets or sets the exception the next removals of a stale staging file throw, or <c>null</c>.
    /// </summary>
    internal Exception? RemoveStagingFailure { get; set; }

    /// <summary>
    /// Gets or sets the exception the next reads of the vacuum state throw, or <c>null</c>.
    /// </summary>
    internal Exception? StateFailure { get; set; }

    /// <summary>
    /// Gets the calls in the order they arrived.
    /// </summary>
    internal IReadOnlyList<string> Calls
    {
        get
        {
            lock (_lock)
            {
                return [.. _calls];
            }
        }
    }

    /// <summary>
    /// Gets the pages asked of every vacuum step, in order.
    /// </summary>
    internal IReadOnlyList<int> StepPages
    {
        get
        {
            lock (_lock)
            {
                return [.. _stepPages];
            }
        }
    }

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Creates the exception the store throws for a busy database.
    /// </summary>
    /// <param name="context">The operation text of the store</param>
    /// <returns>The exception</returns>
    internal static StoreException Busy(string context)
    {
        return new StoreException($"{context}: database is locked", new SqliteException("database is locked", SqliteBusy));
    }

    /// <summary>
    /// Creates the exception the store throws for a failed operation.
    /// </summary>
    /// <param name="context">The operation text of the store</param>
    /// <returns>The exception</returns>
    internal static StoreException Failed(string context)
    {
        return new StoreException($"{context}: disk I/O error", new SqliteException("disk I/O error", SqliteIoError));
    }

    /// <summary>
    /// Creates the exception the store throws when the volume is full.
    /// </summary>
    /// <param name="context">The operation text of the store</param>
    /// <returns>The exception</returns>
    internal static StoreException Full(string context)
    {
        return new StoreException($"{context}: database or disk is full", new SqliteException("database or disk is full", SqliteFull));
    }

    /// <summary>
    /// Writes the default copy content into a target.
    /// </summary>
    /// <param name="target">The target</param>
    /// <param name="cancellationToken">Cancels the write</param>
    /// <returns>A task that completes when the bytes are written</returns>
    internal static async Task WriteContentAsync(FileStream target, CancellationToken cancellationToken)
    {
        await target.WriteAsync(CopyContent.AsMemory(), cancellationToken);
    }

    /// <summary>
    /// Adds a copy that runs a function on the target.
    /// </summary>
    /// <param name="copy">The copy</param>
    internal void AddCopy(Func<FileStream, CancellationToken, Task<BackupCopyOutcome>> copy)
    {
        lock (_lock)
        {
            _copies.Enqueue(copy);
        }
    }

    /// <summary>
    /// Adds a copy that writes the default content and then throws.
    /// </summary>
    /// <param name="exception">The exception</param>
    internal void AddCopy(Exception exception)
    {
        AddCopy(async (target, cancellationToken) =>
                {
                    await WriteContentAsync(target, cancellationToken);

                    throw exception;
                });
    }

    /// <summary>
    /// Adds a copy that writes the default content and returns an outcome.
    /// </summary>
    /// <param name="outcome">The outcome</param>
    internal void AddCopy(BackupCopyOutcome outcome)
    {
        AddCopy(async (target, cancellationToken) =>
                {
                    await WriteContentAsync(target, cancellationToken);

                    return outcome;
                });
    }

    /// <summary>
    /// Adds a vacuum step that throws.
    /// </summary>
    /// <param name="exception">The exception</param>
    internal void AddStep(Exception exception)
    {
        lock (_lock)
        {
            _steps.Enqueue(_ => Task.FromException<long>(exception));
        }
    }

    /// <summary>
    /// Adds a vacuum step that releases a given number of pages.
    /// </summary>
    /// <param name="released">The pages released</param>
    internal void AddStep(long released)
    {
        lock (_lock)
        {
            _steps.Enqueue(_ => Task.FromResult(released));
        }
    }

    /// <summary>
    /// Adds a checkpoint that returns a result.
    /// </summary>
    /// <param name="completed">Whether the checkpoint completed</param>
    internal void AddCheckpoint(bool completed)
    {
        lock (_lock)
        {
            _checkpoints.Enqueue(() => Task.FromResult(completed));
        }
    }

    /// <summary>
    /// Forgets the recorded calls and pages, so a test can look at the calls of one pass.
    /// </summary>
    internal void ClearCalls()
    {
        lock (_lock)
        {
            _calls.Clear();
            _stepPages.Clear();
        }
    }

    /// <summary>
    /// Waits until a call has arrived the given number of times.
    /// </summary>
    /// <param name="call">The name of the call</param>
    /// <param name="count">The number of calls</param>
    /// <param name="cancellationToken">Cancels the wait</param>
    /// <returns>A task that completes when the calls have arrived</returns>
    internal Task WaitForCallsAsync(string call, int count, CancellationToken cancellationToken)
    {
        TaskCompletionSource source;

        lock (_lock)
        {
            if (_calls.Count(candidate => candidate == call) >= count)
            {
                return Task.CompletedTask;
            }

            source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((call, count, source));
        }

        return source.Task.WaitAsync(cancellationToken);
    }

    /// <summary>
    /// Records a call and releases the waiters it satisfies; must be called under the lock.
    /// </summary>
    /// <param name="call">The name of the call</param>
    private void Record(string call)
    {
        _calls.Add(call);

        foreach (var waiter in _waiters.Where(candidate => _calls.Count(name => name == candidate.Call) >= candidate.Count).ToList())
        {
            _waiters.Remove(waiter);
            waiter.Source.TrySetResult();
        }
    }

    #endregion // Methods

    #region IMaintenanceStore

    /// <inheritdoc/>
    public long GetDatabaseBytes()
    {
        lock (_lock)
        {
            Record(Bytes);

            return DatabaseBytes;
        }
    }

    /// <inheritdoc/>
    public async Task<BackupCopyOutcome> CopyToAsync(FileStream target, CancellationToken cancellationToken)
    {
        Func<FileStream, CancellationToken, Task<BackupCopyOutcome>>? copy;

        lock (_lock)
        {
            _copies.TryDequeue(out copy);
            Record(Copy);
        }

        if (copy is not null)
        {
            return await copy(target, cancellationToken);
        }

        await WriteContentAsync(target, cancellationToken);

        return BackupCopyOutcome.Passed;
    }

    /// <inheritdoc/>
    public Task<VacuumState> VacuumStateAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Record(State);

            if (StateFailure is not null)
            {
                return Task.FromException<VacuumState>(StateFailure);
            }

            return Task.FromResult(new VacuumState
                                   {
                                       Incremental = Incremental,
                                       PageSize = PageSize,
                                       FreePages = FreePages
                                   });
        }
    }

    /// <inheritdoc/>
    public Task<long> VacuumStepAsync(int pages, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _stepPages.Add(pages);
            Record(Step);

            if (_steps.TryDequeue(out var step))
            {
                return step(pages);
            }

            var released = Math.Min(pages, FreePages);

            FreePages -= released;

            return Task.FromResult(released);
        }
    }

    /// <inheritdoc/>
    public Task<bool> CheckpointAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Record(Checkpoint);

            return _checkpoints.TryDequeue(out var checkpoint) ? checkpoint() : Task.FromResult(true);
        }
    }

    /// <inheritdoc/>
    public void RemoveStaleStaging()
    {
        lock (_lock)
        {
            Record(RemoveStaging);

            if (RemoveStagingFailure is not null)
            {
                throw RemoveStagingFailure;
            }
        }
    }

    #endregion // IMaintenanceStore
}