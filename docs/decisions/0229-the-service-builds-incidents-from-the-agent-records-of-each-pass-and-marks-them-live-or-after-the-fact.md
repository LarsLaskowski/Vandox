# 0229: The service builds incidents from the agent records stored since its last pass and marks each live or detected after the fact

- **Status:** Accepted
- **Date:** 2026-11-29
- **Area:** Incidents
- **Source:** Issue #53
- **Supersedes:** 0096 (amends it: besides `vandoxd incidents`, the running service now builds incidents; options 3 and 6 of 0096 are taken up here); amends the re-run residual of [0210](0210-data-in-the-windows-of-the-agents-kernel-oom-kills-is-kept-as-long-as-their-incident.md)

## Context

Incidents were built only by `vandoxd incidents`, which rebuilds from every stored log line
([0096](0096-outage-incidents-rebuilt-from-stored-data-merged-by-overlapping-windows.md)). Since v0.2.0 the agent sends live data
and its backlog later; issue #53 asks that detection run continuously on incoming data and that backfilled data extend or create
incidents, marked as detected after the fact. Every record is classified live or backfilled once, when stored
([0130](0130-live-or-backfilled-is-decided-at-write-time.md)). The service shares a 512 MiB container with ingest and the sub-command
(`docker exec`), and an ingest batch must never wait for an incident build (at most for one incident save under the writer lock).

## Options considered

1. **A background pass every 30 seconds over the agent records stored since a record-ID cursor, rebuilding only the ranges they touch,
   aligned to the stored incidents, the cursor saved once after the whole pass, up to the highest ID read at its start** (chosen) — the
   work follows what arrived, not what is stored; the build is the sub-command's, so both give the same incident; the cursor survives
   restarts because retention never removes the highest record ID, and rows of other origins never stay above it.
2. **The full rebuild of 0096 on a timer** — no new code path; but every run reads all stored lines, a cost that grows without bound in
   a long-running service.
3. **Detection inside the ingest write path** — immediate; but a batch's commit and answer would wait for an incident build and could
   fail with it.
4. **Incremental state kept in memory (open clusters, builders)** — cheapest per batch; but lost on a restart, unable to take in backfill
   before the open window, and a second rule set that a re-run would contradict.
5. **The mark from the stored classification: live when one record of one counted kill was stored live** (chosen) — a re-run reproduces
   it, backfill never removes it, and imported data (stored backfilled) reads after the fact.
6. **The mark from the moment the service first saw the kill** — needs no classification; but the sub-command cannot reproduce it and an
   upgrade or restart would change it.
7. **A cursor saved after each group, or moved over agent records only** — less repeated work after a failure; but groups sort by
   capture time and IDs by arrival, so a later group's failure would skip touches of lower IDs, and a pass would rescan every newer
   imported row each time.
8. **The mark only from the agent's `kernel_event` kills** — a forged journal line could never read as live; but the mark states when the
   data arrived, not whether it is genuine, and the alert rules (#56) decide what they trust.

## Decision

Options 1 and 5. A failed pass is logged and repeated; no failure stops the service. The rules — the cursor and its start after an upgrade, the touches, the ranges, the caps per pass, the log lines and
the mark — are in [Incidents](../areas/incidents.md).

## Consequences

- An incident appears within about a minute of its kill under normal load; a flood delays passes but loses nothing.
- Templates are as of an incident's last build: a line stored later but captured before the window does not touch it, so only the next
  build or `vandoxd incidents` brings them up to date. A trigger on the template statistics was rejected as unbounded.
- Kills stored before the first start of this version, and every import, still need `vandoxd incidents`.
- A record that makes every pass fail keeps live detection stopped, logged every 30 seconds, until retention removes it.
- The agent and live tests of a kill are flags of its detected event (record 0230), so the re-run no longer holds the IDs of the agent
  lines of the last 2 minutes: the memory residual of 0210 is gone.
- A backfilled kill whose window starts before the log period can be skipped by a pass that runs before the retention job stored its
  hold; the sub-command builds it later.
- Memory: the service's build and a sub-command's build together stay within the container on data of this version (measured, figure in
  the area document); a database of an earlier build that holds a process snapshot over 16 MiB of JSON can exceed it while both run.
- Any stored log line that reads as an OOM kill makes a live incident, as it makes an incident today (0096).
