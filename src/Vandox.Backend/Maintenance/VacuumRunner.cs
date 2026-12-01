using Microsoft.Extensions.Logging;

using Vandox.Storage;

namespace Vandox.Backend.Maintenance;

#pragma warning disable S4487, S2325, RH2003 // Skeleton: removed with the implementation
/// <summary>
/// Returns the free pages of the database to the file system in bounded steps.
/// </summary>
public sealed class VacuumRunner
{
    #region Fields

    private readonly IMaintenanceStore _store;
    private readonly ILogger _logger;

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
    internal Task<bool> CheckModeAsync(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Runs one vacuum pass.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the pass has ended</returns>
    internal Task RunAsync(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    #endregion // Methods
}
#pragma warning restore S4487, S2325, RH2003 // Skeleton: removed with the implementation