using System.Globalization;
using System.Security.Cryptography;

using Microsoft.Data.Sqlite;

using Vandox.Backend.Cli;
using Vandox.Backend.Hosting;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <c>vandoxd compact</c>
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public class CompactCommandTests
{
    #region Constants

    /// <summary>
    /// The line of a database that is already in incremental vacuum mode.
    /// </summary>
    private const string AlreadyIncrementalLine = "The database is already in incremental vacuum mode; nothing to do.\n";

    /// <summary>
    /// The page size of the database files the tests create.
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
    /// The summary of a compacted database names the size before and after, each label padded to 21 characters; a database already in incremental mode
    /// gets its one line.
    /// </summary>
    /// <param name="outcome">The outcome</param>
    /// <param name="expected">The expected text</param>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow(CompactOutcome.Compacted, "Size before:         1234567 bytes\nSize after:          890 bytes\n")]
    [DataRow(CompactOutcome.AlreadyIncremental, AlreadyIncrementalLine)]
    public void CompactCommandFormatSummaryWritesEachOutcomeText(CompactOutcome outcome, string expected)
    {
        // Arrange
        var result = new CompactResult
                     {
                         Outcome = outcome,
                         BytesBefore = 1_234_567,
                         BytesAfter = 890
                     };

        // Act
        var text = CompactCommand.FormatSummary(result);

        // Assert
        Assert.AreEqual(expected, text, "the summary");
    }

    /// <summary>
    /// A database not in incremental mode is converted and shrunk, and standard output names its size before and after; a database already in that mode
    /// is reported and left unchanged. Both exit with 0.
    /// </summary>
    /// <param name="legacy">Whether the database is a legacy one</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow(true)]
    [DataRow(false)]
    public async Task CompactCommandPrintsSizesAndExitCodes(bool legacy)
    {
        // Arrange
        using var fixture = new BackendFixture();

        await CreateDatabaseAsync(fixture.Storage, legacy);

        var before = DatabaseBytes(fixture.Storage);
        var hashBefore = Hash(fixture.Storage);

        // Act
        var code = await fixture.RunAsync(["compact"], new ServeHooks(), TestContext.CancellationToken);

        // Assert
        var after = new FileInfo(Path.Combine(fixture.Storage, StorageLimits.FileName)).Length;
        var expected = legacy ? Row("Size before:", before) + Row("Size after:", after) : AlreadyIncrementalLine;

        Assert.AreEqual(0, code, "exit code");
        Assert.AreEqual(expected, fixture.Out.ToString().Replace("\r\n", "\n", StringComparison.Ordinal), "standard output");
        Assert.AreEqual("2", await ScalarAsync(fixture.Storage, "PRAGMA auto_vacuum"), "the database is in incremental mode");
        Assert.AreEqual(legacy, hashBefore != Hash(fixture.Storage), "only a legacy database is rewritten");
        Assert.AreEqual(legacy, after < before, "a legacy database with free pages shrinks");
    }

    /// <summary>
    /// Each refusal of the compactor, a failed check of the copy, a database of another user and a write-ahead log that could not be emptied, ends with
    /// exit code 1, one error line with its text and nothing on standard output.
    /// </summary>
    /// <param name="outcome">The outcome</param>
    /// <param name="error">The expected text of the failure</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [TestCategory("AC10")]
    [DataRow(CompactOutcome.CheckFailed, "the integrity check of the compacted copy failed; the database is unchanged")]
    [DataRow(CompactOutcome.WrongOwner, "vandox.db belongs to another user; run compact as the container's user")]
    [DataRow(CompactOutcome.WalNotEmpty, "the write-ahead log could not be emptied; the database is unchanged")]
    public async Task CompactCommandReportsEachRefusal(CompactOutcome outcome, string error)
    {
        // Arrange
        var logger = new ListLogger();
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        var result = new CompactResult
                     {
                         Outcome = outcome
                     };

        // Act
        var code = await CompactCommand.ReportAsync(result, logger, stdout);

        // Assert
        Assert.AreEqual(1, code, "exit code");
        Assert.AreEqual(string.Empty, stdout.ToString(), "nothing on standard output");
        Assert.HasCount(1, logger.Messages, "one line");
        Assert.AreEqual(97, logger.Entries[0].EventId.Id, "the event id");
        Assert.AreEqual(Microsoft.Extensions.Logging.LogLevel.Error, logger.Entries[0].Level, "the level");
        Assert.AreEqual($"compact failed {error}", logger.Messages[0], "the text of the failure");
    }

    /// <summary>
    /// A missing database or a database in use fails with exit code 1 and an error line with the text of the failure, and the database stays as it was.
    /// </summary>
    /// <param name="scenario">The failure to arrange: <c>busy</c> or <c>missing</c></param>
    /// <param name="error">The expected error text, with <c>{0}</c> for the path of the database</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [TestCategory("AC10")]
    [DataRow("busy", "the database is in use; stop the service first")]
    [DataRow("missing", "store: checking {0}: no such file")]
    public async Task CompactCommandLogsFailures(string scenario, string error)
    {
        // Arrange
        using var fixture = new BackendFixture();
        var path = Path.Combine(fixture.Storage, StorageLimits.FileName);
        var missing = scenario == "missing";

        await CreateDatabaseIfAsync(missing == false, fixture.Storage);

        var hashBefore = missing ? string.Empty : Hash(fixture.Storage);
        await using var holder = scenario == "busy" ? await SqliteStore.OpenAsync(fixture.Storage, TestContext.CancellationToken) : null;

        // Act
        var code = await fixture.RunAsync(["compact"], new ServeHooks(), TestContext.CancellationToken);

        // Assert
        var entries = fixture.LogEntries().Where(entry => entry.GetValueOrDefault("msg") == "compact failed").ToList();

        Assert.AreEqual(1, code, "exit code");
        Assert.AreEqual(string.Empty, fixture.Out.ToString(), "nothing on standard output");
        Assert.HasCount(1, entries, "one failure line");
        Assert.AreEqual("ERROR", entries[0].GetValueOrDefault("level"), "level");
        Assert.AreEqual("vandoxd", entries[0].GetValueOrDefault("logger"), "logger");
        Assert.AreEqual(string.Format(CultureInfo.InvariantCulture, error, path), entries[0].GetValueOrDefault("error"), "the text of the failure");
        Assert.AreEqual(hashBefore, missing ? string.Empty : Hash(fixture.Storage), "the database is unchanged");
    }

    /// <summary>
    /// Free space below the need of the compaction, or unknown free space, is refused before writing with exit code 1 and an error line that names the
    /// need and the free space, <c>-1</c> when unknown; the database stays as it was.
    /// </summary>
    /// <param name="free">The free space the probe reports, <c>-1</c> for unknown</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [TestCategory("AC10")]
    [DataRow(1L)]
    [DataRow(-1L)]
    public async Task CompactCommandRefusesBelowNeededSpace(long free)
    {
        // Arrange
        using var fixture = new BackendFixture();

        await CreateDatabaseAsync(fixture.Storage, true);

        var before = DatabaseBytes(fixture.Storage);
        var hashBefore = Hash(fixture.Storage);
        var hooks = new ServeHooks
                    {
                        FreeSpaceProbe = _ => free < 0 ? null : free
                    };

        // Act
        var code = await fixture.RunAsync(["compact"], hooks, TestContext.CancellationToken);

        // Assert
        var entries = fixture.LogEntries().Where(entry => entry.GetValueOrDefault("msg") == "compact needs space").ToList();

        Assert.AreEqual(1, code, "exit code");
        Assert.HasCount(1, entries, "one space line");
        Assert.AreEqual("ERROR", entries[0].GetValueOrDefault("level"), "level");
        Assert.AreEqual(Needed(before).ToString(CultureInfo.InvariantCulture), entries[0].GetValueOrDefault("needed"), "the space needed");
        Assert.AreEqual(free.ToString(CultureInfo.InvariantCulture), entries[0].GetValueOrDefault("available"), "the free space, -1 when unknown");
        Assert.AreEqual(hashBefore, Hash(fixture.Storage), "the database is unchanged");
        Assert.DoesNotContain(entry => entry.Contains(".compact", StringComparison.Ordinal), Directory.EnumerateFileSystemEntries(fixture.Storage), "no staging file is left");
    }

    /// <summary>
    /// A compaction interrupted by the stop of the command exits with 1 and a warning, and the database stays as it was.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [TestCategory("AC10")]
    public async Task CompactCommandLogsInterruption()
    {
        // Arrange
        using var fixture = new BackendFixture();
        using var stop = new CancellationTokenSource();

        await CreateDatabaseAsync(fixture.Storage, true);

        var hashBefore = Hash(fixture.Storage);

        await stop.CancelAsync();

        // Act
        var code = await fixture.RunAsync(["compact"], new ServeHooks(), stop.Token);

        // Assert
        var entries = fixture.LogEntries().Where(entry => entry.GetValueOrDefault("msg") == "compact interrupted").ToList();

        Assert.AreEqual(1, code, "exit code");
        Assert.HasCount(1, entries, "one interruption line");
        Assert.AreEqual("WARN", entries[0].GetValueOrDefault("level"), "level");
        Assert.AreEqual(hashBefore, Hash(fixture.Storage), "the database is unchanged");
    }

    /// <summary>
    /// Computes the space the compaction needs: the size before plus one pointer-map page per <c>page_size / 5</c> pages, rounded up, and one page
    /// (plan, <c>DatabaseCompactor.NeededBytes</c>). For 20,533,248 bytes at 4,096: 5,013 pages, 7 map pages, 8 pages more.
    /// </summary>
    /// <param name="before">The size before</param>
    /// <returns>The bytes needed</returns>
    private static long Needed(long before)
    {
        var pagesPerMap = PageSize / 5;
        var mapPages = ((before / PageSize) + pagesPerMap - 1) / pagesPerMap;

        return before + (PageSize * (mapPages + 1));
    }

    /// <summary>
    /// Creates a line of the summary: the label padded to 21 characters, the size and the unit.
    /// </summary>
    /// <param name="label">The label</param>
    /// <param name="bytes">The size</param>
    /// <returns>The line</returns>
    private static string Row(string label, long bytes)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{label.PadRight(21)}{bytes} bytes\n");
    }

    /// <summary>
    /// Returns the size of the database file and its write-ahead log.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <returns>The size in bytes</returns>
    private static long DatabaseBytes(string directory)
    {
        var path = Path.Combine(directory, StorageLimits.FileName);
        var wal = new FileInfo($"{path}-wal");

        return new FileInfo(path).Length + (wal.Exists ? wal.Length : 0);
    }

    /// <summary>
    /// Returns the SHA-256 of the database file.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <returns>The hash as hexadecimal text</returns>
    private static string Hash(string directory)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, StorageLimits.FileName))));
    }

    /// <summary>
    /// Creates a closed database with free pages when asked to.
    /// </summary>
    /// <param name="create">Whether to create it</param>
    /// <param name="directory">The storage directory</param>
    /// <returns>A task that completes when the database exists</returns>
    private async Task CreateDatabaseIfAsync(bool create, string directory)
    {
        if (create)
        {
            await CreateDatabaseAsync(directory, true);
        }
    }

    /// <summary>
    /// Creates a closed database with free pages: a legacy one, whose WAL mode was set before the store first opened it so it is not in incremental
    /// vacuum mode, or a new one in incremental mode.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="legacy">Whether to create a legacy database</param>
    /// <returns>A task that completes when the database exists</returns>
    private async Task CreateDatabaseAsync(string directory, bool legacy)
    {
        if (legacy)
        {
            await ExecuteAsync(directory, "PRAGMA journal_mode=WAL; CREATE TABLE legacy_marker(x INTEGER); DROP TABLE legacy_marker;");
        }

        await using (await SqliteStore.OpenAsync(directory, TestContext.CancellationToken))
        {
            TestContext.WriteLine("the store created its schema");
        }

        await ExecuteAsync(directory, "CREATE TABLE filler(b BLOB); WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 200) INSERT INTO filler SELECT randomblob(4096) FROM n; DROP TABLE filler;");
    }

    /// <summary>
    /// Runs statements on the database of a store directory and closes the connection.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="sql">The statements</param>
    /// <returns>A task that completes when the statements ran</returns>
    private async Task ExecuteAsync(string directory, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(directory, StorageLimits.FileName)};Pooling=False");

        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statement is a test-owned literal passed by the calling test
        command.CommandText = sql;
#pragma warning restore CA2100

        await command.ExecuteNonQueryAsync(TestContext.CancellationToken);
    }

    /// <summary>
    /// Reads one value of the database of a store directory.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="sql">The query</param>
    /// <returns>A task that returns the value as text</returns>
    private async Task<string> ScalarAsync(string directory, string sql)
    {
        await using var connection = new SqliteConnection($"Data Source={Path.Combine(directory, StorageLimits.FileName)};Mode=ReadOnly;Pooling=False");

        await connection.OpenAsync(TestContext.CancellationToken);

        await using var command = connection.CreateCommand();

#pragma warning disable CA2100 // the statement is a test-owned literal passed by the calling test
        command.CommandText = sql;
#pragma warning restore CA2100

        return Convert.ToString(await command.ExecuteScalarAsync(TestContext.CancellationToken), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    #endregion // Methods
}