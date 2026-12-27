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
| 9 | 30 days with 86,400 gap records, read with the services action, take 2.8 s on the reference host | `docs/BENCHMARKS.md`, *Services view* | confirmed |

## Acceptance criteria

- AC1: `LogGapsAsync` returns the spans of gap records whose collector is `logs`, empty or unnamed, and of `sequence` gap rows that are open
  or final. It returns none for a record with cause `agent_not_running`, a record of another named collector (`systemd`), a `time` row or a
  `closed` row.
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
  may be missing in each (a recorded gap), so its count is only a lower bound.`; without them there is no note. A new address
  without marked hours shows one series and no note.
- AC7: When the gap read fails, the page shows `The templates could not be read. The service log has the details.`, on the deadline its deadline
  text, and in both cases no chart.
- AC8: The gap read goes through the shared read gate.
- AC9: A marked hour between unmarked ones is visible in a chart of 2,160 hours.

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `SqliteStoreLogGapsReturnsOnlyGapsThatCanLoseLines` (one data row per case; each excluded gap is alone in its store) | `tests/Vandox.Storage.Tests/SqliteStoreLogGapsTests.cs` |
| AC2 | `SqliteStoreLogGapsClipsAndMergesSpans`, `SqliteStoreLogGapsCapsSpansAtThousand` | same |
| AC3 | `SqliteStoreLogGapsRefusesABrokenRange`, `SqliteStoreLogGapsEndsWithTheToken` | same |
| AC4 | `MarkUncertainRepeatsCountsOfOverlappedHours` (a count, a 0, a null hour, a touching span, a 1 µs span), `MarkUncertainWithoutOverlapKeepsOneSeries` | `tests/Vandox.Backend.Tests/TemplateHourSeriesTests.cs` |
| AC5 | `MarkUncertainMarksHoursAfterTheReadGaps`, `NotesNameTheEndOfTheReadGaps` | same |
| AC6 | `TemplatesPageMarksUncertainHours`, `TemplatesPageReadsTheGapsOfTheChartHours` (range starting and ending inside an hour; an empty chart), `TemplatesPageDropsTheMarksOfThePreviousAddress` | `tests/Vandox.Backend.Tests/LogTemplatesPageTests.cs` |
| AC7 | `TemplatesPageShowsNoChartWhenTheGapReadFails` (failure and deadline) | same |
| AC8 | new data row `FakeLogExplorer.LogGaps` in `GatedLogExplorerRunsAtMostTheGivenNumberOfCallsAtOnce` and `GatedLogExplorerWaitEndsWithTheToken`, and its case in `CallAsync` | `tests/Vandox.Backend.Tests/GatedLogExplorerTests.cs` |
| AC9 | manual: the Reviewer, on the stamped head: a scratch page served from a copy of `wwwroot` calls `create` of `js/charts.js` with 2,160 points and one marked hour, a screenshot in headless Chrome shows its point; `createStacked` still draws | — |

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
  test through `CompleteUntil`; one call at a time, seen through `FakeLogExplorer.MaxInFlight`.
- **Chart module.** `buildOptions` in `js/charts.js` gives every series a `points.filter`: null when uPlot shows all points, else the indexes
  of the values whose neighbours are both null or missing, skipping `undefined` (bridged) cells. It serves `create` and `createStacked`, so
  a lone value in the incident charts becomes visible too; the history chart is not touched.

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
| Vandox.Backend | `wwwroot/js/charts.js` | lone values as points |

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

- `docs/areas/web-ui-logs-view.md` (+190 words): *Template page* gets the marks, both notes and which gaps count; *Calls and deadline* the failed gap
  read; *Limits* the two series and the gap read over many gap records; the link to 0237; the types.
- `docs/areas/log-exploration.md` (+150 words): *Log gaps* beside *Source hours*: which gaps, window (1 hour before to 7 days after), clipping, merging, cap,
  errors; the scope sentence, the operation list under *Implementation*, the link to 0237.
- `docs/areas/storage-reading.md` (+20 words): *Collector gaps* names the log gap read as a third reader with a narrower filter, by link.
- `docs/areas/web-ui.md` (+35 words): *Charts*: a value between two gaps is drawn as a point.

## Documentation updates

All by the Dev, after the code is green:

- the four area documents above, and the *Log search and exploration* row in `docs/areas/README.md` (gaps added to its list);
- `docs/ARCHITECTURE.md`, the sentence on the logs view: the hourly chart marks hours in which lines may be missing, link to 0237;
- `README.md`, *Explore the logs*: one sentence on uncertain hours;
- `CHANGELOG.md`, *Unreleased*, *Fixed*: one entry for issue #518, lone chart values included.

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

## Security notes

### Security plan review: issue #518, head 39eb269, round 1

No blocking findings, one non-blocking finding.

**Tier and areas**
- `standard` is right. No security control changes: there is no new route, and the page stays behind the fallback policy (`WebAuthentication.cs:84`, `RequireAuthenticatedUser`). The 1,000-span cap and the range check are input handling, not guards.
- Areas 3, 10 and 12 are complete. `js/charts.js` is the project's own file; the vendored `lib/uplot/` (area 13) is not changed.

**What I checked**
- **SQL:** the statements stay constants with bound parameters, and the plan requires the CA2100 pragma with its reason. The schema allows `kind` only `sequence` or `time` and `state` only `open`, `closed` or `final` (`SchemaMigrator.cs`), so the new row filter covers every value.
- **Hostile gap records:**
  - `Gap.Validate` restricts `cause` to fixed exact values, requires `to` after `from`, and limits `collector` to 128 bytes.
  - A stored span that does not parse is skipped, as today.
  - A missing, null or non-text cause must count as "other" (AC1 and *Approach*). A `COALESCE(json_extract(data,'$.cause'),'') <> 'agent_not_running'` filter does that (measurement 1).
- **Deadline:** the new cause filter can skip many records without returning a row, so only SQLite's progress handler can end such a step. `LeaseReaderAsync` attaches it (`SqliteStore.cs:321`), and `ReaderQuery.Translate` turns the interrupt into `OperationCanceledException`. Measurement 2 confirms that the handler ends such a scan.
- **Display:** no cause or collector text reaches the page. Labels and notes are fixed texts with a number or a time, rendered by Razor or passed to uPlot as strings. On failure the page shows only the fixed texts of `PageRunner`, and no chart, so an incomplete count is never shown as complete.
- **Concurrency:** the read goes through the shared gate (AC8), one call at a time under the action's 10-second deadline.

**Measurements**

Both use Python's `sqlite3` with an in-memory database on this sandbox. They do not run the product's code or the reference host.

1. `python3 /tmp/claude-0/s/571640965010/scratchpad/m.py` reads 259,200 gap records, which is 90 days at 30 seconds, with the existing statement and with the cause filter added:
   - `existing 259200 0.286 s`, `0.279 s`, `0.288 s`
   - `with cause filter 259200 0.317 s`, `0.305 s`, `0.323 s`
   - Filter result: `{"cause":null} (1,)`, `{} (1,)`, `{"cause":"agent_not_running"} (0,)`, `{"cause":["x"]} (1,)`
2. `python3 /tmp/claude-0/s/571640965010/scratchpad/p.py` scans 200,000 records that the filter all excludes, with a progress handler that aborts:
   - `ended: interrupted handler calls 51`

Not run: the 90-day gap read on the reference host. Verified fact 9 covers 30 days only. Record 0237 already states the consequence (a slow host may need a narrower range).

#### Findings

**[NON-BLOCKING] The gap read keeps every distinct collector name, so its memory is not bounded by the 1,000 spans**
- **Evidence:** *Bounds* in `plan.md` names only the spans. The shared `CollectorGapReader.Concerns` also stores every distinct `recorded` collector in the dictionary `known`, with no cap. Unknown collector names are accepted (`Check.OptionalName`, up to 128 bytes). A compromised agent that gives each gap record its own name therefore adds one entry per overlapping record, until the 10-second deadline.
- **Impact:** the memory is freed after the read, and I estimate tens of MB up to about 100 MB; I did not measure it. The dictionary already exists for the services view, but this change adds a caller with a range of up to 90 days.
- **Smallest fix:** in `Concerns`, remember an answer only while `known.Count` is below a small constant such as 64, and compute it otherwise. Results do not change. Name this bound in *Bounds*, and add a test in `SqliteStoreLogGapsTests` with more distinct unnamed collectors than the constant, whose spans must all still be returned. That test pins the result past the cap, not the memory itself.
- Recommendation: fix now

## Challenge notes

The plan holds up in its core. I found no reason for a NO CHANGE result, a different tier or a different approach.

**Checked and confirmed in the code**
- Facts 1, 2, 3, 5, 6 and 8.
- Fact 7, from the uPlot source only: `drawSeries` draws points when `show || idxs`. I did not render it.
- Gap records and gap rows outlive the hourly template counts, because the gap horizon includes `rollups_1h` (`docs/areas/retention*.md`, *Events and gaps*). Old hours therefore do not lose their marks.
- No existing test in `LogTemplatesPageTests.cs` or `GatedLogExplorerTests.cs` pins the page's call list in a way the new read would break.

**Minor objections**

1. **Record 0237 is wrong about restarts after a crash.**
   - Option 1 says: "every gap in which log lines can be lost, also a dropped spool file, and no hour for a mere agent restart."
   - After an unclean stop in an earlier boot, the spool restarts its numbers at the clock bound. The jump is reported as a `sequence_missing` gap that becomes final (`docs/areas/wire-format.md`, lines 47-55; `docs/areas/agent-spool.md`, lines 100-107).
   - `AgentTimeline.OpenGap` spans that gap from the last record before the crash to the first one after it. The whole outage is therefore marked through the sequence row, even though the `agent_not_running` record is filtered out.
   - `agent-spool.md` (*Durability and the stop*) says the `logs` collector reads its entries again after such a crash. These marks are often false alarms, but the backend cannot tell them from a real loss, so marking stays the safe choice.
   - Dev:
     - Replace the end of the sentence with "and no hour for a clean stop or an agent restart within the same boot."
     - Add this consequence: "After a crash or power loss the agent's numbers jump, so the backend's sequence gap marks the hours of the outage, although the log shipper usually ships their lines later."
     - State the same in *Log gaps* of `docs/areas/log-exploration.md`.

2. **A sequence gap whose span is reversed or empty marks nothing, and no document says so.**
   - `OpenGap` takes `from_at` from the capture time of the highest-numbered stored record and `to_at` from that of the arriving record (`AgentTimeline.cs`, `Place` and `OpenGap`). It does not order the two.
   - Log lines carry the time of the line (`internal/logship/records.go:170`), so a metric followed by a backlog log line can give `to_at <= from_at`. `GapSpanSet.Add` drops such a span.
   - For the same reason, the span of a sequence gap need not cover the hours of the lost backlog lines.
   - Dev: name this as a stated residual in *Log gaps* of `log-exploration.md` and in the consequences of 0237. Do not change the write path in this pull request.

3. **Fact 9 measures a third of the page's default range.**
   - Without `from`, the page reads 2,160 hours, which is 90 days (`LogTemplatesPage.SelectAsync`). The 2.8 s in `docs/BENCHMARKS.md` covers 30 days and 86,400 gap records, and it includes the `service_state` read.
   - The same collector fault over 90 days gives about 259,200 gap records, on the view that opens by default. Under AC7, passing the deadline removes a chart that is shown today.
   - A synthetic SQLite read of 259,200 small gap records took 0.3 s here, against 0.1 s for 86,400. That was one small table on this sandbox, without the C# merge, and not the reference host. I expect the read to fit the deadline, but the plan does not show it.
   - Dev: in *Limits* of `web-ui-logs-view.md`, say that the default range is 90 days, that the read grows linearly with its gap records, and that the reference-host figure covers 30 days only. Do not cite 2.8 s as the cost of this page.

4. **The first note is untrue for hours marked only by AC5 (changes AC6).**
   - Hours after `CompleteUntil` count into `<n>`, but the text says "Log lines may be missing in each (a recorded gap)". For those hours no gap was read, so none is known.
   - Dev: drop the parenthesis, or word it as "a recorded or unread gap". Tester: assert the final text in the `CompleteUntil` case too.
