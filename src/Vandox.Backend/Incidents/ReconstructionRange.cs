using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// A range of capture times the live incident pass rebuilds, with the touches that caused it.
/// </summary>
public sealed class ReconstructionRange
{
    #region Properties

    /// <summary>
    /// Gets the start of the range.
    /// </summary>
    public DateTimeOffset Start { get; init; }

    /// <summary>
    /// Gets the end of the range, exclusive.
    /// </summary>
    public DateTimeOffset End { get; init; }

    /// <summary>
    /// Gets the touches of the range; a cluster is built only when its window overlaps one of them.
    /// </summary>
    public IReadOnlyList<IncidentTouch> Touches { get; init; } = [];

    #endregion // Properties
}