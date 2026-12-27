# Plan: Mark template-chart hours partly covered by a log shipping gap

Source: Issue #518
Tier: standard — the page shows new information from a new store read; no security control is created, changed or removed.
Security areas touched: 3 Web UI login (a page under `Components/Pages/`, access unchanged), 10 Parsing of external input (stored gap records), 12 Logging and display of external data (the page and its chart)

## Problem / root cause

`TemplateHourSeries.Build` (`src/Vandox.Backend/Logs/TemplateHourSeries.cs`, `ValueOf`) knows only the template's counts and the hours in
which the source has a line. `LogTemplatesPage.SelectAsync` reads no gaps, so an hour with one line and 50 lost minutes looks complete.

## Verified facts

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | A covered hour shows its count or 0, an uncovered one a gap; no gap is read | `TemplateHourSeries.ValueOf`, `LogTemplatesPage.SelectAsync` | confirmed |
| 2 | A bounded gap read exists: `CollectorGapReader.ReadAsync` streams rows and records, clips, merges and keeps 1,000 spans | `CollectorGapReader.cs`, `GapSpanSet.cs`; used for `systemd` and `mariadb` | confirmed |
| 3 | It also returns the agent's downtime (`agent_not_running`, no collector) and `time` rows | `RowsStatement` has no `kind` filter; `SeriesGap.ConcernsCollector` is true for an empty collector | confirmed |
| 4 | Lines written during a downtime are shipped later; what cannot be shipped gets a `logs` gap | `docs/areas/agent-log-shipping.md`, *Commit, save and give-up*, *Gaps* | confirmed |
| 5 | `spool_dropped` gaps, and the sender's gap for a refused record, name no collector and can cover log lines | `internal/spool/put.go` (`model.Gap` without `Collector`), `docs/areas/agent-sending.md` | confirmed |
| 6 | The page sets `_chart = null` and renders before it reads, so each address creates a new chart; `ChartInterop` never changes labels on `update` | `LogTemplatesPage.ListAsync`, `ChartInterop.RenderAsync` | confirmed |
| 7 | uPlot draws nothing for a single value between two nulls when the points are dense; a `points.filter` returning its index draws it | `seriesPointsShow`, `points()` in `uPlot.esm.js`; the Lead rendered 2,160 points in headless Chrome with and without the filter | confirmed |
| 8 | `FakeLogExplorer`, `GatedLogExplorer` and `SqliteStore` are the only implementations of `ILogExplorer` | search of `src`, `tests` | confirmed |
| 9 | 30 days with 86,400 gap records, read with the services action, take 2.8 s on the reference host; no figure exists for the 90 days this page reads by default | `docs/BENCHMARKS.md`, *Services view*; `LogTemplatesPage.SelectAsync` | confirmed |

## Acceptance criteria

- AC1: `LogGapsAsync` returns the spans of gap records whose collector is `logs`, empty or unnamed, and of `sequence` gap rows that are open
  or final. It returns none for a record with cause `agent_not_running`, a record of another named collector (`systemd`), a `time` row or a
  `closed` row. This holds for any number of distinct unnamed collectors.
- AC2: The spans are clipped to the range, sorted and merged, at most 1,000; past that `CompleteUntil` is the start of the first dropped
  span, otherwise null.
- AC3: `LogGapsAsync` refuses a reversed or empty range with `store: invalid query: from must be before to` and one outside the storable range with
  `store: invalid query: from and to must be within the storable range`; a cancelled token ends it with `OperationCanceledException`.
- AC4: Every hour with a count, 0 included, that a span overlaps has its count again in a second series `Lines, uncertain`. A span that only
  touches the hour marks nothing, an hour without a count stays a gap in both series, and the first series is unchanged. Without a marked
  hour the chart has its one series.
- AC5: With `CompleteUntil` set, every hour with a count that ends after it is marked, and the page says `Gaps after <time> UTC are not
  read; the hours after it count as uncertain.` (time as `yyyy-MM-dd HH:mm:ss`).
- AC6: The page reads the gaps once, after the hours, from the start of the chart's first hour to the end of its last, never beside another
  call, and not at all for a chart without points. With marked hours the chart gets both labels, and below it stands `Uncertain hours: <n>. Log lines
  may be missing in each, so its count is only a lower bound.` (`<n>` includes the hours of AC5); without them there is no note. A new address
  without marked hours shows one series and no note.
- AC7: When the gap read fails, the page shows `The templates could not be read. The service log has the details.`, on the deadline its deadline
  text, and in both cases no chart.
- AC8: The gap read goes through the shared read gate.
- AC9: A marked hour, or a short run of adjacent marked hours, between unmarked ones is visible in a chart of 2,160 hours.

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `SqliteStoreLogGapsReturnsOnlyGapsThatCanLoseLines` (one data row per case; each excluded gap is alone in its store), `SqliteStoreLogGapsReturnsSpansOfManyUnnamedCollectors` (100 records, each with its own collector and a separate span) | `tests/Vandox.Storage.Tests/SqliteStoreLogGapsTests.cs` |
| AC2 | `SqliteStoreLogGapsClipsAndMergesSpans`, `SqliteStoreLogGapsCapsSpansAtThousand` | same |
| AC3 | `SqliteStoreLogGapsRefusesABrokenRange`, `SqliteStoreLogGapsEndsWithTheToken` | same |
| AC4 | `MarkUncertainRepeatsCountsOfOverlappedHours` (a count, a 0, a null hour, a touching span, a 1 µs span), `MarkUncertainWithoutOverlapKeepsOneSeries` | `tests/Vandox.Backend.Tests/TemplateHourSeriesTests.cs` |
| AC5 | `MarkUncertainMarksHoursAfterTheReadGaps`, `NotesNameTheEndOfTheReadGaps` (both note texts, an hour marked only by `CompleteUntil` counted) | same |
| AC6 | `TemplatesPageMarksUncertainHours`, `TemplatesPageReadsTheGapsOfTheChartHours` (range starting and ending inside an hour; an empty chart), `TemplatesPageDropsTheMarksOfThePreviousAddress` | `tests/Vandox.Backend.Tests/LogTemplatesPageTests.cs` |
| AC7 | `TemplatesPageShowsNoChartWhenTheGapReadFails` (failure and deadline) | same |
| AC8 | new data row `FakeLogExplorer.LogGaps` in `GatedLogExplorerRunsAtMostTheGivenNumberOfCallsAtOnce` and `GatedLogExplorerWaitEndsWithTheToken`, and its case in `CallAsync` | `tests/Vandox.Backend.Tests/GatedLogExplorerTests.cs` |
| AC9 | manual: the Reviewer, on the stamped head: a scratch page served from a copy of `wwwroot` calls `create` of `js/charts.js` with 2,160 points and runs of 1, 2, 3 and 6 marked hours, also at both ends of the chart; a screenshot in headless Chrome shows a point for each; an unmarked chart has none and `createStacked` still draws | — |

## Approach

- **Store.** `CollectorGapReader` gets a second entry, `ReadLossAsync` (*Signatures*). Its two
  statements are constants built from the existing ones: the rows also need `kind = 'sequence'`, the records also a cause other than
  `GapCause.AgentNotRunning` (a missing cause counts as other). The private row and record readers take the statement text as a parameter, so
  both entries share them; the `CommandText` assignments get the CA2100 pragma with its reason (`.squad/stack.md`). `ReadAsync` and its two
  callers behave as before. `SqliteStore.LogGapsAsync` validates in `LogFilterRules` and reads in one lease.
- **Series.** `TemplateHourSeries.MarkUncertain` walks the hours and the sorted spans together; `Build` stays.
- **Page.** `SelectAsync` hands the built chart to a new private method instead of assigning it. That method assigns a chart without
  points directly; else it reads the gaps from `Times[0]` to one hour after `Times[^1]` (both clamped with `StorableTime.Add`), checks the
  token, and then sets chart and notes together. The notes are cleared wherever `_chart` is.
- **Layout.** The notes stand directly below the chart, each a `<p class="note">`: first the uncertain hours, then the unread gaps.
- **Bounds.** One gap read per selected template, over at most 2,160 hours, under the action's 10-second deadline; 1,000 spans, seen by the
  test through `CompleteUntil`; at most 64 remembered collector names (a private constant in `CollectorGapReader`): past them `Concerns` computes
  the answer without storing it, for the services view too, with the same results (a test pins the results, not the memory); one call at a time, seen through `FakeLogExplorer.MaxInFlight`.
- **Chart module.** `buildOptions` in `js/charts.js` gives every series a `points.filter`: null when uPlot shows all points, else the index
  of the first value of every run between two gaps (or the ends of the chart) that is narrower than a point: the `valToPos` width from its first to
  its last value is below the series' `points.size`. `undefined` (bridged) cells do not end a run. It serves `create` and `createStacked`, so
  such a run in the incident charts becomes visible too; the history chart is not touched.

Early draft PR: no

## Options considered

Which gaps count, how they are read and how an hour is marked: options 1 to 8 of
[0237](../../docs/decisions/0237-the-template-chart-marks-an-hour-as-uncertain-only-for-gaps-that-can-lose-log-lines.md). Chosen: gaps that can lose log lines (not only
those named `logs`, the issue's wording, nor every gap), the streamed read of record 0227, a second series with a note.

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| Vandox.Storage | `LogGapQuery`, `LogGapSpan`, `LogGapList` | new |
| Vandox.Storage | `ILogExplorer`, `SqliteStore`, `LogFilterRules`, `CollectorGapReader` | the gap read |
| Vandox.Backend | `GatedLogExplorer`, `TemplateHourSeries`, `LogsView`, `LogTemplatesPage` (`.razor`, `.razor.cs`) | gate, marks, texts, page |
| Vandox.Backend | `wwwroot/js/charts.js` | values and short runs between gaps as points |

## Signatures (for the Dev's skeleton)

- `public sealed class LogGapQuery` with `public DateTimeOffset From { get; set; }` and `public DateTimeOffset To { get; set; }`
- `public sealed class LogGapSpan` with `public DateTimeOffset From { get; init; }` and `public DateTimeOffset To { get; init; }`
- `public sealed class LogGapList` with `public IReadOnlyList<LogGapSpan> Spans { get; init; } = [];` and `public DateTimeOffset? CompleteUntil { get; init; }`
- `ILogExplorer`, `SqliteStore`, `GatedLogExplorer`: `Task<LogGapList> LogGapsAsync(LogGapQuery query, CancellationToken cancellationToken)`
- `LogFilterRules`: `internal static void Validate(LogGapQuery query)`
- `CollectorGapReader`: `internal static Task<GapSpanSet> ReadLossAsync(SqliteConnection connection, string collector, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)`
- `TemplateHourSeries`: `public static ChartData MarkUncertain(ChartData chart, LogGapList gaps)`
- `TemplateHourSeries`: `public static IReadOnlyList<string> Notes(ChartData chart, LogGapList gaps)`
- `LogsView`: `public const string UncertainSeries`, `public const string UncertainHoursFormat`, `public const string GapsNotReadFormat` (texts of AC4 to AC6)

The skeleton holds the constants for real. `SelectAsync` stays as it is until step 6.

## Test files

The files of *Tests per criterion*; `SqliteStoreLogGapsTests.cs` is new and uses `TimeSeriesSamples.InsertGapAsync`, `TimeSeriesSamples.GapRecord` and
`ServiceHistorySamples.InsertCollectorGapsAsync`.

Existing call sites: `FakeLogExplorer` implements `ILogExplorer`, so the Dev adds the member in step 4 to keep *Build* green, in the fake's
pattern: the constant `LogGaps`, the property `GapResult` (an empty `LogGapList`), the method with a copy of the query. The Tester checks it.
No existing assertion changes: the fake's default has no gap.

Files no unit test can cover: `wwwroot/js/charts.js` (no JavaScript test runner; no coverage report includes it, so no new exclusion). The Tester
confirms or contests this.

## Areas

- `docs/areas/web-ui-logs-view.md` (+220 words): *Template page* gets the marks, both notes and which gaps count; *Calls and deadline* the failed gap
  read; *Limits* the two series and the gap read: the default range is 90 days, its
  time grows linearly with the gap records, and the reference-host figure of the services view covers 30 days only (2.8 s is not cited as this page's
  cost); the link to 0237; the types.
- `docs/areas/log-exploration.md` (+240 words): *Log gaps* beside *Source hours*: which gaps, window (1 hour before to 7 days after), clipping, merging, cap,
  errors; that an outage after a crash or power loss is marked through its sequence gap although its lines are usually shipped later; the residual that a
  sequence gap with a reversed or empty span marks nothing and its span need not cover the hours of lost backlog lines; the scope sentence, the operation list under *Implementation*, the link to 0237.
- `docs/areas/storage-reading.md` (+20 words): *Collector gaps* names the log gap read as a third reader with a narrower filter, by link.
- `docs/areas/web-ui.md` (+35 words): *Charts*: a value or a run narrower than a point between two gaps is drawn with a point.

## Documentation updates

All by the Dev, after the code is green:

- the four area documents above, and the *Log search and exploration* row in `docs/areas/README.md` (gaps added to its list);
- `docs/ARCHITECTURE.md`, the sentence on the logs view: the hourly chart marks hours in which lines may be missing, link to 0237;
- `README.md`, *Explore the logs*: one sentence on uncertain hours;
- `CHANGELOG.md`, *Unreleased*, *Fixed*: one entry for issue #518, single values and short runs between gaps included.

`docs/UNIT_TESTS.md`: none, `FakeLogExplorer` is listed.

## Architecture check

*No data gaps unless explicitly recorded* is strengthened: a count that may be incomplete no longer reads as complete. The other guarantees, the wire
format and the schema are untouched.

## Security considerations

- [x] Byte or length limits on parsed input: no limits added; a stored span that does not parse is skipped, as today, and spans are capped at
  1,000 after merging.
- [x] Exceptions that reach the user: the page's fixed texts through `PageRunner`; a refused query shows only the store's rule.
- The new statements are constants with bound parameters. No agent text (cause, collector) reaches the page; labels and notes are fixed
  texts with a number or a time.

## Decision records

- `docs/decisions/0237-the-template-chart-marks-an-hour-as-uncertain-only-for-gaps-that-can-lose-log-lines.md` (Proposed)

## Out of scope / follow-ups

- The list's *Lines in range* column can be a lower bound for the same reason; the issue asks for the chart only.

## Challenge

1. **Record 0237 on restarts after a crash:** accepted. Option 1 and the consequences of 0237 are corrected; *Areas* has the Dev state it in *Log gaps*.
2. **Reversed or empty sequence-gap span:** accepted as a stated residual in 0237 and *Log gaps*; the write path is not changed here.
3. **Fact 9 covers 30 days:** accepted. The fact and the text for *Limits* say so. No new benchmark: 259,200 synthetic records took about 0.3 s in both
   reviews' measurements, and past the deadline the page says to narrow the range.
4. **Note text:** accepted, AC6 changed: the parenthesis "(a recorded gap)" is dropped, so the text also holds for the hours of AC5.

## Security review

- **Distinct collector names unbounded in the gap read** (non-blocking): fixed in this change, because it adds the caller with the longer range. The bound is
  in *Bounds*, the test under AC1.

## Amendments

| Criterion | Change | Reason | Step | Decided by |
| --------- | ------ | ------ | ---- | ---------- |
| AC9 | also covers a short run of adjacent marked hours | runs of 2 to 6 hours drew 2 to 6 px in a chart of 2,160 hours, so a gap across an hour boundary stayed practically invisible | 8 | Lead |
