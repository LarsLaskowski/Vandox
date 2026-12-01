namespace Vandox.Storage;

/// <summary>
/// The gaps of a range and the time up to which the list is complete.
/// </summary>
public sealed class SeriesGapList
{
    #region Properties

    /// <summary>
    /// Gets the gaps in order of their start.
    /// </summary>
    public List<SeriesGap> Gaps { get; init; } = [];

    /// <summary>
    /// Gets the time up to which the list is complete, <c>null</c> when it is complete.
    /// </summary>
    public DateTimeOffset? CompleteUntil { get; init; }

    #endregion // Properties
}