namespace Vandox.Storage;

/// <summary>
/// The result of compacting the database.
/// </summary>
public sealed class CompactResult
{
    #region Properties

    /// <summary>
    /// Gets the outcome.
    /// </summary>
    public CompactOutcome Outcome { get; init; }

    /// <summary>
    /// Gets the size of the database file and its write-ahead log before, in bytes.
    /// </summary>
    public long BytesBefore { get; init; }

    /// <summary>
    /// Gets the size of the database file after, in bytes.
    /// </summary>
    public long BytesAfter { get; init; }

    /// <summary>
    /// Gets the free space the compaction needs, in bytes.
    /// </summary>
    public long BytesNeeded { get; init; }

    /// <summary>
    /// Gets the free space of the volume in bytes, or <c>null</c> when unknown.
    /// </summary>
    public long? BytesAvailable { get; init; }

    #endregion // Properties
}