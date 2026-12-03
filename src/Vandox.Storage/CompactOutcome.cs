namespace Vandox.Storage;

/// <summary>
/// The result of compacting the database.
/// </summary>
public enum CompactOutcome
{
    /// <summary>
    /// The database was rewritten in incremental vacuum mode.
    /// </summary>
    Compacted,

    /// <summary>
    /// The database is in incremental vacuum mode already; nothing was changed.
    /// </summary>
    AlreadyIncremental,

    /// <summary>
    /// The free space is below the space needed; nothing was changed.
    /// </summary>
    NotEnoughSpace,

    /// <summary>
    /// The integrity check of the compacted copy failed; nothing was changed.
    /// </summary>
    CheckFailed,

    /// <summary>
    /// The database file belongs to another user; nothing was changed.
    /// </summary>
    WrongOwner,

    /// <summary>
    /// The write-ahead log could not be emptied; nothing was changed.
    /// </summary>
    WalNotEmpty
}