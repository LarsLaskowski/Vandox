# 0238: A sequence gap's time span only narrows, to the records that arrive beside it

- **Status:** Proposed
- **Date:** 2026-12-27
- **Area:** Storage writing
- **Source:** Issue #519
- **Supersedes:** —

## Context

A sequence gap ([0180](0180-sequence-and-time-gaps-are-stateful-rows-that-become-final-after-a-quiet-wait.md)) shrinks and splits by number
as the backfill arrives, but kept the time span it was opened with. After a power loss with the backend behind, the rest then started
hours before the missing numbers and was listed beside the agent's downtime gap, against
[0232](0232-the-gap-list-shows-a-backend-gap-only-where-no-more-specific-gap-explains-it.md). Capture times do not always rise with the
numbers (backlog log lines, clock steps), and the timeline runs before the records of the batch are inserted.

## Options considered

1. **Take the capture times of the ends of the arrived run, and move a bound only inward** (chosen) — the run's ends are the new neighbours
   of whatever remains, so no record is read.
2. **Seek the stored neighbours in `records`** — the arriving records are not stored yet and would need merging with the result; retention
   may have removed the neighbour, so the seek would find a far older record; one more seek per bound.
3. **Take the neighbour's time always** — an old log line beside the gap would widen it again, and a time at or past the other bound would
   make the span empty or reversed, which the readers do not show: a known loss would disappear, against
   [0028](0028-data-gaps-are-always-recorded.md).
4. **Narrow only the gap that lost numbers** — a part an agent gap record made final touches the open rests, so its neighbours arrive in
   other gaps; it would keep the whole outage as its span.

## Decision

When records arrive into a sequence gap, each bound of a rest, and of a gap that touches the arrived run, moves to the capture time of the
run's end beside it if that time lies strictly inside the gap's span, and stays otherwise. The rules are in
[Storage writing](../areas/storage-writing.md) (*Agent timeline*).

## Consequences

- A run costs at most two more indexed seeks, for the gaps that touch its two ends.
- A gap that touches another gap whose numbers never arrive keeps its bound on that side: too wide, never too narrow for that reason.
- Where capture times do not rise with the numbers, the span stays an approximation, as when a gap is opened.
- Gaps that shrank before the upgrade keep their span until another record arrives beside them; no migration rewrites them.
