# Spec: Make data gaps visible

Source: Issue #54
Status: Draft

## Problem

An operator who reads a chart after an outage must not take missing data for a calm system. The backend already records every gap
([Detection, alerts and reports](../../docs/areas/detection-and-reports.md), *Live data and backfill*; [Agent](../../docs/areas/agent.md),
*Gaps*), and the history, processes, network and services charts already break at a gap. What is missing today:

- No page lists the gaps or says why data is missing: the history view names *the list of gaps with their causes* as not built
  ([History view](../../docs/areas/web-ui-history-view.md), *Not here*); the stored causes are codes such as `no_data` or `spool_dropped`.
- A stopped agent is not told apart: the agent never records the cause `agent_not_running` (no producer in `internal/`), so a stop shows
  only as the backend's time gap `no_data`, whose rule says the data cannot tell a stopped agent from one that recorded no metric.
- The three charts of the incident page (`IncidentWindowReader`) draw a line straight from the last point before a gap to the first after it:
  they place a point only where a record exists and read no gaps, so the window of an outage, where gaps are most likely, is drawn as if
  data had been there.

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

- E1: A `no_data` span that a gap of every collector (no collector) also covers is not listed again for the covered part; only a part no
  such gap covers is listed, with `No data recorded, cause unknown`. So a stop or a spool drop never shows a second, vaguer entry.
- E2: A span without data whose cause the stored data does not show is listed as `No data recorded, cause unknown`, never as `Agent not
  running`; a gap is never left out because its cause is unknown.
- E3: A gap shorter than the chart's step, where the step still has values, breaks no line; it is listed all the same.
- E4: More than 1,000 gaps in the range: the first 1,000 by start are listed, and the notes say `Gaps after <time> UTC are not shown.`
- E5: No gap in the range: the table *Gaps* is left out.
- E6: The collector is external text from the agent and is shown through the web UI's external-text display.
- E7: A gap of a collector that writes no metric (`logs`, `kernel`, `processes`, …) breaks no history line but is listed.

## Non-functional requirements

- N1: The list adds no deadline and no cap of its own: it runs within the history view's 10-second chart action and the time-series query's
  cap of 1,000 gaps; memory per circuit stays bounded by these caps.
- N2: Gaps stored before the change are listed by the same rules; a stop that the stored data does not show as `agent_not_running` reads as
  `No data recorded, cause unknown` (E2).
- N3: Whatever the agent must do to record a stop adds no write to the monitored server beyond its existing spool and state file, and no
  new configuration option.

## Acceptance criteria

- AC1: With a range that has gaps, the history view shows the table *Gaps* below the chart and above *Events*, one row per listed gap,
  earliest first, with *From (UTC)* and *To (UTC)* as `yyyy-MM-dd HH:mm:ss`, *Cause*, *Collector* and *State* in the texts of
  *Scenarios*; without a gap there is no table (S1, E5, E6, E7).
- AC2: A span the backfill filled completely lists no gap and breaks no line; while it is still missing it is listed with `Data may still
  arrive` and the lines break there (S2, S3).
- AC3: A span in which the agent was not running is listed as `Agent not running`, `Final`, across the whole span the agent did not run,
  for a clean stop, a crash and a server restart (S4, N2, N3).
- AC4: Records the spool dropped are listed as `Dropped from the agent's spool`, `Final` (S5).
- AC5: A `no_data` span is listed only for the part no gap of every collector covers; a span whose cause the data does not show reads
  `No data recorded, cause unknown` (E1, E2).
- AC6: Beyond 1,000 gaps the first 1,000 are listed and the notes say `Gaps after <time> UTC are not shown.` (E4, N1).
- AC7: Each chart of the incident page breaks at a recorded gap that concerns its data and draws no line or band across it (S6).

## Out of scope

- Shading gap spans in the chart; E3 (a gap shorter than a step breaks no line).
- A gap list outside the history view (a page of its own, the services, processes, network or overview pages); the wording of `gap` rows in
  the incident timeline.
- Telling a server restart from an agent stop in the cause text.

## Open questions

- Which view lists the gaps? Answered: the history view, where *Not here* already plans the list and whose query already returns the gaps
  of its range (Lead).
- How is `Agent not running` known, given that a `no_data` gap cannot tell a stopped agent from a silent one? Answered: by the plan, from
  data that shows the stop (an agent record of its stop, or an inference the plan justifies against records 0110 and 0180); a span the data
  does not explain reads `No data recorded, cause unknown` (E2), so no guess is shown as a cause (Lead, guarantee *No data gaps unless
  explicitly recorded*).

## Area documents

- [History view](../../docs/areas/web-ui-history-view.md): the table *Gaps* with its columns, cause and state texts, order, the note at
  the cap; *Not here* no longer names the list.
- [Incidents view](../../docs/areas/web-ui-incidents-view.md): the charts break at a recorded gap; [Web UI](../../docs/areas/web-ui.md),
  *Charts*, if the incidents chart stops refusing a gap.
- [Time-series queries](../../docs/areas/time-series-query.md), *Gaps*: the covering rule of E1 if the query applies it.
- [Agent](../../docs/areas/agent.md), *Gaps*, and [Detection, alerts and reports](../../docs/areas/detection-and-reports.md): how a stop
  becomes `agent_not_running`.
