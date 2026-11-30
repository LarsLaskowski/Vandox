using Microsoft.Extensions.Time.Testing;

using Vandox.Backend.Hosting;
using Vandox.Core.Configuration;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="ServeCommand"/>
/// </summary>
[TestClass]
public class ServeCommandTests
{
    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A finite log retention bounds the live reconstructor's log period at the pass time minus the retention.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task CreateLiveReconstructorFiniteLogRetentionBoundsLogPeriodStart()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var config = new BackendConfig();
        var now = new DateTimeOffset(2026, 11, 13, 10, 2, 30, TimeSpan.Zero);
        var logger = new ListLogger();

        config.Retention.Logs = "30d";

        // Act
        var reconstructor = ServeCommand.CreateLiveReconstructor(store, config, new FakeTimeProvider(now), logger, now);

        // Assert
        Assert.AreEqual(now - TimeSpan.FromDays(30), reconstructor.LogPeriodStart, "the log period starts the retention before the pass time");
        Assert.AreSame(store, reconstructor.Holds, "the holds are the store");
        Assert.AreSame(logger, reconstructor.Logger, "the logger is the given one");
    }

    /// <summary>
    /// An unlimited log retention leaves the live reconstructor's log period unbounded.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC8")]
    public async Task CreateLiveReconstructorUnlimitedLogRetentionLeavesLogPeriodStartNull()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var config = new BackendConfig();
        var now = new DateTimeOffset(2026, 11, 13, 10, 2, 30, TimeSpan.Zero);

        config.Retention.Logs = RetentionPeriod.Unlimited;

        // Act
        var reconstructor = ServeCommand.CreateLiveReconstructor(store, config, new FakeTimeProvider(now), new ListLogger(), now);

        // Assert
        Assert.IsNull(reconstructor.LogPeriodStart, "no retention means no log period start");
    }

    #endregion // Methods
}