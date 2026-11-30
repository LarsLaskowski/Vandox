# Incidents

## Scope

An **incident** is one outage reconstructed from the stored data: the OOM kills whose windows overlap, a timeline of the events of the
window, a structured hypothesis about the cause, metric extremes, the connection peak and the log templates of the window, and a mark
that says whether it was detected live or after the fact. It is stored
([Storage writing](storage-writing.md), *Incidents*) and kept without limit by default (`retention.incidents`, [Retention and rollups](retention.md)). The web UI shows a list and a page per incident, with charts
of the window, every time linked to the logs of that moment, and a note per incident ([Incidents view](web-ui-incidents-view.md)); the
[Forensics report](forensics-report.md) lists them.

## When incidents are built

- **The service** builds the incidents the agent's records touch: a hosted service (`LiveIncidentService`, beside the retention job,
  [Backend host](backend-host.md)) runs a **pass** at start and every **30 seconds**, at once again after a pass that stopped at its
  record cap, and never two at a time. It runs off the request path and takes the writer lock for one incident save at a time, as a
  retention step does, so an ingest batch waits for at most one save and never fails with it.
- **`vandoxd incidents`** ([Backend host](backend-host.md), *Command line and exit codes*) **rebuilds from everything stored**. It is
  still needed after each import (a pass reacts to records of origin `agent` only) and for data stored before the service's first start
  of this version.

Incidents of live and backfilled data alike are built the same way; nothing alerts ([Detection, alerts and reports](detection-and-reports.md),
*Live data and backfill*). A pass builds the incident the sub-command builds from the same data, numbers and notes by *Re-running*;
the templates are as of the last build of the incident ([Log templates](log-templates.md)), since a line stored later but captured
before the window touches nothing: the next build or `vandoxd incidents` brings them up to date.

**A pass** (`LiveIncidentPass`; every instant it computes is clamped to the storable range):

1. **Cursor.** The `meta` key `live_incident_after_id` holds the highest record ID a pass has dealt with. Without it (the first start of
   this version, a new database) the pass saves the highest stored ID, logs `live incidents start` and builds nothing: earlier records
   are the sub-command's. IDs are never reused and retention never removes the highest, so a record stored after a pass is caught by
   the next, whatever its capture time.
2. **Touches.** The records of origin `agent` above the cursor up to the highest ID at the pass's start, in pages of 1,000 by ID, **at
   most 10,000**. A record touches its capture time for one tick; a `gap` touches its own span `[from, to)` cut to the band from 7 days
   before to 1 hour after its capture time, the band of the timeline's gap read (*Content*), or its capture time when the span cannot be
   read or misses the band. A `kernel_event` `oom_kill` and a `log_line` of program `kernel` that contains `Killed process ` may be a kill.
3. **Groups.** Touches sorted by start form a group while the next starts before the group's end plus `before + after`. A group without a
   touch that may be a kill is **skipped when no stored incident's window overlaps its span**, so most passes read nothing more.
4. **Ranges.** A group's range is its span widened by `before + after` on both sides, each end moved to the start (end) of the stored
   incident whose window contains it, so that an older kill, which belongs to that incident, does not split the cluster. Overlapping
   ranges are merged: no cluster is built twice in a pass.
5. **Rebuild.** A reconstructor made for the pass (log period and holds as in *Re-running*) scans each range for kills and builds and
   saves, one at a time, the incidents whose windows overlap a touch of the range; an unchanged one stays untouched.
6. **Save.** The cursor is saved once, after every range: the ID of the last touch read when more wait, else the highest ID of the start,
   so rows of other origins never stay above it. An exception ends the pass before the save, and the next pass repeats its records;
   saves are idempotent.

**Failures.** A busy store is logged as a warning, any other failure as an error (the store's message, or only the exception's type
name, never stored text), once per pass, and the service goes on; only a stop ends it, so no failure reaches the host. A pass that
rebuilt a range logs its counts, a refused incident is logged once per pass that builds it ([Backend host](backend-host.md),
*Logging*). Residual: a record that makes every pass fail keeps live detection stopped, with an error line every 30 seconds, until
retention removes it; ingest, the web UI and `vandoxd incidents` go on.

## Kills and windows

- A **kill** is an event of the signature `oom_kill` (the copies of one kill line in `syslog`, `kern.log` and the journal within 60
  seconds are one kill, [Log signatures](log-signatures.md), *Events and merging*). The reconstruction reads the `log_line` records and
  the agent's `kernel_event` records of a range in one capture order (then record ID) through the detector, so a kill the agent reports
  as a `kernel_event` and as log lines is **one kill** (below). The window of a kill at `t` is `[t − before, t +
  after)`, both ends clipped to the storable range; `before` is `incidents.window_before` (default `1h`) and `after` is
  `incidents.window_after` (default `30m`), each 1 minute to 24 hours ([Configuration options](configuration-options.md)).
- Kills are taken in time order. A kill whose window starts **before the end of the open incident** joins it, and the incident then
  ends where that kill's window ends; otherwise the open incident is closed and the kill opens the next. Windows that only touch are
  two incidents.
- An incident keeps its **first 16 kills** (time, host, victim process ID and command, anonymous RSS, `oom_score_adj`, the first 16
  record IDs, the number of lines) and counts all of them.
- A kill captured at exactly the last storable instant is ignored: no window can end at its own kill.
- **Kernel events.** A `kernel_event` of type `oom_kill` is read as the catalog's `oom_kill` with the fields `victim_pid`,
  `victim_command` (absent when empty or `(unnamed)`), `anon_rss_bytes` (absent when missing or above 9,223,372,036,854,775,807) and
  `oom_score_adj`, and no host; a type `boot` with `booted_at` as the catalog's `boot` with no field (without `booted_at` it is
  skipped: its capture time is the agent's start). Texts are cut at 1,024 bytes as for lines. A line still joins an open event of
  the exact fields as before. Failing that, and for every kernel event, the record joins the **oldest open event of the same
  signature within 60 seconds of its first record whose every field present on both sides is equal**, with a compatible host: the
  catalog needs `anon-rss` and leaves an empty victim absent, the kernel record may lack `anon_rss_bytes`, so exact equality would
  count one kill twice. A line joins an event only on equal fields or an event a kernel event opened. Copies stored live or
  backfilled, in one batch or in several, are one kill.
- **Agent and live.** Each open event carries two flags, OR-ed over the records joined to it: one record not of origin `import`, and
  one stored live. A kill is therefore an agent kill (the re-run rule, *Re-running*) when one of its records is not imported, and a live
  kill when one of its records was stored live, whichever copy came first; no record IDs are held for either test.

## Content

- The **lookback** is the window before the first kill. Boots and service events are judged on the lookback; the timeline covers the
  whole window.
- The **timeline** holds every detected event of the window (time of its first line, signature, host, texts, numbers, the first 16
  record IDs, line count), taken in arrival order up to **1,000 entries and 4 MiB** of serialized JSON (each entry measured as it is
  stored, with the serialization the store uses). The first event that would exceed either cap and every later one are counted in
  `timeline_omitted` and not kept. Two entries are added outside the budget: `backup_first_seen` and `backup_last_seen`, the first and last
  process snapshot of the window that holds a backup program (only the first when it is the same snapshot; the program name and the backup
  programs' summed RSS). The timeline is ordered by time, then type, then first record ID.
- **Gaps.** An agent `gap` record **captured** from 1 hour before the start of the window to 7 days after its end (`[start − 1 h, end +
  7 d)`, each bound clamped to the storable range, pages of 1,000) whose span `[from, to)` overlaps the window is a timeline entry of
  type `gap`: its time is the later of `from` and the start of the window, its texts `cause`, `collector` (when not empty), `from` and
  `to` (round-trip format), its numbers `first_seq` and `last_seq` (when above 0), its record ID and one line. Gaps are added after
  the events under the same 1,000-entry and 4 MiB budget, so a full timeline drops gaps (counted in `timeline_omitted`), never events. A gap
  captured more than 7 days after the window is not in its timeline.
- The **programs of a snapshot** are its `programs` entries or, when it has none, its processes grouped by the first space-separated
  word of `command` (the command itself when that word is empty). A name that starts with `/` becomes the part after its last `/`
  (unless that is empty), so `/usr/sbin/mariadbd` and `mariadbd` are one program. RSS and counts are summed and saturate.
- The **detected mark** (`detected_live` in the stored incident) is **live** when at least one record of one of its counted kills
  (all of them, not only the 16 kept) was stored live ([Detection, alerts and reports](detection-and-reports.md), *Live data and
  backfill*), else **after the fact**. It is decided while the kills are clustered from the stored classification, never from when the
  service saw the kill, so a re-run reproduces it and backfill that joins a live incident never removes it. A kill that arrives only
  backfilled makes an incident after the fact, and so does an imported one (imported records are stored not live). An incident stored
  before this version has no mark and reads as after the fact until a rebuild sets it; a rebuild whose content is equal but for the
  mark is an update. The web UI shows it ([Incidents view](web-ui-incidents-view.md)).
- The **snapshot period** is the lookback after its last boot (`boot` event, a boot line or the agent's `kernel_event` boot with its
  boot time): a snapshot captured at or before that boot describes
  processes the reboot ended and never serves as the baseline; with no boot the period is the whole lookback. A snapshot at or after
  the first kill never counts.
- The **hypothesis** comes from the first and the last process snapshot of the snapshot period and their number: the **growth
  candidates** are the programs of the last snapshot whose RSS is above their RSS in the first (0 when absent there), by growth
  descending, then name, **top three**; the **consumers** are the last snapshot's programs by RSS, **top three**; `backup_running` is
  true when a snapshot of the period holds a backup program, false when snapshots exist and none does; `recent_boot_at` is the time of
  the last boot in the lookback; `service_events` counts `service_start`, `service_stop` and `service_failed` events in the lookback.
  Backup programs are the built-in list, **`pzstd` only**, matched by the program name after the normalization above.
- **Metric extremes**, in this order: the minimum of `mem_available_bytes`, the maximum of `swap_used_bytes`, of `pressure_avg10`
  with the labels `resource=memory` and `kind=some`, of `pressure_avg10` with `resource=memory` and `kind=full`, and of `load1`.
  Labels must equal exactly; a tie keeps the earliest sample; a value that is not finite is not counted. Each extreme has its value,
  time, source and sample count.
- The **connection peak** is the connection snapshot of the window with the most sockets (the sum of its state counts; a tie keeps
  the earliest), with its time, record ID, the number of snapshots and its three processes with the most sockets (summed per
  command). It is taken over the snapshots of **every source** in the window, regular and full alike (the state counts cover every
  socket in both). The agent's snapshots (source `connections`) count sockets without an owner, such as `TIME_WAIT`, which `lsof -ni`
  never listed, so when a window holds snapshots of the agent and of an imported legacy log, the agent's usually win the peak; the
  peak names its record, so its source can be read there. This is accepted, not filtered (record 0115). The *Connections* chart of the
  incident page shows the source of the earliest snapshot only ([Incidents view](web-ui-incidents-view.md)).
- **Templates**: the new templates of the window (source, program, template, first seen, count) and the template spikes of the
  window (source, program, template, hour, count, usual level), the first 20 of each ([Log templates](log-templates.md), *Queries*). The
  spike query covers at most 744 hours from the start of the window.

## Unknown is not none

Missing data makes a statement **unknown**, never negative: fewer than two snapshots in the snapshot period give `growth_known` false
and no growth candidates; no snapshot there gives no consumers and `backup_running` null; a metric without samples is absent; no
connection snapshot gives no peak (`connections` null).

## Re-running

- A rebuilt incident is matched to the stored ones whose window overlaps it ([Storage writing](storage-writing.md), *Incidents*): the
  oldest number keeps the incident and takes the new content, the other overlapped ones are merged into it, an incident without overlap
  is added, and an unchanged one is left untouched. A number that was merged away is never reused.
- **Notes stay with the incident.** The note a user wrote for an incident ([Incidents view](web-ui-incidents-view.md)) survives every
  re-run that updates or keeps the incident (the number is kept), and a note of an incident that a re-run merges away is moved to the
  incident that survives, in the same transaction, keeping the number it was written for ([Storage writing](storage-writing.md),
  *Incident notes*). A re-run never deletes or rewrites a note.
- A stored incident that no rebuilt one overlaps is **kept** as it is, because its lines may have expired.
- **A range rebuild** (a pass) runs the same scan and build as the full run over a range of capture times instead of the storable
  range and builds only the clusters whose window overlaps a touch of the range; its `kept` count stays 0.
- **Windows kept by retention.** The service removes log lines, snapshots and metric values past their periods ([Retention and rollups](retention.md)).
  It keeps every record captured in the window of an OOM kill, with a margin of 5 minutes at both ends, that the agent's kernel collector reported (a `kernel_event` of origin
  `agent`), as long as an incident of it would be kept, so a re-run builds the same incident after the removal. The window of a stored
  incident keeps nothing by itself, and a log line that merely reads as an OOM kill keeps nothing: the window data of such an incident
  follows the periods while the incident stays.
- **The re-run rule.** With a finite `retention.logs`, a re-run takes the start of the log period (now minus `retention.logs`) and the
  stored holds. A kill cluster whose window starts before that start is built and saved only when one hold contains its whole window or
  every kill of it comes from imported records (imported data is never removed; a kill is an agent kill when one of the records it was detected from is not imported); otherwise it is skipped: the stored incidents it
  overlaps stay unchanged, no incident is saved for it, and it counts as `unchanged` in the summary (`kept` never reads negative). A
  cluster in the log period is built as always. With `retention.logs` `unlimited` a re-run rebuilds as before.
- Every incident is saved in its own transaction: an interrupted run keeps what it saved, and the next run completes it.
- An incident the store refuses (a rule of [Storage writing](storage-writing.md), *Incidents*, such as more than 8 MiB of serialized JSON) is **skipped**: it is logged as
  a warning with its first kill time and the store's text, counted as skipped, and the run goes on.
- The run reads every stored log line and kernel event in capture order, a page of 1,000 of each kind at a time merged by capture time,
  then record ID, so it is never confused by records that share a time. A page that does not lead past the previous one is an error
  (`store: reading records: page did not advance`). For each incident it then reads the log lines and kernel events of its window the
  same way, its gaps, the metrics in pages of 1,000 and the process and connection snapshots one at a time.

## Limits and errors

- **Memory** does not grow with the number of lines, kills or incidents: one page of up to 1,000 log lines and one of up to 1,000 kernel
  events of the scan of a range (the log-line page held while an incident it closes is built, about 40 MiB at the model caps), one
  page of the incident's window, two detectors (at most 1,024 open events each, two flags per event and no set of record IDs), one
  open incident and its builder (at most 1,000 timeline entries within 4 MiB, two program maps of at most 4,096 entries each, one
  connection peak, 20 + 20 templates). The service adds at most 10,000 touches of a pass (small rows) and one range and one build at a
  time. The largest single read is one process snapshot, read as UTF-8 bytes; one forged at every cap (a
  legacy monitoring log with 4,096 processes and programs, all texts such that the stored JSON escapes them to six bytes per character,
  about 100 MiB of stored JSON) peaks at about **240 MiB**, plus the page of log lines held by the scan, which leaves the
  service less than half of the container's 512 MiB while it is read. Only a database written by an earlier build can hold such a
  snapshot: this version refuses a payload of more than 16 MiB of JSON when it is written ([Storage writing](storage-writing.md)), so a
  snapshot stored by this version is read from at most 16 MiB of JSON.
- **The service beside the sub-command**, measured on data of this version in one 512 MiB memory cgroup (cgroup v1; the peak includes
  page cache, `failcnt` stayed 0): a database with one process snapshot of 16,770,950 bytes of JSON (4,096 processes, six bytes per
  character), 1,000 log lines of 16 KiB and one kill in one window. The idle service and two concurrent `vandoxd incidents` runs peaked at
  **348 to 357 MiB** of usage (three runs; 253 to 262 MiB of resident memory without cache), **485 MiB** at most with ingest's 128 MiB
  budget ([Ingest endpoint](ingest-endpoint.md)), under 512 MiB. One run alone peaked at 153 to 160 MiB of resident memory, the idle
  service at 97 MiB of usage (40 MiB resident). A pass that rebuilt the window while one run was repeated beside it peaked at 305 and
  334 MiB of usage (213 and 244 MiB resident). Three builds at once (a pass and two runs) are not covered: they peaked at 414 and
  444 MiB of usage (315 and 343 MiB resident), 542 and 572 MiB of usage (443 and 471 MiB resident) with ingest's 128 MiB budget, which is
  more than the container's 512 MiB when page cache is counted. A database of an earlier build that holds a process snapshot
  over 16 MiB of JSON can exceed the container while two builds run (record 0229); the earlier residual of the re-run, the IDs of the
  agent lines of the last 2 minutes (record 0210, issue #457), is gone: the two flags of an open event replace them.
- **Time** of the sub-command grows with all stored log lines and kernel events and, per incident, with the data of its window, so forged
  kills spaced far enough apart to form many incidents multiply the window reads; the cost of the spike query is not bounded by its
  range ([Log templates](log-templates.md), *Limits and errors*). The sub-command runs off any request path. A pass reads at most
  10,000 touches and builds the incidents of the ranges they make, one at a time; a range's scan grows with the lines in it, and a
  `gap` touch spans at most 7 days and 1 hour, so it is bounded; the timeline's gap read adds one indexed range read of 7 days and 1
  hour around the window per built incident. Kills stored faster than a pass builds them wait for the next passes; nothing is lost.
- Kills and boots come from **stored log lines and the agent's kernel events**; a reboot with neither a stored boot line nor a boot
  event is not seen, and the snapshots before it then count as the growth baseline. Copies of one kill more than 60 seconds apart (a wrong `import.time_zone`) are two kills. The old and
  the new names of a legacy program are only partly joined by the program key. `rss_overcounted` program sums add shared memory
  more than once.
- Backup recognition covers `pzstd` only; other backup programs are not recognized.
- **Forged lines make forged incidents**: any local process can write a line that reads as an OOM kill. A flood of kills close
  together merges into one incident whose kept parts are capped; kills spaced more than `before + after` apart make many incidents,
  each up to 8 MiB and kept without limit by default, so the disk use from forged lines outlives their retention until `retention.incidents` is set. A forged **`kernel_event`** needs the agent token, and it keeps the data of its window only (the residual is stated in [Retention and rollups](retention.md), *Windows of OOM kills*). Any stored log line that reads as an OOM kill makes a live incident when it was stored live, as it makes an incident through `vandoxd incidents`; the mark states when the data arrived, not whether it is genuine.
- A **backfilled kill whose window starts before the log period** follows the re-run rule above in a pass too; a pass that runs before the
  retention job stored the hold of an older kill skips its cluster, and `vandoxd incidents` builds it later.
- The victim command, hosts, units, timeline texts, programs, commands and templates of an incident are **external text**: whoever shows
  them escapes them (security area 12 of `.squad/project.md`). The terminal output of `vandoxd incidents` writes the victim command of an
  incident's first kill in double quotes, with `"` and `\` escaped by a backslash and line breaks, tabs, control, format and the other
  invisible characters escaped as in the report's code spans ([Forensics report](forensics-report.md), *External text in the report*); its log lines carry only the store's text and the
  first kill time, never input text.
- The forensics report still reads kills and boots from log lines only ([Forensics report](forensics-report.md)).

## Related decisions

- [0096](../decisions/0096-outage-incidents-rebuilt-from-stored-data-merged-by-overlapping-windows.md) — why incidents are rebuilt by a
  sub-command, matched by overlapping windows, given a structured hypothesis from fixed rules and bounded in memory and size.
- [0229](../decisions/0229-the-service-builds-incidents-from-the-agent-records-of-each-pass-and-marks-them-live-or-after-the-fact.md) — why the
  service builds incidents from the agent records of each pass with a cursor, and the mark from the stored classification.
- [0230](../decisions/0230-the-reconstruction-reads-the-agents-kernel-events-as-kills-and-boots-and-its-gap-records-into-the-timeline.md) — why
  the reconstruction reads kernel events as kills and boots joined with their log copies, and the `gap` records into the timeline.
- [0210](../decisions/0210-data-in-the-windows-of-the-agents-kernel-oom-kills-is-kept-as-long-as-their-incident.md) — why only the windows of the agent's kernel OOM kills are kept and a re-run leaves older unconfirmed incidents unchanged.
- [0107](../decisions/0107-incidents-view-summaries-notes-per-incident-number-time-links-to-the-logs.md) — why notes follow an incident
  through updates and merges and how the web UI shows incidents.
- [0115](../decisions/0115-connection-collector-proc-net-tables-regular-and-full-snapshots-in-one-record-kind.md) — why the agent's
  connection snapshots count sockets without an owner and why the connection peak is not filtered by source.

## Not here

- How incidents and their notes are stored, matched and merged in the database: [Storage writing](storage-writing.md), *Incidents* and
  *Incident notes*; the command line and exit codes of `vandoxd incidents`: [Backend host](backend-host.md).
- The options `incidents.window_before` and `incidents.window_after` and their syntax: [Configuration options](configuration-options.md).
- How a kill and a boot are recognized: [Log signatures](log-signatures.md); the new templates and spikes: [Log templates](log-templates.md).
- The incidents list, page, charts and notes: [Incidents view](web-ui-incidents-view.md).
- Recurrence of outages and the activities before them: [Forensics report](forensics-report.md).
- The log lines of the live pass: [Backend host](backend-host.md), *Logging*; the cursor and the touch reads: [Storage reading](storage-reading.md), *Live incident reads*.

## Implementation

`Vandox.Core.Incidents` (`Incident` and its parts, `KillClusterer`, `KillCluster`, `IncidentBuilder`, `MemoryAnalysis`, `BackupPrograms`,
`IncidentSignatures`, `IncidentLimits`, `IncidentJson`); `Vandox.Core.Signatures` (`SignatureDetector`, `OpenEvent`, `DetectedEvent`);
`Vandox.Storage` (`IIncidentStore`, `ILiveIncidentStore`, `IncidentRepository`, `LiveIncidentQueries`, `SqliteStore`);
`Vandox.Backend` (`Incidents/IncidentReconstructor`, `Incidents/RecordPager`, `Incidents/LiveIncidentPass`, `Incidents/LiveIncidentService`,
`Cli/IncidentsCommand`, `Cli/IncidentSummaryWriter`, and `Cli/Terminal` for the quoting).
