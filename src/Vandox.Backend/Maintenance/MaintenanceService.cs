using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Vandox.Backend.Maintenance;

#pragma warning disable S4487, RH2003 // Skeleton: removed with the implementation
/// <summary>
/// The background job that writes the backups and returns free pages to the file system.
/// </summary>
public sealed class MaintenanceService : BackgroundService
{
    #region Fields

    private readonly BackupRunner? _backups;
    private readonly VacuumRunner _vacuum;
    private readonly BackupSettings? _settings;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="MaintenanceService"/> class.
    /// </summary>
    /// <param name="backups">The backup runner; <c>null</c> when backups are off</param>
    /// <param name="vacuum">The vacuum runner</param>
    /// <param name="settings">The backup settings; <c>null</c> when backups are off</param>
    /// <param name="clock">The clock</param>
    /// <param name="logger">The logger</param>
    public MaintenanceService(BackupRunner? backups, VacuumRunner vacuum, BackupSettings? settings, TimeProvider clock, ILogger logger)
    {
        _backups = backups;
        _vacuum = vacuum;
        _settings = settings;
        _clock = clock;
        _logger = logger;
    }

    #endregion // Constructors

    #region BackgroundService

    /// <inheritdoc/>
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        return Task.CompletedTask;
    }

    #endregion // BackgroundService
}
#pragma warning restore S4487, RH2003 // Skeleton: removed with the implementation