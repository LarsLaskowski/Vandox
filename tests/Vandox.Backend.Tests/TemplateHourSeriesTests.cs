using Vandox.Backend.Components.Charts;
using Vandox.Backend.Logs;
using Vandox.Storage;

namespace Vandox.Backend.Tests;

/// <summary>
/// Tests for <see cref="TemplateHourSeries"/>
/// </summary>
[TestClass]
public class TemplateHourSeriesTests
{
    #region Fields

    private static readonly DateTimeOffset _first = new(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);

    #endregion // Fields

    #region Methods

    /// <summary>
    /// The points are the counts of the template hours.
    /// </summary>
    [TestMethod]
    public void BuildCountsTemplateHours()
    {
        // Arrange
        var hours = new[] { Hour(0, 5), Hour(1, 7), Hour(2, 1) };
        var covered = new[] { At(0), At(1), At(2) };

        // Act
        var data = TemplateHourSeries.Build(hours, covered, At(0), At(3));

        // Assert
        Assert.AreSequenceEqual([At(0), At(1), At(2)], [.. data.Times], "one point per hour");
        Assert.HasCount(1, data.Series, "one series");
        Assert.AreEqual(LogsView.ChartSeries, data.Series[0].Label, "the fixed series label");
        Assert.AreSequenceEqual([5.0, 7.0, 1.0], data.Series[0].Values.ToArray(), "the counts of the template");
    }

    /// <summary>
    /// A covered hour without the template is 0.
    /// </summary>
    [TestMethod]
    public void BuildFillsCoveredHoursWithZero()
    {
        // Arrange
        var hours = new[] { Hour(1, 4) };
        var covered = new[] { At(0), At(1), At(2) };

        // Act
        var data = TemplateHourSeries.Build(hours, covered, At(0), At(3));

        // Assert
        Assert.AreSequenceEqual([At(0), At(1), At(2)], [.. data.Times], "one point per covered hour");
        Assert.AreSequenceEqual([0.0, 4.0, 0.0], data.Series[0].Values.ToArray(), "zero where the source logged without the template");
    }

    /// <summary>
    /// An hour the source did not log is a gap.
    /// </summary>
    [TestMethod]
    public void BuildLeavesUncoveredHoursAsGaps()
    {
        // Arrange
        var hours = new[] { Hour(0, 3) };
        var covered = new[] { At(0), At(2) };

        // Act
        var data = TemplateHourSeries.Build(hours, covered, At(0), At(3));

        // Assert
        Assert.AreSequenceEqual([At(0), At(1), At(2)], [.. data.Times], "every hour from the first to the last");
        Assert.AreSequenceEqual([3.0, null, 0.0], data.Series[0].Values.ToArray(), "a gap for the hour without lines of the source");
    }

    /// <summary>
    /// A range of more than 2,160 hours keeps its last 2,160 hours.
    /// </summary>
    [TestMethod]
    public void BuildKeepsTheLastHoursOfALongRange()
    {
        // Arrange
        const int total = 3000;

        var covered = Enumerable.Range(0, total).Select(At).ToArray();
        var hours = new[] { Hour(0, 9), Hour(total - 1, 2) };

        // Act
        var data = TemplateHourSeries.Build(hours, covered, At(0), At(total));

        // Assert
        Assert.HasCount(TemplateHourSeries.MaxHours, data.Times, "at most the last 2160 hours");
        Assert.AreEqual(At(total - TemplateHourSeries.MaxHours), data.Times[0], "the first kept hour");
        Assert.AreEqual(At(total - 1), data.Times[^1], "the last hour");
        Assert.AreEqual(2.0, data.Series[0].Values[^1], "the count of the last hour");
        Assert.AreEqual(0.0, data.Series[0].Values[0], "the early count is cut away");
    }

    /// <summary>
    /// Every hour with a count that a span overlaps is repeated in a second series; a touching span marks nothing and a gap stays a gap.
    /// </summary>
    [TestMethod]
    [TestCategory("AC4")]
    public void MarkUncertainRepeatsCountsOfOverlappedHours()
    {
        // Arrange
        var chart = Chart(3, 0, null, 5, 2, 7, 4);
        var gaps = Gaps(null,
                        (At(0).AddMinutes(10), At(0).AddMinutes(20)),
                        (At(1).AddMinutes(30), At(3)),
                        (At(4).AddMinutes(30), At(4).AddMinutes(30).AddTicks(10)),
                        (At(6), At(6).AddMinutes(10)));

        // Act
        var data = TemplateHourSeries.MarkUncertain(chart, gaps);

        // Assert
        Assert.AreSequenceEqual([.. chart.Times], [.. data.Times], "the same hours");
        Assert.HasCount(2, data.Series, "the counts and the uncertain counts");
        Assert.AreEqual(LogsView.ChartSeries, data.Series[0].Label, "the label of the first series");
        Assert.AreSequenceEqual([3.0, 0.0, null, 5.0, 2.0, 7.0, 4.0], data.Series[0].Values.ToArray(), "the first series is unchanged");
        Assert.AreEqual("Lines, uncertain", data.Series[1].Label, "the label of the second series");
        Assert.AreSequenceEqual([3.0, 0.0, null, null, 2.0, null, 4.0], data.Series[1].Values.ToArray(), "the counts of the overlapped hours");
    }

    /// <summary>
    /// Without a marked hour the chart keeps its one series.
    /// </summary>
    /// <param name="gap">The kind of span that marks no hour</param>
    [TestMethod]
    [TestCategory("AC4")]
    [DataRow("no span")]
    [DataRow("touching spans")]
    [DataRow("a span over a gap hour")]
    public void MarkUncertainWithoutOverlapKeepsOneSeries(string gap)
    {
        // Arrange
        var chart = Chart(3, null, 5);
        var gaps = gap switch
                   {
                       "no span" => Gaps(null),
                       "touching spans" => Gaps(null, (At(-1), At(0)), (At(3), At(4))),
                       "a span over a gap hour" => Gaps(null, (At(1).AddMinutes(10), At(1).AddMinutes(20))),
                       _ => throw new ArgumentOutOfRangeException(nameof(gap), gap, "unknown case")
                   };

        // Act
        var data = TemplateHourSeries.MarkUncertain(chart, gaps);

        // Assert
        Assert.HasCount(1, data.Series, $"one series with {gap}");
        Assert.AreSequenceEqual([3.0, null, 5.0], data.Series[0].Values.ToArray(), "the counts");
    }

    /// <summary>
    /// Every hour with a count that ends after the time the gaps are complete is marked.
    /// </summary>
    /// <param name="minutes">The minutes after the first hour up to which the gaps are complete</param>
    /// <param name="secondHour">Whether the second hour is marked</param>
    [TestMethod]
    [TestCategory("AC5")]
    [DataRow(120, false)]
    [DataRow(90, true)]
    public void MarkUncertainMarksHoursAfterTheReadGaps(int minutes, bool secondHour)
    {
        // Arrange
        var chart = Chart(1, 2, 3, null, 0);
        var gaps = Gaps(At(0).AddMinutes(minutes));

        // Act
        var data = TemplateHourSeries.MarkUncertain(chart, gaps);

        // Assert
        Assert.HasCount(2, data.Series, "the counts and the uncertain counts");
        Assert.AreSequenceEqual([null, secondHour ? 2.0 : null, 3.0, null, 0.0], data.Series[1].Values.ToArray(), "the hours that end after the bound");
    }

    /// <summary>
    /// The notes give the number of uncertain hours and then the time up to which the gaps are read.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    [TestCategory("AC6")]
    public void NotesNameTheEndOfTheReadGaps()
    {
        // Arrange
        var chart = Chart(1, 2, 3, 4);
        var bound = At(2).AddMinutes(30).AddSeconds(15).AddMilliseconds(500);
        var gaps = Gaps(bound, (At(0), At(0).AddMinutes(1)));
        var onlyBound = Gaps(At(3));
        var empty = Chart(1, null, null, null);

        // Act
        var notes = TemplateHourSeries.Notes(TemplateHourSeries.MarkUncertain(chart, gaps), gaps);
        var boundNotes = TemplateHourSeries.Notes(TemplateHourSeries.MarkUncertain(empty, onlyBound), onlyBound);
        var none = TemplateHourSeries.Notes(TemplateHourSeries.MarkUncertain(chart, Gaps(null)), Gaps(null));

        // Assert
        Assert.AreSequenceEqual([
                                    "Uncertain hours: 3. Log lines may be missing in each, so its count is only a lower bound.",
                                    "Gaps after 2026-10-01 12:30:15 UTC are not read; the hours after it count as uncertain."
                                ],
                                [.. notes],
                                "the hour of the span and the two after the bound, then the bound");
        Assert.AreSequenceEqual(["Gaps after 2026-10-01 13:00:00 UTC are not read; the hours after it count as uncertain."], [.. boundNotes], "no marked hour, but gaps not read");
        Assert.IsEmpty(none, "no note without marked hours");
    }

    /// <summary>
    /// Creates a chart with one value per hour from the first hour of the tests.
    /// </summary>
    /// <param name="values">The values</param>
    /// <returns>The chart</returns>
    private static ChartData Chart(params double?[] values)
    {
        return new ChartData([.. Enumerable.Range(0, values.Length).Select(At)], [new ChartSeries(LogsView.ChartSeries, values)]);
    }

    /// <summary>
    /// Creates a gap list.
    /// </summary>
    /// <param name="completeUntil">The time up to which the spans are complete</param>
    /// <param name="spans">The spans</param>
    /// <returns>The list</returns>
    private static LogGapList Gaps(DateTimeOffset? completeUntil, params (DateTimeOffset From, DateTimeOffset To)[] spans)
    {
        return new LogGapList
               {
                   Spans = [
                               .. spans.Select(span => new LogGapSpan
                                                       {
                                                           From = span.From,
                                                           To = span.To
                                                       })
                           ],
                   CompleteUntil = completeUntil
               };
    }

    /// <summary>
    /// Gets the start of an hour.
    /// </summary>
    /// <param name="offset">The hours after the first hour of the tests</param>
    /// <returns>The start of the hour</returns>
    private static DateTimeOffset At(int offset)
    {
        return _first.AddHours(offset);
    }

    /// <summary>
    /// Creates the count of a template in an hour.
    /// </summary>
    /// <param name="offset">The hours after the first hour of the tests</param>
    /// <param name="count">The number of lines</param>
    /// <returns>The template hour</returns>
    private static TemplateHour Hour(int offset, long count)
    {
        return new TemplateHour
               {
                   Hour = At(offset),
                   Count = count
               };
    }

    #endregion // Methods
}