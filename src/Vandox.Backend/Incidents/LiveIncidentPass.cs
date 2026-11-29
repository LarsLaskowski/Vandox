using Microsoft.Extensions.Logging;

using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// One pass that builds the incidents the agent's newest records touch.
/// </summary>
#pragma warning disable S4487, S2325, RH2003 // Skeleton: removed with the implementation
public sealed class LiveIncidentPass
{
    #region Constants

    /// <summary>
    /// The most touches one pass reads.
    /// </summary>
    public const int MaxRecordsPerPass = 10000;

    #endregion // Constants

    #region Fields

    private readonly ILiveIncidentStore _store;
    private readonly Func<DateTimeOffset, IncidentReconstructor> _reconstructor;
    private readonly TimeSpan _before;
    private readonly TimeSpan _after;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveIncidentPass"/> class.
    /// </summary>
    /// <param name="store">The store of the cursor, the touches and the incident windows</param>
    /// <param name="reconstructor">Creates the reconstructor of a pass from the time of the pass</param>
    /// <param name="before">The window before a kill</param>
    /// <param name="after">The window after a kill</param>
    /// <param name="clock">The clock</param>
    /// <param name="logger">The logger</param>
    public LiveIncidentPass(ILiveIncidentStore store, Func<DateTimeOffset, IncidentReconstructor> reconstructor, TimeSpan before, TimeSpan after, TimeProvider clock, ILogger logger)
    {
        _store = store;
        _reconstructor = reconstructor;
        _before = before;
        _after = after;
        _clock = clock;
        _logger = logger;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Runs one pass.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that returns the outcome</returns>
    /// <exception cref="NotImplementedException">Always, in the skeleton</exception>
    public Task<LivePassResult> RunAsync(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    #endregion // Methods
}
#pragma warning restore S4487, S2325, RH2003 // Skeleton: removed with the implementation