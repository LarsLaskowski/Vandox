namespace Vandox.Backend.Maintenance;

#pragma warning disable S4487, S2325, RH2003 // Skeleton: removed with the implementation
/// <summary>
/// The state of the backups in memory: written by the backup runner, read by the overview page.
/// </summary>
public sealed class BackupStatus
{
    #region Fields

    private readonly bool _enabled;
    private readonly TimeSpan _interval;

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
    public BackupSnapshot Current => new();

    #endregion // Properties

    #region Methods

    /// <summary>
    /// Records the newest backup that a scan found.
    /// </summary>
    /// <param name="newest">The newest backup; <c>null</c> when there is none</param>
    internal void Scanned(BackupFile? newest)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Records a failed attempt.
    /// </summary>
    /// <param name="at">The time of the attempt</param>
    /// <param name="cause">The cause</param>
    internal void Failed(DateTimeOffset at, BackupCause cause)
    {
        throw new NotImplementedException();
    }

    /// <summary>
    /// Records a written backup.
    /// </summary>
    /// <param name="file">The backup file</param>
    internal void Written(BackupFile file)
    {
        throw new NotImplementedException();
    }

    #endregion // Methods
}
#pragma warning restore S4487, S2325, RH2003 // Skeleton: removed with the implementation