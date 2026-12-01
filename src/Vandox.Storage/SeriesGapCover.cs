using Vandox.Core.Model;

namespace Vandox.Storage;

/// <summary>
/// Cuts the gaps of an agent that another gap of the same agent explains more specifically.
/// </summary>
internal static class SeriesGapCover
{
    #region Methods

    /// <summary>
    /// Cuts the spans of the gaps that more specific gaps of the same agent cover and caps the list at <see cref="TimeSeriesService.MaxGaps"/>.
    /// </summary>
    /// <param name="gaps">The gaps in order of their start</param>
    /// <returns>The remaining gaps in order of their start, and the start of the first row past the cap, <see langword="null"/> when none was dropped</returns>
    internal static (List<SeriesGap> Gaps, DateTimeOffset? CompleteUntil) Apply(IReadOnlyList<SeriesGap> gaps)
    {
        var covers = BuildCovers(gaps);

        // The rests of each gap come in order of their start; merging them lazily builds at most MaxGaps + 1 rows.
        var queue = new PriorityQueue<(IEnumerator<SeriesGap> Rests, int Index), (DateTimeOffset From, int Index)>();

        for (var index = 0; index < gaps.Count; index++)
        {
            var rests = Rests(gaps[index], covers).GetEnumerator();

            if (rests.MoveNext())
            {
                queue.Enqueue((rests, index), (rests.Current.From, index));
            }
        }

        var result = new List<SeriesGap>();

        while (queue.TryDequeue(out var item, out _))
        {
            if (result.Count == TimeSeriesService.MaxGaps)
            {
                return (result, item.Rests.Current.From);
            }

            result.Add(item.Rests.Current);

            if (item.Rests.MoveNext())
            {
                queue.Enqueue(item, (item.Rests.Current.From, item.Index));
            }
        }

        return (result, null);
    }

    /// <summary>
    /// Merges the spans of the specific gaps, and of the specific and sequence gaps, of each agent.
    /// </summary>
    /// <param name="gaps">The gaps</param>
    /// <returns>The merged spans by agent: those of the specific gaps and those of the specific and sequence gaps</returns>
    private static Dictionary<string, (List<(DateTimeOffset From, DateTimeOffset To)> Specific, List<(DateTimeOffset From, DateTimeOffset To)> WithSequence)> BuildCovers(IReadOnlyList<SeriesGap> gaps)
    {
        var specific = new Dictionary<string, List<(DateTimeOffset From, DateTimeOffset To)>>();
        var withSequence = new Dictionary<string, List<(DateTimeOffset From, DateTimeOffset To)>>();

        foreach (var gap in gaps)
        {
            var isSequence = gap.Cause == GapCause.SequenceMissing;

            if (isSequence == false && (gap.Cause == GapCause.NoData || gap.Collector.Length > 0))
            {
                continue;
            }

            if (isSequence == false)
            {
                Add(specific, gap);
            }

            Add(withSequence, gap);
        }

        var covers = new Dictionary<string, (List<(DateTimeOffset From, DateTimeOffset To)> Specific, List<(DateTimeOffset From, DateTimeOffset To)> WithSequence)>();

        foreach (var (agent, spans) in withSequence)
        {
            covers[agent] = (specific.TryGetValue(agent, out var own) ? Merge(own) : [], Merge(spans));
        }

        return covers;
    }

    /// <summary>
    /// Adds the span of a gap to the spans of its agent.
    /// </summary>
    /// <param name="spans">The spans by agent</param>
    /// <param name="gap">The gap</param>
    private static void Add(Dictionary<string, List<(DateTimeOffset From, DateTimeOffset To)>> spans, SeriesGap gap)
    {
        if (spans.TryGetValue(gap.AgentId, out var list) == false)
        {
            list = [];
            spans[gap.AgentId] = list;
        }

        list.Add((gap.From, gap.To));
    }

    /// <summary>
    /// Merges overlapping and touching spans.
    /// </summary>
    /// <param name="spans">The spans</param>
    /// <returns>The merged spans in order of their start</returns>
    private static List<(DateTimeOffset From, DateTimeOffset To)> Merge(List<(DateTimeOffset From, DateTimeOffset To)> spans)
    {
        var merged = new List<(DateTimeOffset From, DateTimeOffset To)>();

        foreach (var span in spans.OrderBy(span => span.From))
        {
            if (merged.Count > 0 && span.From <= merged[^1].To)
            {
                if (span.To > merged[^1].To)
                {
                    merged[^1] = (merged[^1].From, span.To);
                }
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }

    /// <summary>
    /// Returns what remains of a gap in order of its start.
    /// </summary>
    /// <param name="gap">The gap</param>
    /// <param name="covers">The merged covering spans by agent</param>
    /// <returns>The gap itself when nothing covers it, else its rests; a rest of a cut no-data gap of at most <see cref="TimelineLimits.TimeGapSpan"/> is left out</returns>
    private static IEnumerable<SeriesGap> Rests(SeriesGap gap, Dictionary<string, (List<(DateTimeOffset From, DateTimeOffset To)> Specific, List<(DateTimeOffset From, DateTimeOffset To)> WithSequence)> covers)
    {
        var isNoData = gap.Cause == GapCause.NoData;

        if ((isNoData || gap.Cause == GapCause.SequenceMissing) == false || covers.TryGetValue(gap.AgentId, out var cover) == false)
        {
            yield return gap;

            yield break;
        }

        var spans = isNoData ? cover.WithSequence : cover.Specific;

        if (spans.Any(span => span.From < gap.To && span.To > gap.From) == false)
        {
            yield return gap;

            yield break;
        }

        var cursor = gap.From;

        foreach (var span in spans.Where(span => span.From < gap.To && span.To > gap.From))
        {
            if (span.From > cursor && Keep(isNoData, span.From - cursor))
            {
                yield return Rest(gap, cursor, span.From);
            }

            if (span.To > cursor)
            {
                cursor = span.To;
            }
        }

        if (cursor < gap.To && Keep(isNoData, gap.To - cursor))
        {
            yield return Rest(gap, cursor, gap.To);
        }
    }

    /// <summary>
    /// Returns whether a rest stays in the list.
    /// </summary>
    /// <param name="isNoData">Whether the gap is a no-data gap</param>
    /// <param name="length">The length of the rest</param>
    /// <returns><see langword="true"/> when the rest stays</returns>
    private static bool Keep(bool isNoData, TimeSpan length)
    {
        return isNoData == false || length > TimelineLimits.TimeGapSpan;
    }

    /// <summary>
    /// Creates the rest of a gap.
    /// </summary>
    /// <param name="gap">The gap</param>
    /// <param name="from">The start of the rest</param>
    /// <param name="to">The end of the rest</param>
    /// <returns>The rest, with every field of the gap but its span</returns>
    private static SeriesGap Rest(SeriesGap gap, DateTimeOffset from, DateTimeOffset to)
    {
        return new SeriesGap
               {
                   AgentId = gap.AgentId,
                   Kind = gap.Kind,
                   Cause = gap.Cause,
                   State = gap.State,
                   Collector = gap.Collector,
                   From = from,
                   To = to
               };
    }

    #endregion // Methods
}