using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Vandox.Backend.Incidents;
using Vandox.Core.Signatures;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="LiveIncidentService"/>, which drives a real pass over a scripted store
/// </summary>
[TestClass]
public class LiveIncidentServiceTests
{
    #region Constants

    private const string Sentinel = "SENTINEL-STORED-TEXT";

    private static readonly DateTimeOffset _start = new(2026, 11, 13, 10, 2, 30, TimeSpan.Zero);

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
    /// The service runs a pass at its start and then one on every 30-second tick of its clock.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    public async Task LiveIncidentServiceRunsPassAtStartAndEveryThirtySeconds()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(5);
        var clock = new TimerSignalingClock(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, new ListLogger()), clock, new ListLogger());

        // Act
        await service.StartAsync(TestContext.CancellationToken);
        await WaitForAsync(service, store, candidate => candidate.SaveCalls >= 1);
        await WaitForAsync(service, clock.WaitForTimersAsync(LiveIncidentService.Tick, 1, TestContext.CancellationToken));

        var atStart = store.ProgressCalls;

        clock.Advance(LiveIncidentService.Tick);
        await WaitForAsync(service, store, candidate => candidate.SaveCalls >= 2);

        var afterFirstTick = store.ProgressCalls;

        clock.Advance(LiveIncidentService.Tick);
        await WaitForAsync(service, store, candidate => candidate.SaveCalls >= 3);
        await service.StopAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(TimeSpan.FromSeconds(30), LiveIncidentService.Tick, "the tick is 30 seconds");
        Assert.AreEqual(1, atStart, "one pass at the start, none before the first tick");
        Assert.AreEqual(2, afterFirstTick, "one pass for the first tick");
        Assert.AreEqual(3, store.ProgressCalls, "one pass for the second tick");
    }

    /// <summary>
    /// A pass that read the most records of a pass is followed at once by the next one, which reads the rest; a pass that did not is followed by the next tick.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentServiceRunsNextPassAtOnceAfterMore()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(LiveIncidentPass.MaxRecordsPerPass + 500);
        var clock = new TimerSignalingClock(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, new ListLogger()), clock, new ListLogger());

        // Act
        await service.StartAsync(TestContext.CancellationToken);
        await WaitForAsync(service, store, candidate => candidate.SaveCalls >= 2);
        await WaitForAsync(service, clock.WaitForTimersAsync(LiveIncidentService.Tick, 1, TestContext.CancellationToken));

        var withoutTick = store.ProgressCalls;
        var cursor = store.AfterId;

        clock.Advance(LiveIncidentService.Tick);
        await WaitForAsync(service, store, candidate => candidate.ProgressCalls >= 3);
        await service.StopAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(2, withoutTick, "the second pass follows the first without a tick");
        Assert.AreEqual((long)LiveIncidentPass.MaxRecordsPerPass + 500, cursor, "the two passes read everything");
        Assert.AreEqual(3, store.ProgressCalls, "after the pass that read the rest the service waits for the tick");
    }

    /// <summary>
    /// Ticks that come while a pass runs do not start a second pass beside it.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentServiceNeverOverlapsPasses()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new ScriptedLiveIncidentStore(5)
                    {
                        Gate = gate
                    };
        var clock = new TimerSignalingClock(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, new ListLogger()), clock, new ListLogger());

        // Act
        await service.StartAsync(TestContext.CancellationToken);
        await WaitForAsync(service, store, candidate => candidate.ProgressCalls >= 1);

        clock.Advance(LiveIncidentService.Tick * 3);
        gate.SetResult();
        await WaitForAsync(service, store, candidate => candidate.SaveCalls >= 1);
        await WaitForAsync(service, clock.WaitForTimersAsync(LiveIncidentService.Tick, 1, TestContext.CancellationToken));

        clock.Advance(LiveIncidentService.Tick);
        await WaitForAsync(service, store, candidate => candidate.SaveCalls >= 2);
        await service.StopAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(1, store.MaxInFlight, "never two passes at once");
    }

    /// <summary>
    /// A busy store is a warning without the stored text, and the next pass runs.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentServiceBusyStoreLogsWarningAndContinues()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(5)
                    {
                        Failure = new StoreException("store: reading incidents: database is locked", new SqliteException(Sentinel, 5))
                    };
        var logger = new ListLogger();
        var clock = new FakeTimeProvider(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, logger), clock, logger);

        // Act
        await service.RunPassAsync(TestContext.CancellationToken);

        var afterBusy = logger.Messages.ToList();

        await service.RunPassAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual(["live incidents pass busy"], afterBusy, "one line, without any text of the store");
        Assert.AreEqual((LogLevel.Warning, new EventId(84)), (logger.Entries[0].Level, logger.Entries[0].EventId), "a warning with the event ID 84");
        Assert.AreEqual(1, store.SaveCalls, "the next pass ran and saved its cursor");
        Assert.HasCount(1, logger.Messages, "nothing more was logged");
    }

    /// <summary>
    /// A failed store is an error with the store's own message, and the next pass runs.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentServiceFailureLogsErrorAndContinues()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(5)
                    {
                        Failure = new StoreException("store: reading incidents: scripted failure")
                    };
        var logger = new ListLogger();
        var clock = new FakeTimeProvider(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, logger), clock, logger);

        // Act
        await service.RunPassAsync(TestContext.CancellationToken);

        var afterFailure = logger.Messages.ToList();

        await service.RunPassAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual(["live incidents pass failed store: reading incidents: scripted failure"], afterFailure, "one line with the store's message");
        Assert.AreEqual((LogLevel.Error, new EventId(85)), (logger.Entries[0].Level, logger.Entries[0].EventId), "an error with the event ID 85");
        Assert.AreEqual(1, store.SaveCalls, "the next pass ran and saved its cursor");
        Assert.HasCount(1, logger.Messages, "nothing more was logged");
    }

    /// <summary>
    /// An exception that is no store failure ends no pass for good: its type name is logged, never its text, and the next pass runs.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentServiceUnexpectedExceptionLogsTypeAndContinues()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(5)
                    {
                        Failure = new InvalidOperationException(Sentinel)
                    };
        var logger = new ListLogger();
        var clock = new FakeTimeProvider(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, logger), clock, logger);

        // Act
        await service.RunPassAsync(TestContext.CancellationToken);

        var afterFailure = logger.Messages.ToList();

        await service.RunPassAsync(TestContext.CancellationToken);

        // Assert
        Assert.HasCount(1, afterFailure, "one line");
        Assert.StartsWith("live incidents pass failed ", afterFailure[0], "the failure line");
        Assert.EndsWith("InvalidOperationException", afterFailure[0], "the type name of the exception");
        Assert.DoesNotContain(Sentinel, afterFailure[0], "no text of the exception");
        Assert.IsNull(logger.Exceptions[0], "the exception itself is not logged");
        Assert.AreEqual((LogLevel.Error, new EventId(85)), (logger.Entries[0].Level, logger.Entries[0].EventId), "an error with the event ID 85");
        Assert.AreEqual(1, store.SaveCalls, "the next pass ran and saved its cursor");
        Assert.HasCount(1, logger.Messages, "nothing more was logged");
    }

    /// <summary>
    /// A pass that fails does not end the service: the next tick runs the next pass, and no failure reaches the host.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentServiceFailureDoesNotEndTheLoop()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(5)
                    {
                        Failure = new InvalidOperationException(Sentinel)
                    };
        var logger = new ListLogger();
        var clock = new TimerSignalingClock(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, logger), clock, logger);

        // Act
        await service.StartAsync(TestContext.CancellationToken);
        await WaitForAsync(service, store, candidate => candidate.ProgressCalls >= 1);
        await WaitForAsync(service, clock.WaitForTimersAsync(LiveIncidentService.Tick, 1, TestContext.CancellationToken));

        var endedEarly = service.ExecuteTask?.IsCompleted ?? true;

        clock.Advance(LiveIncidentService.Tick);
        await WaitForAsync(service, store, candidate => candidate.SaveCalls >= 1);
        await service.StopAsync(TestContext.CancellationToken);

        // Assert
        Assert.IsFalse(endedEarly, "the service runs on after the failed pass");
        Assert.ContainsSingle(entry => entry.EventId.Id == 85, logger.Entries, "one failure line");
        Assert.AreEqual(TaskStatus.RanToCompletion, service.ExecuteTask?.Status, "the service ended without a failure of its own");
    }

    /// <summary>
    /// Stopping the service during a pass cancels it quietly: nothing is logged as a failure and the host sees no exception.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task LiveIncidentServiceCancellationStopsTheService()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(5)
                    {
                        Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)
                    };
        var logger = new ListLogger();
        var clock = new TimerSignalingClock(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, logger), clock, logger);

        await service.StartAsync(TestContext.CancellationToken);
        await WaitForAsync(service, store, candidate => candidate.ProgressCalls >= 1);

        // Act
        await service.StopAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(TaskStatus.RanToCompletion, service.ExecuteTask?.Status, "the service ended without an exception");
        Assert.IsEmpty(logger.Messages, "a cancelled pass is no failure");
    }

    /// <summary>
    /// The first pass of a database without a cursor logs the start with the cursor it sets, once.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC9")]
    public async Task LiveIncidentServiceLogsTheStartOfTheFirstPass()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var real = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var store = new ScriptedLiveIncidentStore(5)
                    {
                        AfterId = null
                    };
        var logger = new ListLogger();
        var clock = new FakeTimeProvider(_start);
        using var service = new LiveIncidentService(Pass(store, real, clock, logger), clock, logger);

        // Act
        await service.RunPassAsync(TestContext.CancellationToken);
        await service.RunPassAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual(["live incidents start 5"], logger.Messages, "one line, at the first pass only");
        Assert.AreEqual((LogLevel.Information, new EventId(86)), (logger.Entries[0].Level, logger.Entries[0].EventId), "information with the event ID 86");
        Assert.AreEqual(5L, store.AfterId, "the cursor is the highest ID");
    }

    /// <summary>
    /// Creates a real pass over a scripted store; the reconstructor reads an empty real store.
    /// </summary>
    /// <param name="store">The scripted store</param>
    /// <param name="real">The store that the reconstructor reads and saves to</param>
    /// <param name="clock">The clock</param>
    /// <param name="logger">The logger of the pass</param>
    /// <returns>The pass</returns>
    private static LiveIncidentPass Pass(ScriptedLiveIncidentStore store, SqliteStore real, TimeProvider clock, ILogger logger)
    {
        var before = TimeSpan.FromHours(1);
        var after = TimeSpan.FromMinutes(30);

        return new LiveIncidentPass(store, _ => new IncidentReconstructor(real, real, real, BuiltInSignatures.Catalog, before, after, clock), before, after, clock, logger);
    }

    /// <summary>
    /// Waits until a condition on the scripted store holds, and fails when the service ends before.
    /// </summary>
    /// <param name="service">The service</param>
    /// <param name="store">The store</param>
    /// <param name="condition">The condition</param>
    /// <returns>A task that completes when the condition holds</returns>
    private Task WaitForAsync(LiveIncidentService service, ScriptedLiveIncidentStore store, Func<ScriptedLiveIncidentStore, bool> condition)
    {
        return WaitForAsync(service, store.WaitForAsync(condition, TestContext.CancellationToken));
    }

    /// <summary>
    /// Waits for a signal, and fails when the service ends before.
    /// </summary>
    /// <param name="service">The service</param>
    /// <param name="signal">The signal</param>
    /// <returns>A task that completes when the signal is given</returns>
    private async Task WaitForAsync(LiveIncidentService service, Task signal)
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