namespace Vandox.Storage;

/// <summary>
/// The cursor of the live incident pass and the highest record ID.
/// </summary>
public sealed class LiveIncidentProgress
{
    #region Properties

    /// <summary>
    /// Gets the highest record ID the pass has handled, or <c>null</c> before the first pass.
    /// </summary>
    public long? AfterId { get; init; }

    /// <summary>
    /// Gets the highest record ID stored.
    /// </summary>
    public long HighestId { get; init; }

    #endregion // Properties
}