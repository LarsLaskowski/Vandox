namespace Vandox.Storage;

/// <summary>
/// Selects the agent records the live incident pass reads: the IDs above one and up to another.
/// </summary>
public sealed class IncidentTouchQuery
{
    #region Properties

    /// <summary>
    /// Gets the ID the records are above (exclusive).
    /// </summary>
    public long AboveId { get; init; }

    /// <summary>
    /// Gets the highest ID read (inclusive).
    /// </summary>
    public long AtMostId { get; init; }

    /// <summary>
    /// Gets the most records returned, 1 to 1,000.
    /// </summary>
    public int Limit { get; init; }

    #endregion // Properties
}