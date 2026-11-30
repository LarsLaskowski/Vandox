using Vandox.Backend.Components.Charts;
using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// Inserts the break points of the recorded gaps into the charts of an incident window.
/// </summary>
internal static class IncidentChartBreaks
{
    #region Methods

    // Skeleton: removed with the implementation
#pragma warning disable RH2003, S1172
    /// <summary>
    /// Inserts one break time into every pair of neighbouring times a gap of the collector or the span after the completeness time overlaps.
    /// </summary>
    /// <param name="chart">The chart, or <see langword="null"/> for none</param>
    /// <param name="gaps">The gaps of the window</param>
    /// <param name="collector">The collector the chart is read from</param>
    /// <param name="completeUntil">The time up to which the gap list is complete, <see langword="null"/> when it is complete</param>
    /// <param name="windowEnd">The end of the window</param>
    /// <returns>The chart with the breaks, the chart itself when there is nothing to break</returns>
    internal static ChartData? Insert(ChartData? chart, IReadOnlyList<SeriesGap> gaps, string collector, DateTimeOffset? completeUntil, DateTimeOffset windowEnd)
    {
        throw new NotImplementedException();
    }

#pragma warning restore RH2003, S1172

    #endregion // Methods
}