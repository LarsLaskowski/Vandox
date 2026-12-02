using System.Diagnostics;
using System.Runtime.Versioning;

using Vandox.Core.IO;

namespace Vandox.Core.Tests;

/// <summary>
/// Tests for <see cref="FileProbe"/>
/// </summary>
[TestClass]
[OSCondition(OperatingSystems.Linux)]
public class FileProbeTests
{
    #region Methods

    /// <summary>
    /// The kind of regular files, directories, links and missing entries is reported.
    /// </summary>
    [TestMethod]
    public void FileProbeGetKindReportsKinds()
    {
        // Arrange
        using var directory = new TempDirectory();
        var file = directory.Write("file.txt", "x");
        var link = Path.Combine(directory.Path, "link");

        File.CreateSymbolicLink(link, file);

        // Act
        var regular = FileProbe.GetKind(file, true);
        var folder = FileProbe.GetKind(directory.Path, true);
        var missing = FileProbe.GetKind(Path.Combine(directory.Path, "nothing"), true);
        var belowFile = FileProbe.GetKind(Path.Combine(file, "below"), true);
        var followed = FileProbe.GetKind(link, true);
        var notFollowed = FileProbe.GetKind(link, false);

        // Assert
        Assert.AreEqual(FileKind.Regular, regular, "regular file");
        Assert.AreEqual(FileKind.Directory, folder, "directory");
        Assert.AreEqual(FileKind.Missing, missing, "missing entry");
        Assert.AreEqual(FileKind.Missing, belowFile, "entry below a file");
        Assert.AreEqual(FileKind.Regular, followed, "link followed");
        Assert.AreEqual(FileKind.Symlink, notFollowed, "link not followed");
    }

    /// <summary>
    /// Special files are not regular files.
    /// </summary>
    [TestMethod]
    public void FileProbeGetKindReportsDeviceAndFifoAsOther()
    {
        // Arrange
        using var directory = new TempDirectory();
        var fifo = Path.Combine(directory.Path, "fifo");

        // Act
        var device = FileProbe.GetKind("/dev/null", true);
        var made = MakeFifo(fifo);
        var kind = made ? FileProbe.GetKind(fifo, true) : FileKind.Other;

        // Assert
        Assert.AreEqual(FileKind.Other, device, "device");
        Assert.AreEqual(FileKind.Other, kind, "FIFO");
    }

    /// <summary>
    /// A regular file is opened and read; a link in the last element is followed only when asked.
    /// </summary>
    [TestMethod]
    public void FileProbeOpenRegularOpensFileAndRefusesLinkWhenNotFollowing()
    {
        // Arrange
        using var directory = new TempDirectory();
        var file = directory.Write("file.txt", "content");
        var link = Path.Combine(directory.Path, "link");

        File.CreateSymbolicLink(link, file);

        // Act
        using var stream = FileProbe.OpenRegular(file, false);
        using var followed = FileProbe.OpenRegular(link, true);
        var text = new StreamReader(stream).ReadToEnd();

        // Assert
        Assert.AreEqual("content", text, "content of the file");
        Assert.IsTrue(followed.CanRead, "a link is followed when asked");
        Assert.ThrowsExactly<SafeIoException>(() => FileProbe.OpenRegular(link, false), "a link is refused when not following");
    }

    /// <summary>
    /// A FIFO is refused without blocking, and so are a device and a directory.
    /// </summary>
    [TestMethod]
    public void FileProbeOpenRegularRefusesSpecialFiles()
    {
        // Arrange
        using var directory = new TempDirectory();
        var fifo = Path.Combine(directory.Path, "fifo");

        // Act and Assert
        Assert.ThrowsExactly<SafeIoException>(() => FileProbe.OpenRegular("/dev/null", true), "device");
        Assert.ThrowsExactly<SafeIoException>(() => FileProbe.OpenRegular(Path.Combine(directory.Path, "missing"), true), "missing file");

        if (MakeFifo(fifo))
        {
            Assert.ThrowsExactly<SafeIoException>(() => FileProbe.OpenRegular(fifo, true), "FIFO");
        }
    }

    /// <summary>
    /// The type and the size of an open file are reported.
    /// </summary>
    [TestMethod]
    public void FileProbeGetKindOfHandleReportsSize()
    {
        // Arrange
        using var directory = new TempDirectory();
        var file = directory.Write("file.txt", "12345");
        using var stream = FileProbe.OpenRegular(file, true);

        // Act
        var kind = FileProbe.GetKind(stream.SafeFileHandle, out var size);

        // Assert
        Assert.AreEqual(FileKind.Regular, kind, "kind");
        Assert.AreEqual(5L, size, "size");
        Assert.IsTrue(FileProbe.IsPrecise, "the precise probe is available on Linux");
    }

    /// <summary>
    /// Entries of one file system report the same device, a separate file system another one, a link is not followed and a missing path is unknown.
    /// </summary>
    [TestMethod]
    [TestCategory("AC10")]
    [TestCategory("AC11")]
    public void FileProbeGetDeviceComparesFileSystems()
    {
        // Arrange
        using var directory = new TempDirectory();
        var file = directory.Write("file.txt", "x");
        var link = Path.Combine(directory.Path, "link");

        File.CreateSymbolicLink(link, "/proc");

        // Act
        var folder = FileProbe.GetDevice(directory.Path);
        var inside = FileProbe.GetDevice(file);
        var linked = FileProbe.GetDevice(link);
        var proc = FileProbe.GetDevice("/proc");
        var missing = FileProbe.GetDevice(Path.Combine(directory.Path, "missing"));

        // Assert
        Assert.IsNotNull(folder, "the device of the directory is known");
        Assert.AreEqual(folder, inside, "a file in the directory is on the same device");
        Assert.AreNotEqual(folder, proc, "/proc is a file system of its own");
        Assert.AreEqual(folder, linked, "a link is not followed: its own device, not that of /proc");
        Assert.IsNull(missing, "a missing path has no device");
    }

    /// <summary>
    /// The owner of an entry is the user <c>stat</c> reports, without following a link, and a file the process creates belongs to its effective user.
    /// </summary>
    [TestMethod]
    [TestCategory("AC7")]
    [TestCategory("AC10")]
    public void FileProbeGetOwnerIsEffectiveUser()
    {
        // Arrange
        using var directory = new TempDirectory();
        var file = directory.Write("file.txt", "x");
        var other = directory.Write("other.txt", "x");
        var link = Path.Combine(directory.Path, "link");
        var changed = Run("chown", $"4242 {other}").ExitCode == 0;

        File.CreateSymbolicLink(link, other);

        // Act
        var user = FileProbe.GetEffectiveUserId();
        var owner = FileProbe.GetOwner(file);
        var root = FileProbe.GetOwner("/");
        var linked = FileProbe.GetOwner(link);
        var otherOwner = FileProbe.GetOwner(other);
        var missing = FileProbe.GetOwner(Path.Combine(directory.Path, "missing"));

        // Assert
        Assert.AreEqual(ParseId(Run("id", "-u").Output), user, "the effective user is the one id -u reports");
        Assert.AreEqual(user, owner, "a file the process created belongs to its effective user");
        Assert.AreEqual(StatOwner("/"), root, "the owner of / is the one stat reports");
        Assert.AreEqual(user, linked, "a link is not followed: the owner of the link itself");
        Assert.AreEqual(changed ? 4242L : user, otherOwner, "the owner of a file given to another user (when the process may change it)");
        Assert.AreEqual(StatOwner(other), otherOwner, "the owner of the other file is the one stat reports");
        Assert.IsNull(missing, "a missing path has no owner");
    }

    /// <summary>
    /// A path names the file behind an open handle only while it is that regular file itself: not after a swap, not through a link, not as a directory or a missing entry.
    /// </summary>
    [TestMethod]
    [TestCategory("AC1")]
    [TestCategory("AC4")]
    public void FileProbeIsSameFileMatchesOnlyTheOpenFile()
    {
        // Arrange
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "temp.db");
        var moved = Path.Combine(directory.Path, "moved.db");
        var link = Path.Combine(directory.Path, "link.db");
        var other = directory.Write("other.db", "x");
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);

        // Act
        var same = FileProbe.IsSameFile(path, stream.SafeFileHandle);
        var otherFile = FileProbe.IsSameFile(other, stream.SafeFileHandle);
        var folder = FileProbe.IsSameFile(directory.Path, stream.SafeFileHandle);

        File.Move(path, moved);
        File.WriteAllText(path, "swapped");
        File.CreateSymbolicLink(link, moved);

        var swapped = FileProbe.IsSameFile(path, stream.SafeFileHandle);
        var renamed = FileProbe.IsSameFile(moved, stream.SafeFileHandle);
        var linked = FileProbe.IsSameFile(link, stream.SafeFileHandle);
        var missing = FileProbe.IsSameFile(Path.Combine(directory.Path, "missing.db"), stream.SafeFileHandle);

        // Assert
        Assert.IsTrue(same, "the path of the open file");
        Assert.IsFalse(otherFile, "another file");
        Assert.IsFalse(folder, "a directory");
        Assert.IsFalse(swapped, "a new file at the old name");
        Assert.IsTrue(renamed, "the open file under its new name");
        Assert.IsFalse(linked, "a link to the open file is not followed");
        Assert.IsFalse(missing, "a missing entry");
    }

    /// <summary>
    /// An exclusive create makes a new file with mode <c>0600</c> that is open for writing, and refuses with an <see cref="IOException"/> any entry at the
    /// name: a regular file, a directory, a link to a missing target and a link to a file outside, whose target stays untouched.
    /// </summary>
    [TestMethod]
    [TestCategory("AC1")]
    [SupportedOSPlatform("linux")]
    public void FileProbeCreateExclusiveCreatesPrivateFileAndRefusesEntries()
    {
        // Arrange
        using var directory = new TempDirectory();
        using var outside = new TempDirectory();
        var created = Path.Combine(directory.Path, "new.db.tmp");
        var regular = directory.Write("regular.db.tmp", "regular");
        var folder = Path.Combine(directory.Path, "folder.db.tmp");
        var dangling = Path.Combine(directory.Path, "dangling.db.tmp");
        var linked = Path.Combine(directory.Path, "linked.db.tmp");
        var target = outside.Write("target.txt", "outside");
        var targetMode = File.GetUnixFileMode(target);

        Directory.CreateDirectory(folder);
        File.CreateSymbolicLink(dangling, Path.Combine(outside.Path, "missing.txt"));
        File.CreateSymbolicLink(linked, target);

        // Act
        using (var stream = FileProbe.CreateExclusive(created))
        {
            stream.Write("x"u8);
        }

        string[] refused = [regular, folder, dangling, linked];
        var refusals = refused.Select(Refusal).ToList();

        // Assert
        Assert.AreEqual(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(created), "the new file has mode 0600");
        Assert.AreEqual("x", File.ReadAllText(created), "the new file is open for writing");
        Assert.AreSequenceEqual(["IOException", "IOException", "IOException", "IOException"], refusals, "a regular file, a directory, a link to a missing target and a link to a file outside are refused");
        Assert.AreEqual("regular", File.ReadAllText(regular), "the regular file is untouched");
        Assert.AreEqual(FileKind.Missing, FileProbe.GetKind(Path.Combine(outside.Path, "missing.txt"), followLinks: false), "nothing is created at the missing target");
        Assert.AreEqual("outside", File.ReadAllText(target), "the target of the link is untouched");
        Assert.AreEqual(targetMode, File.GetUnixFileMode(target), "the mode of the target of the link is untouched");
    }

    /// <summary>
    /// Creates a file exclusively and names the kind of exception that refused it.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns><c>IOException</c> for any <see cref="IOException"/>, the type name of another exception, or <c>created</c></returns>
    private static string Refusal(string path)
    {
        try
        {
            using var stream = FileProbe.CreateExclusive(path);

            return "created";
        }
        catch (IOException)
        {
            return nameof(IOException);
        }
        catch (Exception exception) when (exception is NotImplementedException or UnauthorizedAccessException or InvalidOperationException)
        {
            return exception.GetType().Name;
        }
    }

    /// <summary>
    /// Reads the owner of a path with <c>stat</c>, not following a link.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns>The user ID</returns>
    private static long StatOwner(string path)
    {
        return ParseId(Run("stat", $"-c %u {path}").Output);
    }

    /// <summary>
    /// Parses the numeric output of a system tool.
    /// </summary>
    /// <param name="output">The output</param>
    /// <returns>The number</returns>
    private static long ParseId(string output)
    {
        return long.Parse(output.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Runs a system tool and returns its exit code and standard output.
    /// </summary>
    /// <param name="program">The program</param>
    /// <param name="arguments">The arguments</param>
    /// <returns>The exit code and the output</returns>
    private static (int ExitCode, string Output) Run(string program, string arguments)
    {
        var start = new ProcessStartInfo(program, arguments)
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();

        process.StandardError.ReadToEnd();
        process.WaitForExit();

        return (process.ExitCode, output);
    }

    /// <summary>
    /// Creates a FIFO with the system tool.
    /// </summary>
    /// <param name="path">The path of the FIFO</param>
    /// <returns><c>true</c> when the FIFO was created</returns>
    private static bool MakeFifo(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("mkfifo", path));

            process?.WaitForExit();

            return process?.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    #endregion // Methods
}