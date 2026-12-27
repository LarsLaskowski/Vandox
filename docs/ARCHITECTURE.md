# Architecture

<!-- project:begin architecture -->
Vandox is lean monitoring for a Plesk-managed Linux server, with analysis first: it reconstructs outages
from logs and system metrics and warns early. `vandox-agent` runs on the monitored server; `vandoxd`, the
backend with web UI, runs as a Docker container on any Docker host in the home network (for example a NAS such as Synology or QNAP, a mini PC or a server; called the *backend host* below).

This document describes the target architecture; as of now the binaries' `--version`, the data model and wire format
(Go: `internal/model`, `internal/wire`; backend: `src/Vandox.Core`), the configuration loading (`internal/config` for the agent,
`Vandox.Core.Configuration` for `vandoxd`), the backend service skeleton, the log import framework and the log signature catalog with its detector (`Vandox.Core.Signatures`; `vandoxd incidents` and the running service's live incident pass use it), the log templates with their statistics and queries (`Vandox.Core.Templates`, `Vandox.Storage`), the overview page of the web UI (`/`: freshness, services, key figures, incidents; `Vandox.Backend`), the logs view of the web UI (search, context, template list and chart; `Vandox.Backend`), the history view of the web UI (chosen metrics over a range in one chart, events and the snapshots of a moment; `Vandox.Backend`), the processes view of the web UI (memory and CPU per program over a range in two stacked charts from the per-program rollups, the process snapshot of a moment and the comparison of two moments; `Vandox.Backend`), the network view of the web UI (sockets per state and per program over a range in two stacked charts, the top remote addresses and the listeners of a snapshot with the new ones marked; `Vandox.Backend`), the services view of the web UI (the availability and restarts of the tracked services, MariaDB's availability, memory budget and charts, and its thread snapshots; `Vandox.Backend`), the outage reconstruction (`vandoxd incidents` and the service's live pass, `Vandox.Core.Incidents`), the forensics report as Markdown (`vandoxd report`, `Vandox.Core.Reports`) and as a page of the web UI with its Markdown download, the incidents view of the web UI (list, incident page with charts of the window, notes; `Vandox.Backend`) exist (`vandoxd import`, with the parsers for the journal export, the MariaDB error log, Dovecot's own log file, `syslog` and `kern.log`, the Plesk panel log, the nginx, `sw-cp-server` and Apache error logs and the legacy `top`/`lsof` monitoring log): `vandoxd` loads its configuration, opens and migrates its SQLite database (schema, batched writes, queries and log search
exist as the storage layer; the service reads it through the overview page, the history, logs and incidents views and the report page with its download and writes the notes of incidents and the agent's batches, `vandoxd import` writes through it), listens on the
web and ingest ports, accepts the agent's batches on its ingest endpoint (`POST /v1/batches`: the token bound to one configured agent ID, bounded body, batch and time, two slots through the commit, a free-space floor; `Vandox.Backend` `Ingest`), protects the web UI with a login (one password, server-side sessions, limits on failed sign-ins and the trust in a reverse proxy; `Vandox.Backend` `Security`), answers `/healthz` and shuts down gracefully, and ships as a container with a health
check. Of the agent, the runtime frame exists: `vandox-agent` loads its configuration, logs to the journal, runs its
collectors under the scheduler (its self-metrics, the system metrics, the process and the connection snapshots, the state of the configured systemd services, the state of the local MariaDB server, the kernel's OOM kills and the boots, the lines of the journal and of configured `syslog` and error log files, and the backup runs), keeps every record in its on-disk spool, keeps its small state file and notifies systemd, and its sender sends the spool to the ingest endpoint, current data first and the backlog throttled beside it, and the backend acknowledges each batch after its commit.
Everything else described here — the agent's other collectors, the classification of live and backfilled data, alerting, Telegram, the nightly
report and remote actions — is planned and not implemented yet. The decisions behind it are recorded in
[`docs/decisions/`](decisions/README.md); each section links the records it rests on. Vandox is an own
project rather than an off-the-shelf stack ([0004](decisions/0004-own-project-instead-of-off-the-shelf-stack.md)).

## Monitored server

The monitored server runs Ubuntu 22.04 and Plesk 18 with about 2 GB of RAM. The failure mode Vandox is built
to explain is memory exhaustion, then the OOM killer, then MariaDB, Plesk and mail going down. The RAM stays
at 2 GB; relief comes from swap, tuning the backups and an inventory of running services
([0025](decisions/0025-server-ram-stays-at-2-gb.md)). Services are only disabled in a reversible, documented
way, and agents of the hosting provider are never disabled or changed
([0026](decisions/0026-services-disabled-reversibly-only.md)).

## Components

- `cmd/vandox-agent` — Go (the agent stays small and static, so the monitored server needs no runtime;
  [0073](decisions/0073-backend-in-dotnet-10-with-blazor-agent-stays-go.md)), runs as a systemd service on the monitored server (rules: [Agent](areas/agent.md)). It collects metrics, process
  and network snapshots (read from `/proc`), service and MariaDB state, kernel events and logs, keeps them in
  an on-disk spool and sends them to the backend. It checks the state of the mail services, not individual
  mail accounts. Each collector runs in its own goroutine under a deadline and is abandoned when the
  deadline passes, so a hanging collector or database never blocks the agent; a missed sample is recorded
  as a gap, and a collector that is still stuck is not started again. The scheduler (`internal/scheduler`) runs every
  collector at its own fixed rate, starts an extra run of a collector on request (never beside a run still out), records a gap for every sample it misses (timeout, skip, panic, error, refused record,
  late start) and offers a memory pressure mode with shorter intervals, which the system collector (`internal/sysstats`) switches
  on low available memory or memory pressure stall and in which the process collector (`internal/procstats`) lists every process
  instead of the top ones ([0113](decisions/0113-process-collector-pss-from-smaps-rollup-top-processes-full-snapshot-under-memory-pressure.md),
  [0141](decisions/0141-memory-pressure-mode-switched-by-the-system-collector-with-fixed-hysteretic-thresholds.md)),
  and the connection collector (`internal/connstats`) reads the socket tables of `/proc/net` with their owners from `/proc/<pid>/fdinfo`,
  records the counts and the listener inventory every run and every connection on its first run, under memory pressure and when a
  new listener appears or the socket UID of a known listener changes ([0115](decisions/0115-connection-collector-proc-net-tables-regular-and-full-snapshots-in-one-record-kind.md),
  [0144](decisions/0144-socket-owners-from-fdinfo-on-the-socket-mount-the-agent-learns-at-its-start.md),
  [0143](decisions/0143-new-listener-check-against-the-last-inventory-bounded-privileged-ports-first.md),
  [0147](decisions/0147-a-known-endpoint-whose-socket-uid-changes-is-reported-as-a-changed-listener.md)),
  and the systemd collector (`internal/svcstats`) asks systemd for the state of the configured services over the system bus with a minimal
  D-Bus client of its own (`internal/sdbus`) and records a unit's state on a change, after a start or a lost sample and hourly
  ([0117](decisions/0117-systemd-collector-hand-written-d-bus-client-one-connection-per-run.md),
  [0150](decisions/0150-unit-states-polled-and-recorded-on-change-after-a-lost-sample-and-hourly.md)),
  and the MariaDB collector (`internal/mariadb`) asks the local MariaDB server over its Unix socket, as the `unix_socket` user
  `vandox-agent` with a minimal protocol client of its own and fixed read-only statements, for its availability, status, variables and,
  under load or memory pressure, its process list, records a refused login as `not_answering` with the error number, and derives the
  theoretical memory maximum, rates and the number of non-loopback listeners on its ports
  ([0118](decisions/0118-mariadb-collector-hand-written-client-captured-statements.md),
  [0151](decisions/0151-a-refused-mariadb-login-is-recorded-as-not-answering-with-its-error-code.md),
  [0152](decisions/0152-mariadb-exposure-counted-from-the-kernels-tcp-tables-not-from-bind-address.md)),
  and the kernel event collector (`internal/kernevents`) reads the binary journal files itself with a bounded reader of the two
  layouts journald writes (`internal/journal`), records each OOM kill of the kernel transport with facility 0 with an identity and its drift-corrected
  time, gaps for what it cannot read, and a boot event when the boot ID differs from the saved one; for a live kill it asks the
  scheduler for an extra full run of the process and the connection collector, at most one per collector per 15 seconds, whose
  snapshots name the kills ([0119](decisions/0119-kernel-messages-from-the-binary-journal-files-read-in-pure-go-without-decompression.md),
  [0154](decisions/0154-the-journal-reader-reads-the-compact-layout-chosen-per-file-from-the-headers-flag.md),
  [0153](decisions/0153-a-kill-is-timed-by-its-receipt-corrected-for-the-kernel-clocks-drift.md),
  [0157](decisions/0157-boots-recognized-from-the-saved-boot-id-previous-uptime-from-the-saved-uptime.md),
  [0120](decisions/0120-oom-kill-triggers-extra-process-and-connection-snapshots.md)),
  and the log shipping collector (`internal/logship`) ships every entry of the system and user journal files, decoding zstd items with a
  bounded decoder (`internal/zstdfield`), and the lines of the configured `syslog` files (`internal/syslogline`) and error log files of Plesk, nginx, `sw-cp-server` and Apache (`internal/errorlogline`), which it opens only
  through a walk that follows no link, with a position per journal sequence-number ID and per file; it commits a run's positions as soon
  as the scheduler reports the run's records kept, classifies its lines with the import's mail, MariaDB and kernel report stages in Go,
  sends the groups it still holds when the agent stops, and records a gap for every span it cannot ship
  ([0121](decisions/0121-log-shipping-decodes-zstd-journal-items-with-a-bounded-library-decoder.md),
  [0160](decisions/0160-log-shipping-keeps-a-journal-position-per-seqnum-id.md),
  [0162](decisions/0162-configured-log-files-are-opened-through-a-link-free-walk.md),
  [0164](decisions/0164-error-logs-are-shipped-with-an-operator-named-format-and-a-go-port-of-the-imports-grammars.md),
  [0161](decisions/0161-log-shipping-commits-its-positions-when-the-scheduler-keeps-a-run.md),
  [0167](decisions/0167-live-log-lines-are-classified-by-a-go-port-of-the-imports-stages-in-the-agent.md),
  [0168](decisions/0168-open-log-groups-are-sent-at-a-clean-stop-and-a-holding-source-is-saved-at-its-oldest-held-line.md)),
  and the backup check (`internal/backups`) records the start and the end of a backup run from the processes a configured rule names;
  the journal position, the last boot, the open backup run and the log positions survive restarts in one state file in the spool
  directory, saved by a `state` job and once more when the agent stops (`internal/agentstate`), which also refreshes the saved uptime so that the next start records the span it was not running as a gap `agent_not_running`
  ([0231](decisions/0231-the-agent-records-its-downtime-at-start-from-the-saved-uptime.md)); the kernel
  collector's journal position is committed only after a run whose result was
  kept, and the boot and the open backup run are written to the state only once the scheduler reports the run's records kept ([0158](decisions/0158-backup-runs-as-a-record-kind-of-their-own-recognized-by-process-rules.md),
  [0156](decisions/0156-one-agent-state-file-in-the-spool-directory-written-by-a-state-job.md),
  [0155](decisions/0155-the-kernel-journal-position-is-committed-only-after-a-kept-run-with-a-re-read-cap.md),
  [0159](decisions/0159-boot-and-backup-run-changes-reach-the-state-only-once-their-run-is-kept.md));
  the scheduler hands every run's records to the on-disk spool (`internal/spool`), which numbers them, keeps them in checksummed
  segment files in the same directory within `spool.max_size` and `spool.min_free`, drops its oldest records with a recorded gap when
  full, offers reading from any number and acknowledgement of ranges for the sender, and takes a fresh spool's numbers from the clock
  bound; the state file and the spool's files are the agent's only file writes, and every state save first makes the spool durable, so
  no saved position covers a record a crash can still lose
  ([0123](decisions/0123-agent-spool-in-uncompressed-segment-files-with-checksummed-frames-and-a-bounded-file-count.md),
  [0171](decisions/0171-a-fresh-spool-starts-its-sequence-numbers-above-a-clock-bound.md),
  [0172](decisions/0172-the-spool-keeps-a-bounded-number-of-acknowledged-ranges.md),
  [0175](decisions/0175-the-state-file-syncs-the-spool-before-every-save.md));
  the sender (`internal/sender`) reads the spool in a live and a throttled backfill stream that share one backoff, posts one gzip
  batch per request to the ingest endpoint under `backend.url` with the agent token as a bearer token, through a client that uses no
  proxy and follows no redirect, acknowledges records in the spool only after a `2xx` answer, and gives a record the backend refuses
  on its own up only with a recorded gap
  ([0124](decisions/0124-ingest-request-one-batch-per-post-acknowledged-by-status-alone.md),
  [0125](decisions/0125-sender-with-a-live-and-a-backfill-stream-over-one-shared-backoff.md),
  [0176](decisions/0176-the-sender-gives-up-refused-records-one-by-one-with-a-recorded-gap-at-a-bounded-rate.md));
  the agent records its own resource use as metrics
  (`internal/selfstats`), and tells systemd that it is ready, alive (a watchdog fed only while every collector runner is on
  time) and stopping (`internal/sdnotify`, `internal/agent`)
  ([0110](decisions/0110-agent-runtime-frame-runner-per-collector-gaps-for-every-missed-sample.md),
  [0136](decisions/0136-systemd-notification-by-hand-and-a-watchdog-gated-on-the-collector-runners.md),
  [0111](decisions/0111-system-metrics-three-collectors-from-proc-sys-statfs-and-adjtimex.md)).
- `src/Vandox.Backend` — `vandoxd` (rules: [Backend host](areas/backend-host.md), [Web UI](areas/web-ui.md)), .NET 11 ([0197](decisions/0197-backend-moves-to-dotnet-11-on-the-resolute-chiseled-runtime.md); ASP.NET Core with a Blazor Web App, Interactive Server render mode),
  one container on the backend host: ingest API, SQLite storage, analysis, rules, Telegram notifier, reports and
  web UI. Without arguments it runs the service; `-healthcheck` probes its `/healthz`; `vandoxd import <path>`
  imports logs saved on the backend host
  ([0072](decisions/0072-vandoxd-import-sub-command-output-and-exit-codes.md)); `vandoxd incidents` rebuilds the incidents from the
  stored data ([0096](decisions/0096-outage-incidents-rebuilt-from-stored-data-merged-by-overlapping-windows.md)); `vandoxd templates`
  rebuilds the log template statistics from the stored log lines
  ([0095](decisions/0095-log-templates-token-rules-statistics-in-the-write-path-usual-level-from-covered-hours.md)); `vandoxd report`
  writes the forensics report of the stored data as Markdown to standard output
  ([0100](decisions/0100-forensics-report-as-markdown-from-vandoxd-report.md)). The running service also runs the retention job, a hosted service that folds metric values, process snapshots (per program) and connection snapshots (per state, program and remote address) into 5-minute and hourly rollups and removes expired data in bounded steps ([Retention and rollups](areas/retention.md), [Program rollups](areas/program-rollups.md), [Connection rollups](areas/connection-rollups.md); no other command removes data). A second hosted service, the maintenance service, writes a checked backup of `vandox.db` into `backup.directory` when one is due and, in incremental vacuum mode, returns free pages to the volume in bounded steps; `vandoxd compact` converts an older database with the service stopped ([Database maintenance](areas/database-maintenance.md); [0234](decisions/0234-backups-are-made-with-vacuum-into-a-staging-file-in-the-storage-directory-and-copied-into-an-exclusively-created-file.md), [0235](decisions/0235-free-pages-are-returned-by-incremental-vacuum-in-bounded-steps-and-an-existing-database-converts-only-through-vandoxd-compact.md)). The time-series service (`TimeSeriesService` over `ITimeSeriesReader`, behind the views' read gate) answers the views' queries for metric lines with their gaps and markers in process, without an HTTP route ([Time-series queries](areas/time-series-query.md); [0214](decisions/0214-time-series-queries-share-one-resolution-and-one-time-axis-with-bridged-samples.md), [0215](decisions/0215-a-service-restart-is-a-rise-of-nrestarts-or-a-new-active-enter-time-of-a-running-or-failed-unit.md), [0216](decisions/0216-time-series-context-is-read-in-fixed-windows-around-the-range.md)). Two Kestrel listeners serve
  the web and the ingest port; a middleware routes each request by the label of its listener, and logs are JSON
  lines ([0081](decisions/0081-backend-host-two-listeners-json-logs-blazor-interactive-server.md)). The ingest listener hands only
  `POST /v1/batches` to the ingest endpoint (`Vandox.Backend.Ingest`), which checks the bearer token before it reads the body and the
  header's agent ID against `ingest.agent_id`, decodes the batch with the C# decoder (which reads the gzip framing itself, as the Go
  decoder does), holds one of two slots from the body read through the commit, writes nothing below the free-space floor
  `ingest.min_free`, and answers `204` only after the commit; at shutdown no write starts after the stop signal and the store closes
  only after the started writes ended ([0126](decisions/0126-the-ingest-token-is-bound-to-one-configured-agent-id.md),
  [0177](decisions/0177-ingest-is-bounded-by-two-slots-through-the-commit-and-a-free-space-floor-not-a-rate-cap.md),
  [0179](decisions/0179-ingest-writes-end-only-at-the-shutdown-deadline-and-are-drained-before-the-store-closes.md),
  [0128](decisions/0128-csharp-decoder-reads-the-gzip-framing-itself-to-match-the-go-decoder.md); rules: [Ingest endpoint](areas/ingest-endpoint.md)). The web UI loads only its own
  static assets and sends one self-only Content-Security-Policy ([0098](decisions/0098-web-ui-serves-only-its-own-static-web-assets.md),
  [0099](decisions/0099-web-listener-security-headers-one-self-only-csp.md)). The logs view (`/logs`, `/logs/templates`) searches the
  stored log lines, shows the context of a hit and the templates with their hourly chart, which marks the hours in which lines may be
  missing ([0237](decisions/0237-the-template-chart-marks-an-hour-as-uncertain-only-for-gaps-that-can-lose-log-lines.md)),
  takes every filter from the address and reads
  the store through a gate of two concurrent calls ([0106](decisions/0106-logs-view-address-as-the-view-bounded-search-pages-template-lines-by-normalization.md)),
  which runs them off the dispatcher of the live connection ([0236](decisions/0236-store-reads-of-the-views-leave-the-dispatcher-of-the-circuit-at-the-shared-gate.md)).
  The incidents view (`/incidents`, `/incidents/<number>`) lists bounded summaries of the stored incidents, shows one incident with
  charts read from the records of its window (which break at the gaps recorded in it,
  [0233](decisions/0233-incident-charts-break-at-recorded-gaps-with-a-point-every-series-lacks.md)), links every time to the logs of that moment and saves a note per incident through a
  form post with the antiforgery token; it reads through the same gate of two calls
  ([0107](decisions/0107-incidents-view-summaries-notes-per-incident-number-time-links-to-the-logs.md)).
  The history view (`/history`) draws up to eight chosen metrics over a range in one chart from the time-series query, each on its own
  scale with two drawn axes and the step's minimum, average and maximum in the legend, lists the events and the gaps of the range, each span with one cause ([0232](decisions/0232-the-gap-list-shows-a-backend-gap-only-where-no-more-specific-gap-explains-it.md)), and, for a clicked
  moment, shows the process and the connection snapshot closest to it from three bounded store reads of its own; everything it shows is in
  its address, and it reads through the same gate under a deadline of 10 seconds
  ([0221](decisions/0221-the-history-view-draws-every-metric-on-its-own-scale-with-two-axes-and-step-extremes-in-the-legend.md),
  [0222](decisions/0222-the-history-view-reads-the-moments-snapshots-and-the-metric-list-through-its-own-bounded-reads.md); rules: [History view](areas/web-ui-history-view.md)).
  The processes view (`/processes`) draws the memory and the CPU of the 10 top programs of one source and the rest as `Other programs` in
  two stacked charts, the history chart in a stacked mode, from the per-program rollups, so the charts reach back as far as those are kept;
  for a clicked moment it shows the process snapshot of the same source closest to it, and for two moments the comparison of their
  programs; its reads go through the same gate under a deadline of 10 seconds
  ([0224](decisions/0224-the-processes-view-stacks-program-rollups-on-the-history-chart-and-compares-programs-of-one-source.md); rules: [Processes view](areas/web-ui-processes-view.md)).
  The network view (`/network`) draws the sockets of one source per TCP state and per program in two stacked charts of the same kind, from
  the connection rollups, so the charts reach back as far as those are kept; it lists the 20 remote addresses with the highest average in
  an action of its own after the charts, and shows the listeners of the source's latest connection snapshot in the range, or the one closest
  to a clicked moment, with a listener marked `new` when the source's snapshot 24 to 48 hours older lacks it; its reads go through the same
  gate, each action under a deadline of 10 seconds
  ([0226](decisions/0226-the-network-view-stacks-connection-rollups-and-marks-listeners-new-against-an-inventory-a-day-older.md); rules: [Network view](areas/web-ui-network-view.md)).
  The services view (`/services`) shows, for a range of 30 days by default, the table of the tracked services with their availability (the time a recorded state holds, up to 1 hour 5 minutes, gaps and
  time beyond the cap counting as unknown) and restarts, MariaDB's availability from its status records, its memory budget against the RAM and three more charts, and the thread snapshots the agent
  recorded with the statements of the running threads. The status members are read through a covering index added by schema step 18 and folded in C# on the time-series query's steps, and
  the gaps of each collector are read and merged inside the read; the three sections are three actions through the same gate, each under a deadline of 10 seconds
  ([0227](decisions/0227-availability-is-the-time-a-recorded-state-holds-up-to-a-cap-and-gaps-are-unknown.md), [0228](decisions/0228-mariadb-status-members-are-indexed-and-folded-on-the-time-series-step-axis.md); rules: [Services view](areas/web-ui-services-view.md)).
  The overview page (`/`) shows the data freshness and a running backfill, the agent's spool, the latest state of every service
  unit, the latest key figures and the incidents; it reads through its own bounded store reads over the existing indexes, five calls
  through the same gate in turn, refreshes every 30 seconds over its live connection with a timer that skips overlaps and pauses
  while the connection is lost, and its refreshes do not extend the session
  ([0218](decisions/0218-the-overview-reads-latest-values-through-its-own-bounded-store-reads.md),
  [0219](decisions/0219-the-overview-refreshes-on-a-timer-that-skips-overlaps-and-pauses-while-disconnected.md),
  [0220](decisions/0220-a-circuit-showing-the-overview-does-not-extend-its-session.md); rules: [Overview page](areas/web-ui-overview.md)).
  The report page (`/report`) renders the forensics report from the same blocks the Markdown is written from, in the language of its address,
  lists the outages in pages of 50 and offers the Markdown as a download (`/report/markdown`); one report runs at a time across the service,
  under a deadline of 2 minutes, through the same gate
  ([0108](decisions/0108-report-page-one-block-model-outage-pages-by-rerun-language-in-the-address.md)).
- The backend's libraries, one project each with a test project under `tests/`
  ([0073](decisions/0073-backend-in-dotnet-10-with-blazor-agent-stays-go.md)):
  `Vandox.Core` (data model and validation, the wire decoder, configuration and secrets, safe file access, the
  log parser interface and registry, the line reader that bounds the line length, and the built-in parsers: the
  journal export, the MariaDB error log with its events, Dovecot's own log file, `syslog` and `kern.log` with their
  kernel report grouper and the time zone rules of year-less times, the Plesk panel log and the nginx, `sw-cp-server` and Apache error logs
  (found by content or by a configured path, unreadable lines kept as raw lines), the legacy `top`/`lsof` monitoring log (snapshots
  into metrics, process and connection snapshots), and the classification of Postfix and Dovecot lines; the log signatures, an embedded
  catalog, and the detector that matches them on stored log lines; the normalizer that turns a message into a log template; the
  incident model and the rules that build an incident from the records of its window; the analysis of the forensics report),
  `Vandox.Storage` (the SQLite database, see [Storage](areas/storage.md): schema, migrations, writing batches, queries, log search and
  the log template statistics) and
  `Vandox.Import` (reads a directory, archive or file as streams, detects the parser per file, hashes the
  content, writes the parsers' records in resumable batches and builds the summary)
  ([0069](decisions/0069-log-import-idempotent-per-file-content-hash-with-resumable-batches.md),
  [0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md),
  [0079](decisions/0079-log-parsing-and-import-in-the-backend-without-following-links.md)).
- `internal/` — the agent's Go packages: data model and the versioned wire encoder (see
  [wire format](areas/wire-format.md)), version information, agent configuration loading (see
  *Configuration*), command-line handling (`internal/cli`), start-up, logging and the watchdog loop (`internal/agent`), the collector scheduler (`internal/scheduler`), the live classification of log lines (`internal/logstages`), the self-metrics (`internal/selfstats`), the system metrics (`internal/sysstats`), the process collector (`internal/procstats`), the connection collector (`internal/connstats`) with the start-up probe of the socket mount (`internal/sockmount`), the systemd service collector (`internal/svcstats`) with its D-Bus client (`internal/sdbus`), the MariaDB collector with its protocol client (`internal/mariadb`), the journal file reader (`internal/journal`) with its test-only writer of journal files (`internal/journal/journaltest`), the kernel event collector (`internal/kernevents`), the log shipping collector (`internal/logship`) with its syslog line parser (`internal/syslogline`), its error log line parser (`internal/errorlogline`) and its bounded zstd decoder (`internal/zstdfield`), the agent's state file and its `state` job (`internal/agentstate`), the on-disk spool (`internal/spool`), the sender with its HTTP transport (`internal/sender`), the backup run check (`internal/backups`) and the systemd notification (`internal/sdnotify`). The model and the wire format exist twice, in Go
  (producer) and in C# (consumer); a golden batch produced by the Go encoder and decoded by the C# decoder keeps
  them in step ([0075](decisions/0075-wire-contract-pinned-by-golden-fixtures.md)).

Importing historical logs (including the legacy `top`/`lsof` log) and continuously shipping new log lines are
core parts of Vandox. The agent is written in Go, the backend in .NET; the repository holds both.

```mermaid
flowchart LR
    subgraph Server["Monitored server"]
        C[Collectors] --> SP[(On-disk spool)]
        SP --> SN[Sender]
    end
    subgraph NAS["vandoxd on the backend host"]
        IN[Ingest API] --> DB[(SQLite)]
        DB --> AN[Analysis]
        AN --> RU[Rules]
        RU --> TG[Telegram notifier]
        DB --> RP[Reports]
        RP --> TG
        DB --> UI[Web UI]
    end
    SN --> IN
    WIRE[Wire format: Go encoder, C# decoder] -.-> SN
    WIRE -.-> IN
```

Records: [0004](decisions/0004-own-project-instead-of-off-the-shelf-stack.md),
[0073](decisions/0073-backend-in-dotnet-10-with-blazor-agent-stays-go.md),
[0203](decisions/0203-two-language-toolchain-on-the-templates-shared-dotnet-rules.md),
[0013](decisions/0013-mariadb-access-via-unix-socket-process-privilege.md),
[0014](decisions/0014-log-import-is-a-core-component.md),
[0015](decisions/0015-mail-services-checked-not-mail-accounts.md),
[0019](decisions/0019-agent-reads-proc-instead-of-top-lsof.md),
[0027](decisions/0027-project-name-and-docker-image.md),
[0029](decisions/0029-hanging-collector-never-blocks-the-agent.md),
[0042](decisions/0042-wire-format-gzip-json-lines-standard-library.md),
[0043](decisions/0043-wire-format-major-minor-versioning.md),
[0044](decisions/0044-batch-validated-as-a-whole-agent-records-only.md),
[0084](decisions/0084-log-line-record-gets-an-optional-host-field.md),
[0110](decisions/0110-agent-runtime-frame-runner-per-collector-gaps-for-every-missed-sample.md),
[0136](decisions/0136-systemd-notification-by-hand-and-a-watchdog-gated-on-the-collector-runners.md),
[0137](decisions/0137-agent-log-as-text-lines-on-standard-error-with-the-journals-priority-prefix.md),
[0115](decisions/0115-connection-collector-proc-net-tables-regular-and-full-snapshots-in-one-record-kind.md),
[0143](decisions/0143-new-listener-check-against-the-last-inventory-bounded-privileged-ports-first.md),
[0144](decisions/0144-socket-owners-from-fdinfo-on-the-socket-mount-the-agent-learns-at-its-start.md),
[0145](decisions/0145-fdinfo-lines-accepted-in-the-range-the-kernel-prints-them.md),
[0146](decisions/0146-socket-uid-from-the-tables-uid-column-lowest-uid-and-mixed-uids-per-endpoint.md),
[0147](decisions/0147-a-known-endpoint-whose-socket-uid-changes-is-reported-as-a-changed-listener.md),
[0148](decisions/0148-agent-marks-its-first-snapshot-after-a-start-and-what-its-listener-list-holds.md),
[0117](decisions/0117-systemd-collector-hand-written-d-bus-client-one-connection-per-run.md),
[0150](decisions/0150-unit-states-polled-and-recorded-on-change-after-a-lost-sample-and-hourly.md),
[0118](decisions/0118-mariadb-collector-hand-written-client-captured-statements.md),
[0151](decisions/0151-a-refused-mariadb-login-is-recorded-as-not-answering-with-its-error-code.md),
[0152](decisions/0152-mariadb-exposure-counted-from-the-kernels-tcp-tables-not-from-bind-address.md),
[0119](decisions/0119-kernel-messages-from-the-binary-journal-files-read-in-pure-go-without-decompression.md),
[0153](decisions/0153-a-kill-is-timed-by-its-receipt-corrected-for-the-kernel-clocks-drift.md),
[0154](decisions/0154-the-journal-reader-reads-the-compact-layout-chosen-per-file-from-the-headers-flag.md),
[0120](decisions/0120-oom-kill-triggers-extra-process-and-connection-snapshots.md),
[0155](decisions/0155-the-kernel-journal-position-is-committed-only-after-a-kept-run-with-a-re-read-cap.md),
[0156](decisions/0156-one-agent-state-file-in-the-spool-directory-written-by-a-state-job.md),
[0157](decisions/0157-boots-recognized-from-the-saved-boot-id-previous-uptime-from-the-saved-uptime.md),
[0158](decisions/0158-backup-runs-as-a-record-kind-of-their-own-recognized-by-process-rules.md),
[0159](decisions/0159-boot-and-backup-run-changes-reach-the-state-only-once-their-run-is-kept.md),
[0121](decisions/0121-log-shipping-decodes-zstd-journal-items-with-a-bounded-library-decoder.md),
[0160](decisions/0160-log-shipping-keeps-a-journal-position-per-seqnum-id.md),
[0161](decisions/0161-log-shipping-commits-its-positions-when-the-scheduler-keeps-a-run.md),
[0162](decisions/0162-configured-log-files-are-opened-through-a-link-free-walk.md),
[0163](decisions/0163-the-state-file-keys-a-configured-log-file-by-the-sha-256-of-its-path.md),
[0164](decisions/0164-error-logs-are-shipped-with-an-operator-named-format-and-a-go-port-of-the-imports-grammars.md),
[0165](decisions/0165-error-logs-the-agent-cannot-read-get-a-documented-grant-by-hand-not-a-new-right.md),
[0166](decisions/0166-a-log-line-dated-after-its-runs-start-never-moves-the-files-bookkeeping-times.md),
[0167](decisions/0167-live-log-lines-are-classified-by-a-go-port-of-the-imports-stages-in-the-agent.md),
[0168](decisions/0168-open-log-groups-are-sent-at-a-clean-stop-and-a-holding-source-is-saved-at-its-oldest-held-line.md),
[0169](decisions/0169-a-renamed-log-file-whose-read-keeps-failing-is-given-up-after-150-kept-runs.md),
[0170](decisions/0170-log-shipping-drop-patterns-are-bounded-by-their-compiled-size.md),
[0123](decisions/0123-agent-spool-in-uncompressed-segment-files-with-checksummed-frames-and-a-bounded-file-count.md),
[0171](decisions/0171-a-fresh-spool-starts-its-sequence-numbers-above-a-clock-bound.md),
[0172](decisions/0172-the-spool-keeps-a-bounded-number-of-acknowledged-ranges.md),
[0173](decisions/0173-the-spool-opens-its-files-relative-to-its-directorys-descriptor.md),
[0174](decisions/0174-spool-file-sizes-add-up-saturating-and-a-saturated-sum-is-no-room.md),
[0175](decisions/0175-the-state-file-syncs-the-spool-before-every-save.md),
[0124](decisions/0124-ingest-request-one-batch-per-post-acknowledged-by-status-alone.md),
[0125](decisions/0125-sender-with-a-live-and-a-backfill-stream-over-one-shared-backoff.md),
[0176](decisions/0176-the-sender-gives-up-refused-records-one-by-one-with-a-recorded-gap-at-a-bounded-rate.md),
[0126](decisions/0126-the-ingest-token-is-bound-to-one-configured-agent-id.md),
[0177](decisions/0177-ingest-is-bounded-by-two-slots-through-the-commit-and-a-free-space-floor-not-a-rate-cap.md),
[0178](decisions/0178-a-full-ingest-listener-evicts-the-oldest-connection-that-has-not-passed-the-token-check.md),
[0179](decisions/0179-ingest-writes-end-only-at-the-shutdown-deadline-and-are-drained-before-the-store-closes.md),
[0127](decisions/0127-backend-host-needs-tailscale-in-tun-mode-ingest-port-on-a-required-bind-address.md),
[0128](decisions/0128-csharp-decoder-reads-the-gzip-framing-itself-to-match-the-go-decoder.md).

## Data flow

The agent collects data and writes it to its spool, then sends it in batches over Tailscale to the ingest
API. The backend stores the batches in SQLite; when it stores an agent's connection snapshots it also compares the first one after
an agent start with the agent's previous one, so a listener that opened while the agent was stopped is found
([0116](decisions/0116-listeners-across-agent-starts-compared-when-stored.md)). Analysis, rules, the web UI and Telegram work from the stored
data. Detection, incident reconstruction and alerting are deterministic (rules, thresholds, log signatures);
AI is optional and only used to write the nightly report, which is sent at 06:00, or as soon as the backfill
has completed if the backend host was off at that time. The first release (v0.1.0) is the forensics release:
log import, storage, outage incidents, the forensics report and the web views, working from imported logs; the agent
with its spool and backfill and the ingest API follow in v0.2.0, and alerting, the nightly report and remote actions
build on them.

```mermaid
flowchart LR
    A[vandox-agent] -- "batches over Tailscale" --> I[Ingest API]
    I --> D[(SQLite)]
    D --> AN[Analysis]
    D --> R[Rules]
    D --> W[Web UI]
    AN --> R
    R --> T[Telegram]
```

The log import is a second path into the same database. `vandoxd import <path>` reads a directory, an archive or a
file as streams in two passes (list and hash, then write in bounded batches through the storage layer), next to the
service in the same container. Imported records have origin `import`; they are never live, so they never raise an
alert ([0022](decisions/0022-backfill-detection-and-live-only-alerts.md)). The accepted input, the limits, the
repeatable-import rules, the parser contract and the output are in [Log import](areas/log-import.md).

Incident reconstruction works on the stored data. `vandoxd incidents` runs the signature detector over every stored log
line and the agent's kernel events, merges OOM kills whose windows (configurable before and after a kill) overlap into one incident, builds each
incident's timeline (the agent's recorded gaps included) and structured cause hypothesis from the records of its window and stores it in its own transaction,
matched to the stored incidents by overlapping windows, so a re-run after a further import updates incidents instead of
duplicating them. The running service builds incidents as well: a hosted service (`LiveIncidentService`) runs a pass every 30
seconds off the request path, reads the agent's records stored since the previous pass through a record-ID cursor, and rebuilds
only the ranges they touch with the same reconstruction, so an incident exists within about a minute of its kill; each incident is
marked live or detected after the fact from the stored live classification, and nothing alerts. An import and the data stored before
the upgrade still need `vandoxd incidents`. The rules are in [Incidents](areas/incidents.md)
([0096](decisions/0096-outage-incidents-rebuilt-from-stored-data-merged-by-overlapping-windows.md),
[0229](decisions/0229-the-service-builds-incidents-from-the-agent-records-of-each-pass-and-marks-them-live-or-after-the-fact.md),
[0230](decisions/0230-the-reconstruction-reads-the-agents-kernel-events-as-kills-and-boots-and-its-gap-records-into-the-timeline.md)).

The forensics report works on the stored data as well and stores nothing. `vandoxd report` reads every stored log line (observed
hours and boots), every process snapshot (backups, panel memory, memory consumers) and every stored incident (twice, one at a time),
and reads the stored listener comparisons (the new and changed listeners after an agent start and the agent's own), without decoding a snapshot,
keeps only capped series, compares the share of outages with a time of day, a backup, a boot or high panel memory against the share
of observed hours with it, and writes the result in English or German as Markdown to standard output, all times in UTC; the web UI's
report page runs the same passes and shows the same content. The rules
are in [Forensics report](areas/forensics-report.md) and [Listener changes](areas/listener-changes.md)
([0100](decisions/0100-forensics-report-as-markdown-from-vandoxd-report.md),
[0101](decisions/0101-forensics-rules-share-of-outages-against-observed-hours-binomial-tail.md),
[0102](decisions/0102-report-language-from-a-flag-english-default-text-tables-in-code.md),
[0108](decisions/0108-report-page-one-block-model-outage-pages-by-rerun-language-in-the-address.md),
[0116](decisions/0116-listeners-across-agent-starts-compared-when-stored.md),
[0149](decisions/0149-new-listeners-section-capped-per-finding-kind-changed-endpoints-without-command.md)).

Records: [0006](decisions/0006-agent-connects-outbound-only.md),
[0007](decisions/0007-sqlite-with-fts5-no-external-database.md),
[0008](decisions/0008-deterministic-detection-and-alerting.md),
[0012](decisions/0012-agent-never-contacts-telegram.md),
[0020](decisions/0020-analysis-before-alerting-forensics-release.md),
[0024](decisions/0024-nightly-report-timing.md),
[0069](decisions/0069-log-import-idempotent-per-file-content-hash-with-resumable-batches.md),
[0079](decisions/0079-log-parsing-and-import-in-the-backend-without-following-links.md),
[0072](decisions/0072-vandoxd-import-sub-command-output-and-exit-codes.md),
[0085](decisions/0085-syslog-time-zone-from-import-time-zone-with-embedded-tzdb.md),
[0086](decisions/0086-system-log-parsers-generic-syslog-claim-and-grouped-kernel-reports.md),
[0088](decisions/0088-mariadb-error-log-entries-by-content-and-lifecycle-events-in-log-line.md),
[0091](decisions/0091-mail-lines-classified-in-the-syslog-and-journal-parsers.md),
[0092](decisions/0092-error-logs-by-content-or-configured-path-unreadable-lines-kept-raw.md),
[0093](decisions/0093-legacy-monitoring-log-snapshots-by-header-zone-and-whole-snapshot-validity.md),
[0094](decisions/0094-log-signatures-embedded-yaml-linear-patterns-on-stored-lines.md),
[0095](decisions/0095-log-templates-token-rules-statistics-in-the-write-path-usual-level-from-covered-hours.md),
[0096](decisions/0096-outage-incidents-rebuilt-from-stored-data-merged-by-overlapping-windows.md),
[0100](decisions/0100-forensics-report-as-markdown-from-vandoxd-report.md),
[0101](decisions/0101-forensics-rules-share-of-outages-against-observed-hours-binomial-tail.md),
[0102](decisions/0102-report-language-from-a-flag-english-default-text-tables-in-code.md).

## Network

The rules for the transport, the web UI exposure and the MariaDB access are in [Network and security model](areas/network-and-security-model.md).

The agent connects outbound only and never listens on a port. It sends to the ingest port published on the
backend host's tailnet address; `vandoxd` does not embed Tailscale. The Tailscale ACL allows the monitored server to
reach only that port and nothing else. The web UI is reachable in the home LAN only and requires a login;
TLS for it is terminated by a reverse proxy in front of the container (e.g. the NAS's built-in one), while the ingest path bypasses the proxy and is
encrypted by Tailscale. Telegram is contacted only by the backend, never by the agent.

The compose file `deploy/backend/docker-compose.yml` publishes the web port on `127.0.0.1` by default, for the
reverse proxy on the same host. This is defense in depth, not the access control: depending on the Docker
Engine version and the host firewall, hosts on the LAN may reach a published container port directly, so the
web login is the boundary. The login uses one administrator password stored as an argon2id hash, sessions that live only in the
service's memory, and a cookie that carries just a protected reference to its session; failed sign-ins are limited per client and
overall. The service trusts `X-Forwarded-For` and `X-Forwarded-Proto` only from the addresses in `web.trusted_proxies` (default:
none) and never takes the peer address as proof of having passed the proxy; the operator guide for the proxy is
[REVERSE_PROXY.md](REVERSE_PROXY.md) and the rules are in [Web login](areas/web-login.md). The compose file publishes the ingest port
on the address in the required variable `INGEST_BIND_ADDRESS`, the backend host's tailnet address; the backend host therefore runs
Tailscale in TUN mode, where that address is a host interface (userspace-networking mode is not supported). That binding is defense in
depth as well: LAN hosts may reach the ingest port on the tailnet address, and the token is the boundary
([0060](decisions/0060-compose-file-port-bindings-volumes-and-memory-limit.md),
[0127](decisions/0127-backend-host-needs-tailscale-in-tun-mode-ingest-port-on-a-required-bind-address.md)).

```mermaid
flowchart LR
    subgraph Internet["Internet / server"]
        AG[vandox-agent]
        TGA[Telegram API]
    end
    subgraph Tailnet["Tailnet"]
        ING["Backend host tailnet address : ingest port"]
    end
    subgraph LAN["Home LAN"]
        BR[Browser] -- "HTTPS, login" --> RP[Reverse proxy, TLS]
        RP --> UI[vandoxd web UI]
        ING --> BE[vandoxd]
        BE -- "outbound" --> TGA
    end
    AG -- "outbound only, ACL: ingest port" --> ING
```

Records: [0010](decisions/0010-tailscale-with-strict-acl.md),
[0016](decisions/0016-web-ui-in-home-lan-with-login.md),
[0017](decisions/0017-ingest-via-tailnet-address-and-published-port.md),
[0023](decisions/0023-tls-through-a-reverse-proxy.md),
[0103](decisions/0103-web-login-server-side-sessions-static-login-page-circuits-bound-to-session.md),
[0104](decisions/0104-argon2id-password-hash-konscious-strict-phc-form-hash-password-command.md),
[0105](decisions/0105-forwarded-headers-only-from-trusted-proxies-failed-logins-locked-per-client-and-capped.md),
[0127](decisions/0127-backend-host-needs-tailscale-in-tun-mode-ingest-port-on-a-required-bind-address.md).

## Offline behavior and backfill

The rules for live data, alerts and the nightly report are in [Detection, alerts and reports](areas/detection-and-reports.md).

The backend host runs 24/7 but is sometimes switched off at night (typically 22:00–09:00) a few times a year. While
the backend is unreachable the agent keeps collecting and spools at least 7 days on disk. When the backend
is reachable again it sends current data first, then backfills the spool chronologically and throttled: a live and a backfill
stream share one backoff, so current data never waits behind the backlog, and only the backfill is limited to
`backend.backfill_bandwidth` ([Agent sending](areas/agent-sending.md)). The spool counts a record as delivered only after a `2xx` answer,
which the backend sends after its commit ([Ingest endpoint](areas/ingest-endpoint.md)), or once a record the backend
refused on its own was replaced by a recorded gap.
Every agent record carries a sequence number from a persistent per-agent counter, and every batch the
agent's ID; a batch is identified by the agent ID and the sequence numbers of its records, so a resend is
idempotent (the backend stores each agent ID and sequence number once) and the backend can detect gaps. `vandoxd` classifies every record as live or backfilled when it stores it: a record is live when its capture time, corrected by the agent's
clock offset that the backend measures from caught-up `self` samples (the agent sends none), lies within an allowance of the receive time
and no open sequence gap of the agent lies below its number. The backend keeps the agent's sequence gaps and time gaps (open, closed or final: an
unfilled jump becomes final after 5 minutes without a record arriving into it) as rows of its own, in the batch's transaction. Alert rules are evaluated on live data only, and backfilled data is stored and
analyzed but never alerts ([Detection, alerts and reports](areas/detection-and-reports.md), *Live data and backfill*). The nightly report waits for the backfill if the backend host was off at 06:00. Data that is
nevertheless lost (agent stopped, spool full, collector timed out) is recorded as a gap, so there are no
data gaps unless explicitly recorded.

Records: [0022](decisions/0022-backfill-detection-and-live-only-alerts.md),
[0130](decisions/0130-live-or-backfilled-is-decided-at-write-time.md),
[0180](decisions/0180-sequence-and-time-gaps-are-stateful-rows-that-become-final-after-a-quiet-wait.md),
[0181](decisions/0181-the-agents-clock-offset-is-measured-from-caught-up-self-samples.md),
[0024](decisions/0024-nightly-report-timing.md),
[0028](decisions/0028-data-gaps-are-always-recorded.md),
[0044](decisions/0044-batch-validated-as-a-whole-agent-records-only.md),
[0045](decisions/0045-batch-identified-by-agent-id-and-record-sequence-numbers.md),
[0046](decisions/0046-batch-header-describes-the-capture-context.md),
[0123](decisions/0123-agent-spool-in-uncompressed-segment-files-with-checksummed-frames-and-a-bounded-file-count.md),
[0171](decisions/0171-a-fresh-spool-starts-its-sequence-numbers-above-a-clock-bound.md),
[0172](decisions/0172-the-spool-keeps-a-bounded-number-of-acknowledged-ranges.md),
[0124](decisions/0124-ingest-request-one-batch-per-post-acknowledged-by-status-alone.md),
[0125](decisions/0125-sender-with-a-live-and-a-backfill-stream-over-one-shared-backoff.md),
[0176](decisions/0176-the-sender-gives-up-refused-records-one-by-one-with-a-recorded-gap-at-a-bounded-rate.md).

## Storage and retention

`vandoxd` stores everything in SQLite with the FTS5 extension for log search, in WAL mode, and keeps it bounded with the
retention periods below. The database is the file `vandox.db` in `storage.directory`, created with mode 0600, opened through
`Microsoft.Data.Sqlite` with its bundled SQLite (FTS5 included, no system library needed): one writer connection
with `BEGIN IMMEDIATE`, a pool of query-only readers, WAL and `synchronous=FULL`
([0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md), which carries the Go storage rules over). The storage directory is not created (a missing mount must not be hidden), and a
symbolic link in place of the database or its `-wal`/`-shm` files is refused.

Implemented by `src/Vandox.Storage`:

- **Schema** ([0063](decisions/0063-storage-schema-records-table-typed-metric-and-log-tables-json-payloads.md)):
  one `records` table holds the metadata of every record (kind, origin, source, agent ID, sequence number,
  capture and receive time as nanoseconds since the Unix epoch, boot ID, clock offset). Metrics and log lines
  have typed tables (`metrics`, `log_lines`) keyed by the record ID; every other kind keeps its payload as a
  JSON document in `records.data`. A partial unique index on (agent ID, sequence number) for origin `agent`
  makes a resent record a no-op that never overwrites the stored one; imported and backend records are not
  deduplicated (an import is made idempotent per file content, see below). Capture times are storable between 1677-09-21 and 2262-04-11 and sequence numbers up to
  2^63 - 1. The schema version is 18 (step 18 adds the covering partial index `records_mariadb_status` over the members of the `mariadb_status` records).
- **Migrations** ([0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md)): at
  start-up every step above the stored `meta.schema_version` runs in its own transaction; a database with a
  newer version is refused. Schema version 3 adds the table `import_files`, version 4 the column `log_lines.host`, version 5 the column `log_lines.event`, version 6 the head key and the continuation point of `import_files`, version 7 the line hashes (`import_line_hashes`) and the import attempts of `import_files`, version 8 the log template statistics, version 9 the table `incidents`, version 10 the table `incident_notes`, version 11 the listener marks and comparisons, version 12 the `live` column and the agent timeline tables (streams, clock samples, sample times, gaps), version 13 the changed-listener columns, version 14 the rollup tables, the retention holds and the indexes the removal uses, version 15 the covering index of the service records the time-series query reads, version 16 the per-program rollup tables of process snapshots and the index `records_process_fold`, version 17 the connection rollup tables of connection snapshots with their trim indexes and the index `records_connection_fold`, version 18 the covering index `records_mariadb_status` of the status records of MariaDB (details in [Storage](areas/storage.md), *Migration steps*).
- **Imports** ([0069](decisions/0069-log-import-idempotent-per-file-content-hash-with-resumable-batches.md)):
  `import_files` holds one row per imported file content (SHA-256 of the decompressed content, size, the name
  and modification time the parser got, the source type, the number of records stored so far and whether the
  import is complete). A batch with an import step advances the row in the same transaction as its records, as
  a compare-and-set on the expected count, so an interrupted import resumes where it stopped and two runs of
  the same content never store it twice. A content that starts with a completely imported one (a log that grew
  between two copies) is continued when its format is framed by lines only (syslog, MariaDB error log, Dovecot log, the Plesk and web server error logs, the legacy monitoring log; never a
  journal export): only the part after it is stored, and the row keeps where it continued. The store keeps a short
  hash of every imported content at each of its line ends. With these, an older copy whose content is the start of
  a completely imported one, imported after it, is recognized as contained, and nothing of it is stored.
  Records do not reference their file; imports are idempotent per file content, not per record.
- **Log templates** ([0095](decisions/0095-log-templates-token-rules-statistics-in-the-write-path-usual-level-from-covered-hours.md)):
  the write path normalizes every stored log line into a template and counts it, in the same transaction, per source, program and
  template (first and last seen, count per UTC hour) and per source and hour; queries return the template of a line, its hourly counts,
  the templates new in a range and the hours above a template's usual level, taken only from hours in which the source logged. After an
  upgrade from schema version 7 or a change of the normalization rules, `vandoxd templates` replaces the statistics with ones counted
  from the stored lines, in bounded transactions next to the write path. The rules are in
  [Log templates](areas/log-templates.md), the rebuild in [Storage writing](areas/storage-writing.md).
- **Incidents** ([0096](decisions/0096-outage-incidents-rebuilt-from-stored-data-merged-by-overlapping-windows.md)):
  one row per incident with its window, its first kill, its number of kills and the incident itself as a JSON document; numbers
  are never reused. Saving an incident takes over the oldest stored incident whose window overlaps it, merges the other
  overlapping ones into it and leaves an unchanged one untouched. The notes of incidents are rows of their own, one per incident
  number they were written for; a merge moves the notes of the merged incidents to the kept one in its transaction
  ([0107](decisions/0107-incidents-view-summaries-notes-per-incident-number-time-links-to-the-logs.md)). The rules are in [Storage writing](areas/storage-writing.md).
- **Connections** ([0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md)): one writer connection (immediate transactions, one batch per transaction) and a pool
  of query-only readers, in WAL mode with `synchronous=FULL`, so a committed batch is durable and reads (and
  `/healthz`) do not wait for a write.
- **Log search** ([0066](decisions/0066-log-search-takes-literal-terms-only.md)): the FTS5 index of the log
  messages is filled by the write path in the same transaction, so a line is searchable when it is committed.
  The search text is taken as literal terms only (no FTS5 operators, bounded length and term count). The cost
  of a search grows with the stored lines that contain its terms, so callers bound it with a deadline, which interrupts
  the running statement on the reader connection ([0097](decisions/0097-reader-statements-interrupted-by-a-progress-handler-bound-to-the-token.md)).
  The logs view does not use this search directly: it searches in bounded pages, from the full-text index when the words match fewer
  than a cap of rows and otherwise by a time-ordered scan of at most a fixed number of lines, and finds a template's lines by
  normalizing the candidates its words select ([0106](decisions/0106-logs-view-address-as-the-view-bounded-search-pages-template-lines-by-normalization.md);
  rules in [Log search and exploration](areas/log-exploration.md), *Log exploration*).
- **Interfaces** ([0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md)):
  `IRecordWriter`, `IRecordReader` (with a keyset on the record ID for paging), `ILogSearcher`, `ILogExplorer` (the logs view), `ILogTemplateReader`,
  `IImportTracker`, `IIncidentStore`, `ILiveIncidentStore` (the live incident pass: its cursor, the touches of the agent's records above it and the windows of the stored incidents) and `IIncidentBrowser` (the incidents view: summaries, one incident, notes), `IRetentionStore` (the retention job: fold, kill scan, removal, holds), `IMaintenanceStore` (the maintenance service and `vandoxd compact`: the checked copy into a backup file, the vacuum steps and checkpoint, the stale staging files), `IRollupReader` (the rollup buckets of a series), `IProgramRollupReader` (the top programs of a source per step and the sources with program rollups), `IConnectionRollupReader` (the states and top programs of a source per step, its top remote addresses and the sources with connection rollups, for the network view), `ITimeSeriesReader` (the reads of the time-series query), `IOverviewReader` (the latest values of the overview page), `IHistoryReader` (the metric list and the snapshot closest to a moment, of any source or of one, and the latest snapshot of a source in a range, for the history, the processes and the network view), `IServiceHistoryReader` (the availability of the units over a range) and `IMariaDbHistoryReader` (the status steps, the thread snapshots of a range, the closest one and one snapshot's threads), the last two for the services view; a consumer that depends on the store's semantics is tested against the real store.
- **Write throughput** ([0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md)):
  measured by a benchmark, see [`BENCHMARKS.md`](BENCHMARKS.md).

Retention is the backend's own job ([Retention and rollups](areas/retention.md)); the periods are options (`retention.*`) with these defaults:

| Data | Retention (default) |
| ---- | --------- |
| Raw data (metric values) | 30 days |
| 5-minute rollups | 1 year |
| Hourly rollups (and the template statistics) | 3 years |
| Incidents | unlimited |
| Logs | 90 days |
| Process, connection and MariaDB status snapshots | 30 days |
| Events (OOM kills, boots, service states, backup runs, gaps, listener findings) | 3 years |
| Imported data | kept |
| Windows of agent `kernel_event` OOM kills | kept as long as their incident |

Removal frees space inside `vandox.db`; the volume gets it back only in incremental vacuum mode, where the maintenance service's vacuum passes release the free pages in bounded steps ([0212](decisions/0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md), [0235](decisions/0235-free-pages-are-returned-by-incremental-vacuum-in-bounded-steps-and-an-existing-database-converts-only-through-vandoxd-compact.md)). New databases start in that mode; an existing one converts through `vandoxd compact`. Backups follow [0234](decisions/0234-backups-are-made-with-vacuum-into-a-staging-file-in-the-storage-directory-and-copied-into-an-exclusively-created-file.md).

Log data is stored as it is, without pseudonymization: it is the operator's own server and the data stays in
the home network.

Records: [0007](decisions/0007-sqlite-with-fts5-no-external-database.md), [0208](decisions/0208-metric-rollups-are-folded-from-new-rows-by-record-id-never-recomputed-from-raw.md), [0223](decisions/0223-process-snapshots-are-folded-into-per-program-buckets-beside-a-source-total.md), [0225](decisions/0225-connection-snapshots-are-folded-into-per-state-program-and-address-buckets-ended-buckets-trimmed.md), [0209](decisions/0209-retention-removes-by-capture-time-per-kind-imports-kept-events-kept-three-years.md), [0210](decisions/0210-data-in-the-windows-of-the-agents-kernel-oom-kills-is-kept-as-long-as-their-incident.md), [0211](decisions/0211-a-resent-record-whose-stored-copy-was-removed-is-not-stored-again.md), [0212](decisions/0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md), [0213](decisions/0213-agent-sample-times-follow-the-raw-period-below-a-floor-that-opens-no-time-gap.md), [0234](decisions/0234-backups-are-made-with-vacuum-into-a-staging-file-in-the-storage-directory-and-copied-into-an-exclusively-created-file.md), [0235](decisions/0235-free-pages-are-returned-by-incremental-vacuum-in-bounded-steps-and-an-existing-database-converts-only-through-vandoxd-compact.md),
[0021](decisions/0021-no-pseudonymization-of-log-data.md).

## Remote actions (later)

The rules for the Telegram bot and for remote actions are in [Notification and remote actions](areas/notification-and-remote-actions.md).

Remote actions are not part of v0.1.0. They exist only as signed commands that reference an action from a
fixed list configured locally on the monitored server, and only after the user has confirmed them. The agent
pulls the commands from the backend and verifies the signature before executing; commands are never pushed
to the server.

Records: [0006](decisions/0006-agent-connects-outbound-only.md),
[0009](decisions/0009-remote-actions-as-signed-commands.md).

## Configuration

Both binaries are configured through one strictly parsed YAML file each (`/etc/vandox/agent.yaml`,
`/etc/vandox/vandoxd.yaml`; commented examples under `deploy/agent/` and `deploy/backend/`) and, for secrets only,
`VANDOX_*` environment variables or `*_FILE` files. Each binary implements the rules in its own language:
`internal/config` (Go) for the agent and `Vandox.Core.Configuration` (C#) for the backend
([0078](decisions/0078-configuration-and-secrets-in-the-backend-with-yamldotnet.md)). `vandoxd` loads its
configuration at start-up, and so does the agent (`LoadAgent`). The rules, the options and the
error behavior are in [Configuration and secrets](areas/configuration-and-secrets.md) and
[Configuration options](areas/configuration-options.md).

## Security model

The agent and the backend communicate only over a private Tailscale network. The agent connects outbound
only and never listens on a port, and the Tailscale ACL lets the monitored server reach only the ingest port
on the backend host. The ingest endpoint accepts only the agent token, compared in constant time, for the one agent ID in
`ingest.agent_id`; it bounds what one request costs in memory and time and stops writing below the free-space floor, so a token holder
cannot exhaust the backend's memory or fill its data volume
([0126](decisions/0126-the-ingest-token-is-bound-to-one-configured-agent-id.md), [0177](decisions/0177-ingest-is-bounded-by-two-slots-through-the-commit-and-a-free-space-floor-not-a-rate-cap.md)). The web UI is protected by a login (argon2id password hash, server-side sessions, antiforgery tokens, limited
failed sign-ins) and runs behind a reverse proxy whose forwarded headers are trusted only from `web.trusted_proxies`
([Web login](areas/web-login.md)). The Telegram token
exists only on the backend host. The agent reads MariaDB over the local socket as the user `vandox-agent`, identified
via `unix_socket` and granted only `PROCESS`. Log data is not pseudonymized. Secrets are never logged. The agent runs as the
dedicated user `vandox-agent`, never as root, with only the groups and capabilities that its installation files under `deploy/agent/` list: the unit `vandox-agent.service` and the scripts `install.sh` and `uninstall.sh`, which also limit the unit to tailnet addresses and localhost with `IPAddressAllow=` ([record 0183](decisions/0183-the-agent-unit-allows-only-localhost-and-the-tailnet-ranges-as-addresses.md)); the agent's sender also binds every non-loopback connection to the interface `tailscale0`, so nothing leaves through another interface while Tailscale is down ([record 0134](decisions/0134-sender-binds-non-loopback-connections-to-the-tailnet-device.md)); `backend.url` takes only an IP address, so no name answer chooses where the token goes ([record 0192](decisions/0192-backend-url-names-the-backend-by-ip-address-host-names-are-refused.md))
and, from v0.6.0, a polkit rule that allows restarting only the configured units. The one capability it
needs to read other users' processes (`CAP_SYS_PTRACE`) is the only one in its bounding set, so its systemd unit denies the process-attach
system calls and `process_madvise`, grants no write-side capability and keeps every other capability out of the bounding set. Three barriers
stop the write vectors examined: (a) DAC plus the bounding set (the missing `CAP_DAC_OVERRIDE` stops a write open of another user's
`/proc/<pid>/mem`, the missing `CAP_DAC_READ_SEARCH` the open of `/proc/<pid>/fd/<n>`), (b) the system-call filter, which does not stop an
`openat` or `pwrite`, and (c) the kernel, behind the filter, with its `CAP_SYS_NICE` requirement and its refusal of destructive advice on another
process for `process_madvise` (version-dependent, defence in depth). A compromised agent cannot use its capability to write into another
user's process or file, or to run code as another user, except through a file whose own mode grants the agent's user, its groups (`adm`,
`systemd-journal`) or others write (accepted residual, record 0122): it follows other processes' `/proc/<pid>/cwd` and `/proc/<pid>/root` links
(and their `task/<tid>/` variants, the `root` link also into other mount namespaces such as a container's) to such files even below a closed
directory that contains another process's working or root directory, and its `/proc/<pid>/exe` link (and `task/<tid>/exe`) to that process's
executable file, readable or writable as its own mode allows, a write there reaches another user's process memory where that process
maps the file `MAP_SHARED` and runs code as another user where that user executes the file or reads it as a script or configuration; it reads
the ptrace-checked `/proc` files whose mode allows it, not another user's `mem` or `environ` and not `/etc/shadow`, and credentials it reads
may still lead to root through other services (password reuse, Plesk or MariaDB administration)
([0030](decisions/0030-agent-runs-unprivileged-with-named-capabilities.md),
[0122](decisions/0122-cap-sys-ptrace-alone-cannot-write-another-users-process-memory-through-proc-pid-mem-or-fd.md)). The Telegram bot sends to and
accepts updates only from allowlisted users in their private chats
([0031](decisions/0031-telegram-user-allowlist.md)). Secrets come only from environment variables or Docker
secrets ([0032](decisions/0032-secrets-only-from-environment-or-docker-secrets.md)). The only release
credential, the Docker Hub token, is readable only by the tag-triggered publish job and limited to pushing
`networlddev/vandox` ([0037](decisions/0037-releases-version-tag-plain-tooling-and-attested-artifacts.md)). The OIDC
signing permission exists only in the secret-free `attest` job
([0037](decisions/0037-releases-version-tag-plain-tooling-and-attested-artifacts.md)). Kept
in sync with `SECURITY.md` and the *Security areas* in `.squad/project.md`.

Records: [0006](decisions/0006-agent-connects-outbound-only.md),
[0010](decisions/0010-tailscale-with-strict-acl.md),
[0013](decisions/0013-mariadb-access-via-unix-socket-process-privilege.md),
[0021](decisions/0021-no-pseudonymization-of-log-data.md),
[0030](decisions/0030-agent-runs-unprivileged-with-named-capabilities.md),
[0031](decisions/0031-telegram-user-allowlist.md),
[0032](decisions/0032-secrets-only-from-environment-or-docker-secrets.md),
[0037](decisions/0037-releases-version-tag-plain-tooling-and-attested-artifacts.md).

## Deployment

The agent is released as a binary for the monitored server, the backend as a Docker image published on
Docker Hub as `networlddev/vandox` ([0027](decisions/0027-project-name-and-docker-image.md)). See the
*Versioning and releases* section in [`CONTRIBUTING.md`](CONTRIBUTING.md).

- The agent binary `vandox-agent-linux-amd64`, the install bundle `vandox-agent-install-<version>.tar.gz` (the install and uninstall scripts, the unit, the example configuration, the MariaDB scripts, `VERSION` and the binary's checksum; built reproducibly and attested, [record 0131](decisions/0131-the-agents-install-scripts-unit-and-files-reach-the-server-as-an-install-bundle-released-with-the-binary.md)) and `SHA256SUMS` (the bundle's and the binary's line) are GitHub release assets.
- The image is built from `deploy/backend/Dockerfile` (the .NET SDK image publishes the application onto the
  chiseled ASP.NET runtime image, [0041](decisions/0041-backend-image-chiseled-runtime-base-images-pinned-by-digest.md)) and runs as UID 65532.
  The builder and runtime base images are pinned by digest: each `FROM` names an image and a digest from
  build arguments, and the tag is kept in a separate build argument and in the image's OCI base-image
  labels. The release build sets none of these arguments. The digests are refreshed by hand in a pull
  request, a weekly workflow reports a stale digest as an issue, and a script checks that the builder and runtime tags name the
  .NET version of the target framework.
- The image has a `HEALTHCHECK` that runs `dotnet /app/vandoxd.dll -healthcheck` (the chiseled image has no shell or curl),
  ships an empty `/data` owned by UID 65532 so that a new named volume is writable, and declares no `EXPOSE`
  ([0059](decisions/0059-healthz-checks-the-database-and-the-binary-is-the-health-probe.md)). The compose file
  `deploy/backend/docker-compose.yml` runs it with a data volume, a read-only root file system, dropped
  capabilities and a memory limit; CI starts the image from it
  ([0072](decisions/0072-vandoxd-import-sub-command-output-and-exit-codes.md),
  [0060](decisions/0060-compose-file-port-bindings-volumes-and-memory-limit.md)).
- Releases are built by `.github/workflows/release.yml` only when a GitHub release with a SemVer tag on `main` is
  published on the web page, which creates the tag. Only the repository admin may create these tags (tag
  ruleset), and the workflow checks that the tagged commit is on `main`; a failed run turns the release back
  into a draft.
- Release binaries are built from source without restored CI caches and only after `govulncheck` and the NuGet vulnerability check pass.
  The image that was verified is the image that is pushed, and a published version is never overwritten.
- The binary and the image digest get SLSA build provenance attestations and SPDX SBOM attestations (GitHub
  artifact attestations) from a separate job that holds only the signing permission and no secret; the
  workflow verifies them before it attaches the assets to the GitHub release. The SBOMs are generated in the build job by a
  digest-pinned syft container that runs without network and without access to `dist/`. The syft pin is refreshed by
  hand; the weekly base image digest workflow reports a newer syft release or a moved digest of the pinned tag as an
  issue of its own.

Records: [0037](decisions/0037-releases-version-tag-plain-tooling-and-attested-artifacts.md),
[0041](decisions/0041-backend-image-chiseled-runtime-base-images-pinned-by-digest.md),
[0072](decisions/0072-vandoxd-import-sub-command-output-and-exit-codes.md),
[0059](decisions/0059-healthz-checks-the-database-and-the-binary-is-the-health-probe.md),
[0060](decisions/0060-compose-file-port-bindings-volumes-and-memory-limit.md).
<!-- project:end architecture -->

## Development process

This repository is developed with Claude Code: `AGENTS.md` holds the rules every AI coding agent reads, the
skills live under `.claude/skills/` and the squad roles under `.claude/agents/`. Every pull request is reviewed
before it is opened by the read-only reviewer in `.claude/agents/squad-reviewer.md`. The squad skills
(`squad-issue`, `squad-spec`) wrap that review in the bounded pipeline of [`.squad/routing.md`](../.squad/routing.md):
a Lead plans, picks the tier that decides how much of the pipeline runs and owns every decision, tests come
first, the gates run before the review, and every loop limit ends in a Lead decision — only one the Lead cannot
make reaches the human. The stack's commands live in [`.squad/stack.md`](../.squad/stack.md), the project's
guarantees and attack surface in [`.squad/project.md`](../.squad/project.md).

The reasoning behind individual choices is recorded as decision records in [`docs/decisions/`](decisions/README.md),
not here; this document describes how the system works and links a record where a guarantee or flow results
from one.
