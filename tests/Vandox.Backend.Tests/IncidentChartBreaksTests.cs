using Vandox.Backend.Components.Charts;
using Vandox.Backend.Incidents;
using Vandox.Core.Model;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="IncidentChartBreaks"/>
/// </summary>
[TestClass]
public class IncidentChartBreaksTests
{
    #region Fields

    private static readonly DateTimeOffset _start = new(2026, 10, 12, 4, 0, 0, TimeSpan.Zero);

    #endregion // Fields

    #region Methods

    /// <summary>
    /// A gap breaks the charts of the collectors it concerns only: a named collector its own chart, no collector or an unnamed one all three, another named collector none.
    /// </summary>
    /// <param name="gapCollector">The collector of the gap</param>
    /// <param name="chartCollector">The collector of the chart</param>
    /// <param name="broken">Whether the chart gets a break</param>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow("processes", "processes", true)]
    [DataRow("processes", "system", false)]
    [DataRow("processes", "connections", false)]
    [DataRow("system", "system", true)]
    [DataRow("system", "processes", false)]
    [DataRow("connections", "connections", true)]
    [DataRow("connections", "system", false)]
    [DataRow("", "processes", true)]
    [DataRow("", "system", true)]
    [DataRow("", "connections", true)]
    [DataRow("future-collector", "processes", true)]
    [DataRow("future-collector", "system", true)]
    [DataRow("future-collector", "connections", true)]
    [DataRow("mariadb", "processes", false)]
    [DataRow("mariadb", "system", false)]
    [DataRow("mariadb", "connections", false)]
    [DataRow("logs", "connections", false)]
    public void IncidentChartBreaksFollowTheCollectorOfTheGap(string gapCollector, string chartCollector, bool broken)
    {
        // Arrange
        var chart = Chart(0, 10, 20);
        var gaps = new[] { Gap(12, 15, gapCollector) };

        // Act
        var result = IncidentChartBreaks.Insert(chart, gaps, chartCollector, null, _start.AddHours(1));

        // Assert
        Assert.IsNotNull(result, "the chart is kept");
        Assert.AreSequenceEqual(broken ? [At(0), At(10), At(12), At(20)] : [At(0), At(10), At(20)], [.. result.Times], "the times, with a break at the start of the gap only for a collector the gap concerns");
    }

    /// <summary>
    /// The break lies at the start of the gap when that is strictly between the two points, else at the midpoint of the two points.
    /// </summary>
    [TestMethod]
    [TestCategory("AC7")]
    public void IncidentChartBreaksUseTheMidpointWhenTheGapStartsAtOrBeforeThePoint()
    {
        // Arrange
        var chart = Chart(0, 10, 20, 30);
        var gaps = new[] { Gap(0, 25, string.Empty) };

        // Act
        var result = IncidentChartBreaks.Insert(chart, gaps, "processes", null, _start.AddHours(1));

        // Assert
        Assert.IsNotNull(result, "the chart is kept");
        Assert.AreSequenceEqual([At(0), At(5), At(10), At(15), At(20), At(25), At(30)], [.. result.Times], "midpoints for the intervals the gap starts before or at, its start for the one it starts in");
    }

    /// <summary>
    /// Two points one tick apart have no time between them: a gap over the interval adds no break, because the midpoint is the earlier point.
    /// </summary>
    [TestMethod]
    [TestCategory("AC7")]
    public void IncidentChartBreaksAddNoTimeBetweenPointsOneTickApart()
    {
        // Arrange
        var chart = new ChartData([At(0), At(0).AddTicks(1)], [new ChartSeries("a", [1.0, 2.0])]);
        var gaps = new[] { Gap(0, 10, string.Empty) };

        // Act
        var result = IncidentChartBreaks.Insert(chart, gaps, "processes", null, _start.AddHours(1));

        // Assert
        Assert.AreSame(chart, result, "the midpoint of two points one tick apart is the earlier point, so nothing is inserted");
    }

    /// <summary>
    /// A break holds no value in any series and no bridge, and the points around it keep their values.
    /// </summary>
    [TestMethod]
    [TestCategory("AC7")]
    public void IncidentChartBreaksHoldNothingInEverySeries()
    {
        // Arrange
        var times = new[] { At(0), At(10), At(20) };
        var chart = new ChartData(times,
                                  [new ChartSeries("a", [1.0, 2.0, 3.0], [false, false, false]), new ChartSeries("b", [4.0, null, 6.0], [false, true, false])]);
        var gaps = new[] { Gap(12, 18, string.Empty) };

        // Act
        var result = IncidentChartBreaks.Insert(chart, gaps, "system", null, _start.AddHours(1));

        // Assert
        Assert.IsNotNull(result, "the chart is kept");
        Assert.AreSequenceEqual([At(0), At(10), At(12), At(20)], [.. result.Times], "one break");
        Assert.AreSequenceEqual([1.0, 2.0, null, 3.0], [.. result.Series[0].Values], "the break is no value, never 0");
        Assert.AreSequenceEqual([4.0, null, null, 6.0], [.. result.Series[1].Values], "the break is no value in the second series either");
        Assert.AreSequenceEqual([false, false, false, false], [.. result.Series[0].Bridged], "no bridge in the first series");
        Assert.AreSequenceEqual([false, true, false, false], [.. result.Series[1].Bridged], "the flags of the points are kept, the break bridges nothing");
        Assert.IsFalse(result.Stacked, "a line chart stays a line chart");
    }

    /// <summary>
    /// A stacked chart with a break stays stacked, and the break is no value in any series.
    /// </summary>
    [TestMethod]
    [TestCategory("AC7")]
    public void IncidentChartBreaksKeepAStackedChartStacked()
    {
        // Arrange
        var chart = new ChartData([At(0), At(10)], [new ChartSeries("a", [1.0, 2.0]), new ChartSeries("b", [3.0, 4.0])], true);
        var gaps = new[] { Gap(4, 8, "processes") };

        // Act
        var result = IncidentChartBreaks.Insert(chart, gaps, "processes", null, _start.AddHours(1));

        // Assert
        Assert.IsNotNull(result, "the chart is kept");
        Assert.IsTrue(result.Stacked, "the chart stays stacked");
        Assert.AreSequenceEqual([At(0), At(4), At(10)], [.. result.Times], "one break");
        Assert.IsTrue(result.Series.All(series => series.Values[1] is null), "the break is no value in any series");
        Assert.AreSequenceEqual([1.0, 2.0], [.. result.Series[0].Values.Where(value => value is not null)], "the other points keep their values");
    }

    /// <summary>
    /// Every interval the span after the completeness time overlaps is broken, for every collector.
    /// </summary>
    /// <param name="collector">The collector of the chart</param>
    [TestMethod]
    [TestCategory("AC7")]
    [DataRow("processes")]
    [DataRow("system")]
    [DataRow("connections")]
    public void IncidentChartBreaksEveryIntervalAfterTheCompletenessTime(string collector)
    {
        // Arrange
        var chart = Chart(0, 10, 20, 30);

        // Act
        var result = IncidentChartBreaks.Insert(chart, [], collector, At(15), _start.AddHours(1));

        // Assert
        Assert.IsNotNull(result, "the chart is kept");
        Assert.AreSequenceEqual([At(0), At(10), At(15), At(20), At(25), At(30)], [.. result.Times], "the interval the time lies in is broken at that time, the later one at its midpoint, the earlier ones not");
    }

    /// <summary>
    /// Without a gap, without a completeness time, or with a gap that touches no interval the chart is returned itself, and a chart without two points is never broken.
    /// </summary>
    [TestMethod]
    [TestCategory("AC7")]
    public void IncidentChartBreaksReturnTheChartItselfWithoutAnOverlap()
    {
        // Arrange
        var chart = Chart(10, 20);
        var single = Chart(10);
        var before = new[] { Gap(2, 10, string.Empty) };
        var after = new[] { Gap(20, 30, string.Empty) };
        var all = new[] { Gap(0, 60, string.Empty) };

        // Act
        var none = IncidentChartBreaks.Insert(chart, [], "processes", null, _start.AddHours(1));
        var endsAtFirst = IncidentChartBreaks.Insert(chart, before, "processes", null, _start.AddHours(1));
        var startsAtLast = IncidentChartBreaks.Insert(chart, after, "processes", null, _start.AddHours(1));
        var singlePoint = IncidentChartBreaks.Insert(single, all, "processes", At(0), _start.AddHours(1));
        var missing = IncidentChartBreaks.Insert(null, all, "processes", At(0), _start.AddHours(1));

        // Assert
        Assert.AreSame(chart, none, "no gap, no break");
        Assert.AreSame(chart, endsAtFirst, "a gap that ends at the first point lies outside the interval");
        Assert.AreSame(chart, startsAtLast, "a gap that starts at the last point lies outside the interval");
        Assert.AreSame(single, singlePoint, "one point has no interval");
        Assert.IsNull(missing, "no chart stays none");
    }

    /// <summary>
    /// The span after the completeness time ends at the window end, so a completeness time at or after the last point breaks nothing.
    /// </summary>
    [TestMethod]
    [TestCategory("AC7")]
    public void IncidentChartBreaksIgnoreACompletenessTimeAfterTheLastPoint()
    {
        // Arrange
        var chart = Chart(0, 10);

        // Act
        var result = IncidentChartBreaks.Insert(chart, [], "system", At(10), At(60));

        // Assert
        Assert.AreSame(chart, result, "the span lies after the last point");
    }

    /// <summary>
    /// Creates a chart with one series that has a point at each of the given minutes after the base time.
    /// </summary>
    /// <param name="minutes">The minutes</param>
    /// <returns>The chart</returns>
    private static ChartData Chart(params int[] minutes)
    {
        return new ChartData([.. minutes.Select(At)], [new ChartSeries("a", [.. minutes.Select(minute => (double?)minute + 1)])]);
    }

    /// <summary>
    /// Creates a gap between two minutes after the base time.
    /// </summary>
    /// <param name="from">The start in minutes</param>
    /// <param name="to">The end in minutes</param>
    /// <param name="collector">The collector</param>
    /// <returns>The gap</returns>
    private static SeriesGap Gap(int from, int to, string collector)
    {
        return new SeriesGap
               {
                   AgentId = "agent-1",
                   Kind = GapKind.Time,
                   Cause = GapCause.NoData,
                   State = GapState.Final,
                   Collector = collector,
                   From = At(from),
                   To = At(to)
               };
    }

    /// <summary>
    /// Returns a time in minutes after the base time.
    /// </summary>
    /// <param name="minutes">The minutes</param>
    /// <returns>The time</returns>
    private static DateTimeOffset At(int minutes)
    {
        return _start.AddMinutes(minutes);
    }

    #endregion // Methods
}