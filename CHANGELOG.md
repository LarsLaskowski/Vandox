# Changelog

All notable changes to Vandox are listed here, newest release first. Versions follow [Semantic Versioning](https://semver.org/); a
release is a GitHub release with a `vX.Y.Z` tag on `main` ([CONTRIBUTING.md](docs/CONTRIBUTING.md#versioning-and-releases)). The GitHub release of each
tag lists the merged pull requests in detail.

## [Unreleased]

### Added

- **Backups, vacuum and `vandoxd compact`** (issue #55): with the new option `backup.directory` (`/backups` in the example file and the
  compose file, which now mounts `./backups`; none by default, which keeps backups off) the service writes a consistent copy of
  `vandox.db` every `backup.interval` (24h), named `vandox-<yyyyMMddTHHmmssZ>.db`, mode `0600`, while ingest keeps storing. Each copy passes
  SQLite's integrity check before it gets its name, and only the newest `backup.keep` (7) are kept. A failed attempt (missing or full
  directory, short space, failed check, a link in the way) leaves no file under a backup name, logs the cause and retries after an hour; the
  overview has a new section *Backup* with the last backup, the integrity check and the last failure. New databases are created in
  incremental vacuum mode, and the service returns free pages to the volume in bounded steps; a database made by an earlier version keeps
  working, logs `vacuum mode not incremental` and converts once with `vandoxd compact`, run with the service stopped. `docs/INSTALL.md` has a
  new section *Back up and restore* (space, restore for `docker run` and Compose, upgrade with `compact`). To upgrade, add the `backup:` section
  to `vandoxd.yaml` and the `backups` mount to the container, owned by the container's user.
- **Data gaps visible** (issue #54): the history view lists the gaps of its range in a table *Gaps* (from, to, cause, collector, state), one
  entry per span: a backend gap that a more specific gap of the same agent explains is cut, and the note `Gaps after <time> UTC are not
  shown.` says when the list is cut. The agent now records the span in which it was not running as a gap with the cause `Agent not running`
  at its next start, from the saved uptime (refreshed at a clean stop; no new option), and the incident charts break at the gaps recorded
  in their window instead of drawing across them. A stop before the upgrade is not relabelled.
- **Live incidents** (issue #53): the running service now builds incidents from the agent's data by itself. A background pass at start
  and every 30 seconds reads the agent's records stored since the previous pass and rebuilds only the incidents they touch (an
  OOM kill, a record of an incident's window, a `gap` recorded after it), so an incident is stored, and shown in the list and on the
  overview, normally within a minute of its kill, with no new option. Each incident is marked `live` or `after the fact` (the new
  column and header entry *Detected*): live when a record of one of its kills was stored live, else rebuilt from backfilled or imported
  data; incidents stored before read `after the fact` until rebuilt. The reconstruction, also of `vandoxd incidents`, now reads the
  agent's `kernel_event` records as kills and boots, joined with their log-line copies into one kill or boot, and puts the agent's `gap`
  records of the window into the timeline as entries of type `gap`; the memory the re-run held for the agent test of a kill is gone.
  Kills stored before the upgrade and every import still need `vandoxd incidents`. The pass logs four lines under the logger `live
  incidents`; nothing alerts.
- **Services and MariaDB view** (issue #52): the new page *Services* (`/services`), between *Network* and *Logs*, shows for a range (the presets
  *1 h* to *1 y* or *From* and *To*, in UTC; 30 days by default) the table of the tracked services with their availability (the time a recorded
  state holds, up to 1 hour 5 minutes; time in a gap or beyond that counts as unknown), not-available time, restarts and latest state, and
  the list of the restarts. The section *MariaDB* shows its availability from the status records, its memory in use against the theoretical
  maximum and the RAM, and charts of the connections, the queries per second and the InnoDB buffer pool; *Long-running queries* lists the
  thread snapshots the agent recorded and shows the running threads of one with their statements. A drag zooms into a period, a click or
  a snapshot picks a moment; range and moment are in the address. The three sections are read in actions of their own. The database is
  migrated to schema version 18, which adds the index `records_mariadb_status` over the members of the status records (built in about one second
  for 30 days of them). There is no new option or listener; the storage benchmark gains `--services-view`.
- **Network view** (issue #51): the new page *Network* (`/network`) shows, for a range (the presets *1 h* to *1 y* or *From* and *To*,
  in UTC) and one source, two stacked charts, *Connections per state* (every TCP state and `UDP`) and *Sockets held per program* (the 10
  programs with the highest average and the rest as `Other programs`), and the table *Top remote addresses* (the 20 addresses with the
  highest average), all drawn from the connection rollups so that they reach back as far as `retention.rollups_1h`. The panel *Listeners*
  shows the listeners of the source's latest connection snapshot in the range, or of the one closest to a clicked moment, and marks a
  listener `new` that the source's snapshot 24 to 48 hours older lacks. A drag zooms into a period; source, range and moment are in the
  address. The table is read in an action of its own, so that a range of 1,095 days stays within the 10-second deadline. The storage
  benchmark gains `--network-view`. There is no new option or listener.
- **Rollups of connection snapshots** (issue #486): the retention job now folds every connection snapshot, once, into 5-minute and
  hourly buckets per source: the sockets per TCP state and `UDP`, per program and per remote address (each as minimum, average and
  maximum or highest count), so the sockets of a server outlive `retention.snapshots`; a connection snapshot is removed only after it was
  folded, and the buckets follow `retention.rollups_5m` and `retention.rollups_1h`. Each snapshot is cut to its 50 top programs and 25 top
  remote addresses, a bucket keeps at most 500 programs and 500 (5-minute) or 1,500 (hourly) addresses, and an ended bucket is trimmed to
  its 50 or 100 addresses with the highest sum. The database is migrated to schema version 17 and folds the stored snapshots in steps. There
  is no new option, route or page; the store reads for the states, programs and top addresses are there for the network view (#51). The
  storage benchmark gains `--connections`.
- **Processes view** (issue #50): the new page *Processes* (`/processes`) shows, for a range (the presets *1 h* to *1 y* or *From* and
  *To*, in UTC) and one source, two stacked charts, *Memory per program* and *CPU per program*, of the 10 programs with the highest average
  and the rest as `Other programs`, drawn from the per-program rollups so that they reach back as far as `retention.rollups_1h`. A drag
  zooms into a period; a click picks a moment and shows the process snapshot of the source closest to it within 10 minutes, and a second
  click after *Compare from here* compares the programs of the two moments (memory, CPU, change, new and gone). Source, range and
  moments are in the address. The history chart gains a stacked mode, and the storage benchmark gains `--processes-view`. There is no new
  option, route or listener.
- **Per-program rollups of process snapshots** (issue #458): the retention job now folds every process snapshot, once, into 5-minute and
  hourly buckets per source and program (memory as PSS when every snapshot has it, else RSS, and CPU %, each as minimum, average and
  maximum, with the rest as *other programs*), so a program's history outlives `retention.snapshots`; a process snapshot is removed only
  after it was folded, and the buckets follow `retention.rollups_5m` and `retention.rollups_1h`. The database is migrated to schema version 16 and
  folds the stored snapshots in steps. There is no new option, route or page; the processes view draws them. The storage benchmark gains `--programs`.
- **History view** (issue #49): the new page *History* (`/history`) draws up to 8 chosen metrics over a range (the presets *1 h* to
  *1 y* or *From* and *To*, in UTC) in one chart, each metric on its own scale with the first two axes drawn, a line per label set, a
  step's minimum, average and maximum in the legend and markers for OOM kills, boots, service restarts and backup runs, and lists
  the events below it. A drag zooms into a period; a click picks a moment and shows the process and the connection snapshot closest to it
  within 10 minutes, with a link to the logs of that moment. Metrics, range and moment are in the address. There is no new option, route
  or listener.
- **Overview page** (issue #48): the start page `/` now shows, below `Updated <time>`, the data freshness (last live data, last data
  received, a running backfill and the agent's spool), the latest state of every service unit with `failed` units first, the key figures
  (memory, swap, pressure, disks, MariaDB) and the open and latest incident. A value older than 5 minutes is marked `stale`, a missing
  one `unknown`. It refreshes every 30 seconds over the live connection, and its refreshes do not extend the web session. There is no new
  option, route or listener.
- **Time-series query service** in the backend (issue #47): for a range, up to 16 series and a target number of points it picks the
  resolution (raw values or a rollup step from 5 minutes to whole days), puts all lines on one time axis, marks spans without data as
  gaps and points between another line's samples as *between samples*, and returns the gaps of the range, the markers (OOM kills, boots,
  service restarts, backup runs) and up to when the rollup points are complete. The charts draw a line through a bridged point and
  break it at a gap. Views call it in process; there is no HTTP route and no option. The storage benchmark gains `--query`.

### Fixed

- **Time span of a partly filled gap** (issue #519): the span of a sequence gap that backfilled records shrink or split now follows the
  records that are still missing, so an outage after a power loss is listed once when the backfill has arrived; gaps that shrank before the
  upgrade keep their span.
- **YamlDotNet raised to 18.1.2** to close the high severity advisory [GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h) in the backend's configuration parser.
- **Workstation garbage collection in the image** (issue #511): `vandoxd` now runs with workstation GC without background GC, as the
  compose file states; a misspelled build property had left it on the .NET Web SDK's default of server GC. The image build now fails
  when the published runtime configuration selects another GC.
- **Axis labels of large values** (issue #543): the tick labels of large values are no longer cut off, in all charts of the web UI.
- **Template chart and incomplete hours** (issue #518): an hour in which log lines may be missing no longer reads as complete. Its count
  is repeated in a second series *Lines, uncertain*, with a note below the chart, for gaps that can lose log lines. In the time-series
  charts, those of the incidents view included, a value or a short run of values between two gaps is now marked
  with a point where the chart shows no points.
- **Click on Report shows the page at once** (issue #501): the store reads of the web UI no longer block the page's live connection. The
  report page shows its waiting text while the report is built, other pages stay reachable during a read, and leaving the report page
  stops its run.

## [0.2.0] - 2026-11-13

The live release: the agent `vandox-agent` collects on the monitored Plesk server and sends to the backend over Tailscale, so
Vandox sees an outage as it builds up and not only from the logs afterwards. The agent replaces the legacy `top`/`lsof` monitoring
script; [docs/RETIRE_LEGACY_MONITORING.md](docs/RETIRE_LEGACY_MONITORING.md) compares the two and retires the script without losing
its history. Installation: [docs/INSTALL.md](docs/INSTALL.md), steps 10 and 11.

### Added

- **Agent `vandox-agent`** (`linux/amd64`, Ubuntu 22.04 with systemd) with a scheduler, a strict YAML configuration and a gap record
  for every missed sample. Collectors: system metrics (CPU, load, memory, swap, `/proc/meminfo`, `/proc/vmstat`, pressure stall
  information, disks), file systems, the clock, processes with the PSS memory per program, network connections and listeners from the
  kernel's socket tables with the owning process, systemd services, MariaDB, kernel OOM kills, reboots and backup runs, and its own
  resource use. A memory pressure mode shortens the intervals and records full process and connection snapshots.
- **Log shipping** of the systemd journal, of files in the rsyslog format and of the Plesk panel, nginx and Apache error logs
  (`log_shipping.files`), classified in the agent; lines are shipped live and the files' rotation is followed.
- **A persistent spool and transmission** with backfill: the agent keeps its records on disk while the backend is unreachable and
  sends them afterwards at a bounded bandwidth (`backend.backfill_bandwidth`).
- **Ingest API** in the backend (port 8081, one agent token bound to the one `agent_id`), classifying records as live or backfilled
  from the data, with a free-space guard (`ingest.min_free`).
- **New findings from live data:** listeners that appeared while the agent was stopped, a changed socket owner, and the socket's UID
  and user in the new-listener findings.
- **Install bundle** `vandox-agent-install-vX.Y.Z.tar.gz` with a `SHA256SUMS`, root-run install and uninstall scripts, a hardened
  systemd unit, the example configuration and the MariaDB scripts; the release checks the install in a CI job.
- **Tailscale**: the agent binds every connection that is not to a loopback address to `tailscale0`, the unit reaches only localhost
  and the tailnet, and the documentation has an example tailnet policy with checks for the monitored server.
- **A guide to retire the legacy monitoring script** ([docs/RETIRE_LEGACY_MONITORING.md](docs/RETIRE_LEGACY_MONITORING.md)): a
  comparison with the script's output, the import of its log before and after the retirement, the retirement from root's crontab
  and how to undo it.

### Changed

- **The compose file publishes the ingest port** on the address in `INGEST_BIND_ADDRESS` and refuses to start without it; the agent
  token secret is now used (`ingest.agent_id` names the agent). The Tailscale package on the Docker host must run in TUN mode.
- **The backend runs on .NET 11.**
- The installation guide gained steps 10 and 11 (the ingest port and the agent), and describes running the backend as a host user
  and without Compose.
- The web login behind a reverse proxy that terminates TLS no longer leaves the browser on the login page, and the report page bounds its memory for external texts.

### Not in this release

- Alerting, Telegram, the nightly report, retention and the history views are planned for later releases.
- Several agents: the backend accepts the one agent named in `ingest.agent_id`.

### Known limitations

- The agent runs on `x86_64` Ubuntu 22.04 servers only, and the image on `x86_64` hosts only.
- Nothing expires yet: the database keeps every imported line and every stored record until it is deleted.
- The agent has run on the production Plesk server since v0.2.0-rc.1; this entry states no result of that run. The memory pressure
  thresholds are fixed, and the agent's peak memory under sustained pressure is not yet confirmed by a long-term measurement there;
  a finding is reported as an issue and then examined.
- Of the checks on the monitored server, the agent's reading of the Plesk and web server error logs (a read grant, tried only in a
  stand-in on Ubuntu 24.04), the route and egress checks of the Tailscale setup and the rotation of rsyslog's log have not run on a
  production server; the checks that did run are in [deploy/agent/README.md](deploy/agent/README.md), *Checks on the server*.
- The format of the Plesk panel log and the legacy monitoring log were built from their descriptions; a line in another format is
  kept raw or skipped, and the import's report names it. QNAP Container Station has not been verified on a device.

[0.2.0]: https://github.com/LarsLaskowski/Vandox/releases/tag/v0.2.0

## [0.1.0] - 2026-10-17

The forensics release: Vandox imports the existing logs of a Plesk server and reconstructs past outages, above all memory exhaustion
that ends with the OOM killer terminating MariaDB. It runs as one Docker container on a Docker host in the home network. Installation:
[docs/INSTALL.md](docs/INSTALL.md).

### Added

- **Backend `vandoxd`** as the Docker image `networlddev/vandox` (`linux/amd64`, non-root, read-only root file system, chiseled
  ASP.NET runtime base pinned by digest), with a compose file, a health check (`/healthz`) and a strict YAML configuration with
  secrets from the environment or Docker secrets only.
- **Log import** (`vandoxd import`) of directories, tar and gzip archives and single files, repeatable and resumable, from the
  systemd journal export, rsyslog files (`syslog`, `kern.log`, `mail.log`), the MariaDB error log, Dovecot's own log file, the Plesk
  panel log, the `sw-cp-server`, nginx and Apache error logs and the legacy `top`/`lsof` monitoring log. Postfix and Dovecot lines are
  classified, and multi-line kernel reports become one record.
- **Storage** in one SQLite database with full-text search over the log lines and log templates with their hourly frequency
  (`vandoxd templates` rebuilds them).
- **Detection** of known events (OOM kills, service failures, full disks, `Too many connections` and others) by a catalog of log
  signatures.
- **Outage incidents** (`vandoxd incidents`) rebuilt from the stored data: kills merged by overlapping windows, a timeline, a cause
  hypothesis from fixed rules, memory, swap, pressure and load extremes and new or unusually frequent log templates.
- **Forensics report** over all incidents as Markdown in English or German (`vandoxd report`).
- **Web UI** behind a login (one argon2id password, server-side sessions, lockout of failed sign-ins, forwarded headers trusted only
  from configured proxies, strict security headers): the logs view with bounded full-text search, context and templates; the
  incidents view with timeline, memory charts and notes; the report page with a Markdown download.
- **Release pipeline**: the image and the agent binary are built from the tag, with SPDX SBOMs and provenance attestations on GitHub.

### Not in this release

- **The agent `vandox-agent`.** The release carries the binary, but it only prints its version; collection, the spool, the ingest
  API and live data arrive with v0.2.0.
- Alerting, Telegram, the nightly report, retention and the history views are planned for later releases.

### Known limitations

- The image runs on `x86_64` hosts only.
- Nothing expires yet: the database keeps every imported line until it is deleted.
- The formats of the Plesk panel log and the legacy monitoring log were built from their descriptions and have not been checked
  against a real server; a line in another format is kept raw. The NAS steps of the installation guide have not been verified on a
  device.

[0.1.0]: https://github.com/LarsLaskowski/Vandox/releases/tag/v0.1.0
