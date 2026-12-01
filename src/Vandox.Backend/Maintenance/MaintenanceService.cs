using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

using Vandox.Backend.Hosting;

namespace Vandox.Backend.Maintenance;

/// <summary>
/// The background job that writes the backups and returns free pages to the file system.
/// </summary>
public sealed class MaintenanceService : BackgroundService
{
    #region Constants

    private static readonly TimeSpan _tick = TimeSpan.FromMinutes(5);

    #endregion // Constants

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

    #region Methods

    /// <summary>
    /// Runs the backup runner, when backups are on, and then the vacuum runner.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when both have run</returns>
    private async Task RunPassAsync(CancellationToken cancellationToken)
    {
        if (_backups is not null)
        {
            await _backups.RunIfDueAsync(cancellationToken).ConfigureAwait(false);
        }

        if (cancellationToken.IsCancellationRequested == false)
        {
            await _vacuum.RunAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    #endregion // Methods

    #region BackgroundService

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();

        if (_settings is null)
        {
            _logger.BackupsOff();
        }

        using var timer = new PeriodicTimer(_tick, _clock);

        try
        {
            await _vacuum.CheckModeAsync(stoppingToken).ConfigureAwait(false);

            do
            {
                await RunPassAsync(stoppingToken).ConfigureAwait(false);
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