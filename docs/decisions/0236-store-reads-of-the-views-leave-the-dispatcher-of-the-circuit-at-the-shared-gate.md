# 0236: Store reads of the views leave the dispatcher of the circuit at the shared read gate

- **Status:** Accepted
- **Date:** 2026-12-25
- **Area:** Web UI
- **Source:** Issue #501
- **Supersedes:** —

## Context

Microsoft.Data.Sqlite ([0077](0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md)) has no asynchronous I/O: its `…Async` methods run
to the end on the calling thread. A view starts its reads on the dispatcher of its circuit
([0081](0081-backend-host-two-listeners-json-logs-blazor-interactive-server.md)), so with a free slot in the gate
([0106](0106-logs-view-address-as-the-view-bounded-search-pages-template-lines-by-normalization.md)) the whole read held the dispatcher. The
circuit then sends no render and handles no click until the read ends. The report page
([0108](0108-report-page-one-block-model-outage-pages-by-rerun-language-in-the-address.md)) reads every log line, so after a click on *Report* the
old page stayed for the whole run, up to its deadline of 2 minutes, and leaving the page could not cancel the run. The page tests did not
show it, because their scripted readers are really asynchronous.

## Options considered

1. **The gate always yields to the thread pool before it runs the call** — one place that every store read of every view already passes; at
   most two calls run at once, so at most two pool threads are held.
2. **`Task.Run` around the run in the report page or its service** — cures the slowest page only; the other views hold their circuit for up to
   their deadline of 10 seconds, and each new view has to remember it.
3. **`Task.Run` in the store** — also changes ingest, retention, imports and the commands, which have no dispatcher and gain nothing.
4. **`Task.Yield()` in the page before the read** — lets the waiting text through, but resumes on the dispatcher, so clicks still wait and the run
   is still not cancelled.

## Decision

Option 1: the shared read gate runs every call on the thread pool, never on the context of its caller, whether or not a slot is free. What
the user can rely on is in [Web UI](../areas/web-ui.md) (*Store reads of the views*).

## Consequences

- A view that reads the store outside the gate brings the defect back; every view reads through it.
- A read costs one more switch to the thread pool; the report makes one per page of 1,000 lines.
- Work of a page that is not a store read, such as building its rows, still runs on the dispatcher.
- The actions a page starts together now run concurrently: they share the two slots, and each one's deadline counts its wait for a slot, where
  the blocked dispatcher used to run them one after another.
- A page can now get a new address while it reads, so it has to cancel every read the new address makes stale; the incident page did not.
- A test of this property needs a reader that blocks its thread or records where it ran, not one that awaits a signal.
