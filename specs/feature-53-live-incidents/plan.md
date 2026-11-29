# Plan: Live incidents

Source: Issue #53 | [spec.md](spec.md)
Tier: standard — new behavior in the service (a background pass, two new kinds of records in the reconstruction, a mark); it creates, changes or removes no security control.
Security areas touched: 1 Ingest authentication (memory and the writer lock beside ingest in the service), 10 Parsing of external input (`kernel_event` and `gap` payloads in `Incidents` and the detector), 12 Logging and display of external text (the timeline entry `gap`, the mark, the service's log lines)
Plan size: three projects and a hosted service; the range rule, the joining rule and the memory measurement must be fixed before the skeleton.

## Problem / root cause

See [spec.md](spec.md), *Problem*.

## Verified facts

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | The service builds no incident; only `vandoxd incidents` does | `ServeCommand.cs:277` hosts only `RetentionService`; `IncidentsCommand.cs:50`; `docs/ARCHITECTURE.md:10` | confirmed |
| 2 | The reconstruction reads only `log_line` records | `IncidentReconstructor.RunAsync` (query `Kind = RecordKind.LogLine`), `ReadWindowAsync` | confirmed |
| 3 | Every record read carries its stored `live` flag | `StoredRecord.Live` (`StoredRecord.cs:45`), `RecordQueries.cs:19-21` (`r.live`) | confirmed |
| 4 | Imported and backend records are stored with `live` 0 | `docs/areas/storage-writing.md:113` | confirmed |
| 5 | Record IDs are never reused: retention never removes the highest ID | `docs/areas/retention.md:31`, `RetentionRemover.cs:550`; `records.id` has no `AUTOINCREMENT` (`SchemaMigrator.cs:56`) | confirmed |
| 6 | The agent sends a kill as `kernel_event` and as `log_line` copies by default | `log_shipping.min_priority` default `info` (`configuration-options.md:49`); kernel reports grouped (`agent-log-shipping.md`, *Classification*); `agent-kernel-events.md` | confirmed |
| 7 | The detector joins a line only on equal fields, a compatible host and at most 60 s after the event's first line, in capture order | `log-signatures.md:90-97`; `SignatureDetector.Add`, `Join`, `CloseExpired` | confirmed |
| 8 | Kernel and catalog fields of one kill can differ: catalog needs `anon-rss` and leaves an empty victim absent; the kernel record may lack `anon_rss_bytes`, writes `(unnamed)`; a kernel boot has no `kernel_version` | `signatures.yaml:13,83`; `agent-kernel-events.md`, *The kill line*; `wire-format-records.md` (`boot`) | confirmed |
| 9 | Both sides cut the victim at 1,024 bytes of valid UTF-8 | `SignatureDetector.MaxTextBytes = ModelLimits.MaxShortTextBytes` (1024); `agent-kernel-events.md` | confirmed |
| 10 | A `gap` record's span is not bound to its capture time; the services view reads gap records captured 1 h before to 7 days after a range | `wire-format-records.md:254-256`; `storage-reading.md:194-195` | confirmed |
| 11 | Saving an incident selects the overlapping ones in one immediate transaction, so two processes never store one window twice | `storage-writing.md:167-179`; `storage.md` (*Two processes may open the database at once*) | confirmed |
| 12 | New templates and spikes depend on data before the window | `log-templates.md:82-102` | confirmed |
| 13 | `vandoxd incidents` runs in the service's container (`docker exec`), limit 512 MiB | `README.md:451`; `deploy/backend/docker-compose.yml:60` | confirmed |
| 14 | One build peaks at about 240 MiB with a 100 MiB-JSON snapshot; this version stores snapshots of at most 16 MiB JSON | `incidents.md:110-115` | confirmed |
| 15 | Two builds (service and sub-command) plus ingest's 128 MiB budget and the idle service stay below 512 MiB on data of this version | to verify: Dev, step 6, before the documentation — *Approach*, *Memory* | unverified |
| 16 | A `meta` key/value table exists, so the cursor needs no migration | `SchemaMigrator.cs:51`; `RetentionQueries.ReadMeta`/`WriteMeta` (`:34-39`) | confirmed |
| 17 | Holds of kernel kills are stored by the retention job every 5 minutes | `RetentionService._tick`; `retention.md:53-57` | confirmed |
| 18 | The forensics report feeds the detector log lines only, so the detector change does not reach it | `ForensicsReporter.cs:212-239` (query of `log_line`) | confirmed |
| 19 | The overview already shows an open incident (window ends after now) | `web-ui-overview.md:75-77` | confirmed |
| 20 | #23 and #41 are closed | `gh api …/issues/23`, `/41`: `closed` | confirmed |

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `LiveIncidentPassLiveKernelKillCreatesIncidentWithTimeline`, `LiveIncidentPassFutureKillCreatesIncident`; `LiveIncidentServiceRunsPassAtStartAndEveryThirtySeconds` | `tests/Vandox.Backend.Tests/LiveIncidentPassTests.cs`; `tests/Vandox.Backend.Tests/LiveIncidentServiceTests.cs` |
| AC2 | `LiveIncidentPassBackfilledSnapshotInWindowUpdatesIncident`, `LiveIncidentPassOverlappingKillJoinsIncidentKeepsNote`, `LiveIncidentPassBackfilledKillBridgingTwoIncidentsMergesThem`, `LiveIncidentPassGapCapturedAfterWindowUpdatesIncident`, `LiveIncidentPassRecordOutsideEveryWindowBuildsNothing` | `tests/Vandox.Backend.Tests/LiveIncidentPassTests.cs` |
| AC3 | `IncidentReconstructorBackfilledKillMarksAfterTheFact`, `IncidentReconstructorOneLiveCopyMarksLive`, `IncidentReconstructorLiveSeventeenthKillMarksLive`, `IncidentReconstructorImportedKillMarksAfterTheFact`; `IncidentJsonWithoutMarkReadsAfterTheFact`; `SqliteStoreIncidentSummaryCarriesMark` | `tests/Vandox.Backend.Tests/IncidentReconstructorTests.cs`; `tests/Vandox.Core.Tests/IncidentJsonTests.cs`; `tests/Vandox.Storage.Tests/SqliteStoreIncidentBrowserTests.cs` |
| AC4 | `IncidentRowViewShowsDetectedText` (`live`, `after the fact`); `IncidentDetailViewShowsDetectedText`; `IncidentsPageShowsDetectedColumn`; `IncidentPageShowsDetectedEntry` | `IncidentRowViewTests.cs`, `IncidentDetailViewTests.cs`, `IncidentsPageTests.cs`, `IncidentPageTests.cs` (all `tests/Vandox.Backend.Tests/`) |
| AC5 | `SignatureDetectorKernelKillAndJournalReportAreOneEvent`, `SignatureDetectorKernelKillAfterFileLineIsOneEvent`, `SignatureDetectorKernelKillWithoutAnonRssJoinsLine`, `SignatureDetectorKernelKillOfOtherPidStaysApart`, `SignatureDetectorKernelKillAfterSixtySecondsStaysApart`; `IncidentReconstructorKernelKillAndCopiesInTwoBatchesCountOneKill` (journal and file copy) | `tests/Vandox.Core.Tests/SignatureDetectorTests.cs`; `IncidentReconstructorTests.cs` |
| AC6 | `SignatureDetectorKernelBootJoinsBootLine`; `IncidentBuilderGapAddsTimelineEntry`; `IncidentReconstructorKernelBootSetsSnapshotPeriod`, `IncidentReconstructorGapCapturedAfterWindowIsInTimeline`, `IncidentReconstructorGapOutsideWindowIsNotInTimeline` | `SignatureDetectorTests.cs`; `tests/Vandox.Core.Tests/IncidentBuilderTests.cs`; `IncidentReconstructorTests.cs` |
| AC7 | `LiveIncidentPassIncidentEqualsFullRun` (a pass, then `RunAsync`: every incident `unchanged`), `LiveIncidentPassOldWindowFollowsRerunRule`, `LiveIncidentPassAfterFullRunStoresNoDuplicate` | `LiveIncidentPassTests.cs` |
| AC8 | `LiveIncidentPassRefusedIncidentLogsOncePerPass`, `LiveIncidentPassStoreFailureKeepsCursor`, `LiveIncidentPassRestartBuildsKillStoredBeforeStop`, `LiveIncidentPassCatchesRecordAfterRetentionRemoval`; `LiveIncidentServiceBusyStoreLogsWarningAndContinues`, `LiveIncidentServiceFailureLogsErrorAndContinues` | `LiveIncidentPassTests.cs`; `LiveIncidentServiceTests.cs` |
| AC9 | `LiveIncidentPassImportedRecordsTriggerNothing`, `LiveIncidentPassFirstPassStartsAtHighestId`, `LiveIncidentPassReadsAtMostTenThousandRecords`, `LiveIncidentPassFloodBuildsOneIncidentAtATime`, `LiveIncidentPassFloodRetainsBoundedMemory`; `SqliteStoreLiveIncidentTouchesAreAgentRecordsAboveCursor` | `LiveIncidentPassTests.cs`; `tests/Vandox.Storage.Tests/SqliteStoreLiveIncidentTests.cs` |

The pass tests run against a real `SqliteStore` in `TempDirectory`, records written with `WriteBatchAsync` (agent batches with a
`live` record and a late one) and the import path; `ListLogger` and `FakeTimeProvider` as today. `LiveIncidentPassFloodBuildsOneIncidentAtATime`
wraps the store in a recording `IIncidentStore` that fails when a save starts while another runs.

## Approach

**1. Kernel events in the detector** (`SignatureDetector.Add`, no signature change). A record whose data is a `KernelEvent` of type
`oom_kill` is keyed as the catalog's `oom_kill` with `victim_pid`, `victim_command` (absent when `(unnamed)`), `anon_rss_bytes` (absent
when missing or above `long.MaxValue`) and `oom_score_adj`; type `boot` as the catalog's `boot` with no field; host empty; skipped when
the catalog has no such signature. Capture order holds across both kinds. Joining: a line keeps the exact-key lookup; failing it, and
for every kernel event, the event joins the oldest open event of the same signature within the 60 seconds whose every field present on
both sides is equal, with a compatible host. The open events a kernel event opened are kept in a list per signature beside `_byKey`,
so a line scans only those, and a kernel event scans the open events of its signature (both within the 60-second window).

**2. The reconstruction** (`IncidentReconstructor`). The kill scan and the window's event pass read `log_line` and `kernel_event` of the
range in one capture order through `RecordPager.PageMergedAsync` (one page of 1,000 per kind, the record with the lower capture time,
then ID, first). `RecentAgentLines` becomes `RecentRecordIds(Func<StoredRecord, bool> selects)`, used twice: agent records (origin not
`import`, as today) and live records (`Live`). Each kill is agent and live by its record IDs as today's agent test; the open cluster's
`hasLiveKill` is tracked beside `openHasAgentKill`, so all counted kills count, and `ProcessAsync` sets `incident.DetectedLive` after
`Build()`. After the line pass `ReadWindowAsync` reads the `gap` records captured in `[start − 1 h, end + 7 d)` (clipped to the storable
range, pages of 1,000) and calls `builder.AddGap` for each whose `[from, to)` overlaps the window. `IncidentBuilder.AddGap` adds a timeline
entry `At` = `from`, `Type` `gap`, texts `cause`, `collector` (when not empty) and `to` (round-trip format), numbers `first_seq` and
`last_seq` (when above 0), its record ID, one line, under the same 1,000-entry and 4 MiB budget. `RunAsync` keeps its behavior over the
whole storable range and builds every cluster; `RebuildAsync` runs the same core over `[range.Start, range.End)` and builds a cluster
only when its window overlaps a touch of `range.Touches`; its `Kept` stays 0.

**3. The pass** (`LiveIncidentPass.RunAsync`), one at a time:

1. `LiveIncidentProgressAsync`. Without a cursor (`AfterId` null: first start of this version, also a new database) it saves `HighestId`
   as the cursor, logs `live incidents start`, and ends (S10).
2. Reads `IncidentTouchesAsync` above the cursor in pages of 1,000, at most 10 pages (`MaxRecordsPerPass` 10,000; `More` when the tenth
   page was full). A touch is a record of origin `agent`: its span is `[captured_at, captured_at + 1 tick)`, for a `gap` its `[from, to)`
   (a span that does not parse: the capture time); `MayBeKill` is a `kernel_event` of type `oom_kill` or a `log_line` of program `kernel`
   whose message contains `Killed process ` (a superset of the catalog's pattern, which needs it).
3. Sorts the touches by start and merges them into groups while the next starts before the group's end plus `before + after`.
4. A group without a `MayBeKill` touch whose span no stored window overlaps (`IncidentWindowsAsync`, limit 1) is skipped: most passes
   read nothing more. Otherwise its range starts at `start − before − after` and ends at `end + before + after`, each moved to the start
   (end) of the stored incident whose window contains it. Then no kill before the range chains with one inside: an older kill belongs to
   a stored incident, which would contain the range's start (and the same at the end); kills of imports not yet rebuilt are the
   sub-command's.
5. `RebuildAsync` per group with a reconstructor created for the pass (`LogPeriodStart` = now − `retention.logs`, `Holds` the store).
6. After every group: `SaveLiveIncidentProgressAsync(highest touch ID read)`. A `StoreException` ends the pass before it, so the next pass
   repeats the same records; saves are idempotent (an unchanged incident stays untouched).

**4. The service** (`LiveIncidentService : BackgroundService`): a pass at start and every 30 seconds through a `PeriodicTimer` on the
injected `TimeProvider` (no overlap; a pass longer than the tick delays the next). It logs (event IDs 83–86) `live incidents pass {Records} {Created} {Updated} {Unchanged} {Skipped}` (information) after a pass
that rebuilt a group, `live incidents pass busy` (warning) for `SQLITE_BUSY` (as `RetentionService.IsBusy`), `live incidents pass failed {Error}`
(error, the store's message) for another `StoreException`, and `live incidents start {AfterId}` (information) at the first pass; each
at most once per pass, and goes on; `OperationCanceledException` on stop ends it. A refused incident logs the existing `incident skipped`
once per pass that builds it. Wired in `ServeCommand` beside `RetentionService`, with `incidents.window_before`/`window_after` and the
policy's log period.

**Memory.** One group at a time, one build at a time, the builder's caps; the touches of a pass are at most 10,000 small rows; the
merged pager holds one page per kind. Measurement (fact 15), Dev, step 6, in a scratch worktree: a database with one process snapshot
of 16 MiB of JSON and 1,000 log lines of 16 KiB in one window; the peak working set of `vandoxd incidents` on it (`/usr/bin/time -v`) and
of the idle service; the figures and their sum (two builds + 128 MiB + idle) go into *Limits and errors* of `incidents.md`. Fails closed:
a sum at or over 512 MiB stops step 6 for a Lead decision.

**Output layout.** List: a column `Detected` after `Backup`, before `Note`, cell `live` or `after the fact`. Page header: `<dt>Detected</dt>`
with `<dd>live</dd>` or `<dd>after the fact</dd>` after `Kills`. Both texts come from `IncidentsView.DetectedText`. A `gap` timeline row
shows like any other type (no class).

Early draft PR: no

## Options considered

Records [0229](../../docs/decisions/0229-the-service-builds-incidents-from-the-agent-records-of-each-pass-and-marks-them-live-or-after-the-fact.md)
(when and how the service builds; the mark) and
[0230](../../docs/decisions/0230-the-reconstruction-reads-the-agents-kernel-events-as-kills-and-boots-and-its-gap-records-into-the-timeline.md)
(kernel events and gaps) list them: a timer over the full rebuild, detection in the ingest write path, in-memory incremental state; the
mark from first sight or from kernel kills only; exact field equality, kernel kills only; the backend's gap rows. Also weighed here: a
pass every 10 seconds (rejected: during an open window it rebuilds three times as often for no gain under N1) and touch groups capped by
number instead of records (rejected: the record cap bounds the read and the groups alike).

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| Vandox.Core | `Incidents/Incident.cs` | `DetectedLive` |
| Vandox.Core | `Incidents/IncidentBuilder.cs`, `Incidents/IncidentSignatures.cs` | `AddGap`; constant `Gap` |
| Vandox.Core | `Signatures/SignatureDetector.cs`, `Signatures/OpenEvent.cs` | kernel events, lenient join (*Approach* 1) |
| Vandox.Storage | `ILiveIncidentStore.cs`, `LiveIncidentProgress.cs`, `IncidentTouchQuery.cs`, `IncidentTouch.cs`, `IncidentWindow.cs`, `LiveIncidentQueries.cs` (SQL) | new |
| Vandox.Storage | `SqliteStore.cs` | implements `ILiveIncidentStore` (reader connection; the cursor write in one immediate transaction) |
| Vandox.Storage | `IncidentSummary.cs`, `IncidentSummaryData.cs`, `IncidentRepository.cs` | `DetectedLive` read with the summary |
| Vandox.Backend | `Incidents/IncidentReconstructor.cs`, `Incidents/RecordPager.cs` | *Approach* 2 |
| Vandox.Backend | `Incidents/RecentAgentLines.cs` → `Incidents/RecentRecordIds.cs` | renamed, predicate |
| Vandox.Backend | `Incidents/ReconstructionRange.cs`, `Incidents/LiveIncidentPass.cs`, `Incidents/LivePassResult.cs`, `Incidents/LiveIncidentService.cs` | new |
| Vandox.Backend | `Hosting/BackendLog.cs`, `Hosting/ServeCommand.cs` | events 83–86; registration |
| Vandox.Backend | `Incidents/IncidentsView.cs`, `IncidentRowView.cs`, `IncidentDetailView.cs`, `Components/Pages/IncidentsPage.razor`, `IncidentPage.razor` | the mark |

## Signatures (for the Dev's skeleton)

Properties have get and set unless init is named; new types are public sealed classes unless named otherwise. Only declarations stand
in code spans below.

Vandox.Core:
- `Incident.DetectedLive` — bool, JSON name detected_live (JsonPropertyName attribute)
- `IncidentSignatures.Gap` — public const string, value gap
- `public void AddGap(long recordId, Gap gap)` on IncidentBuilder

Vandox.Storage:
- `ILiveIncidentStore` — public interface with
  `Task<LiveIncidentProgress> LiveIncidentProgressAsync(CancellationToken cancellationToken)`,
  `Task<IReadOnlyList<IncidentTouch>> IncidentTouchesAsync(IncidentTouchQuery query, CancellationToken cancellationToken)`,
  `Task SaveLiveIncidentProgressAsync(long afterId, CancellationToken cancellationToken)` and
  `Task<IReadOnlyList<IncidentWindow>> IncidentWindowsAsync(IncidentQuery query, CancellationToken cancellationToken)`; SqliteStore
  implements it
- `LiveIncidentProgress` with `LiveIncidentProgress.AfterId` (long?, init) and `LiveIncidentProgress.HighestId` (long, init)
- `IncidentTouchQuery` with `IncidentTouchQuery.AboveId` (long, init) and `IncidentTouchQuery.Limit` (int, init; 1 to 1,000)
- `IncidentTouch` with `IncidentTouch.Id` (long), `IncidentTouch.Start` and `IncidentTouch.End` (DateTimeOffset, end exclusive) and
  `IncidentTouch.MayBeKill` (bool), all init
- `IncidentWindow` with `IncidentWindow.Id` (long), `IncidentWindow.Start` and `IncidentWindow.End` (DateTimeOffset), all init
- `IncidentSummary.DetectedLive` (bool); `IncidentSummaryData.DetectedLive` (bool, JSON name detected_live)

Vandox.Backend:
- `public Task<ReconstructionResult> RebuildAsync(ReconstructionRange range, Func<SavedIncident, Task> saved, CancellationToken cancellationToken)`
  on IncidentReconstructor
- `ReconstructionRange` with `ReconstructionRange.Start`, `ReconstructionRange.End` (DateTimeOffset, init) and
  `ReconstructionRange.Touches` (a read-only list of IncidentTouch, init, default empty)
- `internal static Task PageMergedAsync(IRecordReader records, IReadOnlyList<RecordQuery> ranges, int limit, Func<StoredRecord, Task> handle, CancellationToken cancellationToken)`
  on RecordPager
- `internal RecentRecordIds(Func<StoredRecord, bool> selects)` — an internal sealed class with the members of the deleted type it
  replaces (Count, Add, ForgetBefore, ContainsAny)
- Deleted: the type RecentAgentLines and its file.
- `LiveIncidentPass` with `LiveIncidentPass.MaxRecordsPerPass` (public const int, 10000),
  `public LiveIncidentPass(ILiveIncidentStore store, Func<DateTimeOffset, IncidentReconstructor> reconstructor, TimeSpan before, TimeSpan after, TimeProvider clock, ILogger logger)`
  and `public Task<LivePassResult> RunAsync(CancellationToken cancellationToken)`
- `LivePassResult` with `LivePassResult.Records` (long), `LivePassResult.Groups` (long), `LivePassResult.More` (bool),
  `LivePassResult.Started` (bool) and `LivePassResult.Incidents` (a ReconstructionResult, default new)
- `LiveIncidentService` — public sealed class, base BackgroundService, with `LiveIncidentService.Tick` (internal static readonly
  TimeSpan, 30 seconds), `public LiveIncidentService(LiveIncidentPass pass, TimeProvider clock, ILogger logger)` and
  `internal Task RunPassAsync(CancellationToken cancellationToken)`
- on BackendLog, each a LoggerMessage with the event ID, level and message of *Approach* 4 (83 Information, 84 Warning, 85 Error,
  86 Information):
  `internal static partial void LiveIncidentsPass(this ILogger logger, long records, long created, long updated, long unchanged, long skipped)`,
  `internal static partial void LiveIncidentsBusy(this ILogger logger)`,
  `internal static partial void LiveIncidentsFailed(this ILogger logger, string error)`,
  `internal static partial void LiveIncidentsStarted(this ILogger logger, long afterId)`
- `public static string DetectedText(bool live)` on IncidentsView; `IncidentRowView.Detected` and `IncidentDetailView.Detected`
  (string, init, default empty)

The skeleton holds for real: the `ServeCommand` registration and the two razor cells (bound to the stubbed `Detected`). No parameter is
named after a keyword (CA1716), none exceeds seven (S107), no nested type.

## Test files

`tests/Vandox.Backend.Tests/LiveIncidentPassTests.cs` and `LiveIncidentServiceTests.cs` (new), `IncidentReconstructorTests.cs`,
`IncidentRowViewTests.cs`, `IncidentDetailViewTests.cs`, `IncidentsPageTests.cs`, `IncidentPageTests.cs`;
`tests/Vandox.Core.Tests/SignatureDetectorTests.cs`, `IncidentBuilderTests.cs`, `IncidentJsonTests.cs` (new);
`tests/Vandox.Storage.Tests/SqliteStoreLiveIncidentTests.cs` (new), `SqliteStoreIncidentBrowserTests.cs`.

Existing test code: `tests/Vandox.Backend.Tests/RecentAgentLinesTests.cs` becomes `RecentRecordIdsTests.cs` against the renamed type
(Tester). `IncidentReconstructorTests` keep their inputs: log lines only, no `kernel_event` or `gap`, so their incidents gain only
`detected_live` false; an assertion on stored JSON or `unchanged` counts across an upgrade is adapted by the Tester. The eight
`new IncidentReconstructor(` call sites are unchanged.

Files of the change no unit test can cover: none.

## Areas

- `docs/areas/incidents.md` (2,428 words, +480): *When incidents are built* — the service's pass (cursor and its start, touches, groups
  and ranges, the 30-second tick, the caps, failures and log lines in short, catch-up); *Kills and windows* — `kernel_event` kills and the
  joining rule; *Content* — kernel boots, the `gap` entry and its 7-day bound, the mark; *Re-running* — the range rebuild and the
  templates as of the last build; *Limits and errors* — the service's memory with the measured figures and the earlier-build residual, the
  skipped old backfilled kill; the "not read yet (issue #53)" sentences and the *Not here* line go.
- `docs/areas/web-ui-incidents-view.md` (2,038, +50): the `Detected` column and header entry.
- `docs/areas/detection-and-reports.md` (2,192, +40): *Live data and backfill* — the incident mark reads the classification; nothing alerts.
- `docs/areas/backend-host.md` (3,304, +60): the log lines 83–86 in its event list, the background pass beside retention.
- `docs/areas/storage-reading.md` (4,436, +110): the touches read and the incident windows read with their limits and errors.
- `docs/areas/storage-writing.md` (3,623, +30): the cursor write; `detected_live` in the saved document.

## Documentation updates

All by the Dev, once the code is green:

- the area documents of *Areas*;
- `docs/ARCHITECTURE.md`: line 10 (the service now applies the detector to the agent's data), the reconstruction paragraph (~313) with
  links to 0229 and 0230, the store interfaces list (~504: `ILiveIncidentStore`);
- `README.md`, *Reconstruct incidents*: the service builds incidents from the agent's data by itself; the command is still needed after
  an import and for data stored before the upgrade;
- `CHANGELOG.md`, *Unreleased* / *Added*: live incidents and the mark;
- `docs/decisions/0096-…`: unchanged (released).

Sweep: `grep -n -i "incidents\|kernel_event\|#53"` over `docs/areas/*.md` and `docs/ARCHITECTURE.md` found the "not read yet (issue #53)"
sentences in `incidents.md` (lines 16, 132, 153), `ARCHITECTURE.md:10`, and the empty-list text `Run vandoxd incidents after an import.`
in `web-ui-incidents-view.md` and `web-ui-overview.md`, which stays (spec, *Out of scope*). `.squad/project.md`: none (no entry becomes
untrue). `docs/UNIT_TESTS.md`: none (no new test double).

## Architecture check

- *Backfilled data never raises an alert by itself*: nothing alerts; the mark is derived from the stored classification.
- *No data gaps unless recorded*: unknown stays unknown; agent gaps now appear in the timeline.
- Ingest: the pass is a hosted service off the request path; each save takes the writer lock for one transaction, as a retention step
  does, so a batch waits for at most one save.

## Security considerations

- [x] Limits: `gap` spans and kernel fields come from stored payloads validated at write time; an unparsable span falls back to the
  capture time; `anon_rss_bytes` above `long.MaxValue` is absent; texts keep the detector's 1,024-byte cut after decoding. Per pass at
  most 10,000 touches; per window the existing caps.
- [x] Exceptions: none reaches a user. Log lines carry counts and the store's own message only (`live incidents pass failed`); the
  timeline's `gap` texts are external text shown through the existing escaping.

## Decision records

- `docs/decisions/0229-the-service-builds-incidents-from-the-agent-records-of-each-pass-and-marks-them-live-or-after-the-fact.md` (Proposed)
- `docs/decisions/0230-the-reconstruction-reads-the-agents-kernel-events-as-kills-and-boots-and-its-gap-records-into-the-timeline.md` (Proposed)

## Out of scope / follow-ups

As the spec's *Out of scope*; the forensics report keeps reading kills from log lines (0230).
