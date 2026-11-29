namespace Vandox.Storage;

/// <summary>
/// The window of a stored incident.
/// </summary>
public sealed class IncidentWindow
{
    #region Properties

    /// <summary>
    /// Gets the number of the incident.
    /// </summary>
    public long Id { get; init; }

    /// <summary>
    /// Gets the start of the window.
    /// </summary>
    public DateTimeOffset Start { get; init; }

    /// <summary>
    /// Gets the end of the window.
    /// </summary>
    public DateTimeOffset End { get; init; }

    #endregion // Properties
}