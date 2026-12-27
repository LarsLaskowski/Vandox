namespace Vandox.Storage;

/// <summary>
/// A span in which log lines may be missing.
/// </summary>
public sealed class LogGapSpan
{
    #region Properties

    /// <summary>
    /// Gets the start of the span.
    /// </summary>
    public DateTimeOffset From { get; init; }

    /// <summary>
    /// Gets the end of the span.
    /// </summary>
    public DateTimeOffset To { get; init; }

    #endregion // Properties
}