namespace Vandox.Storage;

/// <summary>
/// The query for the log gaps of a range.
/// </summary>
public sealed class LogGapQuery
{
    #region Properties

    /// <summary>
    /// Gets or sets the start of the range.
    /// </summary>
    public DateTimeOffset From { get; set; }

    /// <summary>
    /// Gets or sets the end of the range.
    /// </summary>
    public DateTimeOffset To { get; set; }

    #endregion // Properties
}