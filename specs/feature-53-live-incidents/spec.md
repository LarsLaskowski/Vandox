# Spec: Live incidents

Source: Issue #53
Status: Approved by Lead

## Problem

Incidents exist only after someone runs `vandoxd incidents` ([Incidents](../../docs/areas/incidents.md), *When incidents are
built*). The running service builds none from the agent's live data or its later backlog, so an OOM kill shows on the overview only
after a manual run, if ever. Nothing tells whether an incident was seen as it happened or rebuilt from late data, which the alert rules
to come (#56) need. The reconstruction also ignores the agent's `kernel_event` and `gap` records (record 0096, *Consequences*).

## Scenarios

- S1: Given the service runs, when a batch holding a live agent `kernel_event` of type `oom_kill` is stored, then within 1 minute the
  store holds a new incident with that kill, the timeline of its window stored so far and the hypothesis, without `vandoxd incidents`;
  the overview lists it as open, and the list and the incident page show it.
- S2: Given that incident, while records of its window keep arriving (events, snapshots, metrics, a further overlapping kill), then
  within 1 minute of each batch the same incident (number and note kept) holds them, with a newer *last changed* time.
- S3: Given a live incident, when records of its window arrive later as backfill (the agent sends current data first and its backlog
  behind it, so the lookback's snapshots can come after the kill), then the incident is extended with them in the same way: timeline,
  hypothesis, metric extremes and connection peak are rebuilt from everything now stored in its window, the templates as the
  statistics stand at that build.
- S4: Given the backend host was off from 22:00 to 09:00 and the server had an OOM kill at 03:00, when the agent's backlog with the kill
  arrives after 09:00 (stored backfilled), then an incident is created for it and is marked **detected after the fact**.
- S5: Given a live incident, when a backfilled kill arrives whose window overlaps it, then the kill joins that incident (one incident, as
  the overlap rule of [Incidents](../../docs/areas/incidents.md) says), and the incident stays marked **live**.
- S6: Given a kill the agent reports several times, as its `kernel_event` and as `log_line` copies (the kernel report of its journal
  line, the lines of a shipped `syslog` or `kern.log` file), when they are stored (in one batch or in several), then the incident counts
  it as one kill.
- S7: An agent `kernel_event` boot in the lookback counts like a boot line (snapshot period, last boot, timeline), and an agent `gap`
  record whose span overlaps the window is a timeline entry `gap` with its collector, cause and span (AC6 bounds both).
- S8: Given the same stored data, when `vandoxd incidents` runs, then it builds the same incidents as the service, the `kernel_event`
  kills, boots, gaps and the marks included, and its numbers and notes follow the existing re-run rules. The templates may differ when a
  line captured before a window was stored after the service's last build of it; the sub-command then brings them up to date.
- S9: Given an import, then nothing changes for it: a pass reacts to records of origin `agent` only, so imported kills still become
  incidents through `vandoxd incidents`, marked detected after the fact (imported data is stored with `live` 0). Imported records inside
  a window are read when an agent record makes the service rebuild that incident.
- S10: Given an upgrade on an existing database, when the service starts the first time with this version, then its first pass starts
  at the records stored after that start; incidents of earlier data still come from `vandoxd incidents`.

## Errors and edge cases

- E1: An incident the store refuses (more than 8 MiB of JSON) is skipped and logged as a warning with its first kill time and the store's
  text, as the sub-command does; ingest goes on. It is built again only by a pass that agent records touch, so the warning comes at most
  once per such pass.
- E2: The store fails or is busy (another process holds the lock): the service logs a warning and tries again at its next pass; no batch
  is refused or delayed, no stored record missed.
- E3: The service stops or crashes after a batch was committed and before its incident was built: after the next start the service
  builds it within 1 minute, from the records stored meanwhile. The progress of a pass is saved after its work, a pass repeated after a
  crash changes nothing twice, and a record stored after a pass, whatever its capture time, is caught by the next one, also after a
  retention removal (IDs are never reused).
- E4: A kill dated in the future is built; the overview says ` dated in the future`.
- E5: A backfilled kill whose window starts before the log period follows the re-run rule of
  [Incidents](../../docs/areas/incidents.md) (*Re-running*).
- E6: `vandoxd incidents` beside the service: both save through the store's overlap rules, so no incident is stored twice and no note
  lost; a busy store fails the sub-command as today.
- E7: A flood of kills: kills close together merge into one incident within its caps; kills spaced apart make one incident each. Passes
  never overlap, what one pass does not finish waits for the next, memory stays bounded (N3), and N1 may then be missed.
- E8: The copies of one kill (S6) arrive some live and some backfilled: one kill, which counts as live.
- E10: An agent `gap` record captured after a window but whose span overlaps it (the agent stopped inside the window and recorded it at
  its restart, within 7 days): it touches that incident, which is rebuilt with the `gap` entry.
- E9: An incident stored without a mark shows as after the fact until a rebuild sets it.

## Non-functional requirements

- N1: **Latency.** Under normal load (one agent at its default intervals, windows of the default length) an incident, or its update, is
  in the store within 1 minute after the commit of the batch that brings its data; on an open overview it then shows with the next
  30-second refresh. A flood (E7) may delay it; nothing is lost.
- N2: **Ingest first.** Detection runs off the request path: a batch never waits for an incident build and never fails because of
  detection; it waits for at most one incident save, which takes the writer lock for one transaction as a retention step does
  ([Ingest endpoint](../../docs/areas/ingest-endpoint.md)).
- N3: **Bounds in the service.** A pass reads the records stored since the previous pass and the windows they touch, never every stored
  line; it builds one incident at a time within the caps of [Incidents](../../docs/areas/incidents.md) (*Limits and errors*), so its
  memory does not grow with the stored data, the kills or the incidents, inside the service's 512 MiB container. A record **touches** an
  incident when its capture time lies in the window or, for a `gap` record captured from 1 hour before to 7 days after the window, its
  span overlaps it. The bound covers the service's build
  plus one `vandoxd incidents` build beside it on data of this version (snapshots of at most 16 MiB of JSON); for a larger snapshot of an
  earlier build the plan measures the combined peak and serializes or states the residual.
- N4: **Compatibility.** No new configuration option: the windows are `incidents.window_before` and `incidents.window_after`. Incidents,
  numbers and notes stored by earlier versions stay; the mark of an incident without one reads as after the fact (E9).
- N5: **Guarantee.** Backfilled data never raises an alert by itself (`.squad/project.md`, *Guarantees*): nothing alerts; the mark comes
  from the stored classification, never from when the service saw it.
- N6: **Logs and display.** The service logs created, updated and skipped incidents with numbers, counts and times only, never stored
  text; the mark is a fixed text (security area 12).

## Acceptance criteria

- AC1: With the service running, a stored live agent `kernel_event` OOM kill yields within 1 minute a stored incident holding the kill,
  a timeline with its `oom_kill` entry and the other events of its window, and its hypothesis, without `vandoxd incidents` (S1, E4, N1).
- AC2: Agent records stored after an incident that touch it (N3), live or backfilled — a further overlapping kill and a `gap` captured
  outside the window included — update that incident within 1 minute: same number, its note kept, its content rebuilt from all records
  now stored in its window, the templates as the statistics stand at that build (S2, S3, S5, E10, N1).
- AC3: An incident is marked **live** when at least one record of one of its counted kills (all of them, not only the 16 it keeps) was
  stored live, decided while the kills are clustered, else **detected after the fact**: a
  backfilled kill without an overlapping incident creates an incident marked after the fact, and an imported-only incident and one stored
  without a mark read as after the fact (S4, S5, S9, E8, E9, N4, N5).
- AC4: The incident list shows the mark of each incident as `live` or `after the fact`, and the incident page's header has the entry
  `Detected` with `live` or `after the fact` (S4, S5).
- AC5: A kill stored as its agent `kernel_event` and as `log_line` copies (the journal's kernel report and a line of a shipped file) within
  the 60 seconds of [Log signatures](../../docs/areas/log-signatures.md) (*Events and merging*), in one batch or in several, counts as one
  kill of one incident (S6, E8).
- AC6: An agent `kernel_event` boot with its boot time in the lookback counts as a boot like a boot line, and an agent `gap` record
  captured from 1 hour before to 7 days after the window whose span overlaps it is a timeline entry `gap` with its collector, cause and
  span (S7).
- AC7: `vandoxd incidents` on the same stored data builds the same incidents as the service, kills, boots, gaps and marks included, also
  under the re-run rule of an old window — the templates too when no line captured before a window was stored after the service's last
  build of it — and run beside the service stores no incident twice (S8, E5, E6).
- AC8: A refused incident is skipped and logged at most once per pass that touches it, a store failure is logged and retried at the next
  pass, and neither changes an ingest answer; after a restart the service builds the incidents of records stored before it stopped within
  1 minute, and a record stored after a pass is caught by the next one, also after a retention removal (E1, E2, E3, N2, N6).
- AC9: A pass reacts only to agent records stored since the previous pass, reads the windows of the incidents they touch, holds one
  incident build at a time within the sub-command's caps, never overlaps another pass, and the first pass after an upgrade starts at the
  service's start (S9, S10, E7, N3); a flood test asserts these, not N1's minute.

## Out of scope

- Live detection of imported data: an import still needs `vandoxd incidents`; the empty texts `No incidents are stored. Run vandoxd incidents after
  an import.` stay.
- Alerts and notifications on a live incident (the rule engine #56, Telegram): no message is sent.
- The backend's own sequence and time gaps in the incident, and the charts breaking at gaps: the gap views of #54.
- A mark per timeline entry or per kill; the mark on the overview.
- Forged kill lines: they make live incidents as they make incidents today (residual of
  [Incidents](../../docs/areas/incidents.md), *Limits and errors*).
- An option to switch live detection off.

## Open questions

- Which kills the service reads: Answered: (Lead) those of the sub-command plus the agent's `kernel_event` kills, one definition for
  both (S8); the forged-line residual is record 0096's.
- What "detected after the fact" means: Answered: (Lead) no counted kill stored live (AC3), from the stored classification, so a
  re-run reproduces it and backfill never removes the live mark.
- Whether #23 and #41 are in: Answered: (code) both closed.

## Area documents

- [Incidents](../../docs/areas/incidents.md): the service's passes (trigger, latency, start, catch-up, failures), `kernel_event`
  kills and their copies, the agent's boots and `gap` entries, the mark, the service's bounds; the "not read yet (issue #53)" sentences go.
- [Incidents view](../../docs/areas/web-ui-incidents-view.md): the mark in the list and on the page.
- [Detection, alerts and reports](../../docs/areas/detection-and-reports.md), *Live data and backfill*: the incident mark as a reader
  of the classification.
- [Backend host](../../docs/areas/backend-host.md): the service's log lines of the detection.
- [Storage writing](../../docs/areas/storage-writing.md), *Incidents*: the mark, if stored beside the document.

## Challenge

Spec challenge by the Devil's Advocate, answered by the Lead.

- MAJOR 1 (templates depend on data before the window, so AC7 cannot hold): accepted. The templates of an incident are as of its last
  build; a pass rebuilds only incidents that agent records touch, and a line captured before the window but stored later does not touch
  it. S3, S8, AC2 and AC7 say so; `vandoxd incidents` brings the templates up to date. A trigger on template statistics was rejected: any
  line of a source would touch every later window of the 168-hour baseline, unbounded under N3.
- MAJOR 2 (a `gap` record's span is not tied to its capture time): accepted. *Touches* (N3) covers a gap by its span; E10 added, AC2 and
  AC9 use it.
- Minor 3 (file-shipped copies of a kill): accepted. S6 and AC5 name every `log_line` copy under the 60-second rule of
  *Events and merging*; the test includes a file copy.
- Minor 4 (where the first pass starts after an upgrade; reused record IDs): accepted. S10: at the service's start, history left to the
  sub-command. E3 and AC8: progress saved with the pass's work, and a record stored after a pass is caught even with a reused ID (the
  plan chooses the cursor, as the retention scan does).
- Minor 5 (imported records): accepted. S9: a pass reacts to `agent` records only; imported records in a window are read when an agent
  record makes the service rebuild the incident.
- Minor 6 (N1 under a flood): accepted. N1 is a target under normal load; E7 and AC9: passes never overlap, the rest waits for the
  next pass, and the flood test asserts bounds, not the minute.
- Minor 7 (two builds beside each other in 512 MiB): accepted. N3 states the combined bound for data stored by this version and leaves
  the older-database case to a measurement in the plan, which either serializes the builds or states the residual.
- Minor 8 (the mark over all counted kills): accepted. AC3: every counted kill, decided while clustering.
- Minor 9 (repeated warnings of a refused incident): accepted. E1 and AC8: at most once per pass that touches it.

Plan challenge and Security plan review, as far as they change the spec (Lead):

- Gap spans (plan M3, Security B1): a gap touches a window only when captured from 1 hour before to 7 days after it, the timeline
  read's bound (record 0230); N3, E10 and AC6 say so.
- Boots without a boot time (plan minor 4): not counted (AC6).

## Amendments

| Criterion | Change | Reason | Step | Decided by |
| --- | --- | --- | --- | --- |
| N2 (cited by AC8) | "a batch's checks, commit and answer never wait for it" becomes "never waits for an incident build; it waits for at most one incident save" | Each incident save and the cursor save take the writer lock for one transaction, as the plan's *Architecture check* states; the old wording promised more than the store gives | 8 | Lead |
