# 0231: The agent records its downtime at start from the saved uptime

- **Status:** Proposed
- **Date:** 2026-11-30
- **Area:** Agent
- **Source:** Issue #54
- **Supersedes:** —

## Context

Issue #54 asks the web UI to tell a span in which the agent was not running from other gaps. The gap cause `agent_not_running` is in
the wire format and accepted from the agent, but nothing emits it: a stop shows only as the backend's time gap `no_data`, which cannot
tell a stopped agent from a silent one ([Detection, alerts and reports](../areas/detection-and-reports.md), *Live data and backfill*),
plus a `sequence_missing` gap after an unclean stop. The agent's state file already holds the last boot with its uptime, refreshed every
50 seconds and saved once more at a clean stop ([Agent](../areas/agent.md), *Agent state*). Record
[0148](0148-agent-marks-its-first-snapshot-after-a-start-and-what-its-listener-list-holds.md) rejected `agent_not_running` for
the listener check because the agent lacked the time it stopped; the uptime heartbeat now gives it.

## Options considered

1. **At start, a `gap` `agent_not_running` from the saved boot time plus saved uptime to the start** (chosen) — uses data the agent
   writes already, no new write or option; after a crash the start is up to one heartbeat (60 seconds) early.
2. **The backend relabels a final `no_data` gap that no agent gap covers as `agent_not_running`** — no agent change and old data
   relabelled, but a forward clock step, a frozen process and a run that recorded nothing read the same, so it would show a guess as a
   cause (spec E2).
3. **A stop marker written at shutdown** — exact for a clean stop, but a crash or power loss writes none, which are the outages
   that matter.
4. **The capture time of the newest record in the spool at start** — exact, but acknowledged segments are removed, so after a long
   connected run the spool may hold nothing.

## Decision

At start the agent records one `gap` with cause `agent_not_running`, no collector and no sequence range, from the saved boot's start
plus its saved uptime to the start, before its collectors run; the last save at a clean stop refreshes the uptime first. The rules are in
[Agent](../areas/agent.md) (*Gaps*).

## Consequences

- A clean stop, a crash and a reboot each give one `agent_not_running` gap; the first start, a state file without a boot, or a saved
  end at or after the start give none, and the backend's own gaps remain for those spans.
- After a crash or power loss the gap begins up to 60 seconds before the last record, so up to a minute of stored data lies inside it.
- A stop before the upgrade is not relabelled.
- The gap records of a long stop are captured at the restart; a history range more than 7 days before it does not find the record
  ([0216](0216-time-series-context-is-read-in-fixed-windows-around-the-range.md)) and shows the backend's causes.
