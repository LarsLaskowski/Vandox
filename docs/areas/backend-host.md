# Backend host

## Scope

How the backend `vandoxd` runs as a service: its command line, sub-commands and exit codes, the two listeners and what each may serve,
the health probe, logging, shutdown, the container image and compose file, and how the web UI and the ingest endpoint are exposed. The
operator who deploys the container and the agent that reaches the ingest port rely on it. The ingest endpoint itself is in [Ingest
endpoint](ingest-endpoint.md), the options of the configuration file in [Configuration options](configuration-options.md), the import
sub-command in [Log import](log-import.md).

## Command line and exit codes

- `vandoxd` without a sub-command runs the service. Flags: `-config <file>` (default `/etc/vandox/vandoxd.yaml`), `-healthcheck`,
  `-version` and `-h`. `-version` wins over the other flags and prints the version line to standard output. `-h` prints the usage to
  standard error and exits 0.
- The first positional argument `import` starts the import sub-command, `incidents` the incident reconstruction, `templates` the template rebuild,
  `report` the forensics report, `compact` the conversion to incremental vacuum mode, `hash-password` the password hash; any other positional argument is a usage error.
- `vandoxd hash-password` reads a password from standard input and prints its argon2id hash for the secret
  `VANDOX_WEB_PASSWORD_HASH` ([Web login](web-login.md), *Creating the hash*). It takes no flag but `-h`/`-help`, reads no configuration
  and is not combined with `-healthcheck`.
- `vandoxd [flags] incidents [-config file]` rebuilds the incidents from the stored data ([Incidents](incidents.md)). Its flags are `-config` and `-h`/`-help` (usage to standard error, exit 0); any positional
  argument after `incidents` is a usage error (`vandoxd incidents: no argument is expected`, exit 2), and it is not combined with
  `-healthcheck`. It loads the configuration (invalid: exit 1), opens the database (cannot: exit 1) and writes one line per saved
  incident (`#<number> created|updated|unchanged <first kill, UTC, yyyy-MM-ddTHH:mm:ssZ> kills=<n> victim=<command>`, followed by
  ` merged=<n>` when the incident took over `n` others; the first victim's command in double quotes with its own quotes escaped, `-`
  without one) and then the counts (`Incidents:`, `created:`,
  `updated:`, `unchanged:`, `merged:`, `kept:`, `skipped:`, `OOM kills:`, `Log lines read:`) to standard output; the log goes to standard error as JSON lines. Exit **0** when the run completed
  (also when it skipped an incident the store refused, which the counts show); **1** when the run was interrupted or the store
  failed, without the counts. Run again, it completes the work.
- `vandoxd [flags] templates [-config file]` rebuilds the log template statistics from the stored log lines ([Storage
  writing](storage-writing.md), *Template rebuild*; [Log templates](log-templates.md), *Statistics*). Its flags are `-config` and
  `-h`/`-help` (usage to standard error, exit 0); any positional argument after `templates` is a usage error (`vandoxd templates: no
  argument is expected`, exit 2), and it is not combined with `-healthcheck`. It starts like `incidents` (invalid configuration or
  database that cannot be opened: exit 1), logs `template rebuild started` and `template rebuild progress` after every batch to
  standard error as JSON lines, and writes the three summary lines (`Log lines:`, `Batches:`, `Templates:`) to standard output. Exit
  **0** when the run completed; **1** when it was interrupted (`template rebuild interrupted`: the statistics are incomplete until a
  run completes; run again, it starts over) or the store failed (`template rebuild failed`, including `superseded by another
  rebuild` when a second run started meanwhile; the other run continues), without the summary.
- `vandoxd [flags] report [-config file] [-lang en|de]` writes the forensics report of the stored data as Markdown to standard
  output ([Forensics report](forensics-report.md)). Its flags are `-config`, `-lang` and
  `-h`/`-help` (usage to standard error, exit 0), each also after `report`, in the forms `-lang de`, `-lang=de`, `--lang de` and
  `--lang=de`; a repeated flag takes its last value. `-lang` accepts exactly `en` (the default) or `de`, compared ordinally: any
  other value (`EN`, `de-DE`, an empty value) is a usage error, `vandoxd report: unknown language "<value>" (expected en or de)` with
  the value quoted like every value in a usage error, exit 2; `-lang` without a value is `flag needs an argument: -lang`, exit 2.
  `-lang` belongs to `report` only: before the sub-command or with another one it is `flag provided but not defined: -lang`. Any
  positional argument after `report` is a usage error (`vandoxd report: no argument is expected`, exit 2), and it is not combined with
  `-healthcheck`. It starts like `incidents` (invalid configuration or database that cannot be opened: exit 1), logs `report started`
  to standard error as a JSON line (and no progress while it reads), and writes nothing but the report to standard output. Exit **0** when the report is complete;
  **1** when the run was interrupted (`report interrupted`) or the store failed (`report failed` with the store's text), with an
  incomplete report on standard output that is to be discarded. Apart from the migration every sub-command runs when it opens the
  database, it writes nothing to the store.
- `vandoxd [flags] compact [-config file]` rewrites the database in incremental vacuum mode with the service stopped and prints the size
  before and after ([Database maintenance](database-maintenance.md), *`vandoxd compact`*). Its flags are `-config` and `-h`/`-help`
  (usage to standard error, exit 0); any positional argument after `compact` is a usage error (`vandoxd compact: no argument is
  expected`, exit 2), and it is not combined with `-healthcheck`. It loads the configuration (invalid: exit 1) and opens the database
  file itself, not through the store. Exit **0** when the database was compacted or already in the mode (standard output: `Size before:` and `Size after:` in bytes, or `The database is
  already in incremental vacuum mode; nothing to do.`); **1** when it refused (service running, too little space, another owner of the
  file, a `-wal` that could not be emptied), failed or was interrupted, with the reason as a log line on standard error and the
  database unchanged.
- Exit codes: **0** after a clean shutdown, a printed version or help; **1** when the configuration or the database cannot be loaded or
  opened, or serving fails; **2** for a usage error (unknown flag, flag without value, unexpected argument), with the message and the
  usage on standard error.
- A service start logs one line with the version, the configuration path, both listen addresses and the storage directory, then
  checks the web password hash (a missing or refused hash is logged and exits 1, [Web login](web-login.md), *Password*), then
  opens (and, if needed, creates and migrates) the database, then starts both listeners.

## Listeners and routing

- The service opens two listeners from `web.listen` and `ingest.listen`. Every connection carries the label of the listener that
  accepted it, and **a request reaches only the endpoints of its own listener**. A request on a connection with no label or on the
  wrong listener is answered `404` (fail closed).
- The port routing runs first. On the web listener the forwarded headers of trusted proxies (only when `web.trusted_proxies` is set),
  the security headers and then the login follow, so the ingest listener answers `404` before any authentication is looked at
  ([Web login](web-login.md), *Access*).
- The web listener serves the web UI, its static files and `/healthz`, and every web response carries the security headers of the
  [Web UI](web-ui.md) area, set after the port routing. The ingest listener serves only the ingest endpoint: it hands
  `POST /v1/batches` (method and path compared ordinally and exactly, so `/v1/batches/`, `/V1/batches` and `GET /v1/batches` do not
  match; the query string is ignored) to the [Ingest endpoint](ingest-endpoint.md) and **answers `404` to everything else, `/healthz`
  included**: static files and
  the endpoints of the web UI's live connection are web endpoints too, so they answer `404` there. The web pipeline (forwarded
  headers, security headers, login, antiforgery) never runs on an ingest connection, so no ingest answer carries the security headers.
  `POST /v1/batches` on the web listener goes down the web pipeline and never reaches the ingest endpoint.
- The ingest listener speaks HTTP/1.1 only and keeps at most 16 connections open, evicting one that has not passed the token check
  for a new one ([Ingest endpoint](ingest-endpoint.md), *Connections*); the web listener has no such cap.
- The server sends no `Server` header and limits a request's header read to 5 seconds, its header size to 16 KiB and the idle keep-alive
  to 120 seconds.
- Every open page of the web UI holds one live connection to the server ([Web UI](web-ui.md), *Pages and render mode*). HTML output is
  escaped by default. The number of concurrent pages is bounded only by the single-user home-network use.

## Health

- `GET` and `HEAD /healthz` on the web listener, without authentication: `200` with body `ok` when the schema version can be read from
  the database within 2 seconds, otherwise `503` with body `unavailable`. Responses carry `Cache-Control: no-store` and
  `X-Content-Type-Options: nosniff`. A failure is logged at warning level with the exception type name; the response never contains
  an error text. At most one database check is in flight at a time: requests wait for it or for their own 2-second timeout, so a hung
  volume leaves no pile of stuck work.
- `/healthz` is outside the login ([Web login](web-login.md), *Access*). Reading the schema version, not merely holding a connection, is the
  check, because it makes SQLite read the file.
- `vandoxd -healthcheck` is the container's health probe: it loads the configuration file **without the environment** (no secret is
  read and no `VANDOX_` variable is checked, so an unreadable secret file does not turn a running container unhealthy), derives
  `http://<host>:<port>/healthz` from `web.listen` (an empty, any-address or IPv4-mapped host becomes loopback), sends one `GET` with a
  4-second timeout, no proxy, no redirect and no credentials, and exits 0 on `200`, otherwise 1 with one line on standard error. It opens no database.
- A deployment that starts the service with another `-config` path must give the probe the same path.

## Logging

- Log lines are JSON objects, one per line, on standard error: `time` (UTC, RFC 3339), `level`, `msg` and the attributes. Control and
  format characters in every value are escaped. An exception is logged as its type name in `exception`, never with its text.
- Values that come from the configuration or from input are logged only as attributes, never concatenated into the message; the
  message is a fixed text.
- The level is `log.level`; until the configuration is loaded, start-up errors are logged at `info`. The framework's own categories log
  from warning level unless the level is `debug`, so the health probe does not fill the log.
- The retention job ([Retention and rollups](retention.md)) writes nine lines under the logger `retention`, with counts as attributes and
  never stored text: `retention rollup` (event 69, information, `Values`, `Buckets`), `retention removal records` (70, information,
  `MetricValues`, `LogLines`, `Snapshots`, `Events`, `Gaps`), `retention removal derived` (73, information, `FiveMinuteValues`,
  `HourlyValues`, `TemplateHours`, `Incidents`, `Holds`), `retention program rollup` (76, information, `Snapshots`, `Skipped`, `Buckets`), `retention removal program rollups` (77, information,
  `FiveMinuteRows`, `HourlyRows`), `retention connection rollup` (79, information, `Snapshots`, `Skipped`, `Buckets`, `Trimmed`), `retention removal connection rollups` (80, information, `FiveMinuteRows`, `HourlyRows`), `retention step busy` (71, warning, `Operation`) and `retention step failed`
  (72, error, `Operation`, `Error`, the store's error text). A pass that changed nothing writes nothing.
- The maintenance service writes the lines 87 to 94, 95 and 96 under the logger `maintenance`, and `vandoxd compact` the lines 97 to 99
  under `vandoxd`; they are listed in [Database maintenance](database-maintenance.md), *Log lines*.
- The live incident pass ([Incidents](incidents.md), *When incidents are built*) writes four lines under the logger `live incidents`, with
  counts as attributes and never stored text: `live incidents start` (event 86, information, `AfterId`, the first pass of this version,
  which sets the cursor), `live incidents pass` (83, information, `Records`, `Created`, `Updated`, `Unchanged`, `Skipped`, after a pass that
  rebuilt a range), `live incidents pass busy` (84, warning, the database was busy) and `live incidents pass failed` (85, error, `Error`:
  the store's message for a store failure, only the exception's type name for any other). Each is written at most once per pass. A refused
  incident is logged as `incident skipped` under the same logger, as in `vandoxd incidents`.

## Shutdown

`SIGTERM` or `SIGINT` starts a graceful shutdown with a **10-second** deadline: the listeners stop accepting, running requests
finish, the database is closed, the service logs `vandoxd stopped` and exits 0.

- From the stop signal on no ingest write starts, a started write is cancelled by the deadline at the latest, and on every way out
  the service drains the ingest writes in flight before it closes the database ([Ingest endpoint](ingest-endpoint.md), *Stop*).
- The retention job is a hosted service of the service process only: it folds metric values into rollups and removes expired data in
  bounded steps from start-up on ([Retention and rollups](retention.md)). The stop signal ends it between steps; a step that has begun
  commits or rolls back first, and the drain and the close of the database come after it.
- The maintenance service (backups and vacuum passes, [Database maintenance](database-maintenance.md)) is a hosted service beside it, with
  one pass at start and one every 5 minutes. The stop signal cancels a running backup, which removes its partial file, and cancels a vacuum pass; the steps done stay committed and the next pass checkpoints them.
- The live incident service is a second hosted service beside it: a pass at start and every 30 seconds ([Incidents](incidents.md), *When
  incidents are built*). No failure of a pass reaches the host; the stop signal cancels a pass that has begun and ends the service.
- A second signal ends the process at once. The deadline and the health timeout are constants, not options.

## Container image

- The image is built for `linux/amd64` only.
- The image is built from a pinned .NET build image and runs on the pinned *chiseled* ASP.NET runtime image (no shell, no package
  manager); both base images are referenced by digest through build arguments. The service runs as the non-root user `65532:65532` by
  default; the operator may run it as any other non-root user ID (`user:` in the compose file, `--user`), which then has to own the
  data directory and the secret files. The entry point is the service itself, so `docker run networlddev/vandox` starts it and `--version` works.
- `/data` is an empty directory owned by `65532:65532` with mode `0700`, so a new named volume mounted there is writable by the
  non-root user. Nothing else in the image is owned by that user.
- The image declares **no `EXPOSE`** (tools that pre-fill port mappings would publish every exposed port on all interfaces) and
  **contains no configuration file** (a missing mount must not go unnoticed). Ports are documented in the compose file and the
  example configuration.
- `HEALTHCHECK` runs `-healthcheck` every 30 seconds (timeout 5 s, start period 30 s, start interval 2 s, 3 retries; the start
  interval needs Docker Engine 25 or later and is ignored by older engines). `STOPSIGNAL` is `SIGTERM`.
- The service runs with workstation garbage collection without background GC (`ServerGarbageCollection` and
  `ConcurrentGarbageCollection` set to `false` in `src/Vandox.Backend/Vandox.Backend.csproj`; the Web SDK's default would be server GC).
  The image build fails unless the published `vandoxd.runtimeconfig.json` sets `System.GC.Server` and `System.GC.Concurrent` to `false`.

## Compose file

`deploy/backend/docker-compose.yml` is the supported deployment:

- Image `networlddev/vandox:latest` (the operator pins a version or digest), `restart: unless-stopped`, `mem_limit: 512m`,
  `stop_grace_period: 30s` (always above the 10-second shutdown deadline).
- **Web port** published as `${WEB_BIND_ADDRESS:-127.0.0.1}:8080:8080`: on loopback by default, for a reverse proxy on the same host;
  a proxy on another host sets the variable. A changed `web.listen` port needs the matching change in the file.
- **Ingest port** published as `${INGEST_BIND_ADDRESS:?…}:8081:8081`
  ([0127](../decisions/0127-backend-host-needs-tailscale-in-tun-mode-ingest-port-on-a-required-bind-address.md)). The variable has no
  default: `docker compose` refuses to start without it, with the message `set INGEST_BIND_ADDRESS to this host's tailnet address
  (tailscale ip -4), or 127.0.0.1 without agents`. The operator puts it into `.env` next to the file: the backend host's tailnet
  address, or `127.0.0.1` for an import-only setup without agents. An address the host does not have (Tailscale down, or in
  userspace mode) makes Docker report a port binding error, and the container does not start (*Exposure and trust*). A changed
  `ingest.listen` port needs the matching change in the file.
- Volumes: the named volume `vandox-data` at `/data` (Docker copies the image's ownership into a new volume), `./import` read-only at
  `/import`, the host directory `./backups` at `/backups` (the example configuration sets `backup.directory: /backups`; the directory must
  belong to the container's user, `65532:65532` or the IDs of `user:`, and be writable by nobody else; the compose file says so), the configuration file read-only at
  `/etc/vandox/vandoxd.yaml`.
- The web password hash is a **file secret** the same way (`VANDOX_WEB_PASSWORD_HASH_FILE=/run/secrets/vandox_web_password_hash`),
  created with `vandoxd hash-password` ([Web login](web-login.md), *Creating the hash*); the file has the owner and mode of the token
  file, and the service refuses to start without a valid hash.
- The agent token is a **file secret** (`VANDOX_AGENT_TOKEN_FILE=/run/secrets/vandox_agent_token`). The operator creates
  `secrets/vandox_agent_token` owned by the container's user (`65532:65532` by default) with mode `0400` or `0600`, never world-readable; Compose does not apply owner
  or mode to file secrets, and the service does not enforce them.
- Hardening: read-only root file system with a `tmpfs` on `/tmp`, `cap_drop: ALL`, `no-new-privileges`, `json-file` logs limited to
  3 files of 10 MB.
- A CI smoke test starts this very file with the freshly built image (with `INGEST_BIND_ADDRESS=127.0.0.1` and `ingest.agent_id:
  agent-1` in its copy of `vandoxd.yaml`) and checks health, the web port, that 8081 is bound on exactly `127.0.0.1`, that the gzip of
  the golden batch posted with the token is answered `204` and a repeat too, that a wrong token gets `401`, that `/healthz` on the
  ingest port gets `404`, that `docker compose config` without the variable fails and names it, memory limit, restart policy, read-only root, user, ownership of `/data` and of everything else in the image, that the first backup appears under `backups/` as a regular file with mode `0600` owned by `65532:65532`,
  a clean stop (exit 0, `vandoxd stopped`), that `vandoxd compact` run in the container with `docker compose run --rm` reports the
  incremental vacuum mode and exits 0, and that the database survives re-creating the container.

## Exposure and trust

- **TLS for the web UI is terminated by a reverse proxy**; the service speaks plain HTTP to the proxy and contains no certificate code.
  The UI port is published for that proxy only, as defense in depth. Behind a proxy, `X-Forwarded-For` and `X-Forwarded-Proto` are
  used only from the addresses in `web.trusted_proxies` (default: none), and the session cookies are `Secure` when the request reached
  the proxy over HTTPS ([Web login](web-login.md), *Reverse proxy trust*; setup in [REVERSE_PROXY.md](../REVERSE_PROXY.md)).
- **The loopback binding is not a security boundary.** Depending on the Docker Engine version and the host's firewall, a host on the
  same network may reach a published port or the container's address directly. The access control of the web UI is its login, which
  protects every route except `/healthz` and does not treat the peer address, loopback or `X-Forwarded-*` headers as proof of
  having passed the proxy. Likewise the ingest token, not the network binding, is the boundary of the ingest endpoint.
- **The ingest path is not routed through the proxy.** Agents reach it over Tailscale at the backend host's tailnet address and the
  published ingest port; the backend does not embed Tailscale and holds no Tailscale key. The port binding must stay on the tailnet
  address, and the Tailscale ACL limits who may reach it ([Network and security model](network-and-security-model.md)).
- **The backend host runs Tailscale in TUN mode** (supported); userspace-networking mode is not supported. In TUN mode the tailnet
  address is a host interface, so Docker can publish the ingest port on it; read it with `tailscale ip -4`. In userspace mode, the
  default of the Synology package, the address is no host interface, and Tailscale forwards inbound tailnet connections to
  `127.0.0.1`, where the web port is published: publishing ingest there would leave only the ACL between the tailnet and the web UI.
  On Synology the package is switched to TUN mode as [INSTALL.md](../INSTALL.md) shows.
- **Verified on a host.** The `v0.2.0-rc.1` run on the Product Manager's Synology host showed the switch of the Tailscale package
  to TUN mode with its boot-up task (`tailscale configure-host`, a package restart, repeated at boot by a triggered task) and that
  the container came back after a NAS reboot, with nothing run on top of it.
- **Not verified on a host**, stated as reported or expected: that Docker cannot bind the tailnet address in userspace mode and
  Tailscale forwards to `127.0.0.1` there (issue #40, record 0060); the reason a container may stay down after a reboot — Docker's
  userland proxy binds the host address and fails while it is missing, the iptables-only path may not, and a container whose binding
  failed when the daemon started may not be restarted by `unless-stopped`; remedy: `docker compose up -d` once Tailscale is up; and
  that Synology Container Manager and QNAP Container Station honor `${VAR:?message}` (Compose v2 does, checked by the smoke test).
- **LAN hosts may reach the ingest port.** Docker matches a published port by its destination address only, so a host on the LAN
  that routes packets to the tailnet address may reach the ingest port there, as it may the web port. The token, bound to the one
  agent ID, is the boundary.

## Related decisions

- [0197](../decisions/0197-backend-moves-to-dotnet-11-on-the-resolute-chiseled-runtime.md) — why .NET 11 on the Ubuntu 26.04 chiseled runtime.
- [0201](../decisions/0201-command-output-writes-opt-out-of-cancellation.md) — why the commands write their output with `CancellationToken.None`.
- [0017](../decisions/0017-ingest-via-tailnet-address-and-published-port.md) — why the host's tailnet address and a published port, not `tsnet`.
- [0023](../decisions/0023-tls-through-a-reverse-proxy.md) — why TLS is terminated by a reverse proxy.
- [0059](../decisions/0059-healthz-checks-the-database-and-the-binary-is-the-health-probe.md) — why `/healthz` reads the database and the binary is the probe.
- [0060](../decisions/0060-compose-file-port-bindings-volumes-and-memory-limit.md) — why these port bindings, volumes and limits.
- [0072](../decisions/0072-vandoxd-import-sub-command-output-and-exit-codes.md) — why no arguments run the service and a JSON log handler.
- [0081](../decisions/0081-backend-host-two-listeners-json-logs-blazor-interactive-server.md) — why two labelled listeners, JSON logs and Blazor Interactive Server.
- [0179](../decisions/0179-ingest-writes-end-only-at-the-shutdown-deadline-and-are-drained-before-the-store-closes.md) — how the shutdown
  bounds an ingest write (the endpoint's rules are in [Ingest endpoint](ingest-endpoint.md)).
- [0127](../decisions/0127-backend-host-needs-tailscale-in-tun-mode-ingest-port-on-a-required-bind-address.md) — why TUN mode and a
  required `INGEST_BIND_ADDRESS`.
- [0103](../decisions/0103-web-login-server-side-sessions-static-login-page-circuits-bound-to-session.md), [0104](../decisions/0104-argon2id-password-hash-konscious-strict-phc-form-hash-password-command.md) and [0105](../decisions/0105-forwarded-headers-only-from-trusted-proxies-failed-logins-locked-per-client-and-capped.md) — the login, the password hash and the proxy trust.

## Not here

- The ingest endpoint: its request, answers, token check, connections, limits, slots, memory, time budget, free-space floor, drain
  and log lines: [Ingest endpoint](ingest-endpoint.md).
- The configuration file and the secrets: [Configuration and secrets](configuration-and-secrets.md); the options: [Configuration
  options](configuration-options.md).
- The retention job, its periods and its steps: [Retention and rollups](retention.md). The backups, the vacuum passes and `compact`
  themselves: [Database maintenance](database-maintenance.md). The import sub-command: [Log import](log-import.md). The incident reconstruction (the sub-command and the service's pass), the template statistics and the forensics report
  themselves: [Incidents](incidents.md), [Log templates](log-templates.md), [Forensics report](forensics-report.md).
- The database: [Storage](storage.md). The batch format: [Wire format](wire-format.md). The agent's sending: [Agent
  sending](agent-sending.md).
- The pages, layout, theme, static files, charts and security headers of the web UI: [Web UI](web-ui.md).
- Passwords, sessions, the failed-sign-in limits and the proxy trust: [Web login](web-login.md).
- The Tailscale ACL and the security model of the monitored server: [Network and security model](network-and-security-model.md).

## Implementation

`Vandox.Backend` (`Cli/CommandLine`, `Hosting/BackendApp`, `ServeCommand` (the drain in a `finally`), `ListenerRoutes`, `PortRoutingMiddleware`,
`SecurityHeadersMiddleware`, `HealthEndpoint`, `PingChecker`, `Cli/HealthCheckCommand`, `Cli/StoreCommand`, `Cli/TemplatesCommand`,
`Retention/RetentionService`, `Maintenance/MaintenanceService`, `Cli/CompactCommand`, `Incidents/LiveIncidentService` (registered in `ServeCommand` beside it), `Logging/JsonLineLogger` with `[LoggerMessage]` methods in `Hosting/BackendLog`; the web UI as a Blazor Web App in the Interactive Server render
mode), `deploy/backend/` (Dockerfile, compose file, example configuration), `.github/scripts/smoke-test-backend.sh`. The ingest endpoint's
types are listed in [Ingest endpoint](ingest-endpoint.md), *Implementation*.
