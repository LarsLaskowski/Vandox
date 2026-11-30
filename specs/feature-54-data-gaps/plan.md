# Plan: Make data gaps visible

Source: Issue #54 | [spec.md](spec.md)
Tier: standard — a behavior change in the agent, the time-series query and two pages that creates or changes no security control.
Security areas touched: 3 Web UI login (`HistoryPage`, `IncidentPage` under `Components/Pages/`; gate and login unchanged), 9 File writes (`internal/agentstate`: the last save refreshes the uptime, same save path), 12 Logging and display of external data (the gap's collector on `/history`, one new agent log line)

## Problem / root cause

See [spec.md](spec.md), *Problem*.

## Verified facts

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | No agent code emits `agent_not_running` | `grep GapAgentNotRunning` outside tests: only `internal/model/gap.go:12,47` | confirmed |
| 2 | The state file holds the last boot with its uptime, refreshed every 50 s by the `state` job (10 s grid) | `internal/agentstate/agentstate.go:44,729-778`; `internal/agent/agent.go:288` | confirmed |
| 3 | The last save at a stop does not refresh the uptime | `Store.Flush`, `agentstate.go:305-330`; `Run`, `agent.go:192` | confirmed |
| 4 | The kernel collector always runs and saves a new boot with its uptime | `agent.go:272-275`; `internal/kernevents/boot.go:59-75` | confirmed |
| 5 | An agent `gap` with no collector and no numbers is valid on both sides | `internal/model/gap.go:47-62`; `wire-format-records.md:251`; `Vandox.Core/Model/Gap.cs:74` | confirmed |
| 6 | A sequence gap spans the capture time of the highest stored record to that of the record that opened it; a time gap is more than 2 minutes without a metric | `storage-writing.md:115-117`; `TimelineLimits.TimeGapSpan`; `detection-and-reports.md:60` | confirmed |
| 7 | The downtime gap, put before the scheduler starts, takes the first number after the restart, so the crash's sequence gap ends at its capture time, which is its end | to verify: the AC3 storage test and the Go test `TestRun_RecordsDowntimeGapFirst`, Tester, step 5 | unverified |
| 8 | The query's gap list is capped at 1,000 with a completeness time also from the 1,001-row read and the record pages | `SeriesGapReader.cs:50-62` | confirmed |
| 9 | Nothing outside `Vandox.Storage` reads `TimeSeriesResult.Gaps`; lines are built from the gaps before the result | `grep '\.Gaps\b' src`; `TimeSeriesService.cs:97-136` | confirmed |
| 10 | `SeriesGap.ConcernsCollector` is the rule of E8 | `SeriesGap.cs:85-88` | confirmed |
| 11 | The incident charts read no gaps | `IncidentWindowReader.cs:56-102,178-202` | confirmed |
| 12 | The stacked `ChartData` refuses any missing value; `charts.js` `stack()` counts one as 0; `stackGaps()` nulls every band at a gap | `ChartData.cs:181-191`; `charts.js:70-91,346-372` | confirmed |
| 13 | The incidents stacked chart and the history chart's stacked mode use the same uPlot band setup (fill per series, `bands` pairs, no `spanGaps`), so `stackGaps` data breaks the bands the same way | `charts.js:94-121` against `286-312,438-444`; [Web UI](../../docs/areas/web-ui.md) *Charts* (stacked mode breaks every band) | confirmed |
| 14 | uPlot breaks a line at `null` | `charts.js:123-124` | confirmed |
| 15 | Record 0224 is unreleased | not in `v0.2.0` (`git cat-file -e`); latest tag `v0.2.0` | confirmed |

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `FromGapsListsRowsInOrderWithTexts`, `FromGapWithUnlistedCauseReadsUnknownCause`; `GapCauseTextMapsEveryStoredCause`, `GapStateTextMapsOpenAndFinal`; `PageGapsTableLiesBetweenChartAndEvents`, `PageWithoutGapsHasNoGapsTable`, `PageGapCollectorIsExternalText`, `PageGapOfCollectorWithoutMetricIsListed` | `tests/Vandox.Backend.Tests/HistoryChartViewTests.cs`; `HistoryViewTests.cs`; `HistoryPageTests.cs` |
| AC2 | `QueryAsyncBackfilledSpanListsNoGapAndLinesRunThrough`, `QueryAsyncMissingSpanListedOpenAndBreaksLines` (batches written through the store) | `tests/Vandox.Storage.Tests/TimeSeriesServiceTests.cs` |
| AC3 | Go `TestDowntimeGap` (`t.Run("AC3 …")`: no saved boot, zero boot time, end before start, end at or after start), `TestRun_RecordsDowntimeGapFirst`; `TestStore_FlushUptimeRefreshesTheSavedBoot`; C# `QueryAsyncCleanStopListsOnlyAgentNotRunning`, `QueryAsyncCrashWithNumberJumpListsOnlyAgentNotRunning` (written through the store) | `internal/agent/agent_test.go`; `internal/agentstate/agentstate_test.go`; `TimeSeriesServiceTests.cs` |
| AC4 | `QueryAsyncSpoolDropListsOneDroppedGap` (written through the store) | `TimeSeriesServiceTests.cs` |
| AC5 | `ApplyAgentGapCutsSequenceAndNoDataOfSameAgent`, `ApplySequenceGapCutsNoData`, `ApplyGapOfOtherAgentCutsNothing`, `ApplyCollectorGapCutsNothing`, `ApplyShortNoDataRestIsDropped`, `ApplyLongerRestKeepsCauseAndState`; `QueryAsyncCutGapStillBreaksLines`, `GapsAsyncAppliesCut` | `tests/Vandox.Storage.Tests/SeriesGapCoverTests.cs`; `TimeSeriesServiceTests.cs` |
| AC6 | `FromGapsCompleteUntilAddsCutNote`, `FromGapsCompleteUntilWithFewGapsAddsCutNote`; `QueryAsyncGapRecordPagesRunOutSetGapsCompleteUntil` | `HistoryChartViewTests.cs`; `TimeSeriesServiceTests.cs` |
| AC7 | `ReadAsyncProcessesGapBreaksOnlyMemoryPerProgram`, `ReadAsyncSystemGapBreaksOnlyMemoryAndSwap`, `ReadAsyncConnectionsGapBreaksOnlyConnections`, `ReadAsyncGapWithoutCollectorBreaksAllThree`, `ReadAsyncCutGapListBreaksAfterCompleteUntil`; `InsertBreakAtGapStartInsideInterval`, `InsertBreakAtMidpointWhenGapStartsEarlier`, `InsertOneBreakPerInterval`; `ConstructorStackedAcceptsPointEverySeriesLacks` | `tests/Vandox.Backend.Tests/IncidentWindowReaderTests.cs`; `IncidentChartBreaksTests.cs`; `ChartDataTests.cs` |

`charts.js` has no test runner: the Reviewer reads the `stack` → `stackGaps` change against fact 13 (step 8).

## Approach

Early draft PR: no

**Agent (G1).** At start, after the sink is set and before `newScheduler`, `Run` reads `store.State().Boot` and calls
`recordDowntime`: with a saved boot whose `BootedAt` is not zero and whose end (`BootedAt + Uptime`) lies before now, it puts one record
(origin agent, source `scheduler.Source`, captured now) holding `Gap{From: end, To: now, Cause: agent_not_running}` without collector
or numbers; a failed `Put` logs `downtime gap not recorded` (warn, the error only) and the agent goes on. At the stop,
`store.FlushUptime(time.Now(), proc)` replaces `store.Flush`: it sets the saved boot's uptime from `proc` when `proc`'s boot ID is the
saved one, marks the state dirty and flushes. `Saver.currentUptime` moves into a package function both use (one home). `proc` comes
from one helper `kernelProc(opts)` that `jobs` and `Run` share.

**Cut (G2, record 0232).** `SeriesGapCover.Apply` runs on the capped, sorted list in `TimeSeriesService.QueryAsync` (after
`SeriesAssembler`, which keeps the uncut list) and in the new `GapsAsync`. Per agent ID: *specific* gaps have no collector and a cause
other than `sequence_missing` and `no_data`; a `sequence_missing` gap is cut by the union of the specific spans, a `no_data` gap by that
union plus the `sequence_missing` spans (before their own cut). Each rest keeps every field but `From`/`To`; a rest of a `no_data` gap that
was cut and lasts at most `TimelineLimits.TimeGapSpan` is dropped; the list is sorted by start again (stable). `GapsCompleteUntil` is
unchanged. `GapsAsync(start, end)` validates like `RestartsAsync` (same error texts), clamps the end to now, returns an empty list for a
range not before now, else `SeriesGapReader.ReadAsync` plus the cut.

**History view (G3).** `HistoryChartView.From` builds `Gaps` from `result.Gaps` in list order. Layout: below the chart and above
*Events*, `<h2>Gaps</h2>` and a table `history-gaps` in `table-scroll`, header row `From (UTC)`, `To (UTC)`, `Cause`, `Collector`,
`State`; times `yyyy-MM-dd HH:mm:ss` as plain text (no moment button); the collector through `ExternalText` (`HistoryView.TextChars`,
`TextRuns`), empty without one; no table without gaps. Cause texts as in the spec (`GapCauseText`: the six causes, else `Unknown cause`),
`GapStateText`: `open` → `Data may still arrive`, otherwise `Final`. Note 6, `Gaps after <time> UTC are not shown.`, follows note 5
when `GapsCompleteUntil` is before the range end; the step text follows it. `app.css` adds `table.history-gaps` to the two
`table.history-events` rules.

**Incident charts (G4, record 0233).** `IncidentWindowReader` takes a `TimeSeriesService`; when the window's start is before its end it
calls `GapsAsync(start, end)` once after the snapshot reads and passes each chart through `IncidentChartBreaks.Insert` with its collector
(`processes`, `system`, `connections`). `Insert` returns the chart unchanged for `null` or fewer than two points; else, for each pair of
neighbouring times `t1 < t2`, when a gap with `ConcernsCollector(collector)`, or the span from `CompleteUntil` to the window end, overlaps
`(t1, t2)`, it inserts one break time: the gap's start when it lies strictly between them, else the midpoint (no break when the midpoint
equals `t1`). A break holds `null` in every series and `false` bridge flags where a series has them. `ChartData` refuses a missing stacked
value only when another series has a value at that point (same text). `charts.js`: `createChart` stacks with `stackGaps`; `stack` is
removed. The breaks do not count toward the 300-snapshot cut.

**Resource bounds.** No new cap: the cut is linear-times-agents over at most 1,000 gaps; the history rows (≤ 1,000, a collector of at most
256 characters in 16 runs) add well under 1 MiB per circuit; the incident page adds one gap read (one 1,001-row read and at most ten pages
of 1,001 gap records) through the same gate and its existing deadline.

## Options considered

- Mechanism for `Agent not running`: backend relabelling of `no_data`, a stop marker, the spool's newest record — rejected in record
  0231 (a guess shown as a cause; nothing after a crash; nothing after acknowledged segments are removed).
- Where the cut runs: for the lines too, in the view, stored in the rows — rejected in record 0232.
- Incident charts: drawn with the history chart, or broken by point spacing — rejected in record 0233.
- Where the list lives: a page of its own — rejected in the spec (*Open questions*): the history query already returns the gaps.

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| agent (Go) | `internal/agent/agent.go` | `recordDowntime`, `kernelProc`, stop calls `FlushUptime` |
| agent (Go) | `internal/agentstate/agentstate.go` | `FlushUptime`, shared uptime function |
| Vandox.Storage | `SeriesGapCover.cs` (new), `SeriesGapList.cs` (new), `TimeSeriesService.cs` | cut, `GapsAsync` |
| Vandox.Backend | `History/HistoryGapRow.cs` (new), `HistoryChartView.cs`, `HistoryView.cs`, `Components/Pages/HistoryPage.razor`, `wwwroot/app.css` | gap table, texts, note |
| Vandox.Backend | `Incidents/IncidentChartBreaks.cs` (new), `IncidentWindowReader.cs`, `Components/Charts/ChartData.cs`, `Hosting/ServeCommand.cs`, `wwwroot/js/charts.js` | breaks, wiring |

## Signatures (for the Dev's skeleton)

Go:
- `func (s *Store) FlushUptime(now time.Time, proc fs.FS) error` (`internal/agentstate`)
- `func recordDowntime(ctx context.Context, sink scheduler.Putter, saved *agentstate.Boot, now time.Time, log *slog.Logger)`,
  `func downtimeGap(saved *agentstate.Boot, now time.Time) (model.Record, bool)` and `func kernelProc(opts Options) fs.FS` (`internal/agent`)

C# (public sealed classes unless said; init-only properties, lists defaulting to empty, strings to empty):
- `SeriesGapList` with `SeriesGapList.Gaps` (list of SeriesGap) and `SeriesGapList.CompleteUntil` (nullable DateTimeOffset)
- `Task<SeriesGapList> GapsAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken)` on TimeSeriesService
- `SeriesGapCover` (internal static) with `List<SeriesGap> Apply(IReadOnlyList<SeriesGap> gaps)` (internal)
- `HistoryGapRow` with `HistoryGapRow.Start`, `HistoryGapRow.End` (DateTimeOffset), `HistoryGapRow.Cause`, `HistoryGapRow.State`
  (string) and `HistoryGapRow.Collector` (list of TextRun)
- `HistoryChartView.Gaps` (list of HistoryGapRow)
- On HistoryView: `HistoryView.CutGapsFormat` (const, "Gaps after {0} UTC are not shown."), `string GapCauseText(string cause)` and
  `string GapStateText(string state)` (public static)
- `IncidentChartBreaks` (internal static) with
  `ChartData? Insert(ChartData? chart, IReadOnlyList<SeriesGap> gaps, string collector, DateTimeOffset? completeUntil, DateTimeOffset windowEnd)` (internal)
- `IncidentWindowReader(IRecordReader records, TimeSeriesService series)`; the one-parameter constructor is removed.

The names avoid CA1716 (no parameter or member named from, to or step), at most five parameters (S107), no nested type. The skeleton
holds the DI line in ServeCommand for real.

## Test files

`internal/agent/agent_test.go`, `internal/agentstate/agentstate_test.go`, `tests/Vandox.Storage.Tests/SeriesGapCoverTests.cs` (new),
`tests/Vandox.Storage.Tests/TimeSeriesServiceTests.cs`, `tests/Vandox.Backend.Tests/HistoryChartViewTests.cs`, `HistoryViewTests.cs`,
`HistoryPageTests.cs`, `IncidentWindowReaderTests.cs`, `IncidentChartBreaksTests.cs` (new), `ChartDataTests.cs`.

Existing call sites, adapted by the Tester: the eight `new IncidentWindowReader(records)` in `IncidentWindowReaderTests.cs` and
`IncidentPageHarness.cs:47` (a `TimeSeriesService` over `ScriptedTimeSeriesReader` with no gaps); the gap tests of
`TimeSeriesServiceTests.cs` (lines 762-900, 1396, 1669, 1691) where an input has a no-collector agent gap of the same agent over a
`sequence_missing` or `no_data` row; `HistoryChartViewTests`/`HistoryPageTests` whose scripted results hold gaps (a table now
renders); Go `TestRun_SavesTheStateWhenItStops` and any `Run` test with a seeded state file whose sink assertions now meet the downtime
gap.

Files no unit test covers: `wwwroot/js/charts.js` (no JS test runner; JavaScript is outside the coverage gate) and `app.css` — read
in review. Both are static web assets: the Dev runs the *Image build check* (`.squad/routing.md`, *Criteria verified only in CI*).

## Areas

- `docs/areas/web-ui-history-view.md (+260 words)`: section *Gaps* (layout, texts, order), note 6, memory, *Not here* without the list, implementation.
- `docs/areas/time-series-query.md (+160 words)`: *Gaps* — the cut (list only) and `GapsAsync`; implementation.
- `docs/areas/web-ui-incidents-view.md (+120 words)`: the breaks per chart (E8) and after the completeness time.
- `docs/areas/web-ui.md (+30 words)`: *Charts* — the stacked chart accepts a point every series lacks (lines 82, 102).
- `docs/areas/web-ui-processes-view.md (+5 words)`: line 95, the incidents chart's narrowed refusal.
- `docs/areas/agent.md (+120 words)`: *Gaps* (the downtime gap, its start after a crash) and *Agent state* (the uptime refresh at stop).
- `docs/areas/detection-and-reports.md (+30 words)`: *Time gaps* — the agent's `agent_not_running` names a stop the time gap cannot.
- `docs/areas/wire-format-records.md (+20 words)`: *`gap`* — `agent_not_running` is sent once at start.

## Documentation updates

All by the Dev after the code is green: the area documents above; `docs/ARCHITECTURE.md` — the agent paragraph (lines 82-83: the
downtime gap at start, uptime refreshed at stop, link 0231), the incidents view sentence (line 136: charts break at gaps, 0233) and the
history view sentence (line 139: lists the gaps with their causes, 0232); `CHANGELOG.md` *Unreleased / Added*: the gap list, the
`Agent not running` cause recorded by the agent, the incident charts breaking at gaps; records 0231-0233 stay `Proposed` until merge
(Lead).

## Architecture check

*No data gaps unless explicitly recorded* is strengthened: a stop becomes a recorded gap with its cause, and the cut never removes a span
from the list without another gap of the same agent covering it. *A hanging collector never blocks the agent*: the downtime put runs once
before the scheduler through the spool's bounded `Put`. *Backfilled data never alerts*: untouched.

## Security considerations

- [x] No limits on parsed input: the state file is parsed as today; the collector text is shown through the existing display with its
  256-character, 16-run cap.
- [x] Exceptions: `GapsAsync` failures reach the incident page's window failure handling and text as today; `InvalidQueryException`
  cannot occur (start before end checked, stored times are storable). The agent's put failure logs the error only.

## Decision records

- `docs/decisions/0231-the-agent-records-its-downtime-at-start-from-the-saved-uptime.md` (Proposed)
- `docs/decisions/0232-the-gap-list-shows-a-backend-gap-only-where-no-more-specific-gap-explains-it.md` (Proposed)
- `docs/decisions/0233-incident-charts-break-at-recorded-gaps-with-a-point-every-series-lacks.md` (Proposed)
- `docs/decisions/0224-…` (unreleased) edited in place: its consequence on the incidents chart's refusal.

## Out of scope / follow-ups

See the spec. Follow-up issue: "[Web] Mark template-chart hours partly covered by a log shipping gap".
