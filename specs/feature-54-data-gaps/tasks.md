# Tasks: Make data gaps visible

Plan: [plan.md](plan.md)

| # | Group | Task | Files | Criteria | Depends on | Owner | Done |
| - | ----- | ---- | ----- | -------- | ---------- | ----- | ---- |
| 1 | G1 | Skeleton: `FlushUptime`, `recordDowntime`, `downtimeGap`, `kernelProc` | `internal/agentstate/agentstate.go`, `internal/agent/agent.go` | AC3 | — | Dev | [ ] |
| 2 | G1 | Tests first: `TestDowntimeGap` (with the non-UTC case), `TestRun_RecordsDowntimeGapFirst`, `TestRun_FailedSchedulerPutsNoDowntimeGap`, `TestStore_FlushUptimeRefreshesTheSavedBoot`, `TestSaver_ClockStepMovesSavedEndToSaveTime`; adapt `Run` tests | `internal/agent/agent_test.go`, `internal/agentstate/agentstate_test.go` | AC3 | 1 | Tester | [ ] |
| 3 | G1 | Downtime gap after a successful `newScheduler` (UTC), uptime refresh at stop, `BootedAt` rebased at each uptime refresh, shared uptime function | `internal/agent/agent.go`, `internal/agentstate/agentstate.go` | AC3 | 2 | Dev | [ ] |
| 4 | G2 | Skeleton: `SeriesGapList` (`Gaps`, `CompleteUntil`), `GapsAsync` on `TimeSeriesService`, `SeriesGapCover.Apply` | `src/Vandox.Storage/` | AC2, AC3, AC4, AC5, AC6 | — | Dev | [ ] |
| 5 | G2 | Tests first: `SeriesGapCoverTests` (with `ApplySplitRestsStayWithinMaxGaps`), the storage tests of AC2-AC6 (with `QueryAsyncCutOverMaxGapsLowersGapsCompleteUntil` and the commented crash fixture); adapt the existing gap tests | `tests/Vandox.Storage.Tests/SeriesGapCoverTests.cs`, `tests/Vandox.Storage.Tests/TimeSeriesServiceTests.cs` | AC2, AC3, AC4, AC5, AC6 | 4 | Tester | [ ] |
| 6 | G2 | The cut with its `MaxGaps` cap and completeness time in `QueryAsync` and `GapsAsync` | `src/Vandox.Storage/SeriesGapCover.cs`, `src/Vandox.Storage/TimeSeriesService.cs` | AC2, AC3, AC4, AC5, AC6 | 5 | Dev | [ ] |
| 7 | G3 | Skeleton: `HistoryGapRow` (`Start`, `End`, `Cause`, `State`, `Collector`), `HistoryChartView.Gaps`, `HistoryView.CutGapsFormat`, `GapCauseText`, `GapStateText` | `src/Vandox.Backend/History/` | AC1, AC6 | 6 | Dev | [ ] |
| 8 | G3 | Tests first: history view, chart view and page tests | `tests/Vandox.Backend.Tests/HistoryChartViewTests.cs`, `HistoryViewTests.cs`, `HistoryPageTests.cs` | AC1, AC6 | 7 | Tester | [ ] |
| 9 | G3 | Gap table, texts, note 6, CSS | `src/Vandox.Backend/History/`, `src/Vandox.Backend/Components/Pages/HistoryPage.razor`, `src/Vandox.Backend/wwwroot/app.css` | AC1, AC6 | 8 | Dev | [ ] |
| 10 | G4 | Skeleton: `IncidentChartBreaks.Insert`, two-parameter `IncidentWindowReader` constructor and its DI line | `src/Vandox.Backend/Incidents/`, `src/Vandox.Backend/Hosting/ServeCommand.cs` | AC7 | 6 | Dev | [ ] |
| 11 | G4 | Tests first: breaks, window reader per chart, stacked `ChartData`; adapt constructor call sites | `tests/Vandox.Backend.Tests/IncidentChartBreaksTests.cs`, `IncidentWindowReaderTests.cs`, `IncidentPageHarness.cs`, `ChartDataTests.cs` | AC7 | 10 | Tester | [ ] |
| 12 | G4 | Breaks, gap read, stacked break point, `stackGaps` in `charts.js`; *Image build check* | `src/Vandox.Backend/Incidents/`, `src/Vandox.Backend/Components/Charts/ChartData.cs`, `src/Vandox.Backend/wwwroot/js/charts.js` | AC7 | 11 | Dev | [ ] |
| 13 | G5 | Documentation: the area documents of *Areas*, `docs/ARCHITECTURE.md`, `CHANGELOG.md` (no new API) | `docs/areas/`, `docs/ARCHITECTURE.md`, `CHANGELOG.md` | AC1, AC2, AC3, AC4, AC5, AC6, AC7 | 3, 6, 9, 12 | Dev | [ ] |
