namespace Vandox.Backend.Maintenance;

/// <summary>
/// The state of the backups in memory: written by the backup runner, read by the overview page.
/// </summary>
public sealed class BackupStatus
{
    #region Fields

    private readonly Lock _lock = new();
    private readonly bool _enabled;
    private readonly TimeSpan _interval;
    private BackupFile? _newest;
    private DateTimeOffset? _failedAt;
    private BackupCause? _failedCause;
    private DateTimeOffset? _checkFailedAt;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="BackupStatus"/> class.
    /// </summary>
    /// <param name="enabled">Whether backups are on</param>
    /// <param name="interval">The time between two backups</param>
    public BackupStatus(bool enabled, TimeSpan interval)
    {
        _enabled = enabled;
        _interval = interval;
    }

    #endregion // Constructors

    #region Properties

    /// <summary>
    /// Gets the current state.
    /// </summary>
    public BackupSnapshot Current
    {
        get
        {
            lock (_lock)
            {
                return new BackupSnapshot
                       {
                           Enabled = _enabled,
                           Interval = _interval,
                           Newest = _newest,
                           FailedAt = _failedAt,
                           FailedCause = _failedCause,
                           CheckFailedAt = _checkFailedAt
                       };
            }
        }
    }

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Records the newest backup that a scan found.
    /// </summary>
    /// <param name="newest">The newest backup; <c>null</c> when there is none</param>
    internal void Scanned(BackupFile? newest)
    {
        lock (_lock)
        {
            _newest = newest;
        }
    }

    /// <summary>
    /// Records a failed attempt.
    /// </summary>
    /// <param name="at">The time of the attempt</param>
    /// <param name="cause">The cause</param>
    internal void Failed(DateTimeOffset at, BackupCause cause)
    {
        lock (_lock)
        {
            _failedAt = at;
            _failedCause = cause;

            if (cause == BackupCause.CheckFailed)
            {
                _checkFailedAt = at;
            }
        }
    }

    /// <summary>
    /// Records a written backup.
    /// </summary>
    /// <param name="file">The backup file</param>
    internal void Written(BackupFile file)
    {
        lock (_lock)
        {
            _newest = file;
        }
    }

    #endregion // Methods
}