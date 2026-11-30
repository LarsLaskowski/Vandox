namespace Vandox.Backend.Incidents;

/// <summary>
/// The outcome of one live incident pass.
/// </summary>
public sealed class LivePassResult
{
    #region Properties

    /// <summary>
    /// Gets or sets the number of touches read.
    /// </summary>
    public long Records { get; set; }

    /// <summary>
    /// Gets or sets the number of ranges rebuilt.
    /// </summary>
    public long Groups { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether more records wait above the cursor.
    /// </summary>
    public bool More { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether this was the first pass, which only set the cursor.
    /// </summary>
    public bool Started { get; set; }

    /// <summary>
    /// Gets or sets the counts of the incidents the pass built.
    /// </summary>
    public ReconstructionResult Incidents { get; set; } = new();

    #endregion // Properties
}