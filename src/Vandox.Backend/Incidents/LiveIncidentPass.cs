using Microsoft.Extensions.Logging;

using Vandox.Backend.Hosting;
using Vandox.Core.Model;
using Vandox.Storage;

namespace Vandox.Backend.Incidents;

/// <summary>
/// One pass that builds the incidents the agent's newest records touch.
/// </summary>
public sealed class LiveIncidentPass
{
    #region Constants

    /// <summary>
    /// The most touches one pass reads.
    /// </summary>
    public const int MaxRecordsPerPass = 10000;

    #endregion // Constants

    #region Fields

    private readonly ILiveIncidentStore _store;
    private readonly Func<DateTimeOffset, IncidentReconstructor> _reconstructor;
    private readonly TimeSpan _before;
    private readonly TimeSpan _after;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;

    #endregion // Fields

    #region Constructors

    /// <summary>
    /// Initializes a new instance of the <see cref="LiveIncidentPass"/> class.
    /// </summary>
    /// <param name="store">The store of the cursor, the touches and the incident windows</param>
    /// <param name="reconstructor">Creates the reconstructor of a pass from the time of the pass</param>
    /// <param name="before">The window before a kill</param>
    /// <param name="after">The window after a kill</param>
    /// <param name="clock">The clock</param>
    /// <param name="logger">The logger</param>
    public LiveIncidentPass(ILiveIncidentStore store, Func<DateTimeOffset, IncidentReconstructor> reconstructor, TimeSpan before, TimeSpan after, TimeProvider clock, ILogger logger)
    {
        _store = store;
        _reconstructor = reconstructor;
        _before = before;
        _after = after;
        _clock = clock;
        _logger = logger;
    }

    #endregion // Constructors

    #region Methods

    /// <summary>
    /// Runs one pass.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>A task that returns the outcome</returns>
    /// <exception cref="StoreException">The store failed; the cursor stays and the next pass repeats the records of this one</exception>
    /// <exception cref="OperationCanceledException">The pass was cancelled</exception>
    public async Task<LivePassResult> RunAsync(CancellationToken cancellationToken)
    {
        var progress = await _store.LiveIncidentProgressAsync(cancellationToken).ConfigureAwait(false);
        var result = new LivePassResult();

        if (progress.AfterId is not { } after)
        {
            await _store.SaveLiveIncidentProgressAsync(progress.HighestId, cancellationToken).ConfigureAwait(false);
            _logger.LiveIncidentsStarted(progress.HighestId);
            result.Started = true;

            return result;
        }

        var (touches, last, more) = await ReadTouchesAsync(after, progress.HighestId, cancellationToken).ConfigureAwait(false);

        result.Records = touches.Count;
        result.More = more;

        var ranges = await PlanAsync(touches, cancellationToken).ConfigureAwait(false);

        if (ranges.Count > 0)
        {
            var reconstructor = _reconstructor(_clock.GetUtcNow());

            foreach (var range in ranges)
            {
                var built = await reconstructor.RebuildAsync(range, _ => Task.CompletedTask, cancellationToken).ConfigureAwait(false);

                Add(result.Incidents, built);
            }
        }

        result.Groups = ranges.Count;

        await _store.SaveLiveIncidentProgressAsync(more ? last : progress.HighestId, cancellationToken).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// Adds the counts of a rebuild to the total.
    /// </summary>
    /// <param name="total">The total</param>
    /// <param name="part">The counts to add</param>
    private static void Add(ReconstructionResult total, ReconstructionResult part)
    {
        total.LinesRead += part.LinesRead;
        total.Kills += part.Kills;
        total.Incidents += part.Incidents;
        total.Created += part.Created;
        total.Updated += part.Updated;
        total.Unchanged += part.Unchanged;
        total.Merged += part.Merged;
        total.Kept += part.Kept;
        total.Skipped += part.Skipped;
    }

    /// <summary>
    /// Creates the query that finds the incidents overlapping a span; an empty span (at the end of the storable range) is widened by a tick.
    /// </summary>
    /// <param name="start">The start of the span</param>
    /// <param name="end">The end of the span, exclusive</param>
    /// <param name="limit">The most windows to read</param>
    /// <returns>The query</returns>
    private static IncidentQuery Overlapping(DateTimeOffset start, DateTimeOffset end, int limit)
    {
        var from = start;
        var to = end;

        if (to <= from)
        {
            to = StorableTime.Add(from, TimeSpan.FromTicks(1));
        }

        if (to <= from)
        {
            from = StorableTime.Add(to, TimeSpan.FromTicks(-1));
        }

        return new IncidentQuery
               {
                   From = from,
                   To = to,
                   Limit = limit
               };
    }

    /// <summary>
    /// Groups the touches by time: a touch joins the group while it starts before the group's end plus the reach of a kill.
    /// </summary>
    /// <param name="touches">The touches</param>
    /// <param name="reach">The window before plus the window after a kill</param>
    /// <returns>The groups in time order</returns>
    private static List<List<IncidentTouch>> Group(List<IncidentTouch> touches, TimeSpan reach)
    {
        var groups = new List<List<IncidentTouch>>();
        var groupEnd = StorableTime.Min;

        foreach (var touch in touches.OrderBy(item => item.Start).ThenBy(item => item.Id))
        {
            if (groups.Count > 0 && touch.Start < StorableTime.Add(groupEnd, reach))
            {
                groups[^1].Add(touch);
                groupEnd = touch.End > groupEnd ? touch.End : groupEnd;
            }
            else
            {
                groups.Add([touch]);
                groupEnd = touch.End;
            }
        }

        return groups;
    }

    /// <summary>
    /// Adds a range to the list, merged with the last one when they overlap.
    /// </summary>
    /// <param name="ranges">The ranges so far</param>
    /// <param name="range">The range to add, not before the last one's start</param>
    private static void Merge(List<ReconstructionRange> ranges, ReconstructionRange range)
    {
        if (ranges.Count > 0 && range.Start < ranges[^1].End)
        {
            var previous = ranges[^1];

            ranges[^1] = new ReconstructionRange
                         {
                             Start = previous.Start,
                             End = range.End > previous.End ? range.End : previous.End,
                             Touches = [.. previous.Touches, .. range.Touches]
                         };
        }
        else
        {
            ranges.Add(range);
        }
    }

    /// <summary>
    /// Reads the touches above the cursor, at most <see cref="MaxRecordsPerPass"/>.
    /// </summary>
    /// <param name="after">The cursor</param>
    /// <param name="highest">The highest ID to read</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The touches, the ID of the last one and whether more wait</returns>
    private async Task<(List<IncidentTouch> Touches, long Last, bool More)> ReadTouchesAsync(long after, long highest, CancellationToken cancellationToken)
    {
        const int pageSize = 1000;

        var touches = new List<IncidentTouch>();
        var last = after;

        while (touches.Count < MaxRecordsPerPass)
        {
            var page = await _store.IncidentTouchesAsync(new IncidentTouchQuery
                                                         {
                                                             AboveId = last,
                                                             AtMostId = highest,
                                                             Limit = pageSize
                                                         },
                                                         cancellationToken)
                                   .ConfigureAwait(false);

            touches.AddRange(page);

            if (page.Count > 0)
            {
                last = page[^1].Id;
            }

            if (page.Count < pageSize)
            {
                return (touches, last, false);
            }
        }

        return (touches, last, true);
    }

    /// <summary>
    /// Groups the touches, drops the groups that build nothing and returns the ranges to rebuild.
    /// </summary>
    /// <param name="touches">The touches</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The ranges, in time order and without overlap</returns>
    private async Task<List<ReconstructionRange>> PlanAsync(List<IncidentTouch> touches, CancellationToken cancellationToken)
    {
        var reach = _before + _after;
        var ranges = new List<ReconstructionRange>();

        foreach (var group in Group(touches, reach))
        {
            var start = group.Min(item => item.Start);
            var end = group.Max(item => item.End);

            if (group.Any(item => item.MayBeKill) == false)
            {
                var overlapping = await _store.IncidentWindowsAsync(Overlapping(start, end, 1), cancellationToken).ConfigureAwait(false);

                if (overlapping.Count == 0)
                {
                    continue;
                }
            }

            Merge(ranges,
                  new ReconstructionRange
                  {
                      Start = await AlignStartAsync(StorableTime.Add(start, -reach), cancellationToken).ConfigureAwait(false),
                      End = await AlignEndAsync(StorableTime.Add(end, reach), cancellationToken).ConfigureAwait(false),
                      Touches = group
                  });
        }

        return ranges;
    }

    /// <summary>
    /// Moves the start of a range to the start of the stored incident whose window contains it.
    /// </summary>
    /// <param name="start">The start</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The start of the range</returns>
    private async Task<DateTimeOffset> AlignStartAsync(DateTimeOffset start, CancellationToken cancellationToken)
    {
        var windows = await _store.IncidentWindowsAsync(Overlapping(start, StorableTime.Add(start, TimeSpan.FromTicks(1)), 8), cancellationToken).ConfigureAwait(false);

        return windows.Aggregate(start, (earliest, window) => window.Start < earliest ? window.Start : earliest);
    }

    /// <summary>
    /// Moves the end of a range to the end of the stored incident whose window contains its last instant.
    /// </summary>
    /// <param name="end">The end, exclusive</param>
    /// <param name="cancellationToken">The cancellation token</param>
    /// <returns>The end of the range</returns>
    private async Task<DateTimeOffset> AlignEndAsync(DateTimeOffset end, CancellationToken cancellationToken)
    {
        var windows = await _store.IncidentWindowsAsync(Overlapping(StorableTime.Add(end, TimeSpan.FromTicks(-1)), end, 8), cancellationToken).ConfigureAwait(false);

        return windows.Aggregate(end, (latest, window) => window.End > latest ? window.End : latest);
    }

    #endregion // Methods
}