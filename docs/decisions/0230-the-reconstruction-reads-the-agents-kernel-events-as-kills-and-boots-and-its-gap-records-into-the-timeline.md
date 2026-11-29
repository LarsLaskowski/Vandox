# 0230: The reconstruction reads the agent's kernel events as kills and boots joined with their log copies, and its gap records into the timeline

- **Status:** Proposed
- **Date:** 2026-11-29
- **Area:** Incidents
- **Source:** Issue #53
- **Supersedes:** 0096 (amends its consequence that `kernel_event` and `gap` records are not read)

## Context

The agent reports each OOM kill as a `kernel_event` and, with the default `log_shipping.min_priority`, as `log_line` copies (the
journal's kernel report, lines of a shipped `syslog` or `kern.log`); boots come as `kernel_event` too
([Agent kernel events and boots](../areas/agent-kernel-events.md)). The signature detector merges copies of one event only when their
fields are equal ([Log signatures](../areas/log-signatures.md)), but the kernel record and the catalog read different fields: the kernel
record may lack `anon_rss_bytes`, names an empty victim `(unnamed)`, and a boot record has no kernel version. A `gap` record's span is
not tied to its capture time ([Wire format records](../areas/wire-format-records.md)).

## Options considered

1. **Kernel events through the detector in capture order with the log lines; a kernel event joins an open event of its signature, and a
   line joins an event a kernel event opened, when every field both have is equal** (chosen) — one kill or boot per real one, the
   catalog's own rules unchanged for lines; each event carries whether a joined record is not imported and whether one was stored live.
2. **Exact field equality for kernel events too** — no new rule; but a kill with a malformed `anon-rss` and every boot would count twice.
3. **Kernel events only for agent data, log-line kills dropped** — one source of truth; but an agent without the kernel collector, and
   the copies already stored, would lose their kills, and service and sub-command would disagree on older data.
4. **The agent and live tests by the record IDs of recent lines** (as the re-run held them for 0210) — no detector change; but the
   sets grow with lines of one capture time, in the service twice.
5. **Gap records whose span overlaps the window, read from those captured 1 hour before to 7 days after it, and touching only those
   windows** (chosen, the bound of
   [0227](0227-availability-is-the-time-a-recorded-state-holds-up-to-a-cap-and-gaps-are-unknown.md)) — finds a gap recorded at a later
   restart, with an indexed range read; a span is not bounded at write time, so the band also bounds what a pass rebuilds.
6. **A gap touching by its whole span** — no band; but one gap over the storable range would rebuild every incident each pass.
7. **The backend's stateful gap rows** — they include sequence and time gaps; but they name no collector, and showing them is #54's.

## Decision

Options 1 and 5. A kernel boot counts only with its boot time. The joining rule, the timeline entry `gap` and the bound are in [Incidents](../areas/incidents.md).

## Consequences

- A boot of the agent sets the snapshot period like a boot line, so a reboot without a stored boot line is no longer missed when the
  agent ran.
- A gap recorded more than 7 days after a window is not in its timeline.
- The forensics report still reads kills and boots from log lines only.
