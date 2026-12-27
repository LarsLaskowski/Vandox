# 0237: The template chart marks an hour as uncertain only for gaps that can lose log lines

- **Status:** Accepted
- **Date:** 2026-12-27
- **Area:** Logs view
- **Source:** Issue #518
- **Supersedes:** —

## Context

The template chart ([Logs view](../areas/web-ui-logs-view.md)) shows a count, 0 included, for every hour in which the template's source
logged. Where a recorded gap covers part of the hour, that count is only a lower bound, and [0028](0028-data-gaps-are-always-recorded.md)
forbids showing missing data as normal. Not every recorded gap loses log lines: the log shipper saves its positions, so after a downtime
it ships the lines written meanwhile and records a gap of its own for what it cannot ship
([Agent log shipping](../areas/agent-log-shipping.md)).

## Options considered

Which gaps mark an hour:

1. **Gap records of the collector `logs`, those without a collector or with an unnamed one except the agent's downtime, and the backend's
   sequence gaps** (chosen) — every gap in which log lines can be lost, also a dropped spool file,
   and no hour for a clean stop or an agent restart within the same boot.
2. **Only gap records that name `logs`** — the wording of the issue, but a dropped spool file or missing sequence numbers lose log
   lines as well, and the hour would read as complete.
3. **Every gap that concerns the collector, as the services view does** ([0227](0227-availability-is-the-time-a-recorded-state-holds-up-to-a-cap-and-gaps-are-unknown.md)) —
   no new filter, but each downtime and each time gap marks an hour whose lines are shipped later.

How the gaps are read:

4. **The streamed, merged read of 0227 as an operation of the log explorer, over the hours the chart shows** (chosen) — bounded memory, the
   view's gate and deadline.
5. **The time-series query's gap list** — its cap and pages are used up by the gaps of other collectors, as 0227 found.

How an hour is marked:

6. **A second series that repeats the counts of the uncertain hours, with a note below the chart** (chosen) — the counts stay, the legend
   and a text name the mark, and the chart module keeps its calls.
7. **A gap instead of the count** — hides lines that were counted.
8. **Shaded bands** — a new kind of mark in the simple chart, which its legend would not explain.

## Decision

The template chart repeats the count of every hour that a gap in which log lines can be lost overlaps in a second series, and says below
the chart what it means. The gaps are streamed and merged as in 0227. The rules are in [Logs view](../areas/web-ui-logs-view.md) and
[Log search and exploration](../areas/log-exploration.md).

## Consequences

- A gap names no log source, so it marks the hour for every source, also one that is only imported.
- A single run of the shipper that timed out is a `logs` gap although the next run reads its lines again: such an hour is marked too.
- After a crash or power loss the agent's numbers jump, so the backend's sequence gap marks the hours of the outage, although the log
  shipper usually ships their lines later.
- A sequence gap runs between the capture times of the two records around the missing numbers. With backlog log lines that span can be
  reversed or empty, and then marks nothing, or miss the hours of the lost lines.
- A gap recorded more than 7 days after the end of the chart is not seen (the window of
  [0216](0216-time-series-context-is-read-in-fixed-windows-around-the-range.md)).
- If the gap read fails or passes the deadline, no chart is shown, rather than one without its marks.
- The read grows with the gap records of up to 2,160 hours, the default range; with a collector that records a gap on every run, a slow host may need a
  narrower range.
