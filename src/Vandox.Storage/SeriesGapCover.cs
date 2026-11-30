namespace Vandox.Storage;

/// <summary>
/// Cuts the gaps of an agent that another gap of the same agent explains more specifically.
/// </summary>
internal static class SeriesGapCover
{
    #region Methods

    // Skeleton: removed with the implementation
#pragma warning disable RH2003
    /// <summary>
    /// Cuts the spans of the gaps that more specific gaps of the same agent cover and caps the list at <see cref="TimeSeriesService.MaxGaps"/>.
    /// </summary>
    /// <param name="gaps">The gaps in order of their start</param>
    /// <returns>The remaining gaps in order of their start, and the start of the first row past the cap, <see langword="null"/> when none was dropped</returns>
    internal static (List<SeriesGap> Gaps, DateTimeOffset? CompleteUntil) Apply(IReadOnlyList<SeriesGap> gaps)
    {
        throw new NotImplementedException();
    }

#pragma warning restore RH2003

    #endregion // Methods
}