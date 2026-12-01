# 0233: Incident charts break at recorded gaps with a point every series lacks

- **Status:** Accepted
- **Date:** 2026-11-30
- **Area:** Incidents view
- **Source:** Issue #54
- **Supersedes:** —

## Context

The three charts of the incident page place a point only where a record exists and read no gaps, so a stop inside the window is drawn
as a straight line or band across it ([Incidents view](../areas/web-ui-incidents-view.md)). The memory chart is stacked, and the stacked
chart refuses a missing value ([Web UI](../areas/web-ui.md), *Charts*; [0224](0224-the-processes-view-stacks-program-rollups-on-the-history-chart-and-compares-programs-of-one-source.md)).
Spec E8 assigns gaps to charts by collector, which is the time-series gap's rule for a collector (`SeriesGap.ConcernsCollector`).

## Options considered

1. **Read the window's gaps through the time-series service and insert one break point, every series without a value, into each
   interval between neighbouring points that a concerning gap overlaps; the stacked chart accepts such a point** (chosen) — one read,
   the existing charts, the stacked chart breaks every band there as the history chart's stacked mode does.
2. **Draw the incident charts with the history chart** — gaps handled already, but the incident page would gain the drag, click and
   address handling it does not use.
3. **Break where two points lie further apart than the collector's interval** — no read, but the intervals change under memory
   pressure and a recorded gap shorter than that would not break.

## Decision

The incident page reads the gaps of the window with the time-series service's gap read and puts a break point into every interval of a
chart that a gap concerning that chart overlaps, and into every interval after the time the gap list is complete up to; the stacked
chart accepts a point at which every series lacks a value and still refuses a point at which only some do. The rules are in
[Incidents view](../areas/web-ui-incidents-view.md) and [Web UI](../areas/web-ui.md) (*Charts*).

## Consequences

- Gaps of every agent count, so an imported window that overlaps an agent's gap breaks too (fail-safe).
- A gap inside the window adds one gap read and up to ten pages of gap records to the page's read.
