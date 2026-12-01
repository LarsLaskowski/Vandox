using System.Globalization;
using System.Text.RegularExpressions;

using Vandox.Core.IO;

namespace Vandox.Backend.Maintenance;

/// <summary>
/// The backup directory: names, scan, stale files, rotation and the temporary file.
/// </summary>
internal static partial class BackupFolder
{
    #region Constants

    private const string NameFormat = "yyyyMMdd'T'HHmmss";

    private const string NameStart = "vandox-";

    private const string NameEnd = "Z.db";

    private const string TemporarySuffix = ".tmp";

    private const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly TimeSpan _futureTolerance = TimeSpan.FromMinutes(5);

    #endregion // Constants

    #region Methods

    /// <summary>
    /// Scans the backup directory, without recursion.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="now">The current time</param>
    /// <returns>The scan</returns>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist or is not a directory</exception>
    internal static BackupScan Scan(string directory, DateTimeOffset now)
    {
        if (Directory.Exists(directory) == false)
        {
            throw new DirectoryNotFoundException("the backup directory is missing or not a directory");
        }

        var backups = new List<BackupFile>();
        var future = new List<string>();
        var stale = new List<string>();
        var limit = now + _futureTolerance;

        foreach (var name in Directory.EnumerateFileSystemEntries(directory).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal))
        {
            var isBackup = TryParseName(name, out var createdAt);

            if ((isBackup || StalePattern().IsMatch(name)) == false || IsRegular(Path.Combine(directory, name)) == false)
            {
                continue;
            }

            if (isBackup == false)
            {
                stale.Add(name);
            }
            else if (createdAt > limit)
            {
                future.Add(name);
            }
            else if (TryGetLength(Path.Combine(directory, name)) is { } bytes)
            {
                backups.Add(new BackupFile
                            {
                                Name = name,
                                CreatedAt = createdAt,
                                Bytes = bytes
                            });
            }
        }

        return new BackupScan
               {
                   Backups = backups,
                   Future = future,
                   Stale = stale
               };
    }

    /// <summary>
    /// Builds the name of a backup file.
    /// </summary>
    /// <param name="createdAt">The time of the backup</param>
    /// <returns>The name</returns>
    internal static string FileName(DateTimeOffset createdAt)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{NameStart}{createdAt.UtcDateTime.ToString(NameFormat, CultureInfo.InvariantCulture)}{NameEnd}");
    }

    /// <summary>
    /// Builds the name of the temporary file of a backup.
    /// </summary>
    /// <param name="createdAt">The time of the backup</param>
    /// <returns>The name</returns>
    internal static string TemporaryName(DateTimeOffset createdAt)
    {
        return FileName(createdAt) + TemporarySuffix;
    }

    /// <summary>
    /// Parses the name of a backup file.
    /// </summary>
    /// <param name="name">The file name</param>
    /// <param name="createdAt">Receives the time in the name</param>
    /// <returns><c>true</c> when the name is a backup name</returns>
    internal static bool TryParseName(string name, out DateTimeOffset createdAt)
    {
        createdAt = default;

        var match = NamePattern().Match(name);

        return match.Success
               && DateTimeOffset.TryParseExact(match.Groups[1].Value, NameFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out createdAt);
    }

    /// <summary>
    /// Removes the stale temporary files of a scan; regular files only.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="scan">The scan</param>
    internal static void RemoveStale(string directory, BackupScan scan)
    {
        foreach (var name in scan.Stale)
        {
            DeleteRegular(Path.Combine(directory, name));
        }
    }

    /// <summary>
    /// Deletes the oldest backups beyond the number to keep.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="scan">The scan</param>
    /// <param name="keep">The number of backups to keep</param>
    /// <returns>The number of deleted files</returns>
    internal static int Rotate(string directory, BackupScan scan, int keep)
    {
        return scan.Backups.OrderByDescending(candidate => candidate.CreatedAt).Skip(keep).Count(file => DeleteRegular(Path.Combine(directory, file.Name)));
    }

    /// <summary>
    /// Creates the temporary file exclusively, with mode <c>0600</c>.
    /// </summary>
    /// <param name="directory">The backup directory</param>
    /// <param name="name">The name of the temporary file</param>
    /// <returns>The open stream</returns>
    /// <exception cref="IOException">An entry exists at the name</exception>
    internal static FileStream CreateTemporary(string directory, string name)
    {
        var options = new FileStreamOptions
                      {
                          Mode = FileMode.CreateNew,
                          Access = FileAccess.Write,
                          Share = FileShare.None
                      };

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            options.UnixCreateMode = PrivateMode;
        }

        return new FileStream(Path.Combine(directory, name), options);
    }

    /// <summary>
    /// Matches the name of a backup file; the captured group is the time.
    /// </summary>
    /// <returns>The pattern</returns>
    [GeneratedRegex(@"^vandox-([0-9]{8}T[0-9]{6})Z\.db\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>
    /// Matches the name of a stale temporary file.
    /// </summary>
    /// <returns>The pattern</returns>
    [GeneratedRegex(@"^vandox-[0-9]{8}T[0-9]{6}Z\.db\.tmp\z", RegexOptions.CultureInvariant)]
    private static partial Regex StalePattern();

    /// <summary>
    /// Determines whether a path is a regular file, not following a link.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns><c>true</c> for a regular file</returns>
    private static bool IsRegular(string path)
    {
        return FileProbe.GetKind(path, followLinks: false) == FileKind.Regular;
    }

    /// <summary>
    /// Reads the size of a regular file.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns>The size, or <c>null</c> when the file vanished</returns>
    private static long? TryGetLength(string path)
    {
        var info = new FileInfo(path);

        return info.Exists ? info.Length : null;
    }

    /// <summary>
    /// Deletes a file when it is still a regular file.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns><c>true</c> when the file was deleted</returns>
    private static bool DeleteRegular(string path)
    {
        if (IsRegular(path) == false)
        {
            return false;
        }

        File.Delete(path);

        return true;
    }

    #endregion // Methods
}