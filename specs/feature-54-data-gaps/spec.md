# Spec: Make data gaps visible

Source: Issue #54
Status: Approved by Lead

## Problem

An operator must not take missing data for a calm system. The backend already records every gap
([Detection, alerts and reports](../../docs/areas/detection-and-reports.md), *Live data and backfill*; [Agent](../../docs/areas/agent.md),
*Gaps*), and the history, processes, network and services charts already break at a gap. What is missing today:

- No page lists the gaps or says why data is missing: the history view names *the list of gaps with their causes* as not built
  ([History view](../../docs/areas/web-ui-history-view.md), *Not here*); the stored causes are codes.
- A stopped agent is not told apart: nothing emits the cause `agent_not_running`, so a stop shows only as the backend's `no_data` time
  gap, which cannot tell a stopped agent from a silent one.
- The three charts of the incident page read no gaps and draw straight across one, in the very windows where outages happen.

## Scenarios

- S1: Given chosen metrics and a range with recorded gaps, when the user opens the history view, then a table *Gaps* below the chart (and
  above *Events*) lists every gap that overlaps the range, earliest first, with the columns *From (UTC)*, *To (UTC)*, *Cause*,
  *Collector* and *State*.
- S2: Given the backend host was down for 13 hours while the agent kept running, when the agent's backfill has delivered everything, then
  no gap is listed for those hours and the lines run through them.
- S3: Given that backfill is still running, when the user opens the range, then the missing span is listed with *State* `Data may still
  arrive` and the lines break there; once the data has arrived and the page is read again, the entry is gone and the lines run through.
- S4: Given the agent was not running (stopped, crashed, or the server was down) from T1 to T2, when the user opens a range over that
  span, then a gap from about T1 to about T2 is listed with *Cause* `Agent not running`, *State* `Final`.
- S5: Given the agent's spool reached its size bound and dropped unsent records, when the user opens a range over the dropped span, then it
  is listed with *Cause* `Dropped from the agent's spool`, *State* `Final`.
- S6: Given an incident whose window holds a recorded gap, when the user opens the incident page, then each of its three charts breaks at
  the gap and draws no line or band across it.

Cause texts, by stored cause: `agent_not_running` `Agent not running`; `spool_dropped` `Dropped from the agent's spool`;
`collector_timeout` `Collector timed out`; `sequence_missing` `Records did not arrive`; `no_data` `No data recorded, cause unknown`;
`unknown` `Not collected, cause unknown`; any other stored cause is shown as `Unknown cause`. *State* reads `Final` or `Data may still
arrive` (stored state `open`). *Collector* holds the gap's collector, empty for a gap of every collector.

## Errors and edge cases

- E1: The backend's own gaps are listed only where no more specific gap of every collector (no collector) **of the same agent** explains
  them: a `sequence_missing` or `no_data` gap is not listed for the part an agent gap of every collector covers (`agent_not_running`,
  `spool_dropped`, `unknown`), and a `no_data` gap not for the part a `sequence_missing` gap covers; the rest is listed with its own cause.
  A rest of a cut `no_data` gap of at most 2 minutes, which the time-gap rule would not have recorded on its own, is not listed. So a
  stop, a crash with its numbering jump, or a spool drop shows one entry, never a second, vaguer one over the same span. A gap of
  another agent covers nothing. The rule shapes the list only: the lines break wherever any gap lies.
- E2: A span without data whose cause the stored data does not show is listed with the backend's cause (`Records did not arrive` where
  numbers are missing, else `No data recorded, cause unknown`), never as `Agent not running`; a gap is never left out because its cause is
  unknown. This includes a stop before the agent records its downtime, and one whose record was captured more than 7 days after the
  range ends (the read window of gap records).
- E3: A gap shorter than the chart's step, where the step still has values, breaks no line; it is listed all the same.
- E4: Whenever the query reports its gap list complete only up to a time (more than 1,000 gaps, or its gap reads ran out of pages), the
  gaps before that time are listed and the notes say `Gaps after <time> UTC are not shown.` with that time, also when the rule of E1
  leaves fewer than 1,000 rows.
- E5: No gap in the range: the table *Gaps* is left out.
- E6: The collector is external text from the agent and is shown through the web UI's external-text display.
- E7: A gap of a collector that writes no metric (`logs`, `kernel`, `processes`, …) breaks no history line but is listed.
- E8: Which recorded gaps break which chart of the incident page: a gap of the collector `processes` breaks *Memory per program*, `system`
  *Available memory and swap*, `connections` *Connections*; a gap without a collector (every `sequence_missing` and `no_data` gap among
  them) or of a collector the time-series query does not name breaks all three; any other named collector breaks none. A snapshot or
  value missing inside such a gap is a break, never 0.

## Non-functional requirements

- N1: The list adds no deadline and no cap of its own: it runs within the history view's 10-second chart action and the time-series query's
  cap of 1,000 gaps; memory per circuit stays bounded by these caps.
- N2: Gaps stored before the change are listed by the same rules; a stop that the stored data does not show as `agent_not_running` reads as
  the backend's cause (E2).
- N3: Whatever the agent must do to record a stop adds no write to the monitored server beyond its existing spool and state file, and no
  new configuration option.

## Acceptance criteria

- AC1: With a range that has gaps, the history view shows the table *Gaps* below the chart and above *Events*, one row per listed gap,
  earliest first, with *From (UTC)* and *To (UTC)* as `yyyy-MM-dd HH:mm:ss`, *Cause*, *Collector* and *State* in the texts of
  *Scenarios*; without a gap there is no table (S1, E5, E6, E7).
- AC2: A span the backfill filled completely lists no gap and breaks no line; while it is still missing it is listed with `Data may still
  arrive` and the lines break there (S2, S3).
- AC3: A span in which the agent was not running is listed once, as `Agent not running`, `Final`, across the whole span the agent did not
  run, for a clean stop, a crash with a numbering jump (whose `sequence_missing` and `no_data` gaps over that span are not listed) and a
  server restart (S4, E1, N2, N3).
- AC4: Records the spool dropped are listed once, as `Dropped from the agent's spool`, `Final`, with no `sequence_missing` or `no_data`
  entry over the same span (S5, E1).
- AC5: A `sequence_missing` or `no_data` gap is listed only for the part no more specific gap of every collector of the same agent covers
  (E1); a gap of another agent hides nothing; a span whose cause the data does not show reads `Records did not arrive` or `No data
  recorded, cause unknown` (E2).
- AC6: Whenever the query's gap list is complete only up to a time, the notes say `Gaps after <time> UTC are not shown.` with that time:
  beyond 1,000 gaps, and when the gap reads ran out of pages (E4, N1).
- AC7: Each chart of the incident page breaks at a recorded gap that E8 assigns to it and draws no line or band across it, a missing point
  inside the gap never drawn as 0: a `processes` gap breaks *Memory per program* only, a `system` gap *Available memory and swap* only, a
  `connections` gap *Connections* only, a gap without a collector all three (S6, E8).

## Out of scope

- Shading gap spans in the chart; E3 (a gap shorter than a step breaks no line).
- A gap list outside the history view (a page of its own, the services, processes, network or overview pages); the wording of `gap` rows in
  the incident timeline.
- Telling a server restart from an agent stop in the cause text.
- The template chart of the logs view (`/logs/templates`): it counts log lines per hour and already shows an hour without any line of the
  source as a gap; an hour a `logs` gap covers only in part still holds lines of the source, so its count (0 included) is a lower bound, not
  a drawn-across gap. Marking such hours needs a gap read of its own in the logs view: follow-up issue.

## Open questions

- Which view lists the gaps? Answered: the history view, where *Not here* already plans the list and whose query already returns the gaps
  of its range (Lead).
- How is `Agent not running` known, given that a `no_data` gap cannot tell a stopped agent from a silent one? Answered: by the plan, from
  data that shows the stop: the agent records its downtime at start from its saved uptime (plan, record 0231); a span the data does not
  explain reads the backend's cause (E2), so no guess is shown as a cause (Lead, guarantee *No data gaps unless explicitly recorded*).

## Area documents

- [History view](../../docs/areas/web-ui-history-view.md): the table *Gaps* with its columns, cause and state texts, order, the note at
  the cap; *Not here* no longer names the list.
- [Incidents view](../../docs/areas/web-ui-incidents-view.md): which gaps break which chart (E8). [Web UI](../../docs/areas/web-ui.md),
  *Charts*: the incidents (stacked) chart no longer refuses a gap; record
  [0224](../../docs/decisions/0224-the-processes-view-stacks-program-rollups-on-the-history-chart-and-compares-programs-of-one-source.md)
  (unreleased, edited in place) no longer says the incidents chart keeps its refusal.
- [Time-series queries](../../docs/areas/time-series-query.md), *Gaps*: the covering rule of E1 and the completeness time of E4 where the
  query applies them.
- [Agent](../../docs/areas/agent.md), *Gaps* and *Agent state*: the `agent_not_running` gap at start and the uptime refresh at a clean
  stop.

## Challenge

- Major 1 (a crash also leaves a `sequence_missing` gap over the downtime): accepted. E1 now ranks the causes per agent — an agent gap of
  every collector covers `sequence_missing` and `no_data`, `sequence_missing` covers `no_data` — and E2/N2 name the backend's cause for an
  unexplained span; AC3 and AC4 require one entry, AC3 with a crash and numbering jump.
- Major 2 (which gaps concern each incident chart): accepted. E8 maps `processes`, `system` and `connections` to their charts and a gap
  without or with an unnamed collector to all three; AC7 has one case per chart.
- Minor 3 (record 0224): accepted. Confirmed unreleased (not in tag v0.2.0); named under *Area documents* as edited in place; E8 and AC7 say
  a missing point inside a gap is a break, never 0.
- Minor 4 (the note follows the completeness time): accepted. Confirmed in `SeriesGapReader` (cut also when the record pages or rows run
  out); E4 and AC6 follow the reported time.
- Minor 5 (covering within one agent): accepted, in E1 and AC5.
- Minor 6 (log-template chart): accepted as *Out of scope* with the reason; follow-up issue proposed.
- Lead, while planning (spec defects fixed): E1 drops a rest of a cut `no_data` gap of at most 2 minutes (the agent's gap ends at its
  start, the first sample a moment later) and says the rule shapes the list only; E2 names the stops the data cannot show; *Open
  questions* and *Area documents* name the mechanism the plan chose (record 0231).
