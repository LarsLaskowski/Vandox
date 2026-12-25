# Plan: A store read of a view blocks its live connection, so the click on Report shows no page

Source: Issue #501
Tier: standard — the thread on which the store reads of all views run changes, which changes what the user sees during a read; no security control changes.
Security areas touched: none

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

The flicker of the owner's comment is a separate cause (facts 7 to 10) and becomes a follow-up issue.

## Verified facts

Browser facts: headless Chromium against a Debug build of dab5fdb with 2,000,000 imported nginx lines, in a scratch worktree.

| # | Claim | Evidence | Status |
| - | ----- | -------- | ------ |
| 1 | After the click on *Report* no page shows and the tabs stay clickable | Click at 3.6 s: address `/report`, main area and marked entry still *Overview*; click on *Incidents* at 6.7 s: address `/incidents`, still *Overview*; *Incidents* appeared at 14.2 s. Same from `/logs`. No error banner, no reconnect dialog, no log line | confirmed |
| 2 | The cause is the synchronous read on the dispatcher, not the report's rendering | With only the change of *Approach*: the report page with its waiting text shows within 0.3 s of the click, *Incidents* within 0.2 s of its click during the run, and an undisturbed run ends in the report | confirmed |
| 3 | The change breaks no existing test | `dotnet test tests/Vandox.Backend.Tests` in the scratch worktree: 2,529 passed, 0 failed | confirmed |
| 4 | All views read the store through `WebReaderGate` | `ServeCommand.AddReaders` and `Build` wrap each reader in a `Gated…` type, and every method of those calls `_gate.RunAsync` | confirmed |
| 5 | No page touches its state off the dispatcher once the reads really run elsewhere | Under `Components/Pages`, `ConfigureAwait(false)` occurs only in `OverviewPage`, which applies its model through `InvokeAsync`; the others await with `ConfigureAwait(true)` | confirmed |
| 6 | `/network` is not affected (issue) | By reading: its reads pass the same gate on the dispatcher (fact 4), so it blocks for their length; not measured on that page | refuted |
| 7 | The application itself makes a page flicker about once a minute | All eight pages watched for 130 s with a mutation observer: the only change is the text *Updated …* of the overview every 30 s; no reload, no closed connection | refuted |
| 8 | The blocked circuit causes a reconnect | Read held for 110 s in a scratch build: the server's pings kept arriving every 15 s and the connection stayed open | refuted |
| 9 | A cut live connection looks like a flicker | A test proxy that cut the WebSocket every 20 s: the reconnect dialog covered the page for about 0.05 s each time and vanished. Without WebSocket (long polling) nothing showed in 130 s | confirmed |
| 10 | Such a cut is what the reporter saw | to verify: browser console and proxy settings at the moment of the flicker, by the Product Manager in the follow-up issue; nothing in this plan rests on it | unverified |

## Acceptance criteria

- AC1: A call given to the shared read gate from the dispatcher of a circuit does not run on that dispatcher, although a slot is free.
- AC2: While a store read of the report page blocks its thread, the page is rendered with its title and its waiting text (`ReportsView.Running`), and
  the report appears once the read ends.
- AC3: Leaving the report page while a store read blocks its thread disposes the page without waiting for that read, and the token of the read is
  cancelled.

## Tests per criterion

| AC | Test(s) | Test file |
| -- | ------- | --------- |
| AC1 | `WebReaderGateRunsTheCallOutsideTheDispatcherOfTheCaller` | `tests/Vandox.Backend.Tests/WebReaderGateTests.cs` |
| AC2 | `ReportPageShowsTheWaitingTextWhileAReadBlocksItsThread` | `tests/Vandox.Backend.Tests/ReportPageTests.cs` |
| AC3 | `ReportPageCancelsABlockingReadWhenDisposed` | `tests/Vandox.Backend.Tests/ReportPageTests.cs` |

All three fail on the current code. How they observe it:

- AC1: inside `Dispatcher.CreateDefault().InvokeAsync(…)` the test calls the gate (free slots) with a call that records
  `dispatcher.CheckAccess()` and returns a completed task; the recorded value is false. Nothing blocks, so nothing hangs on the old code.
- AC2, AC3: `ReportPageHarness` over `new GatedRecordReader(records, gate)`, where the `Before` hook of the `ScriptedRecordReader` blocks its
  thread (`ManualResetEventSlim.Wait`, itself bounded by a time limit) instead of awaiting. A scripted reader that awaits, as the existing
  `ReportPageCancelsTheRunWhenDisposed` uses, passes on the old code and proves nothing here. The test starts `AddAsync` in `Task.Run`,
  because the old code blocks the caller; every wait has a time limit, and a `finally` releases the hook.

## Approach

One statement changes in `WebReaderGate.RunAsync`: the wait for the slot is awaited with
`ConfigureAwait(ConfigureAwaitOptions.ForceYielding)` instead of `ConfigureAwait(false)`. The await then always yields and resumes on the
thread pool, also when a slot is free. A comment at the statement says why (SQLite reads are synchronous and would hold the circuit's
dispatcher; record 0236), so nobody simplifies it back. The method's summary says that the call runs on the thread pool.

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
| Vandox.Backend.Tests | `WebReaderGateTests.cs`, `ReportPageTests.cs` | The three tests |

## Signatures (for the Dev's skeleton)

None: no member is added and no signature changes, so step 4 has nothing to build.

## Test files

`tests/Vandox.Backend.Tests/WebReaderGateTests.cs` and `tests/Vandox.Backend.Tests/ReportPageTests.cs`, both existing.

Existing test code that calls a changed signature: none.

Files of the change no unit test can cover: none.

## Areas

- `docs/areas/web-ui.md` (+60 words)

## Documentation updates

Owner: Dev.

- `docs/areas/web-ui.md`, *Store reads of the views*: a bullet that a store read never holds up the live connection of its page: while it runs, the page
  shows its waiting text, other links work, and leaving the page cancels the read. *Related decisions*: record 0236.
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
- [x] Exceptions that reach the user: none new; those of the call reach the page as before.

## Decision records

- `docs/decisions/0236-store-reads-of-the-views-leave-the-dispatcher-of-the-circuit-at-the-shared-gate.md` (Proposed)

## Out of scope / follow-ups

- The flicker about once a minute: a linked issue, since it was not reproduced and needs the browser console and the proxy settings of
  the reporter's setup (facts 7 to 10).
