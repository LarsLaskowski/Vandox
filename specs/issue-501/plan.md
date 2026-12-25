# Plan: A store read of a view blocks its live connection, so the click on Report shows no page

Source: Issue #501
Tier: standard — the thread on which the store reads of all views run changes, which changes what the user sees during a read; no security control changes.
Security areas touched: Web UI login (area 3 of `.squad/project.md`: it names every page under `Components/Pages/`, and `IncidentPage` and `LogsPage` change; who may read or write stays as it is)

## Problem / root cause

`SqliteStore` reads through Microsoft.Data.Sqlite, whose `…Async` methods are synchronous. `WebReaderGate.RunAsync`
(`src/Vandox.Backend/Logs/WebReaderGate.cs`) awaits a free slot, which completes at once, and calls the store on the caller's thread. For a
page that is the dispatcher of its circuit. `ReportPage.RunAsync` calls `StateHasChanged()` and then `ReportService.RunAsync`, which reads every
stored log line without ever giving the dispatcher back. Until the run ends (deadline 2 minutes):

- the render of the new page is not sent, so the old page stays;
- the next clicks change the address in the browser, but their navigation waits in the circuit;
- the page cannot be disposed, so leaving it does not cancel the run.

"Not every time" fits the duration: a small database or a warm cache makes the run short. Every other view has the same defect for the
length of its reads (deadline 10 seconds per action). The overview is not affected: its refresh runs in `Task.Run` (`OverviewRefresher`).

Once the reads really leave the dispatcher, a gap in `IncidentPage.LoadAsync` becomes reachable: it clears the page and reads the new incident, but
leaves the window read of the previous one running with a live token. That read then sets `_window` under the new incident. Until now the
blocked dispatcher hid this. The fix closes it in the same change.

The flicker of the owner's comment is a separate cause (facts 7 to 10) and becomes a follow-up issue.

## Verified facts

Browser facts: headless Chromium against a Debug build of dab5fdb with 2,000,000 imported nginx lines, in a scratch worktree.

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | After the click on *Report* no page shows and the tabs stay clickable | Click at 3.6 s: address `/report`, main area and marked entry still *Overview*; click on *Incidents* at 6.7 s: address `/incidents`, still *Overview*; *Incidents* appeared at 14.2 s. Same from `/logs`. No error banner, no reconnect dialog, no log line | confirmed |
| 2 | The cause is the synchronous read on the dispatcher, not the report's rendering | With only the change of *Approach*: the report page with its waiting text shows within 0.3 s of the click, *Incidents* within 0.2 s of its click during the run, and an undisturbed run ends in the report | confirmed |
| 3 | The change breaks no existing test | `dotnet test tests/Vandox.Backend.Tests` in the scratch worktree: 2,529 passed, 0 failed | confirmed |
| 4 | All views read the store through `WebReaderGate` | `ServeCommand.AddReaders` and `Build` wrap each reader in a `Gated…` type, and every method of those calls `_gate.RunAsync` | confirmed |
| 5 | No page sets its state off the dispatcher once the reads really run elsewhere | Under `Components/Pages`, `ConfigureAwait(false)` occurs only in `OverviewPage`, which applies its model through `InvokeAsync`; the others await with `ConfigureAwait(true)` | confirmed |
| 6 | `/network` is not affected (issue) | By reading: its reads pass the same gate on the dispatcher (fact 4), so it blocks for their length; not measured on that page | refuted |
| 7 | The application itself makes a page flicker about once a minute | All eight pages watched for 130 s with a mutation observer: the only change is the text *Updated …* of the overview every 30 s; no reload, no closed connection | refuted |
| 8 | The blocked circuit causes a reconnect | Read held for 110 s in a scratch build: the server's pings kept arriving every 15 s and the connection stayed open | refuted |
| 9 | A cut live connection looks like a flicker | A test proxy that cut the WebSocket every 20 s: the reconnect dialog covered the page for about 0.05 s each time and vanished. Without WebSocket (long polling) nothing showed in 130 s | confirmed |
| 10 | Such a cut is what the reporter saw | to verify: browser console and proxy settings at the moment of the flicker, by the Product Manager in the follow-up issue; nothing in this plan rests on it | unverified |
| 11 | On the incident page the result of a superseded read can appear | Read in `IncidentPage.LoadAsync`: neither `Reset()` nor the read of the new incident cancels `_windowRunner`; the Devil's Advocate measured the charts of incident 7 under incident 8 on `IncidentPageHarness` | confirmed |
| 12 | On the other pages it cannot | Read in the logs, templates, incidents, history, processes, network, services and report pages: each action checks its token after its reads and before it sets state, and a new address supersedes or cancels the runners whose result it makes stale | confirmed |

## Acceptance criteria

- AC1: A call given to the shared read gate from the dispatcher of a circuit does not run on that dispatcher, although a slot is free.
- AC2: While a store read of the report page blocks its thread, the page is rendered with its title and its waiting text (`ReportsView.Running`), and
  the report appears once the read ends.
- AC3: Leaving the report page while a store read blocks its thread disposes the page without waiting for that read, and the token of the read is
  cancelled.
- AC4: When the number of the incident page changes while the window of the previous incident is read, the token of that read is cancelled at once, before
  the new incident has been read and also when the new number is not positive, and the charts of the previous incident never appear under the new one.
- AC5: From the moment the address of the logs page changes until its search has ended, and also when the new address is not valid, the page offers
  none of *First page*, *Next page*, *Continue* and *Context* of the previous address.

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `WebReaderGateRunsTheCallOutsideTheDispatcherOfTheCaller` | `tests/Vandox.Backend.Tests/WebReaderGateTests.cs` |
| AC2 | `ReportPageShowsTheWaitingTextWhileAReadBlocksItsThread` | `tests/Vandox.Backend.Tests/ReportPageTests.cs` |
| AC3 | `ReportPageCancelsABlockingReadWhenDisposed` | `tests/Vandox.Backend.Tests/ReportPageTests.cs` |
| AC4 | `IncidentPageCancelsTheWindowReadOfThePreviousIncident` (new number: another incident, 0), `IncidentPageCancelsTheReadOfThePreviousIncident` | `tests/Vandox.Backend.Tests/IncidentPageTests.cs` |
| AC5 | `LogsPageOffersNoFirstPageWhileTheTemplateOfANewAddressIsRead`, `LogsPageOffersNoButtonsWhileANewAddressWaitsForARead`, `LogsPageOffersNoFirstPageForAnInvalidAddress` | `tests/Vandox.Backend.Tests/LogsPageTests.cs` |

The first four fail on the code before the change, those of AC5 on 021f4d3; `IncidentPageCancelsTheReadOfThePreviousIncident` fails without
`_runner.CancelCurrent()`. How they observe it:

- AC1: inside `Dispatcher.CreateDefault().InvokeAsync(…)` the test calls the gate (free slots) with a call that records
  `dispatcher.CheckAccess()` and returns a completed task; the recorded value is false. Nothing blocks, so nothing hangs on the old code.
- AC2, AC3: `ReportPageHarness` over `new GatedRecordReader(records, gate)`, where the `Before` hook of the `ScriptedRecordReader` blocks its
  thread (`ManualResetEventSlim.Wait` with a time limit) instead of awaiting. A reader that awaits, as in `ReportPageCancelsTheRunWhenDisposed`,
  passes on the old code. The test keeps its own reference to the inner reader, because `harness.Records` is an unused one here.
  - Order: `AddAsync` in `Task.Run` (the old code blocks the caller), then `records.WaitForCallsAsync(1)`, then the check.
  - The markup is read only through `WaitForHtmlAsync`, which goes through the renderer's dispatcher; `harness.Html()` from the test's thread
    already has the waiting text on the old code. The test asserts that the hook was not released at that moment.
  - `WaitForHtmlAsync` and `DisposeAllAsync` each get their own `WaitAsync` limit, shorter than the limit of the hook.
  - A `finally` releases the hook and awaits the `AddAsync` task before the harness and the gate are disposed.
- AC4: awaiting doubles are enough, no gate needed. The window read of the first incident waits on a signal and ignores its token; the page gets the
  new number while the read of the new incident is held in `FakeIncidentBrowser.Before`. The token is asserted **now**: later the old code
  cancels it too, when the new window read starts. Then the old window read is released with data for a chart, the new incident is released, and with its
  own window read held the page shows the new incident without a chart title. For 0 only the token and the text for an unknown incident apply.
  Second test: the read of the first incident itself is held and ignores its token, the number becomes 0; the token is cancelled at once, and
  after the release only the text for an unknown incident shows.
- AC5: each test starts on the second page of `?template=5`. (1) The template read of `?q=x&template=5` is held: no *First page*; after the release
  the template section and the lines show. (2) A *Context* read is held and ignores its token, then the address changes: before the release
  there are no lines and none of the buttons. This one fails when the reset stays inside the action. (3) The address becomes invalid.

## Approach

One statement changes in `WebReaderGate.RunAsync`: the wait for the slot is awaited with
`ConfigureAwait(ConfigureAwaitOptions.ForceYielding)` instead of `ConfigureAwait(false)`. The await then always yields and resumes on the
thread pool, also when a slot is free. A comment at the statement says why (SQLite reads are synchronous and would hold the circuit's
dispatcher; record 0236), so nobody simplifies it back. The method's summary says that the call runs on the thread pool.

In `IncidentPage.LoadAsync`, `_runner.CancelCurrent()` and `_windowRunner.CancelCurrent()` run before `Reset()`, so also before the return for a
number that is not positive.

In `LogsPage.SearchAsync`, the reset of the result (from `_searching = true` to `StateHasChanged()`) moves out of the action, before
`_runner.RunAsync`, because an action first waits for the end of the superseded read; with `reload` it also sets `_position = null`. A button
of the old address can then no longer supersede the load of the new one. The branch for an invalid address in `LoadAddressAsync` sets
`_position = null` too.

Cancellation while waiting, the slot count and the release in `finally` stay as they are. No user-visible text or layout changes.

Early draft PR: no

## Options considered

- **The gate yields (chosen)** — covers every view at one place.
- **`Task.Run` in `ReportPage` or `ReportService`** — leaves the other views blocked for up to 10 seconds per action.
- **`Task.Run` in `SqliteStore`** — also changes ingest, retention and the commands, which have no dispatcher.
- **`Task.Yield()` in the page** — shows the waiting text, but resumes on the dispatcher; clicks and the cancellation still wait.

## Affected projects and types

| Project | Type / file | Change |
| ------- | ----------- | ------ |
| Vandox.Backend | `src/Vandox.Backend/Logs/WebReaderGate.cs` | The await of the slot, its comment, the summary of `RunAsync` |
| Vandox.Backend | `src/Vandox.Backend/Components/Pages/IncidentPage.razor.cs` | `LoadAsync` cancels both runners first |
| Vandox.Backend | `src/Vandox.Backend/Components/Pages/LogsPage.razor.cs` | `SearchAsync` resets the result before the action; the position goes with the address |
| Vandox.Backend.Tests | `WebReaderGateTests.cs`, `ReportPageTests.cs`, `IncidentPageTests.cs`, `LogsPageTests.cs` | The tests above |

## Signatures (for the Dev's skeleton)

None: no member is added and no signature changes, so step 4 has nothing to build.

## Test files

`WebReaderGateTests.cs`, `ReportPageTests.cs`, `IncidentPageTests.cs` and `LogsPageTests.cs` in `tests/Vandox.Backend.Tests/`, all existing.

Existing test code that calls a changed signature: none.

Files of the change no unit test can cover: none.

## Areas

- `docs/areas/web-ui.md` (+60 words)
- `docs/areas/web-ui-incidents-view.md` (+20 words)
- `docs/areas/web-ui-logs-view.md` (+25 words)

## Documentation updates

Owner: Dev.

- `docs/areas/web-ui.md`, *Store reads of the views*: a bullet that a store read never holds up the live connection of its page: while it runs, the page
  shows its waiting text, other links work, and leaving the page cancels the read. *Related decisions*: record 0236.
- `docs/areas/web-ui-incidents-view.md`, *Calls and deadline*: opening another incident cancels both reads of the previous one.
- `docs/areas/web-ui-logs-view.md`, *Search page*: a new address removes the lines and the page buttons of the previous one at once.
- `docs/ARCHITECTURE.md`, the sentence on the logs view with the "gate of two concurrent calls": the gate runs the calls off the live
  connection's dispatcher, with the link to record 0236.
- `CHANGELOG.md`, *Unreleased*, *Fixed*: issue #501, the click on *Report* now shows the page at once with its waiting text, other pages
  stay reachable during a read, and leaving the report stops its run.

Swept and unchanged: `docs/areas/web-ui-report-page.md` already promises the waiting text and the cancellation, which the fix makes true; the other
view documents only refer to *Store reads of the views*.

## Architecture check

The bound of two store reads at once and the readers left for `/healthz` stay: the slot is taken before the call and released after it. The gate
holds at most two pool threads; before, each read held the thread that served the circuit.

## Security considerations

- [x] Limits on parsed input: no limits.
- [x] Access: `[Authorize]` on the pages, the session check of the circuit and the note form are not touched; `IncidentPage` only cancels earlier.
- [x] Exceptions that reach the user: none new; those of the call reach the page as before.

## Decision records

- `docs/decisions/0236-store-reads-of-the-views-leave-the-dispatcher-of-the-circuit-at-the-shared-gate.md` (Proposed)

## Challenge

- **Major 1, the incident page can show the charts of the previous incident:** accepted. The race is in the code (fact 11) and this change makes it
  reachable, so it is fixed here: *Approach*, AC4 with its test, the affected files and the area document. Fact 5 now covers only the
  thread; fact 12 covers the order of the reads on the other pages. The security area of the pages is listed, so Security reviews the plan;
  the tier stays `standard`, as no control changes.
- **Minor 1, the AC2 test could pass on the old code:** accepted, in *Tests per criterion*.
- **Minor 2, the harness holds another reader, and the order of the clean-up:** accepted, in *Tests per criterion*.
- **Minor 3, actions of one page now run concurrently:** accepted, the proposed sentence is a consequence in record 0236.

## Out of scope / follow-ups

- The flicker about once a minute: a linked issue, since it was not reproduced and needs the browser console and the proxy settings of
  the reporter's setup (facts 7 to 10).

## Amendments

| Criterion | Change | Reason | Step | Decided by |
| --------- | ------ | ------ | ---- | ---------- |
| AC5 | added | Since reads leave the dispatcher, a click on a button of the old address can supersede the load of the new one | 8 | Lead |
