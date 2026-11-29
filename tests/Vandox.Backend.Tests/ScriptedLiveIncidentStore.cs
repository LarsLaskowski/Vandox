using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// A <see cref="ILiveIncidentStore"/> that holds a number of touches of no kill, keeps the cursor in memory, counts its calls and can fail or wait on the first read of a pass.
/// </summary>
internal sealed class ScriptedLiveIncidentStore : ILiveIncidentStore
{
    #region Fields

    private readonly Lock _lock = new();

    private readonly long _touches;

    private List<TaskCompletionSource> _pulse = [];

    private int _inFlight;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="ScriptedLiveIncidentStore"/> class.
    /// </summary>
    /// <param name="touches">The number of touches, with the IDs 1 up to this number</param>
    internal ScriptedLiveIncidentStore(long touches)
    {
        _touches = touches;
    }

    #endregion // Constructors

    #region Properties

    /// <summary>
    /// Gets or sets the cursor; 0 from the start, so the first pass is no start pass.
    /// </summary>
    internal long? AfterId { get; set; } = 0;

    /// <summary>
    /// Gets or sets the exception that the next read of the progress throws; it is cleared by throwing it.
    /// </summary>
    internal Exception? Failure { get; set; }

    /// <summary>
    /// Gets or sets the source that the read of the progress waits for, or <c>null</c> for none.
    /// </summary>
    internal TaskCompletionSource? Gate { get; set; }

    /// <summary>
    /// Gets the number of reads of the progress, one for each pass.
    /// </summary>
    internal int ProgressCalls { get; private set; }

    /// <summary>
    /// Gets the number of cursor saves.
    /// </summary>
    internal int SaveCalls { get; private set; }

    /// <summary>
    /// Gets the highest number of passes that were inside the store at once.
    /// </summary>
    internal int MaxInFlight { get; private set; }

    /// <summary>
    /// Gets the queries of the touch reads.
    /// </summary>
    internal List<IncidentTouchQuery> Queries { get; } = [];

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Waits until a condition on the state of the store holds.
    /// </summary>
    /// <param name="condition">The condition</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the condition holds</returns>
    internal async Task WaitForAsync(Func<ScriptedLiveIncidentStore, bool> condition, CancellationToken cancellationToken)
    {
        while (true)
        {
            Task pulse;

            lock (_lock)
            {
                if (condition(this))
                {
                    return;
                }

                var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                _pulse.Add(source);
                pulse = source.Task;
            }

            await pulse.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Wakes the waiters.
    /// </summary>
    private void Pulse()
    {
        List<TaskCompletionSource> waiting;

        lock (_lock)
        {
            waiting = _pulse;
            _pulse = [];
        }

        waiting.ForEach(source => source.TrySetResult());
    }

    #endregion // Methods

    #region ILiveIncidentStore

    /// <inheritdoc />
    public async Task<LiveIncidentProgress> LiveIncidentProgressAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            ProgressCalls++;
            _inFlight++;
            MaxInFlight = Math.Max(MaxInFlight, _inFlight);
        }

        Pulse();

        try
        {
            if (Gate is not null)
            {
                await Gate.Task.WaitAsync(cancellationToken);
            }

            if (Failure is { } failure)
            {
                Failure = null;

                throw failure;
            }

            return new LiveIncidentProgress
                   {
                       AfterId = AfterId,
                       HighestId = _touches
                   };
        }
        finally
        {
            lock (_lock)
            {
                _inFlight--;
            }

            Pulse();
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<IncidentTouch>> IncidentTouchesAsync(IncidentTouchQuery query, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            Queries.Add(query);
        }

        var first = query.AboveId + 1;
        var last = Math.Min(query.AtMostId, Math.Min(_touches, query.AboveId + query.Limit));
        var touches = new List<IncidentTouch>();
        var origin = new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero);

        for (var id = first; id <= last; id++)
        {
            touches.Add(new IncidentTouch
                        {
                            Id = id,
                            Start = origin.AddSeconds(id),
                            End = origin.AddSeconds(id).AddTicks(1)
                        });
        }

        return Task.FromResult<IReadOnlyList<IncidentTouch>>(touches);
    }

    /// <inheritdoc />
    public Task SaveLiveIncidentProgressAsync(long afterId, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            AfterId = afterId;
            SaveCalls++;
        }

        Pulse();

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<IncidentWindow>> IncidentWindowsAsync(IncidentQuery query, CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<IncidentWindow>>([]);
    }

    #endregion // ILiveIncidentStore
}