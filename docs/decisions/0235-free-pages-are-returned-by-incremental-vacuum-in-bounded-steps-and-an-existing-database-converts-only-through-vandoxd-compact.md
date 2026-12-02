# 0235: Free pages are returned by incremental vacuum in bounded steps, and an existing database converts only through `vandoxd compact`

- **Status:** Accepted
- **Date:** 2026-12-01
- **Area:** Database maintenance
- **Source:** Issue #55
- **Supersedes:** —

## Context

Retention frees pages inside `vandox.db` but never shrinks it (record
[0212](0212-retention-frees-space-inside-the-database-file-not-on-the-volume.md)). SQLite returns free pages to the volume only
through `VACUUM` or through `auto_vacuum`, which must be set before the first table exists or be switched by one full `VACUUM`.
Probes with SQLite 3.53 showed: `PRAGMA auto_vacuum=INCREMENTAL` is ignored once `journal_mode=WAL` has written the header of a new
file and takes effect when it comes first; `PRAGMA incremental_vacuum(N)` releases one page per step of the statement, and Microsoft.Data.Sqlite's `ExecuteNonQuery` steps it
to its end; the released pages
leave the file only at a checkpoint, and a `TRUNCATE` checkpoint reports busy while a reader holds a snapshot; a full in-place
`VACUUM` builds its copy as a temporary database, which in the container lies in the `tmpfs` on `/tmp`, in RAM. The Product
Manager decided that an existing database is converted by an explicit sub-command run with the service stopped, never
automatically at start-up.

## Options considered

1. **`auto_vacuum=FULL`.** Truncates at every commit, the ingest batches included, and needs the same conversion. Rejected.
2. **Incremental vacuum in bounded steps from the maintenance service, then a `TRUNCATE` checkpoint that never waits for a reader**
   (chosen). A step holds the writer lock like a retention step; a checkpoint a reader blocks is retried before the next step.
3. **Convert at start-up.** Rewrites the whole file while ingest waits. Rejected by the Product Manager.
4. **`vandoxd compact` as an in-place `VACUUM`.** Stages a copy of the database in `/tmp`, against the memory limit. Rejected.
5. **`vandoxd compact` as `VACUUM INTO` a temporary file beside `vandox.db` under an exclusive lock, then a rename over it** (chosen):
   needs free space on the storage volume of the file size plus one page per `page_size / 5` pages and one page more (the
   pointer-map pages a conversion adds; probe: 7 pages more on a 20 MB file), no RAM, and leaves the database unchanged until the
   rename. It runs only as the owner of `vandox.db` and renames only after a completed checkpoint left the `-wal` empty.

## Decision

New databases are created with `auto_vacuum=INCREMENTAL` (set before the WAL pragma); the maintenance service releases free pages in
steps of at most 2,048 pages and truncates the `-wal` after a pass. An existing database stays as it is until `vandoxd compact`,
run with the service stopped, rewrites it in incremental mode through `VACUUM INTO` and a rename. The rules are in
[Database maintenance](../areas/database-maintenance.md).

## Consequences

- Incremental mode keeps pointer-map pages, a small cost on every page allocation; the write-throughput criterion is re-measured
  ([Storage](../areas/storage.md), *Write throughput*).
- Until an operator runs `vandoxd compact`, an upgraded installation keeps the behavior of record 0212 and logs a warning at start.
- `vandoxd compact` detects a running service only through the database lock, which it holds from before the copy until after the
  rename; the upgrade notes stop the container first all the same.
- Run as another user (root through `sudo docker run` without `--user`), `compact` would leave a `vandox.db` the service cannot
  open; it refuses before writing when its effective user is not the file's owner.
