namespace Vandox.Storage;

/// <summary>
/// The spans of a range in which log lines may be missing.
/// </summary>
public sealed class LogGapList
{
    #region Properties

    /// <summary>
    /// Gets the spans, clipped to the range, sorted by start and merged.
    /// </summary>
    public IReadOnlyList<LogGapSpan> Spans { get; init; } = [];

    /// <summary>
    /// Gets the time up to which the spans are complete, <c>null</c> when no span was dropped.
    /// </summary>
    public DateTimeOffset? CompleteUntil { get; init; }

    #endregion // Properties
}