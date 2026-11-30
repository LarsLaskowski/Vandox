using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// An <see cref="ILiveIncidentStore"/> over a real store that records the touch queries and the cursor saves.
/// </summary>
internal sealed class RecordingLiveIncidentStore : ILiveIncidentStore
{
    #region Fields

    private readonly ILiveIncidentStore _inner;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="RecordingLiveIncidentStore"/> class.
    /// </summary>
    /// <param name="inner">The store that does the work</param>
    internal RecordingLiveIncidentStore(ILiveIncidentStore inner)
    {
        _inner = inner;
    }

    #endregion // Constructors

    #region Properties

    /// <summary>
    /// Gets the queries of the touch reads.
    /// </summary>
    internal List<IncidentTouchQuery> Queries { get; } = [];

    /// <summary>
    /// Gets the saved cursors.
    /// </summary>
    internal List<long> Saved { get; } = [];

    #endregion // Properties

    #region ILiveIncidentStore

    /// <inheritdoc />
    public Task<LiveIncidentProgress> LiveIncidentProgressAsync(CancellationToken cancellationToken)
    {
        return _inner.LiveIncidentProgressAsync(cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<IncidentTouch>> IncidentTouchesAsync(IncidentTouchQuery query, CancellationToken cancellationToken)
    {
        Queries.Add(query);

        return _inner.IncidentTouchesAsync(query, cancellationToken);
    }

    /// <inheritdoc />
    public Task SaveLiveIncidentProgressAsync(long afterId, CancellationToken cancellationToken)
    {
        Saved.Add(afterId);

        return _inner.SaveLiveIncidentProgressAsync(afterId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<IncidentWindow>> IncidentWindowsAsync(IncidentQuery query, CancellationToken cancellationToken)
    {
        return _inner.IncidentWindowsAsync(query, cancellationToken);
    }

    #endregion // ILiveIncidentStore
}