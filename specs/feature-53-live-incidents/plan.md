# Plan: Live incidents

Source: Issue #53 | [spec.md](spec.md)
Tier: standard — new behavior in the service (a background pass, two new kinds of records in the reconstruction, a mark); it creates, changes or removes no security control.
Security areas touched: 1 Ingest authentication (memory and the writer lock beside ingest in the service), 10 Parsing of external input (`kernel_event` and `gap` payloads in `Incidents` and the detector), 12 Logging and display of external text (the timeline entry `gap`, the mark, the service's log lines), 3 Web UI login (the two incident pages gain the Detected cell; their authorization is unchanged)
Plan size: three projects and a hosted service; the cursor, range and gap-band rules, the joining rule and the failure handling must be fixed before the skeleton.

## Problem / root cause

See [spec.md](spec.md), *Problem*.

## Verified facts

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | The service builds no incident; only `vandoxd incidents` does | `ServeCommand.cs:277` hosts only `RetentionService`; `IncidentsCommand.cs:50`; `docs/ARCHITECTURE.md:10` | confirmed |
| 2 | The reconstruction reads only `log_line` records | `IncidentReconstructor.RunAsync` (query `Kind = RecordKind.LogLine`), `ReadWindowAsync` | confirmed |
| 3 | Every record read carries its stored `live` flag | `StoredRecord.Live` (`StoredRecord.cs:45`), `RecordQueries.cs:19-21` (`r.live`) | confirmed |
| 4 | Imported and backend records are stored with `live` 0 | `docs/areas/storage-writing.md:113` | confirmed |
| 5 | Record IDs are never reused: retention never removes the highest ID; `records.id` is the row ID (an ID range is a primary-key range read) | `docs/areas/retention.md:31`, `RetentionRemover.cs:550`; `id INTEGER PRIMARY KEY`, no `AUTOINCREMENT` (`SchemaMigrator.cs:56`) | confirmed |
| 6 | The agent sends a kill as `kernel_event` and as `log_line` copies by default | `log_shipping.min_priority` default `info` (`configuration-options.md:49`); kernel reports grouped (`agent-log-shipping.md`, *Classification*); `agent-kernel-events.md` | confirmed |
| 7 | The detector joins a line only on equal fields, a compatible host and at most 60 s after the event's first line, in capture order | `log-signatures.md:90-97`; `SignatureDetector.Add`, `Join`, `CloseExpired` | confirmed |
| 8 | Kernel and catalog fields of one kill can differ: catalog needs `anon-rss` and leaves an empty victim absent; the kernel record may lack `anon_rss_bytes`, writes `(unnamed)`; a kernel boot has no `kernel_version` | `signatures.yaml:13,83`; `agent-kernel-events.md`, *The kill line*; `wire-format-records.md` (`boot`) | confirmed |
| 9 | Both sides cut the victim at 1,024 bytes of valid UTF-8 | `SignatureDetector.MaxTextBytes = ModelLimits.MaxShortTextBytes` (1024); `agent-kernel-events.md` | confirmed |
| 10 | A `gap` record's span is bound neither to its capture time nor to the storable range; the services view reads gaps captured 1 h before to 7 days after a range, clamped (`SeriesTime.Add`, internal) | `wire-format-records.md:254-256`; `Gap.cs:60-71`; `storage-reading.md:194-195`; `CollectorGapReader.cs:145-146` | confirmed |
| 11 | Saving an incident selects the overlapping ones in one immediate transaction, so two processes never store one window twice | `storage-writing.md:167-179`; `storage.md` (*Two processes may open the database at once*) | confirmed |
| 12 | New templates and spikes depend on data before the window | `log-templates.md:82-102` | confirmed |
| 13 | `vandoxd incidents` runs in the service's container (`docker exec`), limit 512 MiB | `README.md:451`; `deploy/backend/docker-compose.yml:60` | confirmed |
| 14 | One build peaks at about 240 MiB with a 100 MiB-JSON snapshot; this version stores snapshots of at most 16 MiB JSON | `incidents.md:110-115` | confirmed |
| 15 | Two builds (service and sub-command) plus ingest's 128 MiB budget and the idle service stay below 512 MiB on data of this version | to verify: Security measures on the plan confirmation round, the Dev re-checks in step 6 — *Approach*, *Memory* | unverified |
| 16 | A `meta` key/value table exists, so the cursor needs no migration | `SchemaMigrator.cs:51`; `RetentionQueries.ReadMeta`/`WriteMeta` (`:34-39`) | confirmed |
| 17 | Holds of kernel kills are stored by the retention job every 5 minutes | `RetentionService._tick`; `retention.md:53-57` | confirmed |
| 18 | The forensics report feeds the detector log lines only, so the detector change does not reach it | `ForensicsReporter.cs:212-239` (query of `log_line`) | confirmed |
| 19 | The overview already shows an open incident (window ends after now) | `web-ui-overview.md:75-77` | confirmed |
| 20 | #23 and #41 are closed | `gh api …/issues/23`, `/41`: `closed` | confirmed |
| 21 | An exception out of a hosted service stops the host (no `BackgroundServiceExceptionBehavior`: `StopHost`) | `ServeCommand.cs:277-278` | confirmed |
| 22 | A `kernel_event` boot without `booted_at` is captured at the agent's run start | `wire-format-records.md:212` | confirmed |
| 23 | The catalog's `oom_kill` matches a line by its program `kernel` only (no source list), its pattern needs `Killed process ` | `signatures.yaml:10-13`; `SignatureDetector.MatchLine` | confirmed |
| 24 | The agent test of a kill holds the IDs of the non-import lines of the last 2 minutes (record 0210's residual) | `RecentAgentLines.cs`; `IncidentReconstructor.cs:124-161`; `incidents.md:104-108` | confirmed |
| 25 | The builder fills the timeline in call order and counts entries past the budget in `timeline_omitted` | `IncidentBuilder.AddToTimeline` (`:329-350`) | confirmed |

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `LiveIncidentPassLiveKernelKillCreatesIncidentWithTimeline`, `LiveIncidentPassFutureKillCreatesIncident`; `LiveIncidentServiceRunsPassAtStartAndEveryThirtySeconds` | `tests/Vandox.Backend.Tests/LiveIncidentPassTests.cs`; `tests/Vandox.Backend.Tests/LiveIncidentServiceTests.cs` |
| AC2 | `LiveIncidentPassBackfilledSnapshotInWindowUpdatesIncident`, `LiveIncidentPassOverlappingKillJoinsIncidentKeepsNote`, `LiveIncidentPassBackfilledKillBridgingTwoIncidentsMergesThem`, `LiveIncidentPassGapCapturedAfterWindowUpdatesIncident`, `LiveIncidentPassRecordOutsideEveryWindowBuildsNothing` | `tests/Vandox.Backend.Tests/LiveIncidentPassTests.cs` |
| AC3 | `IncidentReconstructorBackfilledKillMarksAfterTheFact`, `IncidentReconstructorOneLiveCopyMarksLive`, `IncidentReconstructorLiveSeventeenthKillMarksLive`, `IncidentReconstructorImportedKillMarksAfterTheFact`, `IncidentReconstructorManyAgentLinesOfOneTimeJudgeKill`; `SignatureDetectorEventCarriesAgentAndLiveOfEveryJoinedRecord`; `IncidentJsonWithoutMarkReadsAfterTheFact`; `SqliteStoreIncidentSummaryCarriesMark` | `tests/Vandox.Backend.Tests/IncidentReconstructorTests.cs`; `tests/Vandox.Core.Tests/IncidentJsonTests.cs`; `tests/Vandox.Storage.Tests/SqliteStoreIncidentBrowserTests.cs` |
| AC4 | `IncidentRowViewShowsDetectedText` (`live`, `after the fact`); `IncidentDetailViewShowsDetectedText`; `IncidentsPageShowsDetectedColumn`; `IncidentPageShowsDetectedEntry` | `IncidentRowViewTests.cs`, `IncidentDetailViewTests.cs`, `IncidentsPageTests.cs`, `IncidentPageTests.cs` (all `tests/Vandox.Backend.Tests/`) |
| AC5 | `SignatureDetectorKernelKillAndJournalReportAreOneEvent`, `SignatureDetectorKernelKillAfterFileLineIsOneEvent`, `SignatureDetectorKernelKillWithoutAnonRssJoinsLine`, `SignatureDetectorKernelKillOfOtherPidStaysApart`, `SignatureDetectorKernelKillAfterSixtySecondsStaysApart`, `SignatureDetectorManySpacedKernelKillsKeepKernelListBounded`; `IncidentReconstructorKernelKillAndCopiesInTwoBatchesCountOneKill` (journal and file copy) | `tests/Vandox.Core.Tests/SignatureDetectorTests.cs`; `IncidentReconstructorTests.cs` |
| AC6 | `SignatureDetectorKernelBootJoinsBootLine`, `SignatureDetectorKernelBootWithoutBootTimeIsNoBoot`; `IncidentBuilderGapAddsTimelineEntry`, `IncidentBuilderGapStartsAtWindowStart`, `IncidentBuilderGapsPastBudgetKeepEventsAndCountOmitted`; `IncidentReconstructorKernelBootSetsSnapshotPeriod`, `IncidentReconstructorGapCapturedAfterWindowIsInTimeline`, `IncidentReconstructorGapOutsideWindowIsNotInTimeline`, `IncidentReconstructorGapCapturedPastSevenDaysIsNotInTimeline` | `SignatureDetectorTests.cs`; `tests/Vandox.Core.Tests/IncidentBuilderTests.cs`; `IncidentReconstructorTests.cs` |
| AC7 | `LiveIncidentPassIncidentEqualsFullRun` (a pass, then `RunAsync`: every incident `unchanged`), `LiveIncidentPassOldWindowFollowsRerunRule`, `LiveIncidentPassAfterFullRunStoresNoDuplicate` | `LiveIncidentPassTests.cs` |
| AC8 | `LiveIncidentPassRefusedIncidentLogsOncePerPass`, `LiveIncidentPassOverlappingGroupRangesBuildOnce`, `LiveIncidentPassSecondGroupBusyKeepsCursor` (interleaving touch IDs; the next pass rebuilds the second group), `LiveIncidentPassRestartBuildsKillStoredBeforeStop`, `LiveIncidentPassCatchesRecordAfterRetentionRemoval`; `LiveIncidentServiceBusyStoreLogsWarningAndContinues`, `LiveIncidentServiceFailureLogsErrorAndContinues`, `LiveIncidentServiceUnexpectedExceptionLogsTypeAndContinues` | `LiveIncidentPassTests.cs`; `LiveIncidentServiceTests.cs` |
| AC9 | `LiveIncidentPassImportedRecordsTriggerNothing`, `LiveIncidentPassImportOnlyMovesCursorToHighestId` (two passes; the second reads nothing), `LiveIncidentPassFirstPassStartsAtHighestId`, `LiveIncidentPassReadsAtMostTenThousandRecords`, `LiveIncidentPassFloodBuildsOneIncidentAtATime`, `LiveIncidentPassFloodRetainsBoundedMemory`, `LiveIncidentPassLongGapRebuildsOnlyWithinBand` (30 days), `LiveIncidentPassExtremeGapSpansComplete` (0001–9999 and the storable range: completes, cursor moves, only in-band incidents rebuilt), `LiveIncidentPassLineAtStorableMaxCompletes`; `LiveIncidentServiceRunsNextPassAtOnceAfterMore`; `SqliteStoreLiveIncidentTouchesAreAgentRecordsAboveCursor`, `SqliteStoreLiveIncidentTouchesStopAtHighestId`, `SqliteStoreLiveIncidentGapTouchIsClippedToBand`, `SqliteStoreLiveIncidentMayBeKillCoversCatalogKillForms` (the three forms of `signatures.yaml:13`, with and without `[ n.n] `, each matched by the built-in `oom_kill`; its programs exactly `kernel`, no sources) | `LiveIncidentPassTests.cs`; `LiveIncidentServiceTests.cs`; `tests/Vandox.Storage.Tests/SqliteStoreLiveIncidentTests.cs` |

The pass tests run against a real `SqliteStore` in `TempDirectory`, records written with `WriteBatchAsync` (agent batches with a
`live` record and a late one) and the import path; `ListLogger` and `FakeTimeProvider` as today. `LiveIncidentPassFloodBuildsOneIncidentAtATime`
wraps the store in a recording `IIncidentStore` that fails when a save starts while another runs; `LiveIncidentPassSecondGroupBusyKeepsCursor`
wraps it in one that fails the second save with `SQLITE_BUSY`. The service tests drive a real pass over a `ScriptedLiveIncidentStore`
(full touch pages, a thrown exception).

## Approach

**1. Kernel events in the detector** (`SignatureDetector.Add`; the overload with `live`). A record whose data is a `KernelEvent` of type
`oom_kill` is keyed as the catalog's `oom_kill` with `victim_pid`, `victim_command` (absent when `(unnamed)`), `anon_rss_bytes` (absent
when missing or above `long.MaxValue`) and `oom_score_adj`; type `boot` with `booted_at` set as the catalog's `boot` with no field (without
it: skipped, its capture time is the agent's start, fact 22); host empty; skipped when the catalog has no such signature. Capture order
holds across both kinds. Joining: a line keeps the exact-key lookup; failing it, and for every kernel event, the event joins the oldest
open event of the same signature within the 60 seconds whose every field present on both sides is equal, with a compatible host. The
open events a kernel event opened are kept in a list per signature beside `_byKey`; `CloseOldest` removes an event from it as from
`_byKey`. Every open event carries two flags, OR-ed in `Join`: a joined record's origin is not `import` (today's agent test) and a joined
record was stored live; `DetectedEvent.HasAgentRecord` and `HasLiveRecord` carry them. The three-parameter `Add` passes `live` false.

**2. The reconstruction** (`IncidentReconstructor`). The kill scan and the window's event pass read `log_line` and `kernel_event` of the
range in one capture order through `RecordPager.PageMergedAsync` (one page of 1,000 per kind, the lower capture time, then ID, first),
calling `Add` with `StoredRecord.Live`. A kill is agent and live by its event's flags, so all counted kills count and no ID set is held:
`RecentAgentLines` and its 2-minute set are deleted (record 0210's residual goes, fact 24); the open cluster's `hasLiveKill` is tracked
beside `openHasAgentKill`, and `ProcessAsync` sets `incident.DetectedLive` after `Build()`. After the line pass `ReadWindowAsync` reads the
`gap` records captured in `[start − 1 h, end + 7 d)` (each bound through `StorableTime.Add`, pages of 1,000) and calls `builder.AddGap`
for each whose `[from, to)` overlaps the window. `IncidentBuilder.AddGap` adds a timeline entry `At` = the later of `from` and the window
start, `Type` `gap`, texts `cause`, `collector` (when not empty), `from` and `to` (round-trip format), numbers `first_seq` and `last_seq`
(when above 0), its record ID, one line, under the same 1,000-entry and 4 MiB budget; gaps come after the events, so a full budget drops
gaps, counted in `timeline_omitted` (fact 25). `RunAsync` keeps its behavior over the whole storable range; `RebuildAsync` runs the same
core over `[range.Start, range.End)` and builds a cluster only when its window overlaps a touch of `range.Touches`; its `Kept` stays 0.

**3. The pass** (`LiveIncidentPass.RunAsync`), one at a time. Every instant it computes goes through `StorableTime.Add` (clamped to the
storable range, the shared helper `SeriesTime.Add` now calls):

1. `LiveIncidentProgressAsync` gives `AfterId` and `HighestId`. Without a cursor (first start of this version, also a new database) it
   saves `HighestId`, logs `live incidents start`, and ends (S10).
2. Reads `IncidentTouchesAsync` with `AboveId` the cursor and `AtMostId` `HighestId`, in pages of 1,000 by ID, at most 10 pages
   (`MaxRecordsPerPass` 10,000; `More` when the tenth page was full). A touch is a record of origin `agent`; the store computes its span:
   `[captured_at, captured_at + 1 tick)`, for a `gap` its `[from, to)` intersected with the band `[captured_at − 7 d, captured_at + 1 h +
   1 tick)` — exactly the windows whose gap read (*Approach* 2) includes it; an unparsable span or an empty intersection: the capture
   time. `MayBeKill` is a `kernel_event` of type `oom_kill` or a `log_line` of program `kernel` whose message contains `Killed process `
   (a superset of the catalog's condition, fact 23).
3. Sorts the touches by start and merges them into groups while the next starts before the group's end plus `before + after`.
4. A group without a `MayBeKill` touch whose span no stored window overlaps (`IncidentWindowsAsync`, limit 1) is skipped: most passes
   read nothing more. Otherwise its range starts at `start − before − after` and ends at `end + before + after`, each moved to the start
   (end) of the stored incident whose window contains it. Then no kill before the range chains with one inside: an older kill belongs to
   a stored incident, which would contain the range's start (and the same at the end); kills of imports not yet rebuilt are the
   sub-command's. Ranges that overlap are merged (their touches joined), so no cluster is built twice in a pass.
5. `RebuildAsync` per range with a reconstructor created for the pass (`LogPeriodStart` = now − `retention.logs`, `Holds` the store).
6. Once every range is built: `SaveLiveIncidentProgressAsync`, with the ID of the last touch read when `More`, else `HighestId`, so
   rows of other origins never stay above the cursor. An exception ends the pass before it, and the next pass repeats every record of
   this one; saves are idempotent (an unchanged incident stays untouched).

**4. The service** (`LiveIncidentService : BackgroundService`): a pass at start, then the next at once when the pass returned `More`,
else at the next tick of a `PeriodicTimer` every 30 seconds on the injected `TimeProvider` (never overlapping). It logs (event IDs
83–86) `live incidents pass {Records} {Created} {Updated} {Unchanged} {Skipped}` (information) after a pass that rebuilt a range,
`live incidents pass busy` (warning) for `SQLITE_BUSY` (as `RetentionService.IsBusy`), `live incidents pass failed {Error}` (error) for
any other exception — the store's message for a `StoreException`, the exception's type name only otherwise, no external text — and
`live incidents start {AfterId}` (information) at the first pass; each at most once per pass, and goes on. Only an
`OperationCanceledException` with the stop token cancelled ends it, so no failure reaches the host (fact 21). Residual: a record that
makes every pass fail keeps live detection stopped, with an error line every 30 seconds, until retention removes it; ingest, the web UI
and `vandoxd incidents` go on. A refused incident logs the existing `incident skipped` once per pass that builds it. Wired in
`ServeCommand` beside `RetentionService`, with `incidents.window_before`/`window_after` and the policy's log period.

**Memory.** One range and one build at a time within the builder's caps; at most 10,000 small touch rows; one page per kind in the
merged pager; two flags per open event (at most `MaxOpenEvents`). A gap touch spans at most 7 days and 1 hour, so a range's kill scan
is bounded too (its time grows with the lines in it). Fact 15: Security measures on the confirmation round (one 16 MiB-JSON process
snapshot at six bytes per character and 1,000 log lines of 16 KiB in one window; `/usr/bin/time -v` peak of `vandoxd incidents`, the idle
service; two builds + 128 MiB + idle); the Dev repeats it in step 6 in a scratch worktree on the built code, figures into *Limits and
errors* of `incidents.md`. Fails closed: a sum at or over 512 MiB stops step 6 for a Lead decision.

**Output layout.** List: a column `Detected` after `Backup`, before `Note`, cell `live` or `after the fact`. Page header: `<dt>Detected</dt>`
with `<dd>live</dd>` or `<dd>after the fact</dd>` after `Kills`. Both texts come from `IncidentsView.DetectedText`. A `gap` timeline row
shows like any other type (no class).

Early draft PR: no

## Options considered

Records [0229](../../docs/decisions/0229-the-service-builds-incidents-from-the-agent-records-of-each-pass-and-marks-them-live-or-after-the-fact.md)
(when and how the service builds, the cursor, failures; the mark) and
[0230](../../docs/decisions/0230-the-reconstruction-reads-the-agents-kernel-events-as-kills-and-boots-and-its-gap-records-into-the-timeline.md)
(kernel events, the agent and live flags, gaps) list them with why each lost. Also weighed here: a pass every 10 seconds (rejected:
three times the rebuilds of an open window for no gain under N1); touch groups capped by number (rejected: the record cap bounds both);
`BackgroundServiceExceptionBehavior.Ignore` (rejected: it ends the failed loop for good, for retention too).

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| Vandox.Core | `Incidents/Incident.cs` | `DetectedLive` |
| Vandox.Core | `Incidents/IncidentBuilder.cs`, `Incidents/IncidentSignatures.cs` | `AddGap`; constant `Gap` |
| Vandox.Core | `Signatures/SignatureDetector.cs`, `Signatures/OpenEvent.cs`, `Signatures/DetectedEvent.cs` | kernel events, lenient join, the two flags (*Approach* 1) |
| Vandox.Core | `Model/StorableTime.cs`; Vandox.Storage `SeriesTime.cs` | `Add`; `SeriesTime.Add` calls it |
| Vandox.Storage | `ILiveIncidentStore.cs`, `LiveIncidentProgress.cs`, `IncidentTouchQuery.cs`, `IncidentTouch.cs`, `IncidentWindow.cs`, `LiveIncidentQueries.cs` (SQL) | new |
| Vandox.Storage | `SqliteStore.cs` | implements `ILiveIncidentStore` (reader connection; the cursor write in one immediate transaction) |
| Vandox.Storage | `IncidentSummary.cs`, `IncidentSummaryData.cs`, `IncidentRepository.cs` | `DetectedLive` read with the summary |
| Vandox.Backend | `Incidents/IncidentReconstructor.cs`, `Incidents/RecordPager.cs` | *Approach* 2 |
| Vandox.Backend | `Incidents/RecentAgentLines.cs` | deleted |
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
- `public void Add(long recordId, DataRecord record, bool live, ICollection<DetectedEvent> closed)` on SignatureDetector, beside the
  unchanged three-parameter `Add`
- `DetectedEvent.HasAgentRecord` and `DetectedEvent.HasLiveRecord` (bool)
- `internal OpenEvent(SignatureKey key, string host, DateTimeOffset capturedAt, long recordId, bool agentRecord, bool live)` and
  `internal void Join(string host, long recordId, bool agentRecord, bool live)` on OpenEvent (replacing today's constructor and `Join`)
- `public static DateTimeOffset Add(DateTimeOffset instant, TimeSpan span)` on StorableTime (clamped to the storable range)

Vandox.Storage:
- `ILiveIncidentStore` — public interface with
  `Task<LiveIncidentProgress> LiveIncidentProgressAsync(CancellationToken cancellationToken)`,
  `Task<IReadOnlyList<IncidentTouch>> IncidentTouchesAsync(IncidentTouchQuery query, CancellationToken cancellationToken)`,
  `Task SaveLiveIncidentProgressAsync(long afterId, CancellationToken cancellationToken)` and
  `Task<IReadOnlyList<IncidentWindow>> IncidentWindowsAsync(IncidentQuery query, CancellationToken cancellationToken)`; SqliteStore
  implements it
- `LiveIncidentProgress` with `LiveIncidentProgress.AfterId` (long?, init) and `LiveIncidentProgress.HighestId` (long, init)
- `IncidentTouchQuery` with `IncidentTouchQuery.AboveId`, `IncidentTouchQuery.AtMostId` (long, init) and `IncidentTouchQuery.Limit`
  (int, init; 1 to 1,000)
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

Existing test code: `tests/Vandox.Backend.Tests/RecentAgentLinesTests.cs` is deleted with its type (Tester); its agent-versus-import
cases are covered by the existing `IncidentReconstructorTests` of imported and agent kills and the new flag tests. `ScriptedLiveIncidentStore`
(new, Backend tests) falls under the `Scripted*` entry of *Test doubles*. Existing `detector.Add(` call sites keep the
three-parameter overload. `IncidentReconstructorTests` keep their inputs: log lines only, no `kernel_event` or `gap`, so their incidents gain only
`detected_live` false; an assertion on stored JSON or `unchanged` counts across an upgrade is adapted by the Tester. The eight
`new IncidentReconstructor(` call sites are unchanged.

Files of the change no unit test can cover: none.

## Areas

- `docs/areas/incidents.md` (2,428 words, +500): *When incidents are built* — the service's pass (cursor and its start, touches, groups
  and ranges, the 30-second tick, the caps, failures and log lines in short, catch-up); *Kills and windows* — `kernel_event` kills and the
  joining rule; *Content* — kernel boots, the `gap` entry and its 7-day bound, the mark; *Re-running* — the range rebuild and the
  templates as of the last build; *Limits and errors* — the service's memory with the measured figures and the earlier-build residual (the 2-minute
  ID set and its record 0210 / #457 sentence go: two flags per open event), the gap band's read cost, the residual of a record that
  makes every pass fail, the skipped old backfilled kill; the "not read yet (issue #53)" sentences and the *Not here* line go.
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

- [x] Limits: a `gap` span is not bounded at write time (fact 10), so its touch is clipped to the 7-day band of its capture time and
  every instant of the pass and of `ReadWindowAsync` is clamped to the storable range (`StorableTime.Add`); a gap's entry starts no
  earlier than the window; an unparsable span falls back to the capture time; `anon_rss_bytes` above `long.MaxValue` is absent; texts
  keep the detector's 1,024-byte cut after decoding. Per pass at most 10,000 touches; per window the existing caps; no record-ID set.
- [x] Exceptions: none reaches a user or the host (*Approach* 4). Log lines carry counts, the store's own message or an exception's
  type name only (`live incidents pass failed`); the timeline's `gap` texts are external text shown through the existing escaping.

## Decision records

- `docs/decisions/0229-the-service-builds-incidents-from-the-agent-records-of-each-pass-and-marks-them-live-or-after-the-fact.md` (Proposed)
- `docs/decisions/0230-the-reconstruction-reads-the-agents-kernel-events-as-kills-and-boots-and-its-gap-records-into-the-timeline.md` (Proposed)

## Out of scope / follow-ups

As the spec's *Out of scope*; the forensics report keeps reading kills from log lines (0230).

## Challenge

Plan challenge by the Devil's Advocate, answered by the Lead.

- M1 (cursor saved after every group loses touches): accepted. *Approach* 3 step 6 saves once, after every range is built; a failure
  repeats the whole pass (idempotent). `LiveIncidentPassStoreFailureKeepsCursor` became `LiveIncidentPassSecondGroupBusyKeepsCursor`
  with interleaving touch IDs, the next pass rebuilding the second group.
- M2 (the cursor stalls under non-agent rows): accepted. The pass reads touches in `(cursor, HighestId]` (`IncidentTouchQuery.AtMostId`)
  and saves `HighestId` unless `More`, so each row is scanned once over the primary key (fact 5); test
  `LiveIncidentPassImportOnlyMovesCursorToHighestId`, store test `SqliteStoreLiveIncidentTouchesStopAtHighestId`.
- M3 (unbounded gap span): accepted, together with Security B1. A gap's touch is its span intersected with `[captured_at − 7 d,
  captured_at + 1 h + 1 tick)`, the exact band of the timeline's gap read, so it touches precisely the windows it can enter (E10 holds);
  tests `LiveIncidentPassLongGapRebuildsOnlyWithinBand`, `SqliteStoreLiveIncidentGapTouchIsClippedToBand`. Spec N3, E10, AC6 now state
  the band.
- Minor 1 (`More` waits 30 s): accepted. *Approach* 4: the next pass starts at once, never overlapping;
  `LiveIncidentServiceRunsNextPassAtOnceAfterMore`.
- Minor 2 (overlapping ranges build a cluster twice): accepted. Step 4 merges overlapping ranges; `LiveIncidentPassOverlappingGroupRangesBuildOnce`
  asserts one build and one `incident skipped` for a refused one.
- Minor 3 (`MayBeKill` drift): accepted. `SqliteStoreLiveIncidentMayBeKillCoversCatalogKillForms` runs the three message forms with and
  without the `[ n.n] ` prefix through the built-in catalog and the touch read, and pins the catalog's program list (fact 23).
- Minor 4 (boot without `booted_at`): accepted. *Approach* 1 skips it (fact 22); `SignatureDetectorKernelBootWithoutBootTimeIsNoBoot`.
- Minor 5 (gap entries crowd the timeline): accepted as a test. Gaps are added after the events (fact 25), so they never displace one;
  `IncidentBuilderGapsPastBudgetKeepEventsAndCountOmitted`.

## Security review

Security plan review (CHANGES_REQUIRED), answered by the Lead.

- B1 (unbounded gap span, instants past the storable range): accepted. The gap touch is clipped to the band (Challenge M3); every
  instant of the pass and of `ReadWindowAsync` goes through the new `StorableTime.Add`, which `SeriesTime.Add` now calls (one helper);
  `AddGap` starts an entry no earlier than the window start and carries `from` as a text. Tests `LiveIncidentPassExtremeGapSpansComplete`
  (0001–9999 and Min–Max) and `LiveIncidentPassLineAtStorableMaxCompletes`.
- B2 (an unexpected exception stops the host, crash loop): accepted. The service catches every exception but an
  `OperationCanceledException` on stop; `live incidents pass failed` carries the store's message for a `StoreException` and only the
  type name otherwise; residual stated in *Approach* 4 (a record that fails every pass stops live detection, an error line each
  30 seconds, until retention removes it). Test `LiveIncidentServiceUnexpectedExceptionLogsTypeAndContinues`. Option taken over
  `BackgroundServiceExceptionBehavior.Ignore` (*Options considered*).
- B3 (two record-ID sets in the service): accepted. `RecentAgentLines` is deleted, not renamed; each open event ORs two flags in `Join`
  (`DetectedEvent.HasAgentRecord`, `HasLiveRecord`), state bounded by `MaxOpenEvents`; `incidents.md` *Limits and errors* and record 0229
  say the 0210 residual is gone. Test `IncidentReconstructorManyAgentLinesOfOneTimeJudgeKill`.
- B4 (fact 15 unmeasured): accepted. Fact 15 names Security's measurement on the confirmation round; the Dev's step-6 re-check with the
  fail-closed stop at 512 MiB stays.
- Non-blocking (a): accepted. `CloseOldest` removes from the kernel-opened list (*Approach* 1); `SignatureDetectorManySpacedKernelKillsKeepKernelListBounded`.
- Non-blocking (b): accepted, as M1.
- Non-blocking (c): accepted. *Security areas touched* carries the line verbatim.

## Security notes

I'm approving the revised plan at commit `7ccc41950d5c81f28075436846914123327b2f2a`. All four blocking findings and all three non-blocking ones are resolved in `plan.md`, `spec.md` and records 0229/0230. The memory bound (fact 15) holds when measured the way a container counts memory. Three small non-blocking findings remain.

### Round 1 findings
- **B1 (gap span and out-of-range times): resolved.**
  - A gap now touches a window only within the band `[captured_at − 7 d, captured_at + 1 h + 1 tick)`, which matches the 1 hour / 7 days the window read uses (*Approach* 2, step 2; spec N3, E10, AC6).
  - Every time the pass and `ReadWindowAsync` compute goes through `StorableTime.Add`, and `AddGap` never starts an entry before the window start.
  - Tested by `LiveIncidentPassExtremeGapSpansComplete` (0001–9999 and Min–Max), `LiveIncidentPassLineAtStorableMaxCompletes` and `LiveIncidentPassLongGapRebuildsOnlyWithinBand`.
- **B2 (an exception stops the host): resolved.**
  - The service catches everything except a cancellation on stop, so no failure reaches the host (fact 21).
  - The error line carries the store's message for a `StoreException` and only the exception's type otherwise.
  - The accepted risk is stated: a record that fails every pass keeps live detection stopped, with an error line every 30 s, until retention removes it; ingest, the web UI and `vandoxd incidents` keep working.
  - Tested by `LiveIncidentServiceUnexpectedExceptionLogsTypeAndContinues`.
- **B3 (record-ID sets in the service): resolved.**
  - `RecentAgentLines` is deleted. Each open event now carries two flags, "has an agent record" and "has a live record", set as records join it.
  - What it holds is capped by `MaxOpenEvents`, and record 0229 now says the memory residual of 0210 is gone.
  - Tested by `IncidentReconstructorManyAgentLinesOfOneTimeJudgeKill` and `SignatureDetectorEventCarriesAgentAndLiveOfEveryJoinedRecord`.
- **B4 (fact 15 not measured): resolved by the measurement below.**
- **Non-blocking (a):** `CloseOldest` now removes events from the kernel list too, tested by `SignatureDetectorManySpacedKernelKillsKeepKernelListBounded`.
- **Non-blocking (b):** the cursor is saved once, after every range is built: at the last touch read when `More` is set, else at `HighestId`. Tested by `LiveIncidentPassSecondGroupBusyKeepsCursor`.
- **Non-blocking (c):** the *Security areas touched* line now includes area 3 verbatim.

### Fact 15 measurement
The test data was a database written by this version's `SqliteStore.WriteBatchAsync`:
- one agent process snapshot of 4,096 processes, each `cmdline` 664 × `<`, which the default encoder writes as `<` (six bytes per character): **16,770,950 bytes of JSON**, under the 16,777,216-byte cap;
- 1,000 agent log lines with 16 KiB messages and one kernel OOM-kill line, all in one window.

The generator is `/tmp/claude-0/-home-user-Vandox/8ce11560-b6fe-5e96-92d3-674b04c20283/scratchpad/gen/Program.cs`. The binary was `dotnet publish src/Vandox.Backend/Vandox.Backend.csproj -c Release` at the current HEAD, published to the scratchpad. I installed GNU `time` (Debian package `time` 1.9) because `/usr/bin/time` was missing.

1. **`vandoxd incidents` alone:** `/usr/bin/time -v .../vandoxd incidents --config .../vandoxd.yaml` printed `#1 created 2026-11-29T12:00:00Z kills=1 victim="c4000"`.
   - Peak memory (max RSS) over four runs: 161,028 / 159,168 / 157,340 / 156,700 kB.
   - On an empty database: 79,812 / 78,608 kB. With the snapshot shrunk to 477,062 bytes of JSON: 132,612 kB.
   - Forcing workstation GC (`DOTNET_gcServer=0`): 188,128 / 189,004 kB.
2. **Idle service, no memory limit:** `vandoxd --config …` with the two secrets set, `GET /login` returned 200, and after 30 s it held `VmRSS 142564 kB`.
3. **The container case:** a 512 MiB memory cgroup (`/sys/fs/cgroup/memory/vmeasure`, `memory.limit_in_bytes 536870912`) held the service plus two concurrent `vandoxd incidents` runs on two copies of the database.
   - Idle service: `VmRSS 109708 kB`, cgroup usage 63,016,960 bytes (of which 42 MB page cache).
   - During the two builds: cgroup `memory.max_usage_in_bytes` **392,450,048 (374 MiB, page cache included)**. The highest sampled program memory (`total_rss`, excluding page cache) was **253,579,264 (242 MiB)**. `failcnt 0`. The two builds peaked at 162,656 and 169,112 kB.
   - **374 + 128 MiB for ingest = 502 MiB, and 242 + 128 = 370 MiB, both under 512 MiB.** The cgroup was removed afterwards.

This setup overstates the service's build: it runs as a second process with its own runtime (about 78 MiB), not inside the service.

What reading has to cover until the code exists: the merged pager in the new design also holds one page of up to 1,000 `kernel_event` records. Each message is capped at 16 KiB, so the page is about 40 MiB at most, the same as today's log-line page. That fits inside the 142 MiB of program memory left under 512 MiB.

### Non-blocking
- **[NON-BLOCKING] The step-6 formula would stop the work for nothing.** *Approach*, *Memory* and fact 15 say "`/usr/bin/time -v` peak of `vandoxd incidents`, the idle service; two builds + 128 MiB + idle". Adding per-process peaks counts the shared runtime pages once per process and counts the service's build as a whole second process: 2 × 161,028 + 142,564 + 131,072 = 595,692 kB = 582 MiB. That is over 512 MiB, so the Dev's fail-closed stop would trip on data the container holds. Smallest fix, replacing the parenthesis in *Memory* verbatim: `(one 16 MiB-JSON process snapshot at six bytes per character and 1,000 log lines of 16 KiB in one window; the idle service and two concurrent vandoxd incidents runs in one 512 MiB memory cgroup; its peak usage plus 128 MiB, Security's round: 374 MiB with page cache, 242 MiB without)`. Recommendation: fix now
- **[NON-BLOCKING] The store's band computation is not named as clamped.** *Approach* 3 sends "every instant it computes" through `StorableTime.Add`, but step 2 has "the store" compute the band `[captured_at − 7 d, captured_at + 1 h + 1 tick)`, and only the pass and `ReadWindowAsync` are named. For a gap captured near `StorableTime.Min` or `Max`, those bounds leave the storable range. Smallest fix, added to step 2 verbatim: `; the band's bounds go through StorableTime.Add as well`. Extend `SqliteStoreLiveIncidentGapTouchIsClippedToBand` with gaps captured at `StorableTime.Min` and `StorableTime.Max`. Recommendation: fix now
- **[NON-BLOCKING] Existing defect, not this change: the backend ships with server GC.** `src/Vandox.Backend/Vandox.Backend.csproj:13` sets `<ServerGarbageCollector>false</ServerGarbageCollector>`, but the SDK property is `ServerGarbageCollection`: the SDK targets include `RuntimeHostConfigurationOption Include="System.GC.Server" Condition="'$(ServerGarbageCollection)' != ''"`. As a result the published `vandoxd.runtimeconfig.json` has `"System.GC.Server": true`, contrary to the comment at `deploy/backend/docker-compose.yml:59` ("workstation GC, no server GC"). My measurement used the GC the image actually ships with. Smallest fix: rename the property to `ServerGarbageCollection` and re-measure the idle service. Recommendation: issue

I edited no repository files, and the working tree is clean. The publish build output went to the already-ignored `src/*/bin` and `obj` folders, and the measurement files are in `/tmp/claude-0/-home-user-Vandox/8ce11560-b6fe-5e96-92d3-674b04c20283/scratchpad/`.
