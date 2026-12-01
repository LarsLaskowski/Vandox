using System.Runtime.Versioning;

using Microsoft.Data.Sqlite;

using Vandox.Core.IO;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for <see cref="DatabaseCopy"/>
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
[SupportedOSPlatform("linux")]
public class DatabaseCopyTests
{
    #region Constants

    private const string Outside = "outside";

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// The check passes an intact database and fails one whose CHECK constraint a row breaks, a file that is no database and one whose schema page is damaged, without a store error, and leaves the file as it was.
    /// </summary>
    /// <param name="scenario">The scenario: <c>intact</c>, <c>broken constraint</c> or <c>no database</c> or <c>damaged schema</c></param>
    /// <param name="expected">Whether the check passes</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow("intact", true)]
    [DataRow("broken constraint", false)]
    [DataRow("no database", false)]
    [DataRow("damaged schema", false)]
    public async Task DatabaseCopyCheckPassesOnlyIntactDatabase(string scenario, bool expected)
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);

        await PrepareAsync(path, scenario);

        var hash = MaintenanceSamples.Hash(path);

        // Act
        var passed = await DatabaseCopy.CheckAsync(path, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(expected, passed, $"result of the check ({scenario})");
        Assert.AreEqual(hash, MaintenanceSamples.Hash(path), "the checked file is not written");
    }

    /// <summary>
    /// When the copy fails and a link has replaced the staging file meanwhile, the failure that is reported is the first one (the cancel), the link stays and its target is not written.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC4")]
    public async Task DatabaseCopyWriteReportsFirstFailureWhenStagingIsReplacedByLink()
    {
        // Arrange
        using var storage = new TempDirectory();
        using var outside = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        var staging = Path.Combine(storage.Path, MaintenanceSamples.BackupStaging);
        var outsideFile = Path.Combine(outside.Path, Outside);

        await File.WriteAllTextAsync(outsideFile, Outside, TestContext.CancellationToken);

        await using (var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken))
        {
            await MaintenanceSamples.WriteRecordsAsync(store, MaintenanceSamples.ManyRecords, TestContext.CancellationToken);
        }

        SqliteConnection.ClearAllPools();

        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
        await using var connection = new SqliteConnection($"Data Source={path};Pooling=False");

        await connection.OpenAsync(TestContext.CancellationToken);

        // Act
        var failure = await CatchAsync(() => DatabaseCopy.WriteAsync(connection,
                                                                     staging,
                                                                     () =>
                                                                     {
                                                                         File.Delete(staging);
                                                                         File.CreateSymbolicLink(staging, outsideFile);
                                                                         source.Cancel();
                                                                     },
                                                                     source.Token));

        // Assert
        Assert.IsTrue(failure is OperationCanceledException or SqliteException, $"the first failure is reported, not the removal: {failure?.GetType().Name ?? "none"}");
        Assert.AreEqual(FileKind.Symlink, FileProbe.GetKind(staging, followLinks: false), "the link in place of the staging file stays");
        Assert.AreEqual(Outside, await File.ReadAllTextAsync(outsideFile, TestContext.CancellationToken), "the target of the link is not written or removed");
    }

    /// <summary>
    /// Runs a copy and returns the exception it threw.
    /// </summary>
    /// <param name="copy">Starts the copy</param>
    /// <returns>A task that returns the exception, or <c>null</c></returns>
    private static async Task<Exception?> CatchAsync(Func<Task<BackupCopyOutcome>> copy)
    {
        try
        {
            await copy();

            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    /// <summary>
    /// Prepares the file of a check scenario.
    /// </summary>
    /// <param name="path">The path of the database file</param>
    /// <param name="scenario">The scenario</param>
    /// <returns>A task that completes when the file is ready and no connection holds it</returns>
    private async Task PrepareAsync(string path, string scenario)
    {
        if (scenario == "no database")
        {
            await File.WriteAllBytesAsync(path, [.. Enumerable.Repeat((byte)'x', 8192)], TestContext.CancellationToken);

            return;
        }

        await MaintenanceSamples.ExecuteAsync(path, "CREATE TABLE records(x INTEGER); INSERT INTO records VALUES (1), (2);", TestContext.CancellationToken);

        if (scenario == "broken constraint")
        {
            await MaintenanceSamples.BreakIntegrityAsync(path, TestContext.CancellationToken);
        }

        await MaintenanceSamples.ExecuteAsync(path, "PRAGMA wal_checkpoint(TRUNCATE)", TestContext.CancellationToken);

        if (scenario == "damaged schema")
        {
            // The schema table is on the first page after the 100 bytes of the file header: 0xFF there is a corrupt cell.
            var bytes = await File.ReadAllBytesAsync(path, TestContext.CancellationToken);

            Array.Fill(bytes, (byte)0xFF, 100, 200);
            await File.WriteAllBytesAsync(path, bytes, TestContext.CancellationToken);
        }
    }

    #endregion // Methods
}