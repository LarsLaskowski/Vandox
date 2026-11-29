using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Vandox.Backend.Incidents;

/// <summary>
/// The hosted service that runs the live incident pass at start and every 30 seconds.
/// </summary>
#pragma warning disable S4487, S2325, RH2003 // Skeleton: removed with the implementation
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
    /// <exception cref="NotImplementedException">Always, in the skeleton</exception>
    internal Task RunPassAsync(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    #endregion // Methods

    #region BackgroundService

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.CompletedTask;
    }

    #endregion // BackgroundService
}
#pragma warning restore S4487, S2325, RH2003 // Skeleton: removed with the implementation