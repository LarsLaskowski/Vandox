using Microsoft.Extensions.Logging;

using Vandox.Backend.Maintenance;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="MaintenanceService"/>
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public class MaintenanceServiceTests
{
    #region Constants

    /// <summary>
    /// The event id of the line that backups are off.
    /// </summary>
    private const int BackupsOffEventId = 87;

    /// <summary>
    /// The event id of the line that backups are on.
    /// </summary>
    private const int BackupsOnEventId = 88;

    /// <summary>
    /// The start time of the clock.
    /// </summary>
    private static readonly DateTimeOffset _start = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// The time between two passes.
    /// </summary>
    private static readonly TimeSpan _fiveMinutes = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The longest wait for a signal of the service.
    /// </summary>
    private static readonly TimeSpan _guard = TimeSpan.FromSeconds(20);

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Without backup settings the service logs at start that backups are off; with them it does not, and the backup runner logs that backups are on at
    /// its first call.
    /// </summary>
    /// <param name="on">Whether backups are on</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC5")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MaintenanceServiceLogsBackupsOffAndOn(bool on)
    {
        // Arrange
        using var folder = new TempDirectory();
        var store = new ScriptedMaintenanceStore();
        var logger = new ListLogger();
        var clock = new TimerSignalingClock(_start);
        var settings = on ? Settings(folder.Path) : null;
        var backups = settings is null ? null : new BackupRunner(store, settings, new BackupStatus(true, settings.Interval), Probes(), clock, logger);
        using var service = new MaintenanceService(backups, new VacuumRunner(store, logger), settings, clock, logger);

        // Act
        await service.StartAsync(TestContext.CancellationToken);
        await WaitForAsync(service, store.WaitForCallsAsync(ScriptedMaintenanceStore.State, 2, TestContext.CancellationToken));
        await service.StopAsync(TestContext.CancellationToken);

        // Assert
        var events = logger.Entries.Select(entry => entry.EventId.Id).ToList();
        List<string> offLines = on ? [] : ["backups off"];

        Assert.AreEqual(on ? 0 : 1, events.Count(id => id == BackupsOffEventId), "the line that backups are off only when they are off");
        Assert.AreEqual(on ? 1 : 0, events.Count(id => id == BackupsOnEventId), "the line that backups are on only when they are on");
        Assert.IsTrue(logger.Entries.Where(entry => entry.EventId.Id is BackupsOffEventId or BackupsOnEventId).All(entry => entry.Level == LogLevel.Information), "both lines are information");
        Assert.AreSequenceEqual(offLines, [.. logger.Messages.Where((_, index) => logger.Entries[index].EventId.Id == BackupsOffEventId)], "the text of the line that backups are off");
    }

    /// <summary>
    /// At start the service checks the vacuum mode, then runs the backup runner and then the vacuum runner, in turn; every 5 minutes of its clock it runs
    /// both again, where a backup that is not due makes no store call.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    [TestCategory("AC6")]
    public async Task MaintenanceServiceRunsBackupThenVacuumAtStartAndEveryFiveMinutes()
    {
        // Arrange
        using var folder = new TempDirectory();
        var store = new ScriptedMaintenanceStore();
        var logger = new ListLogger();
        var clock = new TimerSignalingClock(_start);
        var settings = Settings(folder.Path);
        var backups = new BackupRunner(store, settings, new BackupStatus(true, settings.Interval), Probes(), clock, logger);
        using var service = new MaintenanceService(backups, new VacuumRunner(store, logger), settings, clock, logger);

        // Act
        await service.StartAsync(TestContext.CancellationToken);
        await WaitForAsync(service, store.WaitForCallsAsync(ScriptedMaintenanceStore.State, 2, TestContext.CancellationToken));

        var startCalls = store.Calls.ToList();

        store.ClearCalls();
        await WaitForAsync(service, clock.WaitForTimersAsync(_fiveMinutes, 1, TestContext.CancellationToken));
        clock.Advance(_fiveMinutes);
        await WaitForAsync(service, store.WaitForCallsAsync(ScriptedMaintenanceStore.State, 1, TestContext.CancellationToken));

        var tickCalls = store.Calls.ToList();

        await service.StopAsync(TestContext.CancellationToken);

        // Assert
        string[] expectedStart = [ScriptedMaintenanceStore.State, ScriptedMaintenanceStore.RemoveStaging, ScriptedMaintenanceStore.Bytes, ScriptedMaintenanceStore.Copy, ScriptedMaintenanceStore.State];

        Assert.AreSequenceEqual([.. expectedStart], startCalls, "the mode check, the backup and then the vacuum pass at start");
        Assert.AreSequenceEqual([ScriptedMaintenanceStore.State], tickCalls, "after 5 minutes the backup is not due and the vacuum pass runs again");
        Assert.IsTrue(File.Exists(Path.Combine(settings.Directory, "vandox-20261001T100000Z.db")), "the backup of the start pass");
    }

    /// <summary>
    /// Creates backup settings in a folder, with both directories created.
    /// </summary>
    /// <param name="folder">The folder</param>
    /// <returns>The settings</returns>
    private static BackupSettings Settings(string folder)
    {
        var settings = new BackupSettings
                       {
                           Directory = Path.Combine(folder, "backups"),
                           StorageDirectory = Path.Combine(folder, "data"),
                           Interval = TimeSpan.FromHours(24),
                           Keep = 7,
                           MinFreeBytes = 0
                       };

        Directory.CreateDirectory(settings.Directory);
        Directory.CreateDirectory(settings.StorageDirectory);

        return settings;
    }

    /// <summary>
    /// Creates probes that report one file system with plenty of space.
    /// </summary>
    /// <returns>The probes</returns>
    private static BackupProbes Probes()
    {
        return new BackupProbes
               {
                   FreeSpace = _ => 1L << 40,
                   Device = _ => 1,
                   TotalSize = _ => 1L << 41
               };
    }

    /// <summary>
    /// Waits for a signal unless the service ends first, at most 20 seconds.
    /// </summary>
    /// <param name="service">The service</param>
    /// <param name="signal">The signal</param>
    /// <returns>A task that completes when the signal has arrived</returns>
    private async Task WaitForAsync(MaintenanceService service, Task signal)
    {
        var work = service.ExecuteTask ?? Task.CompletedTask;
        var first = await Task.WhenAny(signal, work).WaitAsync(_guard, TestContext.CancellationToken);

        if (first != signal)
        {
            Assert.Fail($"the service ended before the signal: {work.Exception?.InnerException?.Message ?? "no error"}");
        }

        await signal;
    }

    #endregion // Methods
}