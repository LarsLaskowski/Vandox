using System.Globalization;

using Vandox.Backend.Components.Charts;
using Vandox.Storage;

namespace Vandox.Backend.Logs;

/// <summary>
/// Builds the hourly chart of one template.
/// </summary>
public static class TemplateHourSeries
{
    #region Constants

    /// <summary>
    /// The largest number of hours of the series.
    /// </summary>
    public const int MaxHours = 2160;

    #endregion // Constants

    #region Methods

    /// <summary>
    /// Builds the series of a template: one point per hour from the first to the last hour of the range that holds a count or a covered hour, at most the last
    /// <see cref="MaxHours"/>. An hour with lines of the template has its count, a covered hour without the template is 0, an hour the source did not log is a gap.
    /// </summary>
    /// <param name="hours">The hours with lines of the template</param>
    /// <param name="coveredHours">The hours in which the source has lines</param>
    /// <param name="from">The start of the range</param>
    /// <param name="to">The end of the range</param>
    /// <returns>The chart data</returns>
    public static ChartData Build(IReadOnlyList<TemplateHour> hours, IReadOnlyList<DateTimeOffset> coveredHours, DateTimeOffset from, DateTimeOffset to)
    {
        ArgumentNullException.ThrowIfNull(hours);
        ArgumentNullException.ThrowIfNull(coveredHours);

        var first = new DateTimeOffset(from.UtcDateTime.Date.AddHours(from.UtcDateTime.Hour), TimeSpan.Zero);
        var counts = hours.Where(hour => hour.Hour >= first && hour.Hour < to).GroupBy(hour => hour.Hour).ToDictionary(group => group.Key, group => group.Sum(hour => hour.Count));
        var covered = coveredHours.Where(hour => hour >= first && hour < to).ToHashSet();
        var all = counts.Keys.Concat(covered).ToList();

        if (all.Count == 0)
        {
            return new ChartData([], [new ChartSeries(LogsView.ChartSeries, [])]);
        }

        var last = all.Max();
        var start = all.Min();
        var count = (int)Math.Min((last - start).TotalHours + 1, MaxHours);
        var times = new List<DateTimeOffset>(count);
        var values = new List<double?>(count);

        start = last.AddHours(1 - count);

        for (var index = 0; index < count; index++)
        {
            var hour = start.AddHours(index);

            times.Add(hour);
            values.Add(ValueOf(hour, counts, covered));
        }

        return new ChartData(times, [new ChartSeries(LogsView.ChartSeries, values)]);
    }

    /// <summary>
    /// Adds a second series that repeats the count of every hour a gap span overlaps or that ends after the time the gaps are complete.
    /// </summary>
    /// <param name="chart">The chart of <see cref="Build"/></param>
    /// <param name="gaps">The gaps of the range</param>
    /// <returns>The chart, with one series when no hour is marked</returns>
    public static ChartData MarkUncertain(ChartData chart, LogGapList gaps)
    {
        ArgumentNullException.ThrowIfNull(chart);
        ArgumentNullException.ThrowIfNull(gaps);

        var counts = chart.Series[0].Values;
        var uncertain = new double?[counts.Count];
        var span = 0;
        var marked = false;

        for (var index = 0; index < counts.Count; index++)
        {
            var hour = chart.Times[index];
            var end = hour.AddHours(1);

            while (span < gaps.Spans.Count && gaps.Spans[span].To <= hour)
            {
                span++;
            }

            var overlapped = span < gaps.Spans.Count && gaps.Spans[span].From < end;

            if (counts[index] is not null && (overlapped || end > gaps.CompleteUntil))
            {
                uncertain[index] = counts[index];
                marked = true;
            }
        }

        return marked ? new ChartData(chart.Times, [chart.Series[0], new ChartSeries(LogsView.UncertainSeries, uncertain)]) : chart;
    }

    /// <summary>
    /// Gets the texts shown below the chart.
    /// </summary>
    /// <param name="chart">The chart of <see cref="MarkUncertain"/></param>
    /// <param name="gaps">The gaps of the range</param>
    /// <returns>The texts in the order they are shown</returns>
    public static IReadOnlyList<string> Notes(ChartData chart, LogGapList gaps)
    {
        ArgumentNullException.ThrowIfNull(chart);
        ArgumentNullException.ThrowIfNull(gaps);

        var notes = new List<string>();

        if (chart.Series.Count > 1)
        {
            var hours = chart.Series[1].Values.Count(value => value is not null);

            notes.Add(LogsView.Format(LogsView.UncertainHoursFormat, hours.ToString(CultureInfo.InvariantCulture)));
        }

        if (gaps.CompleteUntil is { } bound)
        {
            notes.Add(LogsView.Format(LogsView.GapsNotReadFormat, LogsView.ShowSeconds(bound)));
        }

        return notes;
    }

    /// <summary>
    /// Gets the point of an hour.
    /// </summary>
    /// <param name="hour">The start of the hour</param>
    /// <param name="counts">The counts of the template by hour</param>
    /// <param name="covered">The hours in which the source has lines</param>
    /// <returns>The count, 0 for a covered hour without the template, or <c>null</c> for a gap</returns>
    private static double? ValueOf(DateTimeOffset hour, Dictionary<DateTimeOffset, long> counts, HashSet<DateTimeOffset> covered)
    {
        if (counts.TryGetValue(hour, out var value))
        {
            return value;
        }

        return covered.Contains(hour) ? 0 : null;
    }

    #endregion // Methods
}