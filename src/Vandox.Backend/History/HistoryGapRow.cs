using Vandox.Backend.Logs;

namespace Vandox.Backend.History;

/// <summary>
/// A row of the gap list.
/// </summary>
public sealed class HistoryGapRow
{
    #region Properties

    /// <summary>
    /// Gets the start of the gap.
    /// </summary>
    public DateTimeOffset Start { get; init; }

    /// <summary>
    /// Gets the end of the gap.
    /// </summary>
    public DateTimeOffset End { get; init; }

    /// <summary>
    /// Gets the cause text.
    /// </summary>
    public string Cause { get; init; } = string.Empty;

    /// <summary>
    /// Gets the state text.
    /// </summary>
    public string State { get; init; } = string.Empty;

    /// <summary>
    /// Gets the text runs of the collector, empty for none.
    /// </summary>
    public IReadOnlyList<TextRun> Collector { get; init; } = [];

    #endregion // Properties
}