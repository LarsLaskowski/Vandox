namespace Vandox.Storage;

/// <summary>
/// The store operations of the backup and vacuum jobs.
/// </summary>
public interface IMaintenanceStore
{
    #region Methods

    /// <summary>
    /// Returns the size of the database file and its write-ahead log.
    /// </summary>
    /// <returns>The size in bytes</returns>
    long GetDatabaseBytes();

    /// <summary>
    /// Writes a checked copy of the database into an open file.
    /// </summary>
    /// <param name="target">The file to write, created by the caller</param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns whether the copy passed the integrity check</returns>
    /// <exception cref="StoreException">The copy cannot be written</exception>
    Task<BackupCopyOutcome> CopyToAsync(FileStream target, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the vacuum state on a reader connection.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the state</returns>
    Task<VacuumState> VacuumStateAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Releases free pages in one writer transaction.
    /// </summary>
    /// <param name="pages">The most pages to release, from 1 to <see cref="StorageLimits.MaxVacuumStepPages"/></param>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns the number of pages released</returns>
    Task<long> VacuumStepAsync(int pages, CancellationToken cancellationToken);

    /// <summary>
    /// Truncates the write-ahead log without waiting for a reader.
    /// </summary>
    /// <param name="cancellationToken">Cancels the call</param>
    /// <returns>A task that returns <c>true</c> when the checkpoint completed</returns>
    Task<bool> CheckpointAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Removes a staging file a crashed copy left behind.
    /// </summary>
    /// <exception cref="StoreException">The leftover cannot be removed</exception>
    void RemoveStaleStaging();

    #endregion // Methods
}