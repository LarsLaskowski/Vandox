using System.Globalization;

using Microsoft.Extensions.Logging;

using Vandox.Backend.Hosting;
using Vandox.Core.IO;
using Vandox.Storage;

namespace Vandox.Backend.Maintenance;

/// <summary>
/// Writes a backup of the database when one is due.
/// </summary>
public sealed class BackupRunner
{
    #region Constants

    /// <summary>
    /// The errno of a full volume.
    /// </summary>
    private const int ErrnoNoSpace = 28;

    /// <summary>
    /// The errno of an exceeded quota.
    /// </summary>
    private const int ErrnoQuota = 122;

    private static readonly TimeSpan _retryAfterFailure = TimeSpan.FromHours(1);

    #endregion // Constants

    #region Fields

    private readonly IMaintenanceStore _store;
    private readonly BackupSettings _settings;
    private readonly BackupStatus _status;
    private readonly BackupProbes _probes;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private bool _announced;
    private DateTimeOffset? _lastFailure;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupRunner"/> class.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="settings">The settings</param>
    /// <param name="status">The state of the backups</param>
    /// <param name="probes">The probes of the volumes</param>
    /// <param name="clock">The clock</param>
    /// <param name="logger">The logger</param>
    public BackupRunner(IMaintenanceStore store, BackupSettings settings, BackupStatus status, BackupProbes probes, TimeProvider clock, ILogger logger)
    {
        _store = store;
        _settings = settings;
        _status = status;
        _probes = probes;
        _clock = clock;
        _logger = logger;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Writes a backup when one is due.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the check is done</returns>
    internal async Task RunIfDueAsync(CancellationToken cancellationToken)
    {
        var now = _clock.GetUtcNow();

        Announce();

        BackupScan scan;

        try
        {
            scan = BackupFolder.Scan(_settings.Directory, now);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (RecentlyFailed(now) == false)
            {
                Fail(Classify(exception, null, string.Empty, string.Empty), exception.Message);
            }

            return;
        }

        _status.Scanned(scan.Newest);

        if (RecentlyFailed(now) || IsDue(scan, now) == false)
        {
            return;
        }

        foreach (var name in scan.Future)
        {
            _logger.BackupNamedInFuture(name);
        }

        await AttemptAsync(scan, now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Determines the interval text of the log: whole hours as <c>24h</c>, else minutes as <c>90m</c>.
    /// </summary>
    /// <param name="interval">The interval</param>
    /// <returns>The text</returns>
    private static string IntervalText(TimeSpan interval)
    {
        var minutes = (long)interval.TotalMinutes;

        return minutes % 60 == 0 ? string.Create(CultureInfo.InvariantCulture, $"{minutes / 60}h") : string.Create(CultureInfo.InvariantCulture, $"{minutes}m");
    }

    /// <summary>
    /// Cuts a time down to the whole second, in UTC.
    /// </summary>
    /// <param name="time">The time</param>
    /// <returns>The time without its fraction of a second</returns>
    private static DateTimeOffset TruncateToSecond(DateTimeOffset time)
    {
        return new DateTimeOffset(time.UtcTicks - (time.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }

    /// <summary>
    /// Determines whether any entry, a link or a directory included, lies at a path.
    /// </summary>
    /// <param name="path">The path</param>
    /// <returns><c>true</c> when an entry exists; a link is not followed</returns>
    private static bool EntryExists(string path)
    {
        return FileProbe.GetKind(path, followLinks: false) != FileKind.Missing;
    }

    /// <summary>
    /// Determines whether an I/O error says that the volume is full.
    /// </summary>
    /// <param name="exception">The error</param>
    /// <returns><c>true</c> for a full volume or an exceeded quota</returns>
    private static bool IsFull(IOException exception)
    {
        return exception.HResult is ErrnoNoSpace or ErrnoQuota;
    }

    /// <summary>
    /// Maps an exception of an attempt to its cause.
    /// </summary>
    /// <param name="exception">The exception</param>
    /// <param name="stream">The temporary file, <c>null</c> while it is not created</param>
    /// <param name="temporaryPath">The path of the temporary file</param>
    /// <param name="finalPath">The path of the backup file</param>
    /// <returns>The cause</returns>
    private static BackupCause Classify(Exception exception, FileStream? stream, string temporaryPath, string finalPath)
    {
        return exception switch
               {
                   DirectoryNotFoundException => BackupCause.DirectoryMissing,
                   UnauthorizedAccessException => BackupCause.DirectoryNotWritable,
                   StoreException { IsFull: true } => BackupCause.VolumeFull,
                   StoreException { InnerException: IOException inner } when IsFull(inner) => BackupCause.VolumeFull,
                   StoreException => BackupCause.DatabaseError,
                   IOException io when IsFull(io) => BackupCause.VolumeFull,
                   IOException when finalPath.Length > 0 && (EntryExists(finalPath) || (stream is null && EntryExists(temporaryPath))) => BackupCause.InTheWay,
                   _ => BackupCause.WriteError
               };
    }

    /// <summary>
    /// Closes the temporary file and deletes it unless it was renamed or the name no longer belongs to the file this attempt created.
    /// </summary>
    /// <param name="stream">The temporary file, <c>null</c> when it was not created</param>
    /// <param name="temporaryPath">The path of the temporary file</param>
    /// <param name="renamed">Whether the file was renamed to its backup name</param>
    private static void RemoveTemporary(FileStream? stream, string temporaryPath, bool renamed)
    {
        if (stream is null)
        {
            return;
        }

        try
        {
            if (renamed == false && FileProbe.IsSameFile(temporaryPath, stream.SafeFileHandle))
            {
                File.Delete(temporaryPath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The leftover is a stale temporary file that the next attempt removes.
        }
        finally
        {
            stream.Dispose();
        }
    }

    /// <summary>
    /// Logs once that backups are on, with the directory, the interval, the number kept and whether both directories count as one file system.
    /// </summary>
    private void Announce()
    {
        if (_announced)
        {
            return;
        }

        var interval = IntervalText(_settings.Interval);
        var sameVolume = IsSameVolume();

        _announced = true;
        _logger.BackupsOn(_settings.Directory, interval, _settings.Keep, sameVolume);
    }

    /// <summary>
    /// Determines whether a failure lies within the last hour of this run.
    /// </summary>
    /// <param name="now">The current time</param>
    /// <returns><c>true</c> when the next attempt has to wait</returns>
    private bool RecentlyFailed(DateTimeOffset now)
    {
        return _lastFailure is { } failure && now - failure < _retryAfterFailure;
    }

    /// <summary>
    /// Determines whether a backup is due: none counts, or the newest is older than the interval.
    /// </summary>
    /// <param name="scan">The scan</param>
    /// <param name="now">The current time</param>
    /// <returns><c>true</c> when a backup is due</returns>
    private bool IsDue(BackupScan scan, DateTimeOffset now)
    {
        return scan.Newest is not { } newest || now - newest.CreatedAt > _settings.Interval;
    }

    /// <summary>
    /// Determines whether the storage and backup directories count as one file system: unless the devices and the sizes of their file systems are
    /// both known and both differ.
    /// </summary>
    /// <returns><c>true</c> for one file system</returns>
    private bool IsSameVolume()
    {
        var devicesDiffer = _probes.Device(_settings.StorageDirectory) is { } storageDevice && _probes.Device(_settings.Directory) is { } backupDevice && storageDevice != backupDevice;
        var totalsDiffer = _probes.TotalSize(_settings.StorageDirectory) is { } storageTotal && _probes.TotalSize(_settings.Directory) is { } backupTotal && storageTotal != backupTotal;

        return (devicesDiffer && totalsDiffer) == false;
    }

    /// <summary>
    /// Determines whether the volumes hold the space a backup needs: with one file system two copies and the floor on it, else one copy and the floor
    /// on the storage volume and one copy on the backup volume.
    /// </summary>
    /// <returns><c>true</c> when the space is known and enough</returns>
    private bool HasSpace()
    {
        var database = _store.GetDatabaseBytes();
        var storageFree = _probes.FreeSpace(_settings.StorageDirectory);

        if (IsSameVolume())
        {
            return storageFree >= (2 * database) + _settings.MinFreeBytes;
        }

        return storageFree >= database + _settings.MinFreeBytes && _probes.FreeSpace(_settings.Directory) >= database;
    }

    /// <summary>
    /// Records and logs a failed attempt.
    /// </summary>
    /// <param name="cause">The cause</param>
    /// <param name="error">The message of the exception, empty when there is none</param>
    private void Fail(BackupCause cause, string error)
    {
        var now = _clock.GetUtcNow();

        _lastFailure = now;
        _status.Failed(now, cause);
        _logger.BackupFailed(cause.ToString(), error.Length == 0 ? BackupCauseText.Of(cause) : error);
    }

    /// <summary>
    /// Runs one attempt: removes the stale files, checks the space, writes the copy to the temporary file, renames it and rotates.
    /// </summary>
    /// <param name="scan">The scan the attempt starts from</param>
    /// <param name="started">The start of the attempt</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that completes when the attempt has ended</returns>
    private async Task AttemptAsync(BackupScan scan, DateTimeOffset started, CancellationToken cancellationToken)
    {
        var stamp = TruncateToSecond(started);
        var name = BackupFolder.FileName(stamp);
        var finalPath = Path.Combine(_settings.Directory, name);
        var temporaryName = BackupFolder.TemporaryName(stamp);
        var temporaryPath = Path.Combine(_settings.Directory, temporaryName);
        FileStream? stream = null;
        var renamed = false;

        try
        {
            BackupFolder.RemoveStale(_settings.Directory, scan);
            _store.RemoveStaleStaging();

            if (HasSpace() == false)
            {
                Fail(BackupCause.NotEnoughSpace, string.Empty);

                return;
            }

            if (EntryExists(finalPath) || EntryExists(temporaryPath))
            {
                Fail(BackupCause.InTheWay, string.Empty);

                return;
            }

            stream = BackupFolder.CreateTemporary(_settings.Directory, temporaryName);

            if (await _store.CopyToAsync(stream, cancellationToken).ConfigureAwait(false) == BackupCopyOutcome.CheckFailed)
            {
                Fail(BackupCause.CheckFailed, string.Empty);

                return;
            }

            stream.Flush(flushToDisk: true);

            if (FileProbe.IsSameFile(temporaryPath, stream.SafeFileHandle) == false)
            {
                Fail(BackupCause.InTheWay, string.Empty);

                return;
            }

            var bytes = stream.Length;

            File.Move(temporaryPath, finalPath, overwrite: false);
            renamed = true;

            Finish(name, stamp, bytes, started);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Fail(BackupCause.Interrupted, string.Empty);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or StoreException)
        {
            Fail(Classify(exception, stream, temporaryPath, finalPath), exception.Message);
        }
        finally
        {
            RemoveTemporary(stream, temporaryPath, renamed);
        }
    }

    /// <summary>
    /// Records and logs a written backup and rotates the older ones.
    /// </summary>
    /// <param name="name">The name of the backup</param>
    /// <param name="createdAt">The time in the name</param>
    /// <param name="bytes">The size of the backup</param>
    /// <param name="started">The start of the attempt</param>
    private void Finish(string name, DateTimeOffset createdAt, long bytes, DateTimeOffset started)
    {
        var finished = _clock.GetUtcNow();

        _status.Written(new BackupFile
                        {
                            Name = name,
                            CreatedAt = createdAt,
                            Bytes = bytes
                        });

        var seconds = Math.Round((finished - started).TotalSeconds, 1);

        _logger.BackupWritten(name, bytes, seconds);

        try
        {
            var deleted = BackupFolder.Rotate(_settings.Directory, BackupFolder.Scan(_settings.Directory, finished), _settings.Keep);

            if (deleted > 0)
            {
                _logger.BackupsRotated(deleted);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Fail(BackupCause.DirectoryNotWritable, exception.Message);
        }
    }

    #endregion // Methods
}