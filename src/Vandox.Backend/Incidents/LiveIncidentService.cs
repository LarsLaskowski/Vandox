using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Vandox.Backend.Hosting;
using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// The hosted service that runs the live incident pass at start and every 30 seconds.
/// </summary>
public sealed class LiveIncidentService : BackgroundService
{
    #region Fields

    /// <summary>
    /// The time between two passes.
    /// </summary>
    internal static readonly TimeSpan Tick = TimeSpan.FromSeconds(30);

    private readonly LiveIncidentPass _pass;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private bool _more;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveIncidentService"/> class.
    /// </summary>
    /// <param name="pass">The pass</param>
    /// <param name="clock">The clock of the timer</param>
    /// <param name="logger">The logger</param>
    public LiveIncidentService(LiveIncidentPass pass, TimeProvider clock, ILogger logger)
    {
        _pass = pass;
        _clock = clock;
        _logger = logger;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Runs one pass and logs its outcome; a failure is logged and does not escape.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the pass and its log line are done</returns>
    /// <exception cref="OperationCanceledException">The service is stopping</exception>
    internal async Task RunPassAsync(CancellationToken cancellationToken)
    {
        _more = false;

        try
        {
            var result = await _pass.RunAsync(cancellationToken).ConfigureAwait(false);

            _more = result.More;

            if (result.Groups > 0)
            {
                _logger.LiveIncidentsPass(result.Records, result.Incidents.Created, result.Incidents.Updated, result.Incidents.Unchanged, result.Incidents.Skipped);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (StoreException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 5 })
        {
            _logger.LiveIncidentsBusy();
        }
        catch (StoreException exception)
        {
            _logger.LiveIncidentsFailed(exception.Message);
        }
#pragma warning disable CA1031 // no failure of a pass may reach the host
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _logger.LiveIncidentsFailed(exception.GetType().Name);
        }
    }

    #endregion // Methods

    #region BackgroundService

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        using var timer = new PeriodicTimer(Tick, _clock);

        try
        {
            do
            {
                do
                {
                    await RunPassAsync(stoppingToken).ConfigureAwait(false);
                }
                while (_more);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    #endregion // BackgroundService
}