namespace Vandox.Storage;

/// <summary>
/// Limits of the storage layer.
/// </summary>
public static class StorageLimits
{
    #region Constants

    /// <summary>
    /// The name of the database file in the storage directory.
    /// </summary>
    public const string FileName = "vandox.db";

    /// <summary>
    /// The database schema version this build reads and writes.
    /// </summary>
    public const int SchemaVersion = 18;

    /// <summary>
    /// The largest size of the serialized data of one incident in UTF-8 bytes.
    /// </summary>
    public const int MaxIncidentDataBytes = 8388608;

    /// <summary>
    /// The most UTF-8 bytes of a payload stored as JSON.
    /// </summary>
    public const int MaxPayloadBytes = 16777216;

    /// <summary>
    /// The largest number of bases of one content.
    /// </summary>
    public const int MaxImportBases = 64;

    /// <summary>
    /// The largest number of line hashes one row holds.
    /// </summary>
    public const int MaxLineHashes = 4096;

    /// <summary>
    /// The number of bytes of one line hash.
    /// </summary>
    public const int LineHashBytes = 16;

    /// <summary>
    /// The largest number of complete contents compared when a content is checked for being the start of one.
    /// </summary>
    public const int MaxImportContainers = 64;

    /// <summary>
    /// The largest number of records a batch holds.
    /// </summary>
    public const int MaxBatchRecords = 20000;

    /// <summary>
    /// The longest file name an import stores; longer names are cut.
    /// </summary>
    public const int MaxImportNameBytes = 1024;

    /// <summary>
    /// The largest limit of a record query or log search.
    /// </summary>
    public const int MaxQueryLimit = 10000;

    /// <summary>
    /// The largest number of stored metrics one list read returns.
    /// </summary>
    public const int MaxStoredMetrics = 256;

    /// <summary>
    /// The largest number of terms in a log search text.
    /// </summary>
    public const int MaxSearchTerms = 16;

    /// <summary>
    /// The largest size of a log search text in UTF-8 bytes.
    /// </summary>
    public const int MaxSearchBytes = 1024;

    /// <summary>
    /// The longest range of a usual-level query in hours.
    /// </summary>
    public const int MaxSpikeRangeHours = 744;

    /// <summary>
    /// The largest number of baseline hours of a usual-level query.
    /// </summary>
    public const int MaxBaselineHours = 2160;

    /// <summary>
    /// The largest factor of a usual-level query.
    /// </summary>
    public const double MaxSpikeFactor = 1000;

    /// <summary>
    /// The default number of baseline hours.
    /// </summary>
    public const int DefaultBaselineHours = 168;

    /// <summary>
    /// The default fewest baseline hours with lines of the source.
    /// </summary>
    public const int DefaultMinBaselineHours = 24;

    /// <summary>
    /// The default factor above the usual level.
    /// </summary>
    public const double DefaultSpikeFactor = 3;

    /// <summary>
    /// The default fewest lines in an hour to be reported.
    /// </summary>
    public const long DefaultSpikeMinCount = 10;

    /// <summary>
    /// The number of stored log lines a template rebuild counts in one transaction.
    /// </summary>
    public const int TemplateRebuildBatchLines = 10000;

    /// <summary>
    /// The largest limit of a log exploration page.
    /// </summary>
    public const int MaxFindLimit = 1000;

    /// <summary>
    /// The largest scan limit of a log exploration call.
    /// </summary>
    public const int MaxScanRows = 100000;

    /// <summary>
    /// The largest number of context lines on each side of a log line.
    /// </summary>
    public const int MaxContextLines = 20;

    /// <summary>
    /// The largest number of log lines examined on each side of a context.
    /// </summary>
    public const int ContextScanRows = 2000;

    /// <summary>
    /// The most free pages one vacuum step releases.
    /// </summary>
    public const int MaxVacuumStepPages = 2048;

    /// <summary>
    /// The largest number of sources the source list returns.
    /// </summary>
    public const int MaxLogSources = 64;

    /// <summary>
    /// The largest limit of a template list.
    /// </summary>
    public const int MaxTemplateListLimit = 1000;

    /// <summary>
    /// The largest number of UTF-16 characters of an incident note.
    /// </summary>
    public const int MaxNoteChars = 1800;

    /// <summary>
    /// The largest limit of an incident list page.
    /// </summary>
    public const int MaxIncidentListLimit = 100;

    /// <summary>
    /// The largest number of notes read for one incident.
    /// </summary>
    public const int MaxNotesRead = 64;

    /// <summary>
    /// The largest number of programs a per-program rollup read returns.
    /// </summary>
    public const int MaxProgramRollupCount = 50;

    /// <summary>
    /// The largest number of steps a per-program rollup read spans.
    /// </summary>
    public const int MaxProgramRollupSteps = 2000;

    /// <summary>
    /// The largest number of sources the program source list returns.
    /// </summary>
    public const int MaxProgramSources = 256;

    /// <summary>
    /// The largest number of programs a connection rollup read returns.
    /// </summary>
    public const int MaxConnectionRollupPrograms = 10;

    /// <summary>
    /// The largest number of addresses a connection rollup read returns.
    /// </summary>
    public const int MaxConnectionRollupAddresses = 20;

    /// <summary>
    /// The most metric values one fold step reads.
    /// </summary>
    internal const int RollupStepRows = 10000;

    /// <summary>
    /// The most records one removal step removes.
    /// </summary>
    internal const int RemovalStepRecords = 5000;

    /// <summary>
    /// The most rows one removal step examines.
    /// </summary>
    internal const int RemovalStepExamined = 20000;

    /// <summary>
    /// The UTF-8 bytes of labels after which one fold step stops reading.
    /// </summary>
    internal const int RollupStepLabelBytes = 2097152;

    /// <summary>
    /// The most process snapshots one fold step reads.
    /// </summary>
    internal const int ProgramRollupStepRows = 500;

    /// <summary>
    /// The UTF-8 bytes of snapshot data after which one fold step stops reading.
    /// </summary>
    internal const int ProgramRollupStepBytes = 2097152;

    /// <summary>
    /// The most programs one bucket names; the values of further programs stay in the total.
    /// </summary>
    internal const int MaxNamedPrograms = 500;

    /// <summary>
    /// The most programs one snapshot contributes per ranking key.
    /// </summary>
    internal const int ProgramCutPerKey = 50;

    /// <summary>
    /// The most connection snapshots one fold step reads.
    /// </summary>
    internal const int ConnectionRollupStepRows = 500;

    /// <summary>
    /// The UTF-8 bytes of connection snapshot data after which one fold step stops reading.
    /// </summary>
    internal const int ConnectionRollupStepBytes = 2097152;

    /// <summary>
    /// The most programs one connection snapshot contributes.
    /// </summary>
    internal const int ConnectionProgramCut = 50;

    /// <summary>
    /// The most remote addresses one connection snapshot contributes.
    /// </summary>
    internal const int ConnectionAddressCut = 25;

    /// <summary>
    /// The most programs one connection bucket names.
    /// </summary>
    internal const int MaxConnectionPrograms = 500;

    /// <summary>
    /// The most addresses one 5-minute connection bucket names.
    /// </summary>
    internal const int MaxAddressesFiveMinutes = 500;

    /// <summary>
    /// The most addresses one hourly connection bucket names.
    /// </summary>
    internal const int MaxAddressesHourly = 1500;

    /// <summary>
    /// The addresses an ended 5-minute connection bucket keeps after the trim.
    /// </summary>
    internal const int KeptAddressesFiveMinutes = 50;

    /// <summary>
    /// The addresses an ended hourly connection bucket keeps after the trim.
    /// </summary>
    internal const int KeptAddressesHourly = 100;

    /// <summary>
    /// The most buckets per tier one fold step trims.
    /// </summary>
    internal const int ConnectionTrimBucketsPerStep = 20;

    /// <summary>
    /// The nanoseconds a bucket must have ended before the trim touches it.
    /// </summary>
    internal const long ConnectionTrimDelayNanoseconds = 600_000_000_000;

    #endregion // Constants
}