# 0232: The gap list shows a backend gap only where no more specific gap explains it

- **Status:** Proposed
- **Date:** 2026-11-30
- **Area:** Time-series queries
- **Source:** Issue #54
- **Supersedes:** —

## Context

The time-series query returns the backend's sequence and time gaps and the agent's gap records side by side
([Time-series queries](../areas/time-series-query.md), *Gaps*). One stop leaves up to three of them over the same span: the agent's
`agent_not_running` ([0231](0231-the-agent-records-its-downtime-at-start-from-the-saved-uptime.md)), a `sequence_missing` gap after an
unclean stop and a `no_data` time gap. Issue #54's gap list must show one cause per span (spec E1), while the lines must keep
breaking wherever any of them lies.

## Options considered

1. **Cut the backend's gaps by the more specific gaps of the same agent in the returned list only; the lines break on the full
   list** (chosen) — one entry per span, no change to which points are gaps.
2. **Cut them for the lines too** — the union of the spans stays the same, but a dropped short rest would change which points are
   gaps, for no gain.
3. **Cut them in the view** — the incident page's gap read and any later reader would each need the rule.
4. **Store the cut** (narrow the rows when an agent gap arrives) — the write path would walk gap rows for each gap record, and old
   rows would stay uncut.

## Decision

The query's gap list, and its range read of gaps for other views, lists a `sequence_missing` or `no_data` gap only for the part that no gap of the same agent without a collector and with a cause other than `sequence_missing` and `no_data` covers, and a `no_data` gap only for the part no `sequence_missing` gap of
that agent covers; a rest of a cut `no_data` gap of at most 2 minutes is dropped. The line points use the list before the cut. The rules
are in [Time-series queries](../areas/time-series-query.md) (*Gaps*).

## Consequences

- A cut is computed over the at most 1,000 gaps kept. Rests can outnumber the input, so the cut keeps at most 1,000 rows and lowers the
  completeness time to the start of the first one it drops; the list may also hold fewer than 1,000.
- A covering gap beyond the read windows is not seen; the backend gap then shows with its own cause, never hidden.
