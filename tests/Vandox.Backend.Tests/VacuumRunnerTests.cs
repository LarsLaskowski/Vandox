using Microsoft.Extensions.Logging;

using Vandox.Backend.Maintenance;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="VacuumRunner"/>
/// </summary>
[TestClass]
public class VacuumRunnerTests
{
    #region Constants

    /// <summary>
    /// The event id of the warning that the database is not in incremental vacuum mode.
    /// </summary>
    private const int NotIncrementalEventId = 93;

    /// <summary>
    /// The event id of the line of released bytes.
    /// </summary>
    private const int ReleasedEventId = 94;

    /// <summary>
    /// The event id of the warning of a busy step.
    /// </summary>
    private const int BusyEventId = 95;

    /// <summary>
    /// The event id of the line of a failed step.
    /// </summary>
    private const int FailedEventId = 96;

    /// <summary>
    /// The page size of the scripted database.
    /// </summary>
    private const long PageSize = 4096;

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A pass releases free pages only from 16 MiB of free space on, in steps of at most 2,048 pages and at most 16 steps, and checkpoints once after its
    /// steps; below the threshold it does nothing.
    /// </summary>
    /// <param name="freePages">The free pages before the pass</param>
    /// <param name="steps">The pages each step is expected to ask for, separated by commas, empty for none</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    [DataRow(4095L, "")]
    [DataRow(4096L, "2048,2048")]
    [DataRow(5000L, "2048,2048,904")]
    [DataRow(40000L, "2048,2048,2048,2048,2048,2048,2048,2048,2048,2048,2048,2048,2048,2048,2048,2048")]
    public async Task VacuumRunnerStepsBoundedAndCheckpointsAfterPass(long freePages, string steps)
    {
        // Arrange
        var store = Store(freePages);
        var runner = new VacuumRunner(store, new ListLogger());
        var expectedSteps = Pages(steps);
        List<string> expectedCalls = [ScriptedMaintenanceStore.State, .. expectedSteps.Select(_ => ScriptedMaintenanceStore.Step)];

        if (expectedSteps.Count > 0)
        {
            expectedCalls.Add(ScriptedMaintenanceStore.Checkpoint);
        }

        // Act
        await runner.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual(expectedSteps, [.. store.StepPages], "the pages of each step");
        Assert.AreSequenceEqual(expectedCalls, [.. store.Calls], "the state, the steps and one checkpoint after them");
    }

    /// <summary>
    /// A checkpoint that did not complete is retried first at the next pass; while it still does not complete the pass ends before any step, and once it
    /// completes the pass steps and checkpoints as usual.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task VacuumRunnerRetriesPendingCheckpointBeforeSteps()
    {
        // Arrange
        var store = Store(5000);
        var runner = new VacuumRunner(store, new ListLogger());

        store.AddCheckpoint(false);
        store.AddCheckpoint(false);
        store.AddCheckpoint(true);

        await runner.RunAsync(TestContext.CancellationToken);

        store.FreePages = 5000;
        store.ClearCalls();
        await runner.RunAsync(TestContext.CancellationToken);

        var stillBusy = store.Calls.ToList();

        store.ClearCalls();

        // Act
        await runner.RunAsync(TestContext.CancellationToken);

        // Assert
        string[] retried = [ScriptedMaintenanceStore.State, ScriptedMaintenanceStore.Checkpoint, ScriptedMaintenanceStore.Step, ScriptedMaintenanceStore.Step, ScriptedMaintenanceStore.Step, ScriptedMaintenanceStore.Checkpoint];

        Assert.AreSequenceEqual([ScriptedMaintenanceStore.State, ScriptedMaintenanceStore.Checkpoint], stillBusy, "a pending checkpoint is retried first, and the pass ends while it does not complete");
        Assert.AreSequenceEqual([.. retried], [.. store.Calls], "once the pending checkpoint completes the pass steps and checkpoints");
    }

    /// <summary>
    /// A busy step ends the pass with a warning, a failed step with an error line carrying the store's message; no further step and no checkpoint run.
    /// </summary>
    /// <param name="busy">Whether the step is busy, else failed</param>
    /// <param name="eventId">The expected event id</param>
    /// <param name="level">The expected level</param>
    /// <param name="message">The expected message</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    [TestCategory("AC10")]
    [DataRow(true, BusyEventId, LogLevel.Warning, "vacuum step busy")]
    [DataRow(false, FailedEventId, LogLevel.Error, "vacuum step failed store: vacuum: disk I/O error")]
    public async Task VacuumRunnerStopsPassWhenBusy(bool busy, int eventId, LogLevel level, string message)
    {
        // Arrange
        var store = Store(40000);
        var logger = new ListLogger();
        var runner = new VacuumRunner(store, logger);

        store.AddStep(2048);
        store.AddStep(busy ? ScriptedMaintenanceStore.Busy("store: vacuum") : ScriptedMaintenanceStore.Failed("store: vacuum"));

        // Act
        await runner.RunAsync(TestContext.CancellationToken);

        // Assert
        var index = logger.Entries.FindIndex(entry => entry.EventId.Id == eventId);

        Assert.AreSequenceEqual([ScriptedMaintenanceStore.State, ScriptedMaintenanceStore.Step, ScriptedMaintenanceStore.Step], [.. store.Calls], "the pass ends at the busy or failed step");
        Assert.IsGreaterThanOrEqualTo(0, index, "the line is logged");
        Assert.AreEqual(level, logger.Entries[index].Level, "the level");
        Assert.AreEqual(message, logger.Messages[index], "the message");
    }

    /// <summary>
    /// A database not in incremental mode is reported by one warning at the mode check, and a pass on it neither steps nor checkpoints; a database in
    /// incremental mode passes the check silently.
    /// </summary>
    /// <param name="incremental">Whether the database is in incremental mode</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task VacuumRunnerWarnsWhenNotIncremental(bool incremental)
    {
        // Arrange
        var store = Store(incremental ? 0 : 40000);
        var logger = new ListLogger();
        var runner = new VacuumRunner(store, logger);

        store.Incremental = incremental;

        // Act
        var checkedMode = await runner.CheckModeAsync(TestContext.CancellationToken);

        await runner.RunAsync(TestContext.CancellationToken);

        // Assert
        List<string> warnings = incremental ? [] : ["vacuum mode not incremental space is not returned to the volume until vandoxd compact has run with the service stopped"];
        List<object?> remedies = incremental ? [] : [VacuumRunner.CompactRemedy];

        Assert.AreEqual(incremental, checkedMode, "the check reports the mode");
        Assert.AreSequenceEqual(warnings, [.. logger.Messages.Where((_, position) => logger.Entries[position].EventId.Id == NotIncrementalEventId && logger.Entries[position].Level == LogLevel.Warning)], "one warning only when the mode is not incremental");
        Assert.AreSequenceEqual(remedies, [.. logger.Attributes.Where((_, position) => logger.Entries[position].EventId.Id == NotIncrementalEventId).Select(values => values.GetValueOrDefault("Remedy"))], "the remedy as its own attribute");
        Assert.DoesNotContain(ScriptedMaintenanceStore.Step, store.Calls, "no step");
        Assert.DoesNotContain(ScriptedMaintenanceStore.Checkpoint, store.Calls, "no checkpoint");
    }

    /// <summary>
    /// A pass logs the bytes it released, the released pages times the page size, and nothing when it released nothing.
    /// </summary>
    /// <param name="freePages">The free pages before the pass</param>
    /// <param name="releasedPerStep">The pages each scripted step releases, <c>-1</c> for the default</param>
    /// <param name="expected">The expected line, empty for none</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC10")]
    [DataRow(5000L, -1L, "vacuum released 20480000")]
    [DataRow(5000L, 0L, "")]
    public async Task VacuumRunnerLogsReleasedBytes(long freePages, long releasedPerStep, string expected)
    {
        // Arrange
        var store = Store(freePages);
        var logger = new ListLogger();
        var runner = new VacuumRunner(store, logger);

        for (var step = 0; step < 16 && releasedPerStep >= 0; step++)
        {
            store.AddStep(releasedPerStep);
        }

        // Act
        await runner.RunAsync(TestContext.CancellationToken);

        // Assert
        List<string> lines = expected.Length == 0 ? [] : [expected];

        Assert.AreSequenceEqual(lines, [.. logger.Messages.Where((_, position) => logger.Entries[position].EventId.Id == ReleasedEventId && logger.Entries[position].Level == LogLevel.Information)], "the released bytes");
    }

    /// <summary>
    /// A mode check the store cannot answer reports no incremental mode: a busy database with a warning, any other error with an error line carrying
    /// the store's message.
    /// </summary>
    /// <param name="busy">Whether the store is busy, else failed</param>
    /// <param name="eventId">The expected event id</param>
    /// <param name="level">The expected level</param>
    /// <param name="message">The expected message</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC10")]
    [DataRow(true, BusyEventId, LogLevel.Warning, "vacuum step busy")]
    [DataRow(false, FailedEventId, LogLevel.Error, "vacuum step failed store: vacuum state: disk I/O error")]
    public async Task VacuumRunnerCheckModeLogsStoreFailure(bool busy, int eventId, LogLevel level, string message)
    {
        // Arrange
        var store = Store(0);
        var logger = new ListLogger();
        var runner = new VacuumRunner(store, logger);

        store.StateFailure = busy ? ScriptedMaintenanceStore.Busy("store: vacuum state") : ScriptedMaintenanceStore.Failed("store: vacuum state");

        // Act
        var checkedMode = await runner.CheckModeAsync(TestContext.CancellationToken);

        // Assert
        Assert.IsFalse(checkedMode, "a failed check reports no incremental mode");
        Assert.HasCount(1, logger.Messages, "one line");
        Assert.AreEqual(eventId, logger.Entries[0].EventId.Id, "the event id");
        Assert.AreEqual(level, logger.Entries[0].Level, "the level");
        Assert.AreEqual(message, logger.Messages[0], "the message");
    }

    /// <summary>
    /// A mode check cancelled by the service's stop reports no incremental mode and logs nothing.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    public async Task VacuumRunnerCheckModeEndsQuietlyWhenStopped()
    {
        // Arrange
        using var stop = new CancellationTokenSource();
        var store = Store(0);
        var logger = new ListLogger();
        var runner = new VacuumRunner(store, logger);

        await stop.CancelAsync();
        store.StateFailure = new OperationCanceledException(stop.Token);

        // Act
        var checkedMode = await runner.CheckModeAsync(stop.Token);

        // Assert
        Assert.IsFalse(checkedMode, "a stopped check reports no incremental mode");
        Assert.IsEmpty(logger.Messages, "no line");
    }

    /// <summary>
    /// A pass cancelled by the service's stop during a step ends without a checkpoint and without an error line, logs the bytes of the steps done, and
    /// the next pass checkpoints them first.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC6")]
    public async Task VacuumRunnerRunEndsQuietlyWhenStoppedDuringStep()
    {
        // Arrange
        using var stop = new CancellationTokenSource();
        var store = Store(40000);
        var logger = new ListLogger();
        var runner = new VacuumRunner(store, logger);

        await stop.CancelAsync();
        store.AddStep(2048);
        store.AddStep(new OperationCanceledException(stop.Token));

        // Act
        await runner.RunAsync(stop.Token);

        var stoppedCalls = store.Calls.ToList();

        store.ClearCalls();
        await runner.RunAsync(TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual([ScriptedMaintenanceStore.State, ScriptedMaintenanceStore.Step, ScriptedMaintenanceStore.Step], stoppedCalls, "the pass ends at the stopped step without a checkpoint");
        Assert.AreSequenceEqual(["vacuum released 8388608"], [.. logger.Messages.Take(1)], "the bytes of the step done, 2,048 pages of 4,096 bytes");
        Assert.DoesNotContain(entry => entry.EventId.Id is BusyEventId or FailedEventId, logger.Entries, "no busy or failed line");
        Assert.AreSequenceEqual([ScriptedMaintenanceStore.State, ScriptedMaintenanceStore.Checkpoint, ScriptedMaintenanceStore.Step], [.. store.Calls.Take(3)], "the next pass checkpoints the steps done first");
    }

    /// <summary>
    /// Creates a scripted store in incremental mode with a number of free pages.
    /// </summary>
    /// <param name="freePages">The free pages</param>
    /// <returns>The store</returns>
    private static ScriptedMaintenanceStore Store(long freePages)
    {
        return new ScriptedMaintenanceStore
               {
                   PageSize = PageSize,
                   FreePages = freePages
               };
    }

    /// <summary>
    /// Parses a list of page counts.
    /// </summary>
    /// <param name="text">The counts, separated by commas, empty for none</param>
    /// <returns>The counts</returns>
    private static List<int> Pages(string text)
    {
        return text.Length == 0 ? [] : [.. text.Split(',').Select(part => int.Parse(part, System.Globalization.CultureInfo.InvariantCulture))];
    }

    #endregion // Methods
}