using Microsoft.Extensions.Logging;

using Vandox.Storage;

namespace Vandox.Backend.Maintenance;

#pragma warning disable S4487, S2325, RH2003 // Skeleton: removed with the implementation
/// <summary>
/// Writes a backup of the database when one is due.
/// </summary>
public sealed class BackupRunner
{
    #region Fields

    private readonly IMaintenanceStore _store;
    private readonly BackupSettings _settings;
    private readonly BackupStatus _status;
    private readonly BackupProbes _probes;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupRunner"/> class.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="settings">The settings</param>
    /// <param name="status">The state of the backups</param>
    /// <param name="probes">The probes of the volumes</param>
    /// <param name="clock">The clock</param>
    /// <param name="logger">The logger</param>
    public BackupRunner(IMaintenanceStore store, BackupSettings settings, BackupStatus status, BackupProbes probes, TimeProvider clock, ILogger logger)
    {
        _store = store;
        _settings = settings;
        _status = status;
        _probes = probes;
        _clock = clock;
        _logger = logger;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Writes a backup when one is due.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the check is done</returns>
    internal Task RunIfDueAsync(CancellationToken cancellationToken)
    {
        throw new NotImplementedException();
    }

    #endregion // Methods
}
#pragma warning restore S4487, S2325, RH2003 // Skeleton: removed with the implementation