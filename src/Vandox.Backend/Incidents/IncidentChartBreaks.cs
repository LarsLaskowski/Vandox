using Vandox.Backend.Components.Charts;
using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// Inserts the break points of the recorded gaps into the charts of an incident window.
/// </summary>
internal static class IncidentChartBreaks
{
    #region Methods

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
        if (chart is null || chart.Times.Count < 2)
        {
            return chart;
        }

        var spans = gaps.Where(gap => gap.ConcernsCollector(collector)).Select(gap => (gap.From, gap.To)).ToList();

        if (completeUntil is not null)
        {
            spans.Add((completeUntil.Value, windowEnd));
        }

        var times = new List<DateTimeOffset>
                    {
                        chart.Times[0]
                    };
        var source = new List<int>
                     {
                         0
                     };

        for (var index = 1; index < chart.Times.Count; index++)
        {
            var breakAt = BreakBetween(chart.Times[index - 1], chart.Times[index], spans);

            if (breakAt is not null)
            {
                times.Add(breakAt.Value);
                source.Add(-1);
            }

            times.Add(chart.Times[index]);
            source.Add(index);
        }

        if (times.Count == chart.Times.Count)
        {
            return chart;
        }

        var series = chart.Series.Select(item => new ChartSeries(item.Label,
                                                                 [.. source.Select(index => index < 0 ? null : item.Values[index])],
                                                                 item.Bridged.Count == 0 ? item.Bridged : [.. source.Select(index => index >= 0 && item.Bridged[index])]))
                                 .ToList();

        return new ChartData(times, series, chart.Stacked);
    }

    /// <summary>
    /// Finds the break time of an interval.
    /// </summary>
    /// <param name="first">The earlier point</param>
    /// <param name="second">The later point</param>
    /// <param name="spans">The spans that break the chart</param>
    /// <returns>The earliest start of an overlapping span that lies strictly inside the interval, else the midpoint; <see langword="null"/> when no span overlaps or the midpoint is the earlier point</returns>
    private static DateTimeOffset? BreakBetween(DateTimeOffset first, DateTimeOffset second, List<(DateTimeOffset From, DateTimeOffset To)> spans)
    {
        var overlapping = spans.Where(span => span.From < second && span.To > first).ToList();

        if (overlapping.Count == 0)
        {
            return null;
        }

        var inside = overlapping.Where(span => span.From > first).Select(span => span.From).ToList();

        if (inside.Count > 0)
        {
            return inside.Min();
        }

        var midpoint = first + ((second - first) / 2);

        return midpoint > first ? midpoint : null;
    }

    #endregion // Methods
}