# Plan: Narrow a sequence gap's time span when backfilled records shrink it

Source: Issue #519
Tier: standard — the write path stores other gap times than today; no security control is created, changed or removed.
Security areas touched: Ingest authentication (area 1 names `AgentTimeline`)

## Problem / root cause

`AgentTimeline.RemoveFrom` (`src/Vandox.Storage/AgentTimeline.cs`) changes only the numbers of a gap that lost some: `UpdateSequenceGap`
and its statement `AgentTimelineQueries.UpdateSequenceGap` do not write `from_at`/`to_at`, and a split-off rest is inserted with the
`FromAt`/`ToAt` of the old gap. So the rest keeps the span from `OpenGap`.

Related, same cause: `FinalizePart` splits a gap at the numbers an agent `gap` record names (`spool_dropped`), each part with the whole
span. When the open rests beside the named part fill, the part itself loses no number and keeps the whole outage as its span. Fixed here
too, because it is a split gap whose neighbours arrived.

## Verified facts

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | A shrunk or split gap keeps the opening span | `RemoveFrom`, `UpdateSequenceGap` in `AgentTimeline.cs`; the SQL constant sets no time column | confirmed |
| 2 | The rest can poke out of the `agent_not_running` gap and be listed beside it | `SeriesGapCover.Rests` returns the uncovered part of a `sequence_missing` gap at any length; `docs/areas/time-series-query.md` (*Gaps*, residual) | confirmed |
| 3 | The issue's stored neighbours can be sought in the write path | `SqliteStore.WriteBatchAsync` calls `Prepare` before the inserts, so the arriving neighbours are not in `records` yet; their times are in the batch, which the plan uses instead | refuted |
| 4 | The new neighbour of a rest is always an end of the arrived run | `FillRange` removes `[max(first, gap.First), min(last, gap.Last)]`: a lower rest exists only if the run starts inside the gap, an upper rest only if it ends inside | confirmed |
| 5 | Only `FinalizePart` makes gaps whose numbers touch | `RemoveFrom` leaves an arrived number between two rests; `OpenGap` starts above a stored number | confirmed |
| 6 | A batch may hold one number twice; the first one is stored | `BatchValidator` has no such check; `Prepare` sorts stably; `BatchWriter` inserts with `ON CONFLICT DO NOTHING` | confirmed |
| 7 | Readers do not show an empty or reversed span reliably | `docs/areas/log-exploration.md` (*Residual*); `SeriesGapCover` merges spans by `From`/`To` | confirmed |
| 8 | No unique index covers a sequence gap's times | `gaps_time` in `SchemaMigrator` is `WHERE kind = 'time'`; `gaps_to_at` is not unique | confirmed |
| 9 | The production files and the two existing test classes named here carry no diagnostic today | Release build of `tests/Vandox.Storage.Tests` with a SARIF log on a copy of the head | confirmed |

| 10 | A log line's or kernel event's capture time can lie hours off its place in the number order | `docs/areas/wire-format.md` (`captured_at`: "the time stamped in the line"), `internal/logship/files.go` | confirmed |
| 11 | `LiveRules.IsRunTimed` is true only for records stamped at their run | It is also true for `backup_run`: `internal/backups/backups.go` stamps a start with the start of the backup and an end with `last_seen_at`, either of which may be old after an agent restart | refuted |
| 12 | A metric is stamped at the start of its run | `internal/sysstats/sysstats.go`, `internal/selfstats/selfstats.go` (`run.Start`); time gaps already rest on metrics only (`WriteSampleTimes`) | confirmed |

## Acceptance criteria

"Arrived run" means consecutive numbers of one batch of which at least one was missing; a stored record resent among them belongs to the
run, a second copy of a number in the batch does not. A gap touches the run when its numbers border a number of the run that was missing.
All times are raw capture times. The run's "first metric" and
"last metric" are its `metric` records with the lowest and the highest number; no other kind moves a bound.

- AC1: When a run fills the lower end of a sequence gap, open or final, the rest starts at the capture time of the run's last metric; its
  end is unchanged.
- AC2: When a run fills the upper end of a gap, the rest ends at the capture time of the run's first metric; its start is unchanged.
- AC3: When a run splits a gap, the lower rest runs from the old start to the capture time of the run's first metric, the upper rest from
  the capture time of the run's last metric to the old end; both keep cause, state and `detected_at`.
- AC4: A gap whose numbers touch the run (the part an agent `gap` record made final) is narrowed the same way on the side of the run. A gap
  that does not touch it keeps its span and `changed_at`. Consecutive numbers of which none was missing (a resend) change nothing, and
  neither does the second copy of a number in the batch. A stored metric resent within a run counts as a metric of the run.
- AC5: A bound moves only to a time strictly between the gap's current start and end; for a time before, after or equal to either it stays.
- AC6: After a power loss with the backend behind, once the backfill has arrived up to a metric at or after the start of the downtime gap,
  the gap list shows the outage once, as
  `agent_not_running`, with no `sequence_missing` entry.
- AC7: A gap that closes keeps its last span.
- AC8: A record of another kind at a run's end never sets a bound, also when its time lies inside the span: the bound goes to the metric
  AC1 to AC3 name. A run without a metric shrinks or splits the numbers and leaves both bounds as they were.

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `SqliteStoreGapSpanLowerFillMovesStart` (rows: open, final) | `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs` |
| AC2 | `SqliteStoreGapSpanUpperFillMovesEnd` | `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs` |
| AC3 | `SqliteStoreGapSpanMiddleFillSplitsSpan` | `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs` |
| AC4 | `SqliteStoreGapSpanNamedPartFollowsFilledNeighbours`, `SqliteStoreGapSpanRunAcrossTouchingGapsNarrowsBoth`, `SqliteStoreGapSpanDistantGapStaysUnchanged`, `SqliteStoreGapSpanRepeatedNumberChangesNothing`, `SqliteStoreGapSpanSecondCopySetsNoBound` (rows: metric, `gap` record as first copy), `SqliteStoreGapSpanResentMetricInRunSetsBound`, `SqliteStoreGapSpanResentRunEndKeepsNeighbourGap` | `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs` |
| AC5 | `SqliteStoreGapSpanTimeNotInsideKeepsBound` (rows: before, equal to start, equal to end, after; each for a lower and an upper fill), `SqliteStoreGapSpanTouchingGapWithUnmovedBoundStaysUnchanged` | `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs` |
| AC6 | `QueryAsyncPowerLossWithBackendBehindListsOnlyAgentNotRunning` | `tests/Vandox.Storage.Tests/TimeSeriesServiceTests.cs` |
| AC7 | `SqliteStoreGapSpanClosedGapKeepsSpan` | `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs` |
| AC8 | `SqliteStoreGapSpanLogLineAtRunEndSetsNoBound` (rows: start, end), `SqliteStoreGapSpanRunWithoutMetricKeepsSpan` (rows: log lines, `backup_run`) | `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs` |

Inputs only one guard rejects:

- Touch check above the run: AC2's gap 4-9, run 7-9 arrives; the seek for number 10 finds the rest 4-6, whose start must stay.
- Touch check below the run: `…DistantGapStaysUnchanged`, gaps 4-5 and 8-10 with 6-7 stored; 8 arrives, 4-5 keeps its end and `changed_at`.
- "Was missing" check: `…RepeatedNumberChangesNothing`, open 11-19 and final 20-29; the batch holds 11 to 19 and 19 again with a later
  capture time inside the span; 20-29 starts at the time of the first 19. A resend of that batch then changes no row.
- Second copy: `…SecondCopySetsNoBound`, gap 4-9 (3..100). Metric 4 (s 40), metric 4 (s 80), log line 5: 6-9 is 40..100. A `gap` record 4
  naming 1-2, metric 4 (s 80), log line 5: 6-9 stays 3..100 (the `gap` record flushes the run between the copies).
- Resent metric: `…ResentMetricInRunSetsBound`, metric 2 (s 50), log line 3 (s 3), gap 4-9 (3..100); metric 2, log lines 3 to 5 arrive: 6-9
  is 50..100.
- Run end that was not missing: `…ResentRunEndKeepsNeighbourGap`, metric 3 (s 3), log line 6 (s 90), metric 10 (s 100); log line 6 and
  metric 7 (s 40) arrive: 4-5 keeps 3..90 and `changed_at`.
- Write only if moved: `…TouchingGapWithUnmovedBoundStaysUnchanged`, the named part 10-14; metrics 9 and 15 (s 300 each) arrive: its row
  keeps `changed_at`.
- Strictly inside: the AC5 rows "equal to end" for a lower fill and "equal to start" for an upper fill.
- Metrics only: AC8. Start: run 4-100 with metrics and, as number 100, a log line stamped shortly before the gap's end; the rest starts at
  the metric 99. End: run 101-199 whose number 101 is a log line stamped shortly after the gap's start; the rest ends at the metric 102.
  The `backup_run` row rejects a check by `LiveRules.IsRunTimed`.

AC6 input: numbers 1-3 stored until second 59; at the restart (second 3600) the downtime record (from second 150) has number 200, metrics
follow; then the backfill brings 4-100, one a second from second 60. On today's code a `sequence_missing` rest from second 59 to 150 is listed.

Passing before the fix as well, as expected in step 5: AC5, AC7, `…RunWithoutMetricKeepsSpan` and `…DistantGapStaysUnchanged`.

## Approach

All in `AgentTimeline`, private members only:

- Two nullable fields beside `_runStart`/`_runEnd` hold the capture times (nanoseconds, `StorageTime.ToNanoseconds`) of the pending run's
  first and last metric (`record.Data is MetricPoint`, as `WriteSampleTimes` tests it). `ExtendRun` takes the record and sets them;
  a new run starts with both `null`. It ignores a number equal to `_runEnd`, which `FlushRun` keeps, so a second copy is recognized after
  a flush too.
- `UpdateSequenceGap` takes one `SequenceGapRow` instead of five values and writes its numbers, state, cause and both times; callers pass
  `gap with { … }`. The SQL constant additionally sets `from_at = $from, to_at = $to` (`TimelineParameter.From`/`To` exist).
  `FinalizePart` passes its spans unchanged.
- One static helper returns the time a bound gets: the run's metric time if there is one and it is strictly between the row's `FromAt` and `ToAt`, else the old
  bound. `RemoveFrom` uses it for the rests, always against the span of the gap before the change.
- `FillRange`: when the gap it just handled contained the run's last number as its own last (`gap.Last == last`), seek `FindGap` at
  `last + 1`; if the found gap's `First` is `last + 1`, narrow its start. When `gap.First == first`, seek at `first - 1`; if the found gap's
  `Last` is `first - 1`, narrow its end. Write the row only if the bound moved. These conditions are the "was missing" check: a
  number in no gap causes no seek.
- Bound of the work: at most two more index seeks and two more updates per run, no new row, no new statement. No test counts seeks; the
  existing `AgentTimelineQueriesUseIndexSearchesOnly` pins that every statement stays an index search.
- Keep the loop's body in small methods (RH2008, S3776).

Early draft PR: no

## Options considered

In record 0238: the arrived run's first and last metric with inward-only bounds (chosen); the run's end records of any kind, or of the kinds
`LiveRules.IsRunTimed` names (a wrong time inside the span hides a loss for good); seeking the stored neighbours in `records`, as the issue
words it (not stored yet, retention may have removed them); always taking the neighbour's time (widens, or hides a loss behind an empty
span); narrowing only the gap that lost numbers (a named part keeps the whole outage).

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| `Vandox.Storage` | `AgentTimeline.cs` | as in *Approach* |
| `Vandox.Storage` | `AgentTimelineQueries.cs` | `UpdateSequenceGap` SQL and its summary ("the number range, the time span, the state and the cause") |

## Signatures (for the Dev's skeleton)

None: only private members and the text of one constant change. The tests compile against today's code.

## Test files

- New: `tests/Vandox.Storage.Tests/SqliteStoreGapSpanTests.cs`, using `TimelineSamples`.
- Changed: `tests/Vandox.Storage.Tests/TimeSeriesServiceTests.cs` (AC6). The Tester also corrects the comment in
  `QueryAsyncCrashWithNumberJumpListsOnlyAgentNotRunning`, which says that a shrunk gap keeps its first `from_at`; its input and
  assertions stay.

Existing test code that calls a changed signature: none. No existing assertion on a sequence gap's times follows a fill.

Files no unit test can cover: none.

## Areas

- `docs/areas/storage-writing.md (+110 words)`: *Agent timeline*
- `docs/areas/time-series-query.md (+20 words)`: *Gaps*
- `docs/areas/detection-and-reports.md (+15 words)`: *Sequence gaps*
- `docs/areas/storage.md (+10 words)`: the `gaps` row
- `docs/areas/log-exploration.md (+15 words)`: *Log gaps*

## Documentation updates

Dev, once the code is green:

- `docs/areas/storage-writing.md`, *Sequence gaps*: the rule of AC1 to AC5, AC7 and AC8 with a link to record 0238, and that a gap touching
  another gap whose numbers never arrive keeps its bound there. "one indexed seek per gap the run touches" gains the two seeks at the run's
  ends.
- `docs/areas/time-series-query.md`, *Gaps*: replace the bullet "Residual: after a power loss …": a `sequence_missing` rest starts before
  the downtime gap until the backfill has arrived; afterwards by at most the time between the last arrived metric and the last save.
- `docs/areas/log-exploration.md`, *Log gaps*, *Residual*: the first sentence becomes "a sequence gap is opened from the capture time of the
  record before the missing numbers to that of the record after them, and only narrows as records arrive ([Storage
  writing](storage-writing.md), *Agent timeline*)."; the rest of the bullet stays.
- `docs/areas/detection-and-reports.md`, *Sequence gaps*: after "the gap shrinks, splits in two … or is `closed`", that the time span
  narrows with it, linking *Agent timeline*.
- `docs/areas/storage.md`, row `gaps`: `from_at`/`to_at` of a sequence gap are the times at its opening, narrowed as records arrive.
- `CHANGELOG.md`, *Unreleased*, *Fixed*: the span of a partly filled gap now follows the missing records, so an outage after a power loss
  is listed once; gaps that shrank before the upgrade keep their span.

Swept and still true: `docs/areas/web-ui-overview.md` (*Backfill*),
`docs/areas/storage-reading.md`, `docs/areas/retention.md`, `docs/INSTALL.md`, `docs/ARCHITECTURE.md`, `.squad/project.md`.

## Architecture check

"No data gaps unless explicitly recorded" (0028) holds: every missing number stays in its row, and AC5 keeps a span from becoming empty or
reversed by a fill. Classification uses numbers only, so live or backfilled does not change.

## Security considerations

- [x] Limits on parsed input: no limits added.
- [x] Exceptions that can reach a user-visible message: none new. Times are only compared, and `last + 1` cannot overflow, because a run lies
  below `max_seq`.
- A log line's time, which whoever writes the log can choose, moves no bound (AC8). It can still be a bound at the opening of a gap, as today.
- An agent holding the token already chooses its capture times; it can narrow its own gaps' spans, not remove a gap or touch another
  agent's (every seek is by agent ID).

## Decision records

- `docs/decisions/0238-a-sequence-gaps-time-span-only-narrows-to-the-records-that-arrive-beside-it.md` (Proposed)
- `docs/decisions/0231-the-agent-records-its-downtime-at-start-from-the-saved-uptime.md` (unreleased, edited in place: the residual this
  change removes)

## Challenge

- **Major, a log line at a run's end narrows the span past missing data for good:** accepted. Only metrics move a bound now (AC1 to AC3
  reworded, AC8 added with a test per bound and one for a run without a metric; *Approach*, record 0238). Deviation from the proposed
  `LiveRules.IsRunTimed`: it is true for `backup_run`, whose time may be hours old as well (fact 11), so the same loss would remain.
  Metrics are stamped at their run and already define the time gaps.
- **Minor, the residual in `docs/areas/log-exploration.md` becomes untrue:** accepted. The proposed sentence is in *Documentation updates*.

## Security review

- **Note, a log line's time can be chosen without the token and sticks:** fixed by removing the cause: no log line moves a bound (AC8). The
  proposed sentence for record 0238 is moot, because a time at a run's end no longer narrows a span; the record states what remains, a log
  line's time as a bound at the opening. The Dev's rule text in `docs/areas/storage-writing.md` says in one clause that only metrics move a
  bound and that the opening takes a record of any kind.

## Out of scope / follow-ups

- No migration of gaps that shrank before the upgrade: the times beside them may already be removed by retention.
- No walk along a chain of touching gaps: it would not be bounded.

## Amendments

| Criterion | Change | Reason | Step | Decided by |
| --------- | ------ | ------ | ---- | ---------- |
| AC4 (and "arrived run") | a run needs one missing number, not only missing ones; a stored metric resent within it may set a bound; touching is defined by a missing number; a second copy is named apart from a resend | an agent never issues a number twice, so a resent metric is the stored record with its time, and it lies on the correct side of the rest; excluding it would only keep the span wider | 8 | Lead |
