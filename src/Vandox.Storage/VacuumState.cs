namespace Vandox.Storage;

/// <summary>
/// The vacuum state of the database.
/// </summary>
public sealed class VacuumState
{
    #region Properties

    /// <summary>
    /// Gets a value indicating whether the database is in incremental vacuum mode.
    /// </summary>
    public bool Incremental { get; init; }

    /// <summary>
    /// Gets the size of a page in bytes.
    /// </summary>
    public long PageSize { get; init; }

    /// <summary>
    /// Gets the number of free pages.
    /// </summary>
    public long FreePages { get; init; }

    #endregion // Properties
}