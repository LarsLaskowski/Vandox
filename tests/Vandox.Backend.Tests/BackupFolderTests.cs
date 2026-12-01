using System.Runtime.Versioning;

using Vandox.Backend.Maintenance;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="BackupFolder"/>
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public class BackupFolderTests
{
    #region Constants

    /// <summary>
    /// The content of the file outside the directory that links point at.
    /// </summary>
    private const string OutsideContent = "outside";

    /// <summary>
    /// The time of the scans.
    /// </summary>
    private static readonly DateTimeOffset _now = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);

    #endregion // Constants

    #region Fields

    /// <summary>
    /// The temporary folder of the test.
    /// </summary>
    private string _root = string.Empty;

    #endregion // Fields

    #region Properties

    /// <summary>
    /// Gets the backup directory.
    /// </summary>
    private string Backups => Path.Combine(_root, "backups");

    /// <summary>
    /// Gets the file outside the backup directory that links point at.
    /// </summary>
    private string Outside => Path.Combine(_root, "outside.txt");

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Creates the backup directory and the outside file.
    /// </summary>
    [TestInitialize]
    public void Initialize()
    {
        _root = Path.Combine(Path.GetTempPath(), $"vandox-backup-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Backups);
        File.WriteAllText(Outside, OutsideContent);
    }

    /// <summary>
    /// Deletes the folders.
    /// </summary>
    [TestCleanup]
    public void Cleanup()
    {
        Directory.Delete(_root, true);
    }

    /// <summary>
    /// A backup is named after its time in UTC to the second, its temporary file adds <c>.tmp</c>, and a backup name parses back to its time in UTC.
    /// </summary>
    [TestMethod]
    [TestCategory("AC1")]
    public void BackupFolderNamesParseAndFormat()
    {
        // Arrange
        var createdAt = new DateTimeOffset(2026, 10, 1, 12, 0, 5, TimeSpan.FromHours(2));

        // Act
        var name = BackupFolder.FileName(createdAt);
        var temporary = BackupFolder.TemporaryName(createdAt);
        var parsed = BackupFolder.TryParseName("vandox-20261001T100005Z.db", out var parsedAt);

        // Assert
        Assert.AreEqual("vandox-20261001T100005Z.db", name, "the name in UTC");
        Assert.AreEqual("vandox-20261001T100005Z.db.tmp", temporary, "the temporary name");
        Assert.IsTrue(parsed, "a backup name parses");
        Assert.AreEqual(new DateTimeOffset(2026, 10, 1, 10, 0, 5, TimeSpan.Zero), parsedAt, "the time in the name");
        Assert.AreEqual(TimeSpan.Zero, parsedAt.Offset, "the time is in UTC");
    }

    /// <summary>
    /// A name that is not exactly a backup name, or names no valid time, is not a backup name.
    /// </summary>
    /// <param name="name">The name</param>
    [TestMethod]
    [TestCategory("AC3")]
    [DataRow("")]
    [DataRow("vandox-20261001T100005Z.db.tmp")]
    [DataRow("vandox-20261001T100005Z.db-journal")]
    [DataRow("Vandox-20261001T100005Z.db")]
    [DataRow("xvandox-20261001T100005Z.db")]
    [DataRow("vandox-20261001T100005.db")]
    [DataRow("vandox-20261001T100005Z.db ")]
    [DataRow("vandox-20261001T100005Z.db\n")]
    [DataRow("vandox-2026101T1000005Z.db")]
    [DataRow("vandox-20261301T100005Z.db")]
    [DataRow("vandox-20261001T250005Z.db")]
    [DataRow("vandox-20260230T100005Z.db")]
    [DataRow("vandox-+2026101T100005Z.db")]
    public void BackupFolderTryParseNameRefusesOtherNames(string name)
    {
        // Act
        var parsed = BackupFolder.TryParseName(name, out _);

        // Assert
        Assert.IsFalse(parsed, "not a backup name");
    }

    /// <summary>
    /// A scan counts a backup named at most 5 minutes ahead of now and lists one named later as in the future; the newest backup is the newest that
    /// counts.
    /// </summary>
    [TestMethod]
    [TestCategory("AC11")]
    public void BackupFolderScanIgnoresFutureNames()
    {
        // Arrange
        Place("vandox-20261001T090000Z.db", "ab");
        Place("vandox-20261001T100500Z.db", "abc");
        Place("vandox-20261001T100501Z.db", "abcd");

        // Act
        var scan = BackupFolder.Scan(Backups, _now);

        // Assert
        Assert.AreSequenceEqual(["vandox-20261001T090000Z.db", "vandox-20261001T100500Z.db"], scan.Backups.Select(file => file.Name).Order(StringComparer.Ordinal).ToList(), "the backups that count");
        Assert.AreSequenceEqual(["vandox-20261001T100501Z.db"], scan.Future.ToList(), "the backup in the future");
        Assert.IsNotNull(scan.Newest, "a newest backup");
        Assert.AreEqual("vandox-20261001T100500Z.db", scan.Newest.Name, "the newest backup that counts");
        Assert.AreEqual(_now.AddMinutes(5), scan.Newest.CreatedAt, "its time");
        Assert.AreEqual(3L, scan.Newest.Bytes, "its size");
    }

    /// <summary>
    /// A scan reads the one directory without recursion and keeps only regular files, never links or directories, as backups and as stale temporary files;
    /// other names are ignored.
    /// </summary>
    [TestMethod]
    [TestCategory("AC3")]
    [TestCategory("AC4")]
    public void BackupFolderScanKeepsRegularFilesOnly()
    {
        // Arrange
        Place("vandox-20261001T080000Z.db", "abcde");
        Place("vandox-20261001T070000Z.db.tmp", "partial");
        Place("vandox-20261001T060000Z.db.tmp-journal", "journal");
        Place("vandox.db", "database");
        Place("notes.txt", "notes");
        Link("vandox-20261001T090000Z.db");
        Link("vandox-20261001T090500Z.db.tmp");
        Directory.CreateDirectory(Path.Combine(Backups, "vandox-20261001T091000Z.db"));
        Directory.CreateDirectory(Path.Combine(Backups, "vandox-20261001T091500Z.db.tmp"));
        Directory.CreateDirectory(Path.Combine(Backups, "sub"));
        File.WriteAllText(Path.Combine(Backups, "sub", "vandox-20261001T092000Z.db"), "nested");

        // Act
        var scan = BackupFolder.Scan(Backups, _now);

        // Assert
        Assert.AreSequenceEqual(["vandox-20261001T080000Z.db"], scan.Backups.Select(file => file.Name).ToList(), "only the regular backup file");
        Assert.AreEqual(5L, scan.Backups[0].Bytes, "its size");
        Assert.AreSequenceEqual(["vandox-20261001T070000Z.db.tmp"], scan.Stale.ToList(), "only the regular temporary file is stale");
        Assert.IsEmpty(scan.Future, "nothing in the future");
    }

    /// <summary>
    /// Rotation deletes the oldest regular backups beyond the number to keep and touches nothing else: no future backup, no link or directory under a
    /// backup name, no other name, and nothing a link points at.
    /// </summary>
    [TestMethod]
    [TestCategory("AC3")]
    public void BackupFolderRotateKeepsNewestAndTouchesNoOtherFile()
    {
        // Arrange
        for (var hours = 1; hours <= 5; hours++)
        {
            Place(Name(_now.AddHours(-hours)), "backup");
        }

        Place(Name(_now.AddHours(1)), "future");
        Place("notes.txt", "notes");
        Place("vandox.db", "database");
        Place("vandox-20261001T000000Z.db.bak", "other");
        Link(Name(_now.AddHours(-10)));
        Directory.CreateDirectory(Path.Combine(Backups, Name(_now.AddHours(-20))));

        var scan = BackupFolder.Scan(Backups, _now);

        // Act
        var deleted = BackupFolder.Rotate(Backups, scan, 2);

        // Assert
        string[] expected = [Name(_now.AddHours(-1)), Name(_now.AddHours(-2)), Name(_now.AddHours(1)), "notes.txt", "vandox.db", "vandox-20261001T000000Z.db.bak", Name(_now.AddHours(-10)), Name(_now.AddHours(-20))];

        Assert.AreEqual(3, deleted, "the three oldest regular backups are deleted");
        Assert.AreSequenceEqual(expected.Order(StringComparer.Ordinal).ToList(), Names(), "the two newest, the future backup, the other names, the link and the directory stay");
        Assert.AreEqual(Outside, new FileInfo(Path.Combine(Backups, Name(_now.AddHours(-10)))).LinkTarget, "the link stays a link");
        Assert.AreEqual(OutsideContent, File.ReadAllText(Outside), "the target of the link is untouched");
    }

    /// <summary>
    /// A backup that is swapped for a link after the scan is checked again before its deletion and left in place, with the file it points at.
    /// </summary>
    [TestMethod]
    [TestCategory("AC3")]
    public void BackupFolderRotateSkipsBackupSwappedForLink()
    {
        // Arrange
        for (var hours = 1; hours <= 3; hours++)
        {
            Place(Name(_now.AddHours(-hours)), "backup");
        }

        var scan = BackupFolder.Scan(Backups, _now);
        var swapped = Name(_now.AddHours(-3));

        File.Delete(Path.Combine(Backups, swapped));
        Link(swapped);

        // Act
        BackupFolder.Rotate(Backups, scan, 1);

        // Assert
        Assert.AreSequenceEqual(new[] { Name(_now.AddHours(-1)), swapped }.Order(StringComparer.Ordinal).ToList(), Names(), "the newest backup and the link stay, the other old backup is deleted");
        Assert.AreEqual(Outside, new FileInfo(Path.Combine(Backups, swapped)).LinkTarget, "the link stays a link");
        Assert.AreEqual(OutsideContent, File.ReadAllText(Outside), "the target of the link is untouched");
    }

    /// <summary>
    /// The stale temporary files of a scan are removed when they are regular files; a link or directory under a temporary name, a file swapped for a link
    /// after the scan and names of other patterns stay.
    /// </summary>
    [TestMethod]
    [TestCategory("AC4")]
    public void BackupFolderRemovesStaleTemporaryFilesNotLinks()
    {
        // Arrange
        Place("vandox-20261001T070000Z.db.tmp", "partial");
        Place("vandox-20261001T071000Z.db.tmp", "partial");
        Place("vandox-20261001T072000Z.db.tmp-journal", "journal");
        Link("vandox-20261001T073000Z.db.tmp");
        Directory.CreateDirectory(Path.Combine(Backups, "vandox-20261001T074000Z.db.tmp"));

        var scan = BackupFolder.Scan(Backups, _now);

        File.Delete(Path.Combine(Backups, "vandox-20261001T071000Z.db.tmp"));
        Link("vandox-20261001T071000Z.db.tmp");

        // Act
        BackupFolder.RemoveStale(Backups, scan);

        // Assert
        string[] expected = ["vandox-20261001T071000Z.db.tmp", "vandox-20261001T072000Z.db.tmp-journal", "vandox-20261001T073000Z.db.tmp", "vandox-20261001T074000Z.db.tmp"];

        Assert.AreSequenceEqual(expected.ToList(), Names(), "only the regular stale file is removed");
        Assert.AreEqual(Outside, new FileInfo(Path.Combine(Backups, "vandox-20261001T071000Z.db.tmp")).LinkTarget, "the file swapped for a link stays a link");
        Assert.AreEqual(OutsideContent, File.ReadAllText(Outside), "the target of the links is untouched");
    }

    /// <summary>
    /// The temporary file is created exclusively with mode 0600 and written through its stream; an existing file or a link at its name is refused and
    /// the file the link points at stays untouched.
    /// </summary>
    [TestMethod]
    [TestCategory("AC1")]
    [TestCategory("AC4")]
    [SupportedOSPlatform("linux")]
    public void BackupFolderCreateTemporaryIsExclusiveWithMode0600()
    {
        // Arrange
        const string name = "vandox-20261001T100000Z.db.tmp";
        const string linked = "vandox-20261001T100001Z.db.tmp";

        Link(linked);

        // Act
        using (var stream = BackupFolder.CreateTemporary(Backups, name))
        {
            stream.WriteByte(42);
        }

        var again = Assert.Throws<IOException>(() => BackupFolder.CreateTemporary(Backups, name), "an existing file is refused");
        var throughLink = Assert.Throws<IOException>(() => BackupFolder.CreateTemporary(Backups, linked), "a link is refused");

        // Assert
        var path = Path.Combine(Backups, name);

        Assert.IsNotNull(again, "the existing file is refused");
        Assert.IsNotNull(throughLink, "the link is refused");
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path), "mode 0600");
        Assert.AreSequenceEqual(new byte[] { 42 }, File.ReadAllBytes(path), "the byte written through the stream");
        Assert.AreEqual(OutsideContent, File.ReadAllText(Outside), "the target of the link is untouched");
    }

    /// <summary>
    /// Builds the name of a backup the way the plan names it.
    /// </summary>
    /// <param name="createdAt">The time</param>
    /// <returns>The name</returns>
    private static string Name(DateTimeOffset createdAt)
    {
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"vandox-{createdAt.UtcDateTime:yyyyMMdd'T'HHmmss}Z.db");
    }

    /// <summary>
    /// Places a regular file into the backup directory.
    /// </summary>
    /// <param name="name">The name</param>
    /// <param name="content">The content</param>
    private void Place(string name, string content)
    {
        File.WriteAllText(Path.Combine(Backups, name), content);
    }

    /// <summary>
    /// Places a link to the outside file into the backup directory.
    /// </summary>
    /// <param name="name">The name</param>
    private void Link(string name)
    {
        File.CreateSymbolicLink(Path.Combine(Backups, name), Outside);
    }

    /// <summary>
    /// Lists the names of the entries of the backup directory, sorted.
    /// </summary>
    /// <returns>The names</returns>
    private List<string> Names()
    {
        return [.. Directory.EnumerateFileSystemEntries(Backups).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];
    }

    #endregion // Methods
}