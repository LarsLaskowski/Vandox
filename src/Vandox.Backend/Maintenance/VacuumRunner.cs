using Microsoft.Extensions.Logging;

using Vandox.Backend.Hosting;
using Vandox.Storage;

namespace Vandox.Backend.Maintenance;

/// <summary>
/// Returns the free pages of the database to the file system in bounded steps.
/// </summary>
public sealed class VacuumRunner
{
    #region Constants

    /// <summary>
    /// The remedy named in the log line of a database that is not in incremental vacuum mode.
    /// </summary>
    internal const string CompactRemedy = "space is not returned to the volume until vandoxd compact has run with the service stopped";

    /// <summary>
    /// The free space, in bytes, from which a pass releases pages: 16 MiB.
    /// </summary>
    private const long ThresholdBytes = 16L << 20;

    /// <summary>
    /// The number of steps of one pass at most.
    /// </summary>
    private const int MaxStepsPerPass = 16;

    #endregion // Constants

    #region Fields

    private readonly IMaintenanceStore _store;
    private readonly ILogger _logger;
    private bool _checkpointPending;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="VacuumRunner"/> class.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="logger">The logger</param>
    public VacuumRunner(IMaintenanceStore store, ILogger logger)
    {
        _store = store;
        _logger = logger;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Checks the vacuum mode of the database and logs when it is not incremental.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that returns <c>true</c> when the database is in incremental mode</returns>
    internal async Task<bool> CheckModeAsync(CancellationToken cancellationToken)
    {
        try
        {
            var state = await _store.VacuumStateAsync(cancellationToken).ConfigureAwait(false);

            if (state.Incremental == false)
            {
                _logger.VacuumNotIncremental(CompactRemedy);
            }

            return state.Incremental;
        }
        catch (StoreException exception)
        {
            LogFailure(exception);

            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping.
            return false;
        }
    }

    /// <summary>
    /// Runs one vacuum pass.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the pass has ended</returns>
    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        var released = 0L;
        var pageSize = 0L;

        try
        {
            var state = await _store.VacuumStateAsync(cancellationToken).ConfigureAwait(false);

            pageSize = state.PageSize;

            if (state.Incremental == false || await CompletePendingCheckpointAsync(cancellationToken).ConfigureAwait(false) == false)
            {
                return;
            }

            var remaining = state.FreePages * state.PageSize >= ThresholdBytes ? state.FreePages : 0;

            for (var step = 0; step < MaxStepsPerPass && remaining > 0; step++)
            {
                var pages = (int)Math.Min(remaining, StorageLimits.MaxVacuumStepPages);
                var done = await _store.VacuumStepAsync(pages, cancellationToken).ConfigureAwait(false);

                released += done;
                remaining -= pages;
                _checkpointPending |= done > 0;

                if (done < pages)
                {
                    break;
                }
            }

            if (_checkpointPending)
            {
                _checkpointPending = await _store.CheckpointAsync(cancellationToken).ConfigureAwait(false) == false;
            }
        }
        catch (StoreException exception)
        {
            LogFailure(exception);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping: the steps done stay committed and the next pass checkpoints them.
        }
        finally
        {
            if (released > 0)
            {
                _logger.VacuumReleased(released * pageSize);
            }
        }
    }

    /// <summary>
    /// Retries a checkpoint that did not complete at the pass before.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that returns <c>true</c> when no checkpoint is pending any more</returns>
    private async Task<bool> CompletePendingCheckpointAsync(CancellationToken cancellationToken)
    {
        if (_checkpointPending)
        {
            _checkpointPending = await _store.CheckpointAsync(cancellationToken).ConfigureAwait(false) == false;
        }

        return _checkpointPending == false;
    }

    /// <summary>
    /// Logs a failed step: a busy database as a warning, any other error with the store's message.
    /// </summary>
    /// <param name="exception">The error</param>
    private void LogFailure(StoreException exception)
    {
        if (exception.IsBusy)
        {
            _logger.VacuumStepBusy();
        }
        else
        {
            _logger.VacuumStepFailed(exception.Message);
        }
    }

    #endregion // Methods
}