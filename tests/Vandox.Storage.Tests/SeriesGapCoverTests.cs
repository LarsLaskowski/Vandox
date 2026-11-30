using System.Globalization;

using Vandox.Core.Model;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for <see cref="SeriesGapCover"/>
/// </summary>
[TestClass]
public class SeriesGapCoverTests
{
    #region Constants

    private const string Agent = "agent-1";

    #endregion // Constants

    #region Methods

    /// <summary>
    /// A gap of every collector with a specific cause cuts the sequence gap and the no-data gap of its agent; the rests keep the gaps' fields.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void ApplyAgentGapCutsSequenceAndNoDataOfSameAgent()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 0, 30),
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 40, 80),
                                   Gap(Agent, GapKind.Sequence, GapCause.SpoolDropped, string.Empty, 10, 20),
                                   Gap(Agent, GapKind.Sequence, GapCause.Unknown, string.Empty, 50, 60)
                               ];

        // Act
        var (rests, completeUntil) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual(["agent-1|sequence|0-10|sequence_missing|", "agent-1|sequence|10-20|spool_dropped|", "agent-1|sequence|20-30|sequence_missing|", "agent-1|time|40-50|no_data|", "agent-1|sequence|50-60|unknown|", "agent-1|time|60-80|no_data|"],
                                rests.Select(Describe).ToList(),
                                "the sequence gap and the no-data gap lose the spans of the specific gaps, the specific gaps stay, in order of their start");
        Assert.IsNull(completeUntil, "nothing was dropped");
    }

    /// <summary>
    /// A sequence gap cuts the no-data gap of its agent, also where the sequence gap is cut itself by a specific gap.
    /// </summary>
    [TestMethod]
    [TestCategory("AC3")]
    [TestCategory("AC5")]
    public void ApplySequenceGapCutsNoData()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 0, 100),
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 10, 40),
                                   Gap(Agent, GapKind.Sequence, GapCause.AgentNotRunning, string.Empty, 20, 30)
                               ];

        // Act
        var (rests, _) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual(["agent-1|time|0-10|no_data|", "agent-1|sequence|10-20|sequence_missing|", "agent-1|sequence|20-30|agent_not_running|", "agent-1|sequence|30-40|sequence_missing|", "agent-1|time|40-100|no_data|"],
                                rests.Select(Describe).ToList(),
                                "the no-data gap is cut by the whole span of the sequence gap, including the part a specific gap covers");
    }

    /// <summary>
    /// A gap that a specific gap covers completely is not listed at all.
    /// </summary>
    [TestMethod]
    [TestCategory("AC3")]
    public void ApplyGapCoveredCompletelyIsDropped()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 10, 20),
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 12, 18),
                                   Gap(Agent, GapKind.Sequence, GapCause.AgentNotRunning, string.Empty, 5, 25)
                               ];

        // Act
        var (rests, completeUntil) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual(["agent-1|sequence|5-25|agent_not_running|"], rests.Select(Describe).ToList(), "only the covering gap is left");
        Assert.IsNull(completeUntil, "nothing was dropped by the cap");
    }

    /// <summary>
    /// A gap of another agent covers nothing.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void ApplyGapOfOtherAgentCutsNothing()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 10, 40),
                                   Gap("agent-2", GapKind.Sequence, GapCause.AgentNotRunning, string.Empty, 0, 100)
                               ];

        // Act
        var (rests, _) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual(["agent-2|sequence|0-100|agent_not_running|", "agent-1|sequence|10-40|sequence_missing|"], rests.Select(Describe).ToList(), "both stay whole");
    }

    /// <summary>
    /// A gap of one collector covers nothing, whatever its cause; neither does a sequence or no-data gap with a collector cut.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void ApplyCollectorGapCutsNothing()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 10, 40),
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 50, 90),
                                   Gap(Agent, GapKind.Sequence, GapCause.CollectorTimeout, "logs", 0, 100),
                                   Gap(Agent, GapKind.Sequence, GapCause.Unknown, "system", 0, 100)
                               ];

        // Act
        var (rests, _) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual(["agent-1|sequence|0-100|collector_timeout|logs", "agent-1|sequence|0-100|unknown|system", "agent-1|sequence|10-40|sequence_missing|", "agent-1|time|50-90|no_data|"],
                                rests.Select(Describe).ToList(),
                                "every gap stays whole, ordered by start with the input order kept for equal starts");
    }

    /// <summary>
    /// Spans that only touch cut nothing.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void ApplyTouchingGapCutsNothing()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 20, 30),
                                   Gap(Agent, GapKind.Sequence, GapCause.SpoolDropped, string.Empty, 10, 20)
                               ];

        // Act
        var (rests, _) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual(["agent-1|sequence|10-20|spool_dropped|", "agent-1|sequence|20-30|sequence_missing|"], rests.Select(Describe).ToList(), "the sequence gap ends where the other starts and stays whole");
    }

    /// <summary>
    /// A rest of a cut no-data gap of at most two minutes is dropped, a longer one and a short gap that was never cut stay.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void ApplyShortNoDataRestIsDropped()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 0, 52),
                                   Gap(Agent, GapKind.Sequence, GapCause.SpoolDropped, string.Empty, 2, 50),
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 100, 101),
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 200, 210),
                                   Gap(Agent, GapKind.Sequence, GapCause.SpoolDropped, string.Empty, 203, 205),
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 300, 303),
                                   Gap(Agent, GapKind.Sequence, GapCause.SpoolDropped, string.Empty, 301, 302)
                               ];

        // Act
        var (rests, _) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual([
                                    "agent-1|sequence|2-50|spool_dropped|",
                                    "agent-1|time|100-101|no_data|",
                                    "agent-1|time|200-203|no_data|",
                                    "agent-1|sequence|203-205|spool_dropped|",
                                    "agent-1|time|205-210|no_data|",
                                    "agent-1|sequence|301-302|spool_dropped|"
                                ],
                                rests.Select(Describe).ToList(),
                                "the rests of 2 minutes (0-2, 50-52) and of 1 minute (300-301, 302-303) are dropped; the rests of 3 and 5 minutes and the 1-minute gap that was never cut stay");
    }

    /// <summary>
    /// A rest longer than two minutes keeps the cause, state and kind of its gap.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void ApplyLongerRestKeepsCauseAndState()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Time, GapCause.NoData, string.Empty, 0, 60, GapState.Open),
                                   Gap(Agent, GapKind.Sequence, GapCause.AgentNotRunning, string.Empty, 20, 30),
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 100, 160, GapState.Open),
                                   Gap(Agent, GapKind.Sequence, GapCause.SpoolDropped, string.Empty, 110, 120)
                               ];

        // Act
        var (rests, _) = SeriesGapCover.Apply(gaps);

        // Assert
        Assert.AreSequenceEqual([
                                    "agent-1|time|open|0-20|no_data|",
                                    "agent-1|sequence|final|20-30|agent_not_running|",
                                    "agent-1|time|open|30-60|no_data|",
                                    "agent-1|sequence|open|100-110|sequence_missing|",
                                    "agent-1|sequence|final|110-120|spool_dropped|",
                                    "agent-1|sequence|open|120-160|sequence_missing|"
                                ],
                                rests.Select(rest => $"{rest.AgentId}|{rest.Kind}|{rest.State}|{Minutes(rest.From)}-{Minutes(rest.To)}|{rest.Cause}|{rest.Collector}").ToList(),
                                "both rests of each cut gap keep its kind, state and cause");
    }

    /// <summary>
    /// Gaps nothing covers come back in order of their start, and an empty list stays empty without a completeness time.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    public void ApplyUncutGapsAreSortedByStart()
    {
        // Arrange
        List<SeriesGap> gaps = [
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 30, 40),
                                   Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, 10, 20)
                               ];

        // Act
        var (rests, completeUntil) = SeriesGapCover.Apply(gaps);
        var (none, noneUntil) = SeriesGapCover.Apply([]);

        // Assert
        Assert.AreSequenceEqual(["agent-1|sequence|10-20|sequence_missing|", "agent-1|sequence|30-40|sequence_missing|"], rests.Select(Describe).ToList(), "ordered by start");
        Assert.IsNull(completeUntil, "nothing was dropped");
        Assert.IsEmpty(none, "an empty list stays empty");
        Assert.IsNull(noneUntil, "and complete");
    }

    /// <summary>
    /// Rests can outnumber the input: 500 overlapping long sequence gaps split by 500 short specific gaps of one agent leave at most 1,000 rows, with the start of the first dropped rest as the completeness time.
    /// </summary>
    [TestMethod]
    [TestCategory("AC5")]
    [TestCategory("AC6")]
    public void ApplySplitRestsStayWithinMaxGaps()
    {
        // Arrange: the specific gaps lie at minutes 0, 2, 4, ... and last one minute each; the long gaps all span minute -1 to 1,000.
        // Every long gap leaves the rest -1..0, the 499 holes between the specific gaps (1..2, 3..4, ...) and the tail 999..1000.
        var gaps = new List<SeriesGap>();

        for (var index = 0; index < 500; index++)
        {
            gaps.Add(Gap(Agent, GapKind.Sequence, GapCause.SequenceMissing, string.Empty, -1, 1000));
            gaps.Add(Gap(Agent, GapKind.Sequence, GapCause.Unknown, string.Empty, index * 2, (index * 2) + 1));
        }

        // Act
        var (rests, completeUntil) = SeriesGapCover.Apply(gaps);

        // Assert: sorted by start, the rows are 500 rests from minute -1, the specific gap at 0, and 500 rests from minute 1; the row 1,001 is a rest from minute 1.
        Assert.HasCount(TimeSeriesService.MaxGaps, rests, "the list is capped");
        Assert.AreEqual(At(-1), rests[0].From, "the first row starts at minute -1");
        Assert.IsTrue(rests.Zip(rests.Skip(1)).All(pair => pair.First.From <= pair.Second.From), "the rows are in order of their start");
        Assert.AreEqual(At(1), completeUntil, "the list is complete up to the start of the first rest that was dropped");
        Assert.IsTrue(rests.All(rest => rest.From <= completeUntil), "no row starts after the completeness time");
    }

    /// <summary>
    /// Creates a gap of an agent from minute to minute after <see cref="Samples.Base"/>.
    /// </summary>
    /// <param name="agent">The agent ID</param>
    /// <param name="kind">The kind</param>
    /// <param name="cause">The cause</param>
    /// <param name="collector">The collector</param>
    /// <param name="fromMinutes">The start in minutes</param>
    /// <param name="toMinutes">The end in minutes</param>
    /// <param name="state">The state</param>
    /// <returns>The gap</returns>
    private static SeriesGap Gap(string agent, string kind, string cause, string collector, int fromMinutes, int toMinutes, string state = GapState.Final)
    {
        return new SeriesGap
               {
                   AgentId = agent,
                   Kind = kind,
                   Cause = cause,
                   State = state,
                   Collector = collector,
                   From = At(fromMinutes),
                   To = At(toMinutes)
               };
    }

    /// <summary>
    /// Gets an instant a number of minutes after <see cref="Samples.Base"/>.
    /// </summary>
    /// <param name="minutes">The minutes</param>
    /// <returns>The instant</returns>
    private static DateTimeOffset At(int minutes)
    {
        return Samples.Base.AddMinutes(minutes);
    }

    /// <summary>
    /// Describes a gap by agent, kind, span in minutes, cause and collector.
    /// </summary>
    /// <param name="gap">The gap</param>
    /// <returns>The description</returns>
    private static string Describe(SeriesGap gap)
    {
        return $"{gap.AgentId}|{gap.Kind}|{Minutes(gap.From)}-{Minutes(gap.To)}|{gap.Cause}|{gap.Collector}";
    }

    /// <summary>
    /// Gets the minutes after <see cref="Samples.Base"/> of an instant as text.
    /// </summary>
    /// <param name="instant">The instant</param>
    /// <returns>The minutes</returns>
    private static string Minutes(DateTimeOffset instant)
    {
        return (instant - Samples.Base).TotalMinutes.ToString("0", CultureInfo.InvariantCulture);
    }

    #endregion // Methods
}