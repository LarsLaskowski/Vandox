using Vandox.Core.Model;

namespace Vandox.Storage.Tests;

/// <summary>
/// Tests for the log gap read of <see cref="SqliteStore"/>
/// </summary>
[TestClass]
public class SqliteStoreLogGapsTests
{
    #region Constants

    private const string Prefix = "store: invalid query: ";

    #endregion // Constants

    #region Properties

    /// <summary>
    /// Gets or sets the context of the running test.
    /// </summary>
    public TestContext TestContext { get; set; } = null!;

    #endregion // Properties

    #region Methods

    /// <summary>
    /// A gap is returned only when it can lose log lines. Each case is alone in its store, so an excluded one is excluded by its own property.
    /// </summary>
    /// <param name="gap">The gap stored</param>
    /// <param name="returned">Whether the gap is returned</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    [DataRow("record of logs", true)]
    [DataRow("record of no collector", true)]
    [DataRow("record of an unnamed collector", true)]
    [DataRow("record without a cause", true)]
    [DataRow("open sequence row", true)]
    [DataRow("final sequence row", true)]
    [DataRow("record of the agent downtime", false)]
    [DataRow("record of systemd", false)]
    [DataRow("time row", false)]
    [DataRow("closed sequence row", false)]
    public async Task SqliteStoreLogGapsReturnsOnlyGapsThatCanLoseLines(string gap, bool returned)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await ArrangeAsync(directory, store, gap);

        // Act
        var result = await store.LogGapsAsync(Query(0, 60), TestContext.CancellationToken);

        // Assert
        (DateTimeOffset From, DateTimeOffset To)[] expected = returned ? [(At(10), At(20))] : [];

        Assert.AreSequenceEqual(expected, Spans(result), $"the spans with a {gap}");
        Assert.IsNull(result.CompleteUntil, "no span was dropped");
    }

    /// <summary>
    /// Records of many distinct unnamed collectors are all returned, and a record of another named collector after them stays excluded.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC1")]
    public async Task SqliteStoreLogGapsReturnsSpansOfManyUnnamedCollectors()
    {
        // Arrange
        const int count = 100;

        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        foreach (var index in Enumerable.Range(0, count))
        {
            await InsertRecordsAsync(directory, $"collector-{index:000}", index * 2);
        }

        await InsertRecordsAsync(directory, "systemd", count * 2);

        // Act
        var result = await store.LogGapsAsync(Query(0, 240), TestContext.CancellationToken);

        // Assert
        var expected = Enumerable.Range(0, count).Select(index => (At(index * 2), At((index * 2) + 1))).ToArray();

        Assert.AreSequenceEqual(expected, Spans(result), "one span per unnamed collector, none of systemd");
    }

    /// <summary>
    /// The spans are clipped to the range, sorted by start, and merged when they overlap or touch.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    public async Task SqliteStoreLogGapsClipsAndMergesSpans()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await InsertRowAsync(directory, 90, 120, 1);
        await InsertRowAsync(directory, 5, 20, 3);
        await InsertRowAsync(directory, 200, 210, 5);
        await WriteRecordAsync(store, GapCause.NoData, "logs", 50, 60, 0);
        await WriteRecordAsync(store, GapCause.NoData, "logs", -10, 10, 0);
        await WriteRecordAsync(store, GapCause.NoData, "logs", 20, 30, 0);
        await WriteRecordAsync(store, GapCause.NoData, "logs", -20, 0, 0);

        // Act
        var result = await store.LogGapsAsync(Query(0, 100), TestContext.CancellationToken);

        // Assert
        Assert.AreSequenceEqual([(At(0), At(30)), (At(50), At(60)), (At(90), At(100))], Spans(result), "clipped, sorted and merged");
        Assert.IsNull(result.CompleteUntil, "no span was dropped");
    }

    /// <summary>
    /// At most 1,000 merged spans are returned; past that the result names the start of the first dropped span.
    /// </summary>
    /// <param name="rows">The number of stored gap rows, 20 seconds apart</param>
    /// <param name="seconds">The length of each span in seconds</param>
    /// <param name="spans">The number of spans expected</param>
    /// <param name="completeSeconds">The seconds after the start at which the spans are complete, -1 for all</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC2")]
    [DataRow(1000, 10, 1000, -1)]
    [DataRow(1001, 10, 1000, 20000)]
    [DataRow(1200, 10, 1000, 20000)]
    [DataRow(1200, 30, 1, -1)]
    public async Task SqliteStoreLogGapsCapsSpansAtThousand(int rows, int seconds, int spans, int completeSeconds)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        await TimeSeriesSamples.InsertGapRowsAsync(directory.Path, rows, At(0), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(seconds), TestContext.CancellationToken);

        // Act
        var result = await store.LogGapsAsync(Query(0, 480), TestContext.CancellationToken);

        // Assert
        DateTimeOffset? expected = completeSeconds < 0 ? null : At(0).AddSeconds(completeSeconds);

        Assert.HasCount(spans, result.Spans, "the merged spans");
        Assert.AreEqual(At(0), result.Spans[0].From, "the earliest spans are kept");
        Assert.AreEqual(expected, result.CompleteUntil, "the start of the first dropped span, or none");
    }

    /// <summary>
    /// A reversed, empty or unstorable range is refused with the rule it breaks.
    /// </summary>
    /// <param name="range">The broken range</param>
    /// <param name="rule">The rule named</param>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    [DataRow("reversed", "from must be before to")]
    [DataRow("empty", "from must be before to")]
    [DataRow("too early", "from and to must be within the storable range")]
    [DataRow("too late", "from and to must be within the storable range")]
    public async Task SqliteStoreLogGapsRefusesABrokenRange(string range, string rule)
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);

        var (from, to) = range switch
                         {
                             "reversed" => (At(10), At(5)),
                             "empty" => (At(5), At(5)),
                             "too early" => (StorableTime.Min.AddTicks(-1), At(5)),
                             "too late" => (At(5), StorableTime.Max.AddTicks(1)),
                             _ => throw new ArgumentOutOfRangeException(nameof(range), range, "unknown range")
                         };

        var query = new LogGapQuery
                    {
                        From = from,
                        To = to
                    };

        // Act
        var exception = await Assert.ThrowsExactlyAsync<InvalidQueryException>(() => store.LogGapsAsync(query, TestContext.CancellationToken));

        // Assert
        Assert.AreEqual(Prefix + rule, exception.Message, $"the message of the {range} range");
    }

    /// <summary>
    /// A cancelled token ends the read.
    /// </summary>
    /// <returns>A task that completes when the test is done</returns>
    [TestMethod]
    [TestCategory("AC3")]
    public async Task SqliteStoreLogGapsEndsWithTheToken()
    {
        // Arrange
        using var directory = new TempDirectory();
        await using var store = await SqliteStore.OpenAsync(directory.Path, TestContext.CancellationToken);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);

        await stop.CancelAsync();

        // Act
        var exception = await Assert.ThrowsAsync<OperationCanceledException>(() => store.LogGapsAsync(Query(0, 60), stop.Token));

        // Assert
        Assert.IsNotNull(exception, "the read ended with an OperationCanceledException");
    }

    /// <summary>
    /// Gets an instant a number of minutes after <see cref="Samples.Base"/>.
    /// </summary>
    /// <param name="minutes">The minutes</param>
    /// <returns>The instant</returns>
    private static DateTimeOffset At(double minutes)
    {
        return ServiceHistorySamples.At(minutes);
    }

    /// <summary>
    /// Creates a query of a range in minutes after <see cref="Samples.Base"/>.
    /// </summary>
    /// <param name="from">The start of the range</param>
    /// <param name="to">The end of the range</param>
    /// <returns>The query</returns>
    private static LogGapQuery Query(int from, int to)
    {
        return new LogGapQuery
               {
                   From = At(from),
                   To = At(to)
               };
    }

    /// <summary>
    /// Gets the spans of a result as pairs.
    /// </summary>
    /// <param name="result">The result</param>
    /// <returns>The pairs in the order of the result</returns>
    private static (DateTimeOffset From, DateTimeOffset To)[] Spans(LogGapList result)
    {
        return [.. result.Spans.Select(span => (span.From, span.To))];
    }

    /// <summary>
    /// Stores the gap of a case, from minute 10 to minute 20.
    /// </summary>
    /// <param name="directory">The store directory</param>
    /// <param name="store">The store</param>
    /// <param name="gap">The case</param>
    /// <returns>A task that completes when the gap is stored</returns>
    private Task ArrangeAsync(TempDirectory directory, SqliteStore store, string gap)
    {
        return gap switch
               {
                   "record of logs" => WriteRecordAsync(store, GapCause.NoData, "logs", 10, 20, 0),
                   "record of no collector" => WriteRecordAsync(store, GapCause.SpoolDropped, string.Empty, 10, 20, 5),
                   "record of an unnamed collector" => WriteRecordAsync(store, GapCause.NoData, "future", 10, 20, 0),
                   "record without a cause" => TimeSeriesSamples.InsertRecordAsync(directory.Path, "gap", At(20), "{\"from\":\"2026-10-01T10:10:00Z\",\"to\":\"2026-10-01T10:20:00Z\"}", TestContext.CancellationToken),
                   "open sequence row" => InsertRowAsync(directory, 10, 20, 1),
                   "final sequence row" => InsertRowAsync(directory,
                                                          new SampleGap
                                                          {
                                                              State = GapState.Final,
                                                              FirstSeq = 1,
                                                              LastSeq = 2,
                                                              From = At(10),
                                                              To = At(20)
                                                          }),
                   "record of the agent downtime" => WriteRecordAsync(store, GapCause.AgentNotRunning, string.Empty, 10, 20, 0),
                   "record of systemd" => WriteRecordAsync(store, GapCause.NoData, "systemd", 10, 20, 0),
                   "time row" => InsertRowAsync(directory,
                                                new SampleGap
                                                {
                                                    Kind = GapKind.Time,
                                                    FromSeq = 1,
                                                    ToSeq = 2,
                                                    From = At(10),
                                                    To = At(20)
                                                }),
                   "closed sequence row" => InsertRowAsync(directory,
                                                           new SampleGap
                                                           {
                                                               State = GapState.Closed,
                                                               FirstSeq = 1,
                                                               LastSeq = 2,
                                                               From = At(10),
                                                               To = At(20)
                                                           }),
                   _ => throw new ArgumentOutOfRangeException(nameof(gap), gap, "unknown case")
               };
    }

    /// <summary>
    /// Writes a gap record through the store.
    /// </summary>
    /// <param name="store">The store</param>
    /// <param name="cause">The cause</param>
    /// <param name="collector">The collector, empty for none</param>
    /// <param name="from">The start of the span in minutes</param>
    /// <param name="to">The end of the span in minutes</param>
    /// <param name="firstSeq">The first missing number, 0 for none</param>
    /// <returns>A task that completes when the record is stored</returns>
    private Task WriteRecordAsync(SqliteStore store, string cause, string collector, int from, int to, ulong firstSeq)
    {
        var record = TimeSeriesSamples.GapRecord(At(to), At(from), At(to), cause, collector, firstSeq, firstSeq);

        return TimeSeriesSamples.WriteAsync(store, "agent-1", "boot-1", TestContext.CancellationToken, record);
    }

    /// <summary>
    /// Inserts one gap record of a collector with a span of one minute.
    /// </summary>
    /// <param name="directory">The store directory</param>
    /// <param name="collector">The collector</param>
    /// <param name="minute">The start of the span in minutes</param>
    /// <returns>A task that completes when the record is stored</returns>
    private Task InsertRecordsAsync(TempDirectory directory, string collector, int minute)
    {
        return ServiceHistorySamples.InsertCollectorGapsAsync(directory.Path, collector, 1, At(minute), TimeSpan.Zero, TimeSpan.FromMinutes(1), TestContext.CancellationToken);
    }

    /// <summary>
    /// Inserts an open sequence gap row.
    /// </summary>
    /// <param name="directory">The store directory</param>
    /// <param name="from">The start of the span in minutes</param>
    /// <param name="to">The end of the span in minutes</param>
    /// <param name="firstSeq">The first missing number; the last is one more</param>
    /// <returns>A task that completes when the row is stored</returns>
    private Task InsertRowAsync(TempDirectory directory, int from, int to, long firstSeq)
    {
        return InsertRowAsync(directory,
                              new SampleGap
                              {
                                  FirstSeq = firstSeq,
                                  LastSeq = firstSeq + 1,
                                  From = At(from),
                                  To = At(to)
                              });
    }

    /// <summary>
    /// Inserts a gap row.
    /// </summary>
    /// <param name="directory">The store directory</param>
    /// <param name="row">The row</param>
    /// <returns>A task that completes when the row is stored</returns>
    private Task InsertRowAsync(TempDirectory directory, SampleGap row)
    {
        return TimeSeriesSamples.InsertGapAsync(directory.Path, row, TestContext.CancellationToken);
    }

    #endregion // Methods
}