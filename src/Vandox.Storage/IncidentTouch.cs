namespace Vandox.Storage;

/// <summary>
/// The span of time an agent record can change an incident in.
/// </summary>
public sealed class IncidentTouch
{
    #region Properties

    /// <summary>
    /// Gets the record ID.
    /// </summary>
    public long Id { get; init; }

    /// <summary>
    /// Gets the start of the span.
    /// </summary>
    public DateTimeOffset Start { get; init; }

    /// <summary>
    /// Gets the end of the span, exclusive.
    /// </summary>
    public DateTimeOffset End { get; init; }

    /// <summary>
    /// Gets a value indicating whether the record may be an OOM kill.
    /// </summary>
    public bool MayBeKill { get; init; }

    #endregion // Properties
}