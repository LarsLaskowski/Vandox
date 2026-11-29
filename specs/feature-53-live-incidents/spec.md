# Spec: Live incidents

Source: Issue #53
Status: Draft

## Problem

Incidents exist only after someone runs `vandoxd incidents`, which rebuilds them from every stored log line
([Incidents](../../docs/areas/incidents.md), *When incidents are built*). Since v0.2.0 the agent sends its data live, and after a
backend outage it sends the backlog later. Today the running service builds no incident from either: an OOM kill on the monitored
server shows on the overview only after a manual run, which may happen days later or never. Nothing tells a user whether an incident was
seen as it happened or only rebuilt from late data, and the alert rules to come (#56) need exactly that. The reconstruction also ignores
the agent's own `kernel_event` and `gap` records (record 0096, *Consequences*): a kill reaches it only as a log line, and boots and gaps
the agent recorded never reach it.

## Scenarios

- S1: Given the service runs and the agent sends live data, when a batch holding an OOM kill of the agent's kernel collector (a
  `kernel_event` of type `oom_kill`) is stored, then within 1 minute the store holds a new incident with that kill, the timeline of the
  events of its window stored so far and the hypothesis from its lookback, without anyone running `vandoxd incidents`. The overview lists
  it as open (`#<n>, open, first kill <time>, <victim>`), and the list and the incident page show it.
- S2: Given that incident, while records captured inside its window keep arriving (more events, snapshots, metrics, a further kill whose
  window overlaps), then within 1 minute of each batch the same incident (same number, note kept) holds them; the incident page shows the
  newer *last changed* time.
- S3: Given a live incident, when records of its window arrive later as backfill (the agent sends current data first and its backlog
  behind it, so the lookback's snapshots can come after the kill), then the incident is extended with them in the same way: timeline,
  hypothesis, metric extremes, connection peak and templates are rebuilt from everything now stored in its window.
- S4: Given the backend host was off from 22:00 to 09:00 and the server had an OOM kill at 03:00, when the agent's backlog with the kill
  arrives after 09:00 (stored backfilled), then an incident is created for it and is marked **detected after the fact**.
- S5: Given a live incident, when a backfilled kill arrives whose window overlaps it, then the kill joins that incident (one incident, as
  the overlap rule of [Incidents](../../docs/areas/incidents.md) says), and the incident stays marked **live**.
- S6: Given a kill the agent reports twice, as its `kernel_event` and as the kernel report of its journal line (`log_line`), when both
  are stored (in one batch or in two), then the incident counts it as one kill.
- S7: Given an agent `kernel_event` of type `boot` in an incident's lookback and an agent `gap` record whose span overlaps the window, then
  the boot counts as a boot (snapshot period, last boot, timeline entry `boot`) like a boot line, and the gap is a timeline entry of type
  `gap` with its collector, cause and span.
- S8: Given the same stored data, when `vandoxd incidents` runs, then it builds the same incidents as the service, the `kernel_event`
  kills, boots, gaps and the marks included, and its numbers and notes follow the existing re-run rules.
- S9: Given an import, then nothing changes for it: its incidents still come from `vandoxd incidents`, and they are marked detected
  after the fact (imported data is stored backfilled).

## Errors and edge cases

- E1: An incident the store refuses (more than 8 MiB of JSON) is skipped and logged as a warning with its first kill time and the store's
  text, as the sub-command does; ingest goes on.
- E2: The store fails or is busy while an incident is built or saved (another process holds the lock): the service logs a warning and
  tries again at its next pass; no batch is refused or delayed because of it, and no stored record is missed.
- E3: The service stops or crashes after a batch was committed and before its incident was built: after the next start the service
  builds it within 1 minute, from the records stored meanwhile.
- E4: A kill dated in the future (an agent clock ahead): the incident is built; the overview says ` dated in the future` as today.
- E5: A backfilled kill whose window starts before the log period (now minus `retention.logs`): it follows the re-run rule of
  [Incidents](../../docs/areas/incidents.md) (*Re-running*), in the service as in the sub-command.
- E6: `vandoxd incidents` runs while the service runs: both save through the store's overlap rules, so no incident is stored twice and
  no note is lost; a busy store fails the sub-command with its existing error and exit code.
- E7: A flood of kills: kills close together merge into one incident within its caps; kills spaced apart make one incident each, and the
  service's work per pass stays bounded (N3).
- E8: The two copies of one kill (S6) arrive one live and one backfilled: one kill, which counts as live.
- E9: An incident stored by an earlier version (no mark): shown as detected after the fact until a rebuild sets its mark.

## Non-functional requirements

- N1: **Latency.** An incident, or its update, is in the store within 1 minute after the commit of the batch that brings its data; on
  an open overview it then shows with the next 30-second refresh.
- N2: **Ingest first.** Detection runs off the request path: a batch's checks, commit and answer never wait for it and never fail
  because of it ([Ingest endpoint](../../docs/areas/ingest-endpoint.md)).
- N3: **Bounds in the service.** A pass reads the records stored since the previous pass and the windows they touch, never every stored
  line; it builds one incident at a time within the caps of [Incidents](../../docs/areas/incidents.md) (*Limits and errors*), so its
  memory does not grow with the stored data, the kills or the incidents, inside the service's 512 MiB container.
- N4: **Compatibility.** No new configuration option: the windows are `incidents.window_before` and `incidents.window_after`. Incidents,
  numbers and notes stored by earlier versions stay; the mark of an incident without one reads as after the fact (E9).
- N5: **Guarantee.** Backfilled data never raises an alert by itself (`.squad/project.md`, *Guarantees*): nothing alerts; the mark is
  derived from the classification stored with each record, never from when the service saw it.
- N6: **Logs and display.** The service logs created, updated, unchanged and skipped incidents with numbers, counts and times only,
  never stored text; the mark is a fixed text, and the external text of incidents keeps its rules (security area 12).

## Acceptance criteria

- AC1: With the service running, a stored live agent `kernel_event` OOM kill yields within 1 minute a stored incident holding the kill,
  a timeline with its `oom_kill` entry and the other events of its window, and its hypothesis, without `vandoxd incidents` (S1, E4, N1).
- AC2: Records captured inside a stored incident's window and stored after it, live or backfilled — a further overlapping kill included
  — update that incident within 1 minute: same number, its note kept, its content rebuilt from all records now stored in its window
  (S2, S3, S5, N1).
- AC3: An incident is marked **live** when at least one record of one of its kills was stored live, else **detected after the fact**: a
  backfilled kill without an overlapping incident creates an incident marked after the fact, and an imported-only incident and one stored
  without a mark read as after the fact (S4, S5, S9, E8, E9, N4, N5).
- AC4: The incident list shows the mark of each incident as `live` or `after the fact`, and the incident page's header says `Detected
  live` or `Detected after the fact` (S4, S5).
- AC5: A kill stored as its agent `kernel_event` and as the kernel report of its journal line, in one batch or in two, counts as one kill
  of one incident (S6, E8).
- AC6: An agent `kernel_event` boot in the lookback counts as a boot like a boot line, and an agent `gap` record whose span overlaps the
  window is a timeline entry `gap` with its collector, cause and span (S7).
- AC7: `vandoxd incidents` on the same stored data builds the same incidents as the service, kills, boots, gaps and marks included, also
  under the re-run rule of an old window, and run beside the service stores no incident twice (S8, E5, E6).
- AC8: A refused incident is skipped and logged, a store failure is logged and retried at the next pass, and neither changes an ingest
  answer; after a restart the service builds the incidents of records stored before it stopped within 1 minute (E1, E2, E3, N2, N6).
- AC9: A pass reads only the records stored since the previous pass and the windows of the incidents they touch, and holds one incident
  build at a time within the sub-command's caps (E7, N3).

## Out of scope

- Live detection of imported data: an import still needs `vandoxd incidents`; the empty texts `No incidents are stored. Run vandoxd incidents after
  an import.` stay.
- Alerts and notifications on a live incident (the rule engine #56, Telegram): no message is sent.
- The backend's own sequence and time gaps in the incident, and the charts breaking at gaps: the gap views of #54.
- A mark per timeline entry or per kill; the mark on the overview.
- Forged kill lines (any local process): they make live incidents as they make incidents today, the residual of
  [Incidents](../../docs/areas/incidents.md) (*Limits and errors*); a forged `kernel_event` needs the agent token.
- An option to switch live detection off.

## Open questions

- Which kills the service reads: Answered: (Lead) the same as the sub-command, the catalog's `oom_kill` log lines, plus the agent's
  `kernel_event` kills; one definition keeps service and re-run from building different incidents (S8), and the forged-line residual is
  the accepted one of record 0096.
- What "detected after the fact" means: Answered: (Lead) an incident none of whose kills was stored live (AC3), decided from the stored
  classification ([Detection, alerts and reports](../../docs/areas/detection-and-reports.md), *Live data and backfill*), so a re-run
  reproduces it and an extension by backfill never takes away the live mark.
- How soon is "continuously": Answered: (Lead) within 1 minute of the batch commit (N1), under the overview's 30-second refresh plus a
  margin for the builds.
- Whether dependencies #23 and #41 are in: Answered: (code) both closed; the reconstruction (`IncidentReconstructor`) and the
  write-time classification (`StoredRecord.Live`) exist, and the service builds no incident (`ServeCommand` hosts only the retention job).

## Area documents

- [Incidents](../../docs/areas/incidents.md): *When incidents are built* gains the service's continuous detection (pass, latency,
  catch-up after a restart, failures); *Kills and windows* the `kernel_event` kills and the one-kill rule for their journal copies;
  *Content* the agent's boots and `gap` timeline entries and the mark; *Limits and errors* the service's bounds; the "not read yet
  (issue #53)" sentences go.
- [Incidents view](../../docs/areas/web-ui-incidents-view.md): the mark in the list and on the page.
- [Detection, alerts and reports](../../docs/areas/detection-and-reports.md), *Live data and backfill*: the incident mark as a reader
  of the classification.
- [Backend host](../../docs/areas/backend-host.md): the service's log lines of the detection.
- [Storage writing](../../docs/areas/storage-writing.md), *Incidents*: the mark as part of a saved incident, if the plan stores it
  beside the document.
