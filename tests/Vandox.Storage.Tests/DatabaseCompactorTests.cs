using System.Globalization;
using System.Runtime.Versioning;

using Microsoft.Data.Sqlite;

using Vandox.Core.IO;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for <see cref="DatabaseCompactor"/>
/// </summary>
[TestClass]
public class DatabaseCompactorTests
{
    #region Constants

    private const string AutoVacuum = "PRAGMA auto_vacuum";

    private const string CountRecords = "SELECT count(*) FROM records";

    private const string Outside = "outside";

    private const int RecordCount = 200;

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A database not in incremental vacuum mode is rewritten in that mode without free pages: it keeps its records, gets mode 0600, is smaller than before, and no staging file is left.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [OSCondition(OperatingSystems.Linux)]
    [SupportedOSPlatform("linux")]
    public async Task DatabaseCompactorConvertsAndShrinksLegacyDatabase()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        var owners = new List<string>();

        await CreateLegacyWithFreePagesAsync(storage.Path);

        var modeBefore = await MaintenanceSamples.ScalarAsync(path, AutoVacuum, TestContext.CancellationToken);
        var bytesBefore = MaintenanceSamples.DatabaseBytes(storage.Path);

        // Act
        var result = await DatabaseCompactor.CompactAsync(storage.Path,
                                                          _ => long.MaxValue,
                                                          file =>
                                                          {
                                                              owners.Add(file);

                                                              return true;
                                                          },
                                                          TestContext.CancellationToken);

        // Assert
        Assert.AreEqual("0", modeBefore, "the legacy database is not in incremental vacuum mode");
        Assert.AreEqual(CompactOutcome.Compacted, result.Outcome, "outcome");
        Assert.AreSequenceEqual([path], owners, "the owner of vandox.db is checked");
        Assert.AreEqual(bytesBefore, result.BytesBefore, "the size before is vandox.db and its -wal");
        Assert.AreEqual(new FileInfo(path).Length, result.BytesAfter, "the size after is the new vandox.db");
        Assert.IsLessThan(bytesBefore, result.BytesAfter, "the free pages are gone");
        Assert.AreEqual("2", await MaintenanceSamples.ScalarAsync(path, AutoVacuum, TestContext.CancellationToken), "the database is in incremental vacuum mode");
        Assert.AreEqual("0", await MaintenanceSamples.ScalarAsync(path, "PRAGMA freelist_count", TestContext.CancellationToken), "the database has no free page");
        Assert.AreEqual("ok", await MaintenanceSamples.IntegrityAsync(path, TestContext.CancellationToken), "the database passes the integrity check");
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "mode of the new database file");
        AssertNoStaging(storage.Path);

        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        Assert.AreEqual(RecordCount.ToString(CultureInfo.InvariantCulture), await MaintenanceSamples.ScalarAsync(path, CountRecords, TestContext.CancellationToken), "the records are kept");
        Assert.IsTrue((await store.VacuumStateAsync(TestContext.CancellationToken)).Incremental, "the store reports incremental vacuum mode");
    }

    /// <summary>
    /// A database already in incremental vacuum mode is reported and left byte for byte unchanged, also when the owner is unknown.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task DatabaseCompactorLeavesIncrementalDatabaseUnchanged()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);

        await using (var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken))
        {
            await MaintenanceSamples.WriteRecordsAsync(store, RecordCount, TestContext.CancellationToken);
        }

        SqliteConnection.ClearAllPools();

        var hash = MaintenanceSamples.Hash(path);

        // Act
        var result = await DatabaseCompactor.CompactAsync(storage.Path, _ => long.MaxValue, _ => null, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(CompactOutcome.AlreadyIncremental, result.Outcome, "outcome");
        Assert.AreEqual(hash, MaintenanceSamples.Hash(path), "vandox.db is unchanged");
        AssertNoStaging(storage.Path);
    }

    /// <summary>
    /// While a store holds the database open, even idle, the compaction fails as busy after the busy timeout and leaves the file unchanged.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task DatabaseCompactorRefusesWhileStoreIsOpen()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);

        await CreateLegacyWithFreePagesAsync(storage.Path);

        await using var store = await SqliteStore.OpenAsync(storage.Path, TestContext.CancellationToken);

        await store.PingAsync(TestContext.CancellationToken);

        var hash = MaintenanceSamples.Hash(path);

        // Act
        var exception = await Assert.ThrowsExactlyAsync<StoreException>(() => DatabaseCompactor.CompactAsync(storage.Path, _ => long.MaxValue, _ => true, TestContext.CancellationToken), "busy database");

        // Assert
        Assert.IsTrue(exception.IsBusy, "the error is a busy database");
        Assert.AreEqual(hash, MaintenanceSamples.Hash(path), "vandox.db is unchanged");
        AssertNoStaging(storage.Path);
    }

    /// <summary>
    /// The compaction is refused below the space it needs and with unknown free space, leaving the database unchanged, and runs at exactly that space; a stale staging file and its <c>-journal</c> are removed before the free space is read.
    /// </summary>
    /// <param name="row">The free space offered: <c>short</c> (one byte below), <c>unknown</c>, <c>exact</c>, or <c>stale</c> (exact once the stale files are gone, one byte short before)</param>
    /// <param name="outcome">The expected outcome</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow("short", CompactOutcome.NotEnoughSpace)]
    [DataRow("unknown", CompactOutcome.NotEnoughSpace)]
    [DataRow("exact", CompactOutcome.Compacted)]
    [DataRow("stale", CompactOutcome.Compacted)]
    public async Task DatabaseCompactorRefusesBelowNeededSpace(string row, CompactOutcome outcome)
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        var staging = Path.Combine(storage.Path, MaintenanceSamples.CompactStaging);

        await CreateLegacyWithFreePagesAsync(storage.Path);

        if (row == "stale")
        {
            await File.WriteAllBytesAsync(staging, new byte[4096], TestContext.CancellationToken);
            await File.WriteAllBytesAsync(staging + MaintenanceSamples.JournalSuffix, new byte[512], TestContext.CancellationToken);
        }

        var hash = MaintenanceSamples.Hash(path);
        var bytesBefore = MaintenanceSamples.DatabaseBytes(storage.Path);
        var need = DatabaseCompactor.NeededBytes(bytesBefore, 4096);
        long? available = row switch
                          {
                              "short" => need - 1,
                              "unknown" => null,
                              _ => need
                          };

        // Act
        var result = await DatabaseCompactor.CompactAsync(storage.Path, _ => File.Exists(staging) || File.Exists(staging + MaintenanceSamples.JournalSuffix) ? need - 1 : available, _ => true, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(outcome, result.Outcome, $"outcome with {row} space");
        Assert.AreEqual(bytesBefore, result.BytesBefore, "the size before");
        Assert.AreEqual(need, result.BytesNeeded, "the space needed");
        Assert.AreEqual(available, result.BytesAvailable, "the free space read");
        Assert.IsTrue(outcome == CompactOutcome.Compacted || hash == MaintenanceSamples.Hash(path), "a refused compaction leaves vandox.db unchanged");
        Assert.AreEqual(outcome == CompactOutcome.Compacted ? "2" : "0", await MaintenanceSamples.ScalarAsync(path, AutoVacuum, TestContext.CancellationToken), "the vacuum mode after the call");
        AssertNoStaging(storage.Path);
    }

    /// <summary>
    /// The space needed is the size before plus one pointer-map page per <c>page_size / 5</c> pages, rounded up, and one page; for the measured file of 20,533,248 bytes that is at least the 7 pages the copy added.
    /// </summary>
    /// <param name="bytesBefore">The size of the database file and its write-ahead log</param>
    /// <param name="pageSize">The page size</param>
    /// <param name="expected">The expected need</param>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow(20533248L, 4096L, 20566016L)]
    [DataRow(4096L, 4096L, 12288L)]
    [DataRow(3354624L, 4096L, 3362816L)]
    [DataRow(3358720L, 4096L, 3371008L)]
    [DataRow(49232L, 4096L, 57424L)]
    [DataRow(1024L, 1024L, 3072L)]
    [DataRow(859045888L, 65536L, 859242496L)]
    public void DatabaseCompactorNeededBytesCountsPointerMapPages(long bytesBefore, long pageSize, long expected)
    {
        // Hand calculation of the rows: one pointer-map page covers page_size / 5 pages (819 at 4,096; 204 at 1,024; 13,107 at 65,536).
        // 20,533,248 / 4,096 = 5,013 pages; 5,013 / 819 = 6.12 -> 7 map pages, + 1 = 8 pages = 32,768 bytes (the measured copy added 7).
        // 4,096: 1 page -> 1 map page, + 1 = 2 pages = 8,192 bytes. 3,354,624: 819 pages fill one map page -> 1, + 1 = 8,192 bytes.
        // 3,358,720: 820 pages -> 2 map pages, + 1 = 3 pages = 12,288 bytes. 49,232 (10 pages and a -wal of 8,272 bytes): 12.02 pages -> 1, + 1 = 8,192 bytes.
        // 1,024 at 1,024: 1 page -> 1, + 1 = 2,048 bytes. 859,045,888 at 65,536: 13,108 pages / 13,107 -> 2, + 1 = 3 pages = 196,608 bytes.

        // Act
        var need = DatabaseCompactor.NeededBytes(bytesBefore, pageSize);

        // Assert
        Assert.AreEqual(expected, need, $"NeededBytes({bytesBefore}, {pageSize})");
        Assert.IsGreaterThanOrEqualTo(bytesBefore + (2 * pageSize), need, "at least one map page and one page more than the size before");
    }

    /// <summary>
    /// A file that belongs to another user is refused before anything is written.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task DatabaseCompactorRefusesOtherOwner()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);
        var owners = new List<string>();

        await CreateLegacyWithFreePagesAsync(storage.Path);

        var hash = MaintenanceSamples.Hash(path);
        var names = MaintenanceSamples.Names(storage.Path);

        // Act
        var result = await DatabaseCompactor.CompactAsync(storage.Path,
                                                          _ => long.MaxValue,
                                                          file =>
                                                          {
                                                              owners.Add(file);

                                                              return false;
                                                          },
                                                          TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(CompactOutcome.WrongOwner, result.Outcome, "outcome");
        Assert.AreSequenceEqual([path], owners, "the owner of vandox.db is checked");
        Assert.AreEqual(hash, MaintenanceSamples.Hash(path), "vandox.db is unchanged");
        Assert.AreSequenceEqual(names, MaintenanceSamples.Names(storage.Path), "no file is created or removed");
    }

    /// <summary>
    /// A checkpoint completed only when its first column is 0 and the <c>-wal</c> is absent or empty.
    /// </summary>
    /// <param name="busy">The first column of the checkpoint result</param>
    /// <param name="walBytes">The size of the <c>-wal</c>, or <c>null</c> when absent</param>
    /// <param name="expected">Whether the checkpoint completed</param>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow(0L, null, true)]
    [DataRow(0L, 0L, true)]
    [DataRow(1L, null, false)]
    [DataRow(1L, 0L, false)]
    [DataRow(0L, 1L, false)]
    [DataRow(0L, 4152L, false)]
    [DataRow(1L, 4152L, false)]
    public void DatabaseCompactorCheckpointCompletedOnlyWithEmptyWal(long busy, long? walBytes, bool expected)
    {
        // Act
        var completed = DatabaseCompactor.CheckpointCompleted(busy, walBytes);

        // Assert
        Assert.AreEqual(expected, completed, $"CheckpointCompleted({busy}, {walBytes?.ToString(CultureInfo.InvariantCulture) ?? "null"})");
    }

    /// <summary>
    /// A link in place of <c>vandox.db</c>, of its <c>-wal</c> or of the staging file, and a missing database, fail without following the link, without changing its target and without creating a file.
    /// </summary>
    /// <param name="layout">The entry in the way</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    [OSCondition(OperatingSystems.Linux)]
    [DataRow("database link")]
    [DataRow("wal link")]
    [DataRow("staging link")]
    [DataRow("missing")]
    public async Task DatabaseCompactorRefusesLinks(string layout)
    {
        // Arrange
        using var storage = new TempDirectory();
        using var outside = new TempDirectory();
        var outsideDatabase = Path.Combine(outside.Path, StorageLimits.FileName);
        var outsideFile = Path.Combine(outside.Path, Outside);

        await CreateLegacyWithFreePagesAsync(outside.Path);
        await File.WriteAllTextAsync(outsideFile, Outside, TestContext.CancellationToken);
        await PlantAsync(storage.Path, outside.Path, layout);

        var names = KeptNames(storage.Path);
        var outsideHash = MaintenanceSamples.Hash(outsideDatabase);

        // Act
        await Assert.ThrowsExactlyAsync<StoreException>(() => DatabaseCompactor.CompactAsync(storage.Path, _ => long.MaxValue, _ => true, TestContext.CancellationToken), $"{layout} is refused");

        // Assert
        Assert.AreSequenceEqual(names, KeptNames(storage.Path), "no entry is created or removed, links included");
        Assert.AreEqual(outsideHash, MaintenanceSamples.Hash(outsideDatabase), "the database outside is unchanged");
        Assert.AreEqual(Outside, await File.ReadAllTextAsync(outsideFile, TestContext.CancellationToken), "the file outside is unchanged");
        Assert.AreEqual("0", await MaintenanceSamples.ScalarAsync(outsideDatabase, AutoVacuum, TestContext.CancellationToken), "the database outside is not converted");
    }

    /// <summary>
    /// A database that fails the integrity check of its copy is refused as <see cref="CompactOutcome.CheckFailed"/>: the file stays byte for byte as it was and no staging file is left.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC7")]
    public async Task DatabaseCompactorRefusesWhenCopyFailsCheck()
    {
        // Arrange
        using var storage = new TempDirectory();
        var path = Path.Combine(storage.Path, StorageLimits.FileName);

        await CreateLegacyWithFreePagesAsync(storage.Path);
        await MaintenanceSamples.BreakIntegrityAsync(path, TestContext.CancellationToken);

        SqliteConnection.ClearAllPools();

        var hash = MaintenanceSamples.Hash(path);

        // Act
        var result = await DatabaseCompactor.CompactAsync(storage.Path, _ => long.MaxValue, _ => true, TestContext.CancellationToken);

        // Assert
        Assert.AreEqual(CompactOutcome.CheckFailed, result.Outcome, "outcome");
        Assert.AreEqual(hash, MaintenanceSamples.Hash(path), "vandox.db is unchanged");
        Assert.AreEqual("0", await MaintenanceSamples.ScalarAsync(path, AutoVacuum, TestContext.CancellationToken), "the database is not converted");
        AssertNoStaging(storage.Path);
    }

    /// <summary>
    /// Lists the entries of the storage directory except the regular <c>-wal</c> and <c>-shm</c> files SQLite itself creates and removes.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <returns>The names, sorted</returns>
    private static List<string> KeptNames(string directory)
    {
        return [
                   .. MaintenanceSamples.Names(directory)
                                        .Where(name => (name.EndsWith("-wal", StringComparison.Ordinal) || name.EndsWith("-shm", StringComparison.Ordinal)) == false
                                                       || FileProbe.GetKind(Path.Combine(directory, name), followLinks: false) != FileKind.Regular)
               ];
    }

    /// <summary>
    /// Asserts that neither the staging file of <c>compact</c> nor its journal exists.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    private static void AssertNoStaging(string directory)
    {
        var staging = Path.Combine(directory, MaintenanceSamples.CompactStaging);

        Assert.AreEqual(FileKind.Missing, FileProbe.GetKind(staging, followLinks: false), "no staging file is left");
        Assert.AreEqual(FileKind.Missing, FileProbe.GetKind(staging + MaintenanceSamples.JournalSuffix, followLinks: false), "no journal of the staging file is left");
    }

    /// <summary>
    /// Creates a legacy database with records and free pages and closes it.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <returns>A task that completes when the database is closed</returns>
    private async Task CreateLegacyWithFreePagesAsync(string directory)
    {
        await MaintenanceSamples.CreateLegacyAsync(directory, TestContext.CancellationToken);

        await using (var store = await SqliteStore.OpenAsync(directory, TestContext.CancellationToken))
        {
            await MaintenanceSamples.WriteRecordsAsync(store, RecordCount, TestContext.CancellationToken);
            await MaintenanceSamples.FreePagesAsync(Path.Combine(directory, StorageLimits.FileName), 300, TestContext.CancellationToken);
        }

        SqliteConnection.ClearAllPools();
    }

    /// <summary>
    /// Plants the entry of a layout in the storage directory.
    /// </summary>
    /// <param name="directory">The storage directory</param>
    /// <param name="outsideDirectory">The directory outside with a database and a file</param>
    /// <param name="layout">The layout</param>
    /// <returns>A task that completes when the entries exist</returns>
    private async Task PlantAsync(string directory, string outsideDirectory, string layout)
    {
        var path = Path.Combine(directory, StorageLimits.FileName);

        switch (layout)
        {
            case "database link":
                {
                    File.CreateSymbolicLink(path, Path.Combine(outsideDirectory, StorageLimits.FileName));
                }
                break;

            case "wal link":
                {
                    await CreateLegacyWithFreePagesAsync(directory);
                    File.CreateSymbolicLink($"{path}-wal", Path.Combine(outsideDirectory, Outside));
                }
                break;

            case "staging link":
                {
                    await CreateLegacyWithFreePagesAsync(directory);
                    File.CreateSymbolicLink(Path.Combine(directory, MaintenanceSamples.CompactStaging), Path.Combine(outsideDirectory, Outside));
                }
                break;
        }
    }

    #endregion // Methods
}