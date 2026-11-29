namespace Vandox.Storage;

/// <summary>
/// Reads what the live incident pass needs and keeps its cursor.
/// </summary>
public interface ILiveIncidentStore
{
    #region Methods

    /// <summary>
    /// Returns the cursor of the pass and the highest record ID.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>A task that returns the progress</returns>
    Task<LiveIncidentProgress> LiveIncidentProgressAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Returns the touches of the agent records in an ID range, ordered by ID.
    /// </summary>
    /// <param name="query">The query</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>A task that returns the touches</returns>
    /// <exception cref="InvalidQueryException">The query breaks a rule</exception>
    Task<IReadOnlyList<IncidentTouch>> IncidentTouchesAsync(IncidentTouchQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Saves the cursor of the pass.
    /// </summary>
    /// <param name="afterId">The highest record ID handled</param>
    /// <param name="cancellationToken">Cancels the write</param>
    /// <returns>A task that completes when the cursor is stored</returns>
    Task SaveLiveIncidentProgressAsync(long afterId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the windows of the stored incidents that overlap a range, ordered by start and ID.
    /// </summary>
    /// <param name="query">The query</param>
    /// <param name="cancellationToken">Cancels the read</param>
    /// <returns>A task that returns the windows</returns>
    /// <exception cref="InvalidQueryException">The query breaks a rule</exception>
    Task<IReadOnlyList<IncidentWindow>> IncidentWindowsAsync(IncidentQuery query, CancellationToken cancellationToken);

    #endregion // Methods
}