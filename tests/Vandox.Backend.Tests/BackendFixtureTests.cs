using System.Net;
using System.Net.Sockets;

using Microsoft.Extensions.DependencyInjection;

using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="BackendFixture"/>
/// </summary>
[TestClass]
public class BackendFixtureTests
{
    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Reading the log entries while another thread writes JSON lines to standard error never throws and ends with every line.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task LogEntriesWhileLoggingParsesEveryLine()
    {
        // Arrange
        const int lineCount = 5000;
        using var fixture = new BackendFixture();
        var counts = new List<int>();

        // Act
        var producer = Task.Run(() =>
                                {
                                    for (var index = 0; index < lineCount; index++)
                                    {
                                        fixture.Error.WriteLine($"{{\"msg\":\"entry\",\"n\":{index}}}");
                                    }
                                },
                                TestContext.CancellationToken);

        while (producer.Status < TaskStatus.RanToCompletion)
        {
            counts.Add(fixture.LogEntries().Count);
        }

        await producer;

        var final = fixture.LogEntries();

        // Assert
        Assert.IsInstanceOfType<LockedTextWriter>(fixture.Error, "the captured standard error is a locked writer");
        Assert.IsTrue(counts.All(count => count <= lineCount), "no call returns more entries than lines written");
        Assert.IsTrue(counts.Zip(counts.Skip(1)).All(pair => pair.First <= pair.Second), "every call returns at least the entries of the call before");
        Assert.HasCount(lineCount, final, "the last call returns every line");
        Assert.AreEqual((lineCount - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), final[^1]["n"], "the last entry is the last line written");
    }

    /// <summary>
    /// A start whose web port was taken after it was chosen runs again on new ports and returns the run that started.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    [OSCondition(OperatingSystems.Linux)]
    public async Task BackendFixtureStartServiceAsyncStartsAgainOnNewPortsWhenThePortIsTaken()
    {
        // Arrange
        using var fixture = new BackendFixture();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        var firstWebPort = fixture.WebPort;
        using var holder = new TcpListener(IPAddress.Loopback, firstWebPort);

        holder.Start();
        fixture.UseTrustedProxies("127.0.0.1");

        // Act
        var run = await fixture.StartServiceAsync(stop.Token, TestContext.CancellationToken);
        var configuration = await File.ReadAllTextAsync(fixture.ConfigPath, TestContext.CancellationToken);

        await stop.CancelAsync();

        var exitCode = await run;

        // Assert
        Assert.AreNotEqual(firstWebPort, fixture.WebPort, "the web port is a newly chosen one");
        Assert.AreEqual(0, exitCode, "the returned run is the one that started and stopped cleanly");
        Assert.Contains($"listen: 127.0.0.1:{fixture.WebPort}\n", configuration, "the configuration file holds the new web port");
        Assert.Contains($"listen: 127.0.0.1:{fixture.IngestPort}\n", configuration, "the configuration file holds the new ingest port");
        Assert.Contains("trusted_proxies: \"127.0.0.1\"", configuration, "the configuration file keeps the trusted-proxies option");
        Assert.DoesNotContain("ServingFailed", fixture.Error.ToString(), "the output of the failed attempt was cleared");
    }

    /// <summary>
    /// A start that ends before it reports its start in every attempt throws with the exit code and the standard error of every attempt.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task BackendFixtureStartServiceAsyncThrowsWithTheOutputWhenEveryAttemptEnds()
    {
        // Arrange
        using var fixture = new BackendFixture();

        fixture.UseTrustedProxies("not-an-address");

        // Act
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.StartServiceAsync(TestContext.CancellationToken, TestContext.CancellationToken));

        // Assert
        Assert.Contains("attempt 1", exception.Message, "the message names the first attempt");
        Assert.Contains("attempt 2", exception.Message, "the message names the second attempt");
        Assert.Contains("attempt 3", exception.Message, "the message names the third attempt");
        Assert.DoesNotContain("attempt 4", exception.Message, "there are three attempts in total");
        Assert.Contains("web.trusted_proxies", exception.Message, "the message holds the configuration error");
        Assert.Contains("exit code 1", exception.Message, "the message holds the exit code");
    }

    /// <summary>
    /// A start with a built action passes it the service provider of the run that started, which resolves services while the run listens.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    [OSCondition(OperatingSystems.Linux)]
    public async Task BackendFixtureStartServiceAsyncPassesTheStartedRunsProviderToBuilt()
    {
        // Arrange
        using var fixture = new BackendFixture();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        using var holder = new TcpListener(IPAddress.Loopback, fixture.WebPort);
        var providers = new List<IServiceProvider>();

        holder.Start();

        // Act
        var run = await fixture.StartServiceAsync(stop.Token, TestContext.CancellationToken, built: providers.Add);
        var searcher = providers[^1].GetService<ILogSearcher>();

        await stop.CancelAsync();

        var exitCode = await run;

        // Assert
        Assert.HasCount(2, providers, "the action is called once per attempt: the failed one and the one that started");
        Assert.IsNotNull(searcher, "the last provider resolves services while the run listens");
        Assert.AreEqual(0, exitCode, "the returned run stopped cleanly");
    }

    /// <summary>
    /// A wait whose run ends before the start throws with the exit code and the standard error.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task BackendFixtureWaitForStartAsyncThrowsWithTheOutputWhenTheRunEnds()
    {
        // Arrange
        using var fixture = new BackendFixture();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        fixture.UseTrustedProxies("not-an-address");

        var run = fixture.RunAsync([], null, TestContext.CancellationToken);

        // Act
        var exception = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => fixture.WaitForStartAsync(started.Task, run, TestContext.CancellationToken));

        // Assert
        Assert.StartsWith("the service stopped before it started, exit code 1, standard error:\n", exception.Message, "the message names the exit code");
        Assert.Contains("web.trusted_proxies", exception.Message, "the message holds the standard error");
    }

    /// <summary>
    /// A wait returns once the start task completes, while the run is still going.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task BackendFixtureWaitForStartAsyncReturnsWhenTheServiceStarts()
    {
        // Arrange
        using var fixture = new BackendFixture();
        var run = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        // Act
        await fixture.WaitForStartAsync(Task.CompletedTask, run.Task, TestContext.CancellationToken);

        // Assert
        Assert.IsFalse(run.Task.IsCompleted, "the run was not awaited");
    }

    #endregion // Methods
}