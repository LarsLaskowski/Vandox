# Benchmarks

This document records how the performance criteria of Vandox are measured and what the measurements were.
Benchmarks live next to the tests of the code they measure (Go: a benchmark in the `_test.go` file; .NET: an opt-in test that runs only when `VANDOX_BENCHMARK` is set) or, when the reference host has no SDK, as a console program under `tools/`; they never assert a duration
([`UNIT_TESTS.md`](UNIT_TESTS.md)). Only results from the reference host count against a criterion; results
from the development host show the order of magnitude.

The reference host of the agent is the monitored server (*Agent footprint*), not the host below.

Reference host: a NAS (Intel Celeron J3455, running `vandoxd` in Docker). It has an SSD volume and a slower HDD volume; the
tables say which one a run used. The data directory of the container can be on either volume; the SSD is recommended.

## Storage write throughput

Criterion (issue #14, restated by [0083](decisions/0083-storage-write-criterion-is-the-median-of-five-batches-on-the-data-volume.md)):
the **median of five batches** of 10,000 records, each written in one transaction, takes under one second on the reference host, on the volume
that holds the database. The first batch (fresh database, start-up included) is reported next to it. Two programs measure it the same way: five
batches of 10,000 new agent metric points, one `WriteBatchAsync` call each, into one database that keeps the earlier batches' records; each prints
the time of every batch and the records per second.

- `tools/Vandox.StorageBenchmark`, a console program that needs only the .NET runtime and is what runs on the reference host. It stays in the
  repository to repeat the measurement after a change of the storage layer, the schema or the host.
- `WriteThroughputOfTenThousandMetricsPerBatch` (`tests/Vandox.Storage.Tests/WriteThroughputTests.cs`), an opt-in test for
  the development host.

Background: [0063](decisions/0063-storage-schema-records-table-typed-metric-and-log-tables-json-payloads.md),
[0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md) (the move to Microsoft.Data.Sqlite) and
[0083](decisions/0083-storage-write-criterion-is-the-median-of-five-batches-on-the-data-volume.md) (the writer change after the first
reference-host result). The earlier Go benchmark also measured log lines and a mixed batch; those variants are not ported.

### Procedure

On a machine with the .NET SDK, build the tool and copy the output folder to the reference host:

```bash
dotnet publish tools/Vandox.StorageBenchmark -c Release -o publish -p:DebugType=none
```

On the reference host (runtime only), with an existing folder on the volume that holds (or will hold) the database; the program creates its
database in a subfolder and removes it afterwards, and first prints how long a 4 KiB write takes to reach the disk on that volume:

```bash
dotnet publish/Vandox.StorageBenchmark.dll <existing folder on the data volume> [--batches N] [--size N] [--warmup]
```

`--warmup` writes a small batch first that is not counted, which shows how much of the first batch is start-up cost; `--backfill` runs the scenario of the agent timeline instead (below). On the development host the
same measurement runs with `dotnet run -c Release --project tools/Vandox.StorageBenchmark -- <folder>` or, as a test,

```bash
VANDOX_BENCHMARK=1 dotnet test tests/Vandox.Storage.Tests --filter WriteThroughput --logger "console;verbosity=detailed"
```

### Results

| Writer | Host | CPU | Date | First batch (ms) | Later batches (ms) | Median of five (ms) |
| ------ | ---- | --- | ---- | ---------------: | -----------------: | ------------------: |
| before [0083](decisions/0083-storage-write-criterion-is-the-median-of-five-batches-on-the-data-volume.md) | development host (4 vCPU) | Intel Xeon 2.10 GHz | 2026-10-07 | 499–679 | 277–584 | 309–390 |
| before 0083 | Reference host (Linux 4.4, .NET 10.0.10, SSD volume) | Celeron J3455 | 2026-10-07 | 1480 | 890–1119 | 1085 |
| after 0083 | development host (4 vCPU) | Intel Xeon 2.10 GHz | 2026-10-07 | 285–329 | 242–368 | 272–320 |
| after 0083 (cached parameters, synchronous calls) | Reference host (SSD volume) | Celeron J3455 | 2026-10-07 | 1043 | 797–1004 | 925 |
| after 0083 (and writer page cache of 16 MiB) | Reference host (SSD volume) | Celeron J3455 | 2026-10-07 | 1001 | 711–783 | **783** |
| after 0083 (and writer page cache of 16 MiB) | Reference host (HDD volume) | Celeron J3455 | 2026-10-07 | 1171 | 1079–1471 | **1171** |
| after the log templates of [0095](decisions/0095-log-templates-token-rules-statistics-in-the-write-path-usual-level-from-covered-hours.md) (two runs; metric batches run no template statement) | development host (4 vCPU) | Intel Xeon 2.10 GHz | 2026-10-12 | 273–386 | 185–402 | 273–282 |
| `main` at `3e9611b` (published program, three runs; see below) | Reference host (SSD volume, .NET 10.0.14) | Celeron J3455 | 2026-11-08 | 1,438–1,580 | 852–974 | **906–936** |

Outcome against the restated criterion on the reference host: **met on the SSD volume**. The current result is the row of 2026-11-08, measured with the writer of `main` at `3e9611b` (median 906 to 936 ms in three runs, about 10,300 to 11,700 records/s in the later batches); the 783 ms of the row of 2026-10-07 (12,800 records/s in a steady state)
is from before the agent timeline. The criterion is **not met on the HDD volume** (median 1171 ms, about 8,500 records/s). A 4 KiB write needs about 10 ms to reach the disk on the SSD and about 122 ms on the HDD: on the
SSD the writer is CPU-bound, on the HDD the median was about 390 ms higher (1171 against 783 ms, both before the agent timeline) because each commit waits for the disk. The database can be put on
either volume; the HDD works too, with the slower writes shown here, which is far above what the agent sends (hundreds of records per minute). The
first batch was about 250 ms slower than the later ones on the SSD before the agent timeline (fresh file, start-up; 1480 ms with the unchanged writer); in the run of 2026-11-08 it took 1,438 to 1,580 ms against 852 to 974 ms for the later batches. `ReadyToRun`
made no difference on the development host. The FTS5 remedy of record 0063 (option c) does not apply, because this measurement writes no log lines.
The development-host rows are not the reference host.

**Run of 2026-11-08 on the reference host.** The procedure above, with the tool published from `main` at `3e9611b` (`dotnet publish -c Release`, framework-dependent) and run
in the `mcr.microsoft.com/dotnet/runtime:10.0` container (Ubuntu 24.04.5 inside, .NET 10.0.14, 4 logical CPUs) with the folder on the SSD volume (two M.2 SSDs used as a normal
volume, not a cache); a 4 KiB write reached the disk in 9.0 to 10.0 ms (median). Three runs gave medians of five batches of 936, 934 and 906 ms, so the criterion of under 1000 ms
is met in all three; batches 2 to 5 took 852 to 974 ms and the first batch 1,438 to 1,580 ms. One run with `--warmup` gave a warm-up batch of 1000 records of 368 ms and
batches of 1331 / 856 / 872 / 897 / 907 ms, median 897 ms, met. The prediction below, made before this run (about 900 ms), held: measured 897 to 936 ms.

A different, slower procedure, not the one of this document: `dotnet run` inside the `mcr.microsoft.com/dotnet/sdk:10.0` container gave medians of 1112, 964 and 1077 ms (met in one
run of three; first batch 1.6 to 2.0 s). The `--backfill` scenario (below) was run three times with that procedure, five rounds each: medians of the filling batch 1603, 1487 and 1561 ms
(rounds 1378 to 2548 ms; first rounds 2010, 2548 and 2298 ms). With the published program the scenario ran once on 2026-11-09 (folder `/bench/bf4` on the SSD volume): rounds of 1804, 1482, 1366, 1338 and
1369 ms (5544, 6746, 7319, 7474 and 7302 records/s), median 1369 ms, fastest 1338 ms. It is a single run and the scenario has no criterion of its own.

**Listener marks** ([0116](decisions/0116-listeners-across-agent-starts-compared-when-stored.md)). The write path
also inserts a row of `connection_marks` for each usable agent connection snapshot and, once per batch, computes the comparison of each agent start
it affected. Measured on the development host (4 vCPU Intel Xeon 2.10 GHz, .NET 10, Debug build) through `SqliteStore.WriteBatchAsync` with the
same five batches of 10,000 records, three runs before and after the change (ms per batch, run 1 / run 2 / run 3):

| Batches | Before | After |
| ------- | -----: | ----: |
| 5 × 10,000 metric points (the case above) | 231 / 222 / 248 | 224 / 278 / 246 |
| 5 × 10,000 usable snapshots of 12 listeners each | 392 / 410 / 451 | 431 / 445 / 463 |
| a start stored first, then a 7-day backlog of snapshots in chronological batches of 1,008 (median per batch) | 36–37 | 35 / 47 / 47 |
| the same, total of the 10 batches | 354–368 | 363 / 452 / 447 |

A metric batch pays nothing for the marks, and a batch of usable snapshots pays one `connection_marks` insert and one index lookup of the next mark
for each of them. A start stored before a backlog of its predecessors is not decoded per record: the backlog's batches decoded two payloads in all
for the start (`ListenerMarkWriter.PayloadDecodes`, checked by a test). The programs of these runs were not kept in the repository; the first case is
`WriteThroughputOfTenThousandMetricsPerBatch`. The reference host is not measured.

**Agent timeline** ([0130](decisions/0130-live-or-backfilled-is-decided-at-write-time.md), [0180](decisions/0180-sequence-and-time-gaps-are-stateful-rows-that-become-final-after-a-quiet-wait.md), [0181](decisions/0181-the-agents-clock-offset-is-measured-from-caught-up-self-samples.md)).
The write path of a batch with an agent ID also classifies each record and keeps the agent's gaps, clock samples, sample times and stream row in
the same transaction ([Storage writing](areas/storage-writing.md), *Agent timeline*). Measured on the development host (4 vCPU Intel Xeon 2.10 GHz, .NET 10.0, Release build of the
tool, no flush cost: a 4 KiB write reaches the disk in 0.2-0.3 ms) with the contiguous scenario above, `tools/Vandox.StorageBenchmark` of
`origin/main` (before) and of this change (after), alternating, three runs each (ms per batch, batches 1 to 5; its metric points carry
capture times that repeat every hour, so the first batch inserts about 3,600 sample times and the later batches find them):

| Run | Before | After |
| --- | -----: | ----: |
| 1 | 304 / 375 / 351 / 212 / 194 (median 304) | 453 / 432 / 322 / 240 / 225 (median 322) |
| 2 | 280 / 330 / 340 / 262 / 247 (median 280) | 426 / 478 / 319 / 221 / 231 (median 319) |
| 3 | 279 / 325 / 308 / 211 / 215 (median 279) | 429 / 419 / 335 / 221 / 250 (median 335) |

The median of five batches rose from 279-304 ms to 319-335 ms (about 12 to 15 per cent), the first batches by about 120 ms: they pay a
sample-time row and its lookups for each new capture time of a metric, the later ones mostly the stream row and the classification. The criterion
stays met on the development host with a wide margin. A rise of the same proportion would put the reference host's 783 ms median at about 900 ms, still under one second; the
run of 2026-11-08 on the reference host above measured 897 to 936 ms.

The scenario of the backfill (`--backfill`, option of the same tool: `dotnet run -c Release --project tools/Vandox.StorageBenchmark -- <folder> --backfill [--size N]`)
is the costly path of the timeline: for each of five agents in one database, a small batch is stored, a small batch far above it opens a sequence gap of
10,000 numbers and a time gap of 10,020 seconds, and one batch of 10,000 metric points, each captured a second after the one before, fills the whole sequence
gap and the time gap (every point narrows the time gap, and the batch closes both). Three runs, ms of the filling batch for the rounds 1 to 5:

| Run | Filling batch (ms) |
| --- | -----------------: |
| 1 | 701 / 409 / 455 / 317 / 321 (median 409) |
| 2 | 644 / 415 / 375 / 364 / 339 (median 375) |
| 3 | 654 / 399 / 476 / 370 / 340 (median 399) |

Filling a gap of 10,000 numbers and 10,000 sample times costs about the same as a contiguous batch of 10,000 records after the first (median 375-409 ms;
the first round pays the start-up of the database): the numbers of a batch are applied as one run, so the gap row is written once, and each new sample time
costs a few index seeks. There is no "before" for this scenario, because `origin/main` keeps no gaps; the nearest comparison is the contiguous batch above. The program
removes its database afterwards and asserts nothing.

## Backup

Criterion (issue #55, [0234](decisions/0234-backups-are-made-with-vacuum-into-a-staging-file-in-the-storage-directory-and-copied-into-an-exclusively-created-file.md)):
while a backup runs, the median batch time of the write scenario of *Storage write throughput* (a fresh store, the median of five batches of 10,000 records)
on the volume of `data/` is at most twice its median without a backup on the same host; it is measured while the backend makes a real backup (its two
stages, the `VACUUM INTO` of the staging copy with its integrity check, and the byte copy into the backup file). On the reference host, in the run of 2026-12-02 (the head with the incremental `auto_vacuum` mode, a self-contained .NET 11 build, the `vandoxd`
container running beside the benchmark), the write scenario takes 1,286 ms even without a backup, above the bar of one second of *Storage write throughput*.
The row of 2026-11-08 (906 to 936 ms) is a different build under different conditions and is not compared with it. N1 is therefore the relative bound decided
by the Product Manager on 2026-12-02: the median during a backup is at most twice the median alone. The `auto_vacuum` mode of new databases (incremental) must not slow the write path by more than 3 per cent.

### Procedure

On the reference host, with the self-contained build of the head (`publish-sc`) and `BENCH` an empty folder on the volume of `data/` and `backups/`,
while the `vandoxd` container runs:

1. Three runs alone, no backup: `publish-sc/Vandox.StorageBenchmark "$BENCH"`.
2. Make a backup due: move the backups out of `backups/` (or delete the one of the dry run), then
   `START=$(date -u +%Y-%m-%dT%H:%M:%SZ)` and `sudo docker restart vandoxd`; the first tick makes the backup.
3. At once, until the backend logs the backup:

   ```bash
   until sudo docker logs --since "$START" vandoxd 2>&1 | grep -q 'backup written'; do date -u +%T; publish-sc/Vandox.StorageBenchmark "$BENCH"; done
   ```

4. Report the volume type (SSD or HDD), every run's median with its start time, and the time and seconds of event 89 (`backup written`); then put the
   backups back.

Pass condition: only runs ending before event 89 count, and at least five. The median of the counted medians is at most twice the median of the alone
medians: the criterion is met. (The first wording, both medians under 1,000 ms, was void on the reference host because the alone median is above 1 s;
had the alone median been under 1 s and the median during the backup at or above it, the backup's two stages would be paced.)

`--backup` measures the backup's own effect, not the criterion:

```bash
dotnet publish/Vandox.StorageBenchmark.dll <existing folder on the data volume> --backup [--size N]
```

The program builds a store of about 1 GiB in a subfolder, times five batches of `N` metric points (default 10,000) while nothing else runs, then
five more batches while `CopyToAsync` of the store runs into a file created beside it (`CreateNew`; restarted until the five batches have ended and
one copy has finished). Its batches write into that 1 GiB store, so its times are not those of the write criterion. It prints each batch with the stage
the copy was in (`VACUUM INTO` and check, byte copy), the medians alone, during a copy and per stage, their ratio and the seconds of each copy stage; it
prints no verdict, removes the subfolder afterwards and asserts nothing.
The effect of the `auto_vacuum` mode is the first scenario of *Storage write throughput*, run before and after the change of the pragma.

### Results

| Measurement | Host | CPU | Date | Result |
| ----------- | ---- | --- | ---- | ------ |
| storage benchmark, median of five batches, before / after the `auto_vacuum` pragma | development host (4 vCPU) | Intel Xeon 2.10 GHz | 2026-12-01 | 377 ms / 391.5 ms (median of the medians, +3.8 %; +3.1 % of the means) |
| `--backup`, 1 GiB store, median of five batches alone | development host (4 vCPU) | Intel Xeon 2.10 GHz | 2026-12-01 | 1,030 ms (856 to 1,030 ms over runs) |
| `--backup`, median of the batches during a copy | development host (4 vCPU) | Intel Xeon 2.10 GHz | 2026-12-01 | 893 ms; single batches up to 1.8 s |
| `--backup`, duration of one copy of 1 GiB (`VACUUM INTO`, check and byte copy) | development host (4 vCPU) | Intel Xeon 2.10 GHz | 2026-12-01 | 29.6 s |
| `--backup`, median of five batches alone (self-contained build of `75d6ee8` on the SSD data volume, the `vandoxd` container running beside it) | reference NAS | Celeron J3455 | 2026-12-02 | 3,874 / 3,975 / 3,875 / 3,788 / 4,040 ms, median 3,875 ms |
| `--backup`, batches during a copy | reference NAS | Celeron J3455 | 2026-12-02 | 24 batches, median 4,638 ms (1.20 times), slowest 6,544 ms, all in `VACUUM INTO` and the check (110.1 s) |
| `--backup`, byte copy of 888 MiB | reference NAS | Celeron J3455 | 2026-12-02 | 2.8 s, no batch in it |
| real backup of the dry run, ingest running | reference NAS | Celeron J3455 | 2026-12-02 | 13.76 GB in 771.9 s (about 56 s per GB) |
| write scenario, median of five batches alone (three runs, container running beside it) | reference NAS, SSD data volume | Celeron J3455 | 2026-12-02 | 1,286 / 1,349 / 1,255 ms, median 1,286 ms |
| write scenario during a real backup (median of 84 run medians) | reference NAS, SSD data volume | Celeron J3455 | 2026-12-02 | 1,363 ms, maximum 2,038 ms: 1.06 times the alone median; **N1 met** (at most 2 times) |
| `compact` of the dry run | reference NAS | Celeron J3455 | 2026-12-02 | 14,159,310,848 to 13,764,177,920 bytes |

The difference of the pragma (3.1 to 3.8 per cent) lies within the run-to-run spread of the storage benchmark on the development host (about
15 per cent either way), so it is not a measured slowdown; the Lead decided to accept it as noise. The batches during a copy were not slower than
those alone (the median alone is the larger of the two in these runs); `VACUUM INTO` and the byte copy take no writer lock. The "alone" median of
this scenario, on a store of 1 GiB, is itself near one second on the development host: the comparison that counts is the one between "alone" and
"during a copy", and the criterion on the reference host.
On the reference NAS the `--backup` baseline alone is near 3.9 s: the 1 GiB store is not the write scenario's fresh one, so the bar of one second does not
apply to this scenario; its ratio does (1.20 times). In the run of 2026-12-02 (the head with the incremental `auto_vacuum` mode, a self-contained .NET 11 build, the `vandoxd` container running beside the
benchmark) the write scenario itself is above one second there without any backup (1,286 ms alone; the flush of a commit takes about 8 to 11 ms on that host),
so the bar of one second is not met under those conditions; the row of 2026-11-08 (906 to 936 ms) is a different build under different conditions and is not
compared with it.
N1 is therefore the relative bound: the median during a real
backup, 1,363 ms, is 1.06 times the alone median, under the limit of 2 times; the criterion is met and the backup's stages are not paced.

## Retention steps

Criterion (issue #46, AC6): one step of the retention job stays within the work of one ingest batch, so ingest waits for at most one step
([Retention and rollups](areas/retention.md), *The job*). Measured with the `--retention` scenario of the storage benchmark: **the median of
five fold steps and the median of five removal steps are at or below the median of the five batches of 10,000 records of the same run**, on
the volume that holds the database. Only a run on the reference host counts against the criterion.

### Procedure

Publish the tool as above and run it on the reference host, on the volume that holds the database (the SSD volume):

```bash
dotnet publish/Vandox.StorageBenchmark.dll <existing folder on the data volume> --retention [--size N]
```

The reference host has no .NET 11 runtime installed, so the tool is published self-contained there and run without `dotnet`:

```bash
dotnet publish tools/Vandox.StorageBenchmark -c Release -r linux-x64 --self-contained -p:DebugType=none -o publish-sc
publish-sc/Vandox.StorageBenchmark <existing folder on the data volume> --retention
```

`--retention` cannot be combined with other options but `--size N`, the number of metric points per batch (default 10,000, 1 to 20,000). The
program writes, in a fresh database, 5,000 imported metric points and 5,000 held ones (agent points inside a stored hold of their window) 80
and 75 days before a fixed clock, then five batches of `N` agent metric points 60 days before it (the raw period is 30 days); the times of
the batches are printed. Then it folds the first step, which holds the imported and the held values and is not counted, and times every
fold step that follows (five at the default size), and times the first five removal steps, which walk past the imported and the held values
before they remove expired ones. It prints the median batch, the median fold step, the median removal step and whether both steps are at or
below the batch.

### Results

| Host | Date | Volume | Size | Median batch | Median fold step | Median removal step | Verdict |
| ---- | ---- | ------ | ---: | -----------: | ---------------: | ------------------: | ------- |
| development host (4 logical CPUs, Ubuntu 24.04), not the reference host | 2026-11-14 | local disk | 10,000 | 314 ms | 14 ms | 37 ms | order of magnitude only |
| Reference host (Linux 4.4, 4 logical CPUs, .NET 11.0.0 self-contained, branch head 24c76b2) | 2026-11-14 | SSD volume | 10,000 | 1246 ms | 88 ms | 246 ms | **AC6 met** |

The run on the reference host SSD volume is recorded above (Product Manager). Batches 1528, 1315, 1231, 1206, 1246 ms
(median 1246 ms); fold steps 94, 88, 95, 87, 53 ms (median 88 ms, each folding 10,000 values into 37 to 38 buckets); removal steps 246, 187, 339, 281, 222 ms
(median 246 ms; steps 1 and 2 remove 0 values while they walk past the imported and the held values, steps 3 to 5 remove 5,000 each). The fold step (88 ms) and
the removal step (246 ms) are at or below the median batch (1246 ms), so AC6 is met.

## Time-series query

Criterion (issue #47, AC10): **the reference workload runs in under one second, median of five runs, on the reference host** (the SSD
volume). It is the one-year query of [Time-series queries](areas/time-series-query.md): the service reads the rollups of eight series, one of
them `cpu_percent` with its eight modes (15 lines), at a target of 1,000 points, with the markers and gaps of the year. Only a run on the
reference host counts against the criterion.

### Procedure

Publish the tool and run it on the reference host as for the retention steps (self-contained on the reference host):

```bash
dotnet publish/Vandox.StorageBenchmark.dll <existing folder on the data volume> --query
```

`--query` takes no other option. In a fresh database under a fixed clock (2026-12-01 12:00 UTC) the program writes, through the store's batch
write, 15 metric lines (`system`: `cpu_percent` with the labels `mode` of eight modes, `mem_available_bytes`, `swap_used_bytes`, `load1`,
`load5`, `load15`, `filesystem_used_percent`; `self`: `agent_rss_bytes`), one value per line a minute for the last 30 days and one every 15
minutes before, back to a year before the clock; the hourly `service_state` re-records of 10 units over the year (87,600 records), a backup run
a day (a start and an end record), 50 OOM kills and 1,000 gap records. It folds every value into the rollups and then queries the 8 series
for the year at 1,000 points through `TimeSeriesService` over the store: one query that is not counted, then five that are timed. It prints the
times, the shape of the result and the median, and whether it is under one second.

After the fold the program drops the index `records_service_state` of schema step 15 and creates it again from the stored `service_state` records, and prints the
time of the creation: that is what the upgrade of a version 14 database costs once ([Storage](areas/storage.md), *Migration steps*). The
index is in place for the timed query runs.

After the median line the program prints a **breakdown**: five more runs of the same query through a wrapper that times every store read
(the reader lease included) and counts its calls. It prints, per part, the median time and the calls: the rollup steps of `cpu_percent`
(one call, eight label sets), of the other seven series (seven calls), the earliest unfolded time, the gap rows, the gap records, the
kernel events, the service changes, the previous service states, the boot reads and the backup runs, then the engine as the rest of the
query. It then times the read of the service changes and of the gap records alone and the steps of one `cpu_percent` label set, five times
each, and one reader lease (median of 20). The total of the breakdown runs differs from the median line by the run-to-run spread of the
host, which on the development host is up to a factor of two between two runs; the parts are what to compare.

The values older than 30 days are written every 15 minutes, not at the agent's default intervals (30 and 60 seconds): a query reads
rollup buckets, and the hourly buckets that a one-year query reads are the same in number, so the older density only makes the fold of the
setup shorter; the raw values of the last 30 days are written every minute. The database holds about 1.2 million records.

### Results

| Host | Date | Volume | Median query | Times | Verdict |
| ---- | ---- | ------ | -----------: | ----- | ------- |
| development host (4 logical CPUs, Ubuntu 24.04, .NET 11.0.0), not the reference host | 2026-11-14 | local disk | 791 ms | 791, 957, 762, 858, 731 ms | order of magnitude only |
| Reference host, published from the first implementation | 2026-11-15 | SSD volume | **2,386 ms** | 2,394, 2,449, 2,342, 2,386, 2,331 ms | **not met** (limit 1,000 ms) |
| development host, first implementation | 2026-11-15 | local disk | 717 ms, 624 ms | 608, 618, 778, 782, 717 ms; 866, 905, 624, 522, 518 ms | order of magnitude only |
| development host, after the first reductions (three runs) | 2026-11-15 | local disk | 468 ms, 306 ms, 382 ms | 472, 404, 425, 468, 513 ms; 297, 306, 291, 316, 346 ms; 355, 266, 399, 384, 382 ms | goal of 250 ms not reached; order of magnitude only |
| development host, with the covering index (three runs) | 2026-11-15 | local disk | 289 ms, 216 ms, 218 ms | 259, 229, 304, 289, 318 ms; 218, 189, 204, 216, 233 ms; 210, 179, 218, 415, 321 ms | goal of 250 ms reached (median of the three medians 218 ms); order of magnitude only |
| Reference host (Linux 4.4, 4 logical CPUs, .NET 11.0.0 self-contained), re-run with the covering index | 2026-11-15 | SSD volume | **795 ms** | 812, 784, 795, 864, 779 ms | **met** (limit 1,000 ms) |

The first reference-host run of 2026-11-15 (first implementation) wrote 1,219,780 records in 123 s and folded the values in 27 s, and the same database answered the query in 2,386
ms: 3.2 times the development host of that day (735 ms), so the reference host does not meet the criterion with the first implementation.
The development-host runs wrote the same records in 25 to 27 s, folded the values in 7 to 8 s, and answered with a 12-hour step, 730 times,
15 lines, 1,000 markers (cut) and 1,000 gaps (cut). A run on the development host is a measure of the code, not of the criterion; the
spread between two runs of the same code is large (the first run after the first reductions took 468 ms, the second 306 ms).

**Breakdown** (median of five runs through the timing reader, in ms; the reference host column is the run of 2026-11-15 with the covering index):

| Part | Calls | First implementation (two runs) | After the first reductions (three runs) | With the covering index (three runs) | Reference host with the covering index |
| ---- | ----: | -------------------: | --------------------: | --------------------: | --------------: |
| rollup steps, `cpu_percent` (8 label sets) | 1 | 97, 85 | 37, 46, 45 | 44, 44, 45 | 161.2 |
| rollup steps, the other seven series | 7 | 101, 79 | 36, 49, 47 | 43, 44, 41 | 152.1 |
| service changes (87,600 records of the year) | 1 | 505, 448 | 137, 167, 168 | 108, 107, 104 | 396.5 |
| gap rows, gap records, kernel events, backup runs, earliest unfolded, previous states | 6 | 19, 17 | 14, 17, 15 | 15, 16, 15 | 60.3 (gap rows 28.0, gap records 14.1, backup runs 10.9, kernel events 2.9, previous states 2.5, earliest unfolded 1.9) |
| boot reads | 0 | 0, 0 | 0, 0, 0 | 0, 0, 0 | 0.0 |
| engine (the query less the reads) | | 12, not measurable | 3, 16, 6 | 3, 3, 21 | 37.3 |
| median of the breakdown runs | | 734, 618 | 226, 295, 281 | 213, 213, 225 | 807 |

In the first implementation the service changes took two thirds of the query (the statement alone 443 ms for 1,738 rows over the 87,600 `service_state`
records: it extracted four members of each record and ran six window functions over a sort by unit) and the rollup steps
a quarter (one read per label set that built a list of up to 8,760 buckets and merged them in the program). What the first reductions changed
([Time-series queries](areas/time-series-query.md), *Limits and errors*): the service changes are streamed once in capture order with three
members per record, the last record of each unit is kept in memory, and only the changed records and their predecessors are read in full;
the rollup steps are merged in SQL per step, with one prepared statement for all label sets of a series; and the restart and backup checks
read the boots once instead of once per check (this benchmark makes no boot read: 0 calls).

The goal of the first reductions was a development-host median of at most 250 ms (about 825 ms on the reference host at the factor of 3.2). The three runs
reached 468, 306 and 382 ms, the breakdowns 226 to 295 ms, so the goal is **not reached** and the reference host is estimated at about 1.2 s
(not measured). The remainder is the service changes (about 140 to 170 ms: SQLite fetches and parses 87,600 payloads, about 90 ms in a separate measurement, and
87,600 rows cross into the program), the rollup steps (about 70 to 95 ms: 15 label sets, each a statement of 4 to 6 ms inside its connection,
plus the label-set reads and a new reader connection for each call) and the engine. The further options (parallel reads, reader caches or
pooling, a covering index on `service_state`) were not taken in the first reductions.

**The covering index** ([0217](decisions/0217-service-state-members-are-indexed-for-the-restart-markers.md)): schema step 15 adds
`records_service_state`, and the three service reads (the stream, the rows of the changes and the previous states) read only the indexed
expressions, so SQLite answers them from the index without fetching or parsing a payload (`EXPLAIN QUERY PLAN` shows `COVERING INDEX
records_service_state` for each, pinned by a test). The service changes fell from 137 to 168 ms to 104 to 108 ms; the three runs reached
289, 216 and 218 ms (the first run of a series after the database is written is the slowest), the goal of at most 250 ms is reached on the
development host with a median of 218 ms of the three medians (the reference host was estimated at about 0.7 s at the factor of 3.2 and measured 795 ms,
see below). The
remainder of the service changes is the 87,600 index rows crossing into the program. **Building the index** on this database (87,600 `service_state` records among 1.2 million) took 257, 243 and 282 ms; this is the cost of
the upgrade of a database at version 14, during which the writer is busy ([Storage](areas/storage.md), *Migration steps*); at the factor
of 3.2 about 0.8 to 0.9 s on the reference host (estimated; measured below at 899 ms).

**Re-run on the reference host with the covering index** (Product Manager, 2026-11-15, self-contained build of the merged implementation, on the SSD volume,
Linux 4.4, .NET 11.0.0, 4 logical CPUs). The tool wrote 1,219,780 records in 129 s
and folded 1,130,400 values in 28 s; the service state index was rebuilt over the 87,600 service records in **899 ms** (the cost of the
upgrade of a version 14 database on the reference host). The five query times were 812, 784, 795, 864 and 779 ms, median **795 ms**: the
criterion (under 1,000 ms) is **met**, with a margin of about 20 percent. The earlier row (2,386 ms, not met) stays as the
record of the first implementation; the run is 3.0 times faster, and 3.6 times the development-host median of 218 ms (the factor of 3.2
used for the estimate was too low).

The breakdown of the reference host (median of five runs, 807 ms in total, in the table above) shows the service changes as the largest part, 396.5
ms or about half of the query (the read alone took 380.3 ms for 1,738 rows), then the
rollup steps with 313.3 ms (`cpu_percent` 161.2 ms in one call, the other seven series 152.1 ms in seven calls), the six smaller reads with 60.3 ms and the
engine with 37.3 ms; no boot read is made (0 calls). The statement alone for the steps of one `cpu_percent` label set took 16.8 ms (730
rows), and one reader lease 1.13 ms. The remaining parallel reads, reader caches or pooling were not needed.

## Program rollups

Criteria (issue #458, AC7): a fold step stays within the work of one ingest batch (N2); the disk growth of a day of snapshots is measured
and stated (N4); a one-year read of the top programs returns within the views' 10-second deadline (N3)
([Program rollups](areas/program-rollups.md)). Measured with the `--programs` scenario of the storage benchmark. Only a run on the reference
host counts against a criterion.

### Procedure

Publish the tool as for the retention steps and run it on the reference host, on the volume that holds the database (the SSD volume):

```bash
dotnet publish/Vandox.StorageBenchmark.dll <existing folder on the data volume> --programs
```

`--programs` takes no other option. It measures, each in a fresh database under a fixed clock (2026-12-01 12:00 UTC):

- **N2**: five batches of 10,000 metric points and 500 process snapshots of 80 programs each; it times the fold steps against the median
  batch (each step folds the metric values and up to 500 snapshots or 2 MiB of snapshot data, whichever comes first).
- **N4**: a day of one snapshot a minute (1,440 snapshots of 80 programs); `page_count` before and after the fold, with the page size, and
  the time and steps of the fold.
- **N3**: a year of 8,760 hourly snapshots, folded; the median of five one-year reads at a 6-hour step, memory, *n* = 10. It then drops
  the program tables and the watermark, rebuilds them as schema step 16 does and prints the time of that step.
- **Worst case**: one fold step of 10,000 metric points and snapshots of 4,096 programs with 1,024-byte names, and one snapshot of about
  16 MiB, reported beside the typical figures.

### Results

| Host | Date | Volume | Median batch | Median fold step | N4: a day (1,440 snapshots) | Year folded | One-year read, median of 5 | Schema step 16 | Worst case | Verdict |
| ---- | ---- | ------ | -----------: | ---------------: | --------------------------- | ----------- | -------------------------: | -------------: | ---------- | ------- |
| development host (sandbox, 4 logical CPUs, Ubuntu 24.04, .NET 11), not the reference host | 2026-11-21 | local disk | 517 ms | 125 ms (275 snapshots per step, limited by the 2 MiB budget) | `page_count` 2,996 to 3,699 at 4,096-byte pages (+703 pages, +2,812 KiB); fold 376 ms in 6 steps | 11,382 ms in 32 steps | 382 ms (458, 372, 382, 365, 382 ms) | 21 ms (a version 15 database reverted by hand: the creation of the tables and the index build only) | 10,000 metrics and one 4,096-program snapshot: 35 ms in 1 step; one snapshot of about 16 MiB: 33 ms in 1 step | order of magnitude only |
| Reference host (Linux 4.4, 4 logical CPUs, .NET 11.0.0 self-contained linux-x64, branch head 75e433a) | 2026-11-21 | SSD volume | 1,667 ms (3,923, 1,846, 1,537, 1,667, 1,616 ms) | 317 ms (steps 1 to 10: 1,215, 480, 369, 379, 317, 270, 304, 286, 274, 38 ms; 275 snapshots and 60 to 61 program buckets per step) | `page_count` 2,996 to 3,699 at 4,096-byte pages (+2,812 KiB); fold 1,464 ms in 6 steps | 50,399 ms in 32 steps (1,368 to 1,707 ms per step, 550 program buckets each) | 1,270 ms (1,527, 1,257, 1,270, 1,264, 1,284 ms; 1,460 steps, 10 programs) | 62 ms (a version 15 database reverted by hand: the tables and the index build only) | 10,000 metrics and one 4,096-program snapshot: 185 ms in 1 step; one snapshot of about 16 MiB: 103 ms in 1 step | **N2 met** (fold step 317 ms within the median batch of 1,667 ms); **N3 met** (read far within 10 s) |

The development-host row shows the order of magnitude: the fold step (125 ms) is at about a quarter of that run's median batch (517 ms),
and the read is far below the deadline. On the reference host the median fold step (317 ms) is about 19 % of the median batch (1,667 ms), which meets
N2. A step whose snapshots each fall into a bucket of their own, as in the year of hourly snapshots
(550 program buckets per step), took 1,368 to 1,707 ms: at most about 2 % above the median batch and below the slowest batch (3,923 ms); the first
fold after an upgrade of an agent's snapshots, taken every minute, resembles the day of N4 instead (1,464 ms in 6 steps). The
one-year read (1,270 ms) is far within the 10-second deadline. The published tool was the self-contained build, because the NAS has no .NET 11 runtime
(*Retention steps*). The first batch (3,923 ms) wrote into a fresh file and the first fold step (1,215 ms) held the first 10,000 metric values.

## Connection rollups

Criteria (issue #486, AC9): a fold step stays within the work of one ingest batch (N1); the disk growth of a day of one snapshot a minute
is measured and stated (N3); a read of states and programs, and a read of remote addresses, over one year at a 6-hour step and over 1,095
days (the default `retention.rollups_1h`) at a 1-day step return within the views' 10-second deadline, with every snapshot naming 25 addresses
no earlier snapshot named (N2, N7) ([Connection rollups](areas/connection-rollups.md)). Measured with the `--connections` scenario of the
storage benchmark. Only a run on the reference host counts against a criterion. The run on the reference host is recorded below (Product Manager).

### Procedure

Publish the tool self-contained as for the retention steps and run it on the reference host, on the volume that holds the database (the SSD
volume):

```bash
dotnet publish tools/Vandox.StorageBenchmark -c Release -r linux-x64 --self-contained -p:DebugType=none -o publish-sc
publish-sc/Vandox.StorageBenchmark <existing folder on the data volume> --connections
```

On a host with the .NET 11 runtime the tool runs as `dotnet publish/Vandox.StorageBenchmark.dll <existing folder> --connections`.
`--connections` takes no other option. It measures, each in a fresh database under a fixed clock (2026-12-01 12:00 UTC) and the default
periods:

- **N1**: five batches of 10,000 metric points, 500 process snapshots of 80 programs and 500 regular connection snapshots (13 states, 40
  processes of 15 programs, 25 remote addresses no earlier snapshot named, and the 30 listeners of a Plesk host); it times the fold steps
  against the median batch, and the steps that only trim. A regular snapshot is the cut the agent makes (25 remote addresses); each
  folding step's line names its values, process and connection snapshots, connection buckets and trimmed addresses.
- **Worst case**: one fold step of 10,000 metric points and 8 full snapshots (4,096 remote addresses and 4,096 connections each, 30
  listeners), up to the 2 MiB budget, reported beside the typical figures.
- **N3**: a day of one snapshot a minute (1,440 regular snapshots, 25 new addresses each); `page_count` before and after the fold and the
  trim, with the page size, the number of rollup rows left and the time and steps of the pass.
- **N2**: 1,095 days of hourly buckets at the trimmed size (26,280 buckets of 100 addresses, 13 states and 15 programs, 3,363,840 rows),
  written directly into the tables by SQL (not folded; the time of the write is reported); the median of five reads of states and
  programs and of addresses over the last year at a 6-hour step, and over all 1,095 days at a 1-day step.
- **N7**: one hour of 1,500 addresses folded before it ends, and the pass that trims it.
- **Schema step 17**: a year of 8,760 hourly regular snapshots stored, the database taken back to version 16 by hand, and the time of the
  open that applies step 17.

### Results

| Host | Date | Volume | N1: median batch | N1: median fold step | Trim-only steps | Worst-case step | N3: a day (1,440 snapshots) | Schema step 17 | Verdict |
| ---- | ---- | ------ | ---------------: | -------------------: | --------------- | --------------- | --------------------------- | -------------: | ------- |
| development host (sandbox, 4 logical CPUs, Ubuntu 24.04, .NET 11), not the reference host | 2026-11-23 | local disk (`/tmp`) | 663 ms | 350 ms (10 steps of 19 to 518 ms) | 22 steps, 158 ms in all (7.2 ms each), 95,800 addresses trimmed | 8 full snapshots: 3 folding steps (slowest 86 ms), 178 ms in all | +1,884 pages of 4,096 bytes (+7,536 KiB), 27,086 rollup rows after the trim; fold and trim 846 ms in 5 steps (137, 136, 189, 205 and 85 ms) and 14 trim-only steps of 6.7 ms each | 11 ms (8,760 stored hourly snapshots, the tables, the indexes and `records_connection_fold`) | order of magnitude only |
| Reference host (4 logical CPUs, .NET 11.0.0 self-contained) | 2026-11-24 | SSD volume | 1,942 ms (4,740, 2,110, 1,834, 1,942, 1,913 ms) | 1,203 ms (steps 1 to 10: 2,826, 1,245, 1,203, 1,232, 1,211, 1,147, 1,199, 712, 655, 95 ms) | 22 steps, 722 ms in all (32.8 ms each), 95,800 addresses trimmed | 3 folding steps (332, 189, 131 ms; slowest 332 ms), 651 ms in all | `page_count` 2,291 to 4,175 (+1,884 pages of 4,096 bytes, +7,536 KiB), 27,086 rollup rows; fold and trim 4,290 ms in 5 steps (840, 828, 895, 845, 374 ms) and 14 trim-only steps (507 ms, 36.2 ms each) | 47 ms | **N1 met** |

| Host | Date | Volume | Read | Range, step | States and programs, median of 5 | Addresses, median of 5 | Trim of an untrimmed hour (N7) | Verdict |
| ---- | ---- | ------ | ---- | ----------- | -------------------------------: | ---------------------: | -----------------------------: | ------- |
| development host (as above) | 2026-11-23 | local disk (`/tmp`) | 1,095 days written by SQL in 8.9 s | 1 year, 6 hours | 385 ms | 642 ms | 6 ms (1,500 addresses) | order of magnitude only |
| development host (as above) | 2026-11-23 | local disk (`/tmp`) | (same database) | 1,095 days, 1 day | 1,088 ms | 2,087 ms | | order of magnitude only |
| Reference host (as above) | 2026-11-24 | SSD volume | written by SQL in 55,489 ms | 1 year, 6 hours | 1,525 ms (1,743, 1,559, 1,513, 1,525, 1,521 ms; 1,460 steps, 10 programs) | 2,697 ms (2,691, 2,654, 2,697, 2,798, 2,737 ms; 20 addresses, 875,980 further) | 19 ms (1,500 addresses, 1 step, 100 kept) | **N2 met** |
| Reference host (as above) | 2026-11-24 | SSD volume | (same database) | 1,095 days, 1 day | 4,251 ms (4,275, 4,251, 4,204, 4,236, 4,253 ms; 1,096 steps) | 8,022 ms (7,966, 8,171, 8,022, 8,154, 7,980 ms; 2,627,980 further) | | **N2 met** |

On the development host the fold step (median 350 ms) is about half of the median batch (663 ms), and the slowest step (518 ms) stays below
it, which is the order of magnitude N1 asks for; a step of full snapshots (up to the 2 MiB budget) took at most 86 ms. The reads of both
kinds over 1,095 days at the trimmed size took 1.1 s and 2.1 s, far below the 10-second deadline. On the reference host the median fold step (1,203 ms) is about 62 % of the median batch (1,942 ms), which meets N1; the first step (2,826 ms) is above the median batch and below the first batch (4,740 ms); a step of full snapshots took at most 332 ms; every read median is below 10 s, the slowest 8,022 ms (addresses, 1,095 days), so N2 is met and the fallback of record 0225 (50 addresses per hourly bucket) is not taken.

The data written directly by SQL in the read scenario has the size the trim leaves (100 addresses per hour), not the size the fold
writes; the day of N3 and the trim of N7 exercise the fold and the trim itself. The file of a day grows by the untrimmed buckets (the
fold writes a bucket whole and the trim cuts it once the fold has caught up), and freed pages are reused.

**The yearly disk cost at the default periods**, per source under full address churn, estimated from the row size: 365 days of
`rollups_5m` are 8.2 million rows (365 × 288 × (50 addresses + 13 states + 15 programs)), 1,095 days of `rollups_1h` 3.4 million
(1,095 × 24 × (100 + 13 + 15)), together 11.6 million rows. The row size was measured on the development host on a copy of the tables
filled with 8,760 hourly buckets of 100 addresses, 13 states and 15 programs (1,121,280 rows) and with 2,880 5-minute buckets of 50
addresses (224,640 rows), page size 4,096 bytes, from SQLite's `dbstat`: the table takes 53.7 and 52.2 bytes a row and, with the index on
`bucket` that the removal walk uses, 99.0 and 96.1 bytes a row. That is roughly 600 MB for the tables and roughly 1.1 GB with their index
for one source; a source with few distinct addresses needs far less, and the totals tables are small. The estimate assumes addresses
of about 10 bytes as text and program names of about 8 bytes; longer names cost more. It is not a measured year.

## Processes view

Criterion (issue #50, AC10 and N4): the charts of a 30-day and of a 1-year range, over a database of one source with a year of hourly and 30
days of one-minute snapshots of 80 programs, folded, draw within the views' 10-second deadline ([Processes view](areas/web-ui-processes-view.md),
*Limits and errors*). The reads of the page are the source list, the memory read and the CPU read of the top 10 programs; the moment read
and the comparison of two points are measured beside them. Measured with the `--processes-view` scenario of the storage benchmark. The tool prints whether every
median of five is under 10,000 ms. Only a run on the reference host counts against the criterion.

### Procedure

The reference host has no .NET 11 runtime installed, so the tool is published self-contained there, as for the retention steps, and run on the
volume that holds the database (the SSD volume):

```bash
dotnet publish tools/Vandox.StorageBenchmark -c Release -r linux-x64 --self-contained -p:DebugType=none -o publish-sc
publish-sc/Vandox.StorageBenchmark <existing folder on the data volume> --processes-view
```

On a host with the .NET 11 runtime the tool runs as `dotnet publish/Vandox.StorageBenchmark.dll <existing folder> --processes-view`.
`--processes-view` takes no other option. Under a fixed clock (2026-12-01 12:00 UTC) and the default periods it writes, into a fresh
database, 8,760 hourly snapshots (the last year) and 43,200 one-minute snapshots (the last 30 days) of 80 programs of one source, folds
them, and prints the times of both. For a range of 30 days and one of 365 days ending at the clock, at the step the page chooses for a
chart 1,000 pixels wide (1 hour and 12 hours), it times, each as the median of five: the source list, the memory read, the CPU read and
the whole chart read of the page (`ProcessesChartReader`: the source list and both reads); then the moment read (10 days back) and the
comparison of two points (10 and 200 days back). It prints the verdict on the criterion. The database is deleted at the end.

### Results

| Host | Date | Volume | Data set stored, folded | Range | Step | Source list | Memory read | CPU read | Whole chart read | Moment read | Comparison of two points | Verdict |
| ---- | ---- | ------ | ----------------------- | ----- | ---- | ----------: | ----------: | -------: | ---------------: | ----------: | -----------------------: | ------- |
| development host (sandbox, Ubuntu 24.04, .NET 11, 4 logical CPUs), not the reference host | 2026-11-21 | local disk | stored in 8.5 s, folded in 27.8 s (189 steps) | 30 days | 1 hour | 3 ms | 47 ms | 50 ms | 104 ms | 2 ms | 4 ms | order of magnitude only |
| development host (as above) | 2026-11-21 | local disk | (same database) | 1 year | 12 hours | 7 ms | 374 ms | 378 ms | 779 ms | | | order of magnitude only |
| Reference host (Linux 4.4, 4 logical CPUs, .NET 11.0.0 self-contained, branch head f913f8d) | 2026-11-22 | SSD volume | stored in 26,428 ms, folded in 104,798 ms (189 steps) | 30 days | 1 hour | 10 ms | 154 ms | 156 ms | 330 ms | 6 ms | 13 ms | **AC10 met** |
| Reference host (as above) | 2026-11-22 | SSD volume | (same database) | 1 year | 12 hours | 23 ms | 1,263 ms | 1,293 ms | 2,550 ms | | | **AC10 met** |

The moment read and the comparison do not depend on the range of the chart; they are listed once, in the 30-day row of each host. The
whole chart read is the source list and both reads of the top programs, and its figures are their sum within the measuring error (30 days:
3 + 47 + 50 ms against 104 ms; 1 year: 7 + 374 + 378 ms against 779 ms; reference host, 30 days: 10 + 154 + 156 ms against 330 ms; 1 year:
23 + 1,263 + 1,293 ms against 2,550 ms). On the development host every median is far below the deadline.

**Outcome on the reference host (Product Manager, 2026-11-22): met.** The self-contained build of the branch head `f913f8d` (the NAS has no .NET 11
runtime) wrote the 8,760 hourly and 43,200 one-minute snapshots in 26,428 ms and folded them in 104,798 ms (189 steps: the 32 steps that fold
the hourly snapshots took 1,497 to 3,038 ms each with 550 program buckets, the one-minute snapshots 281 to 396 ms each with 60 to 61
buckets). All ten medians of five are far under the 10,000 ms of the criterion; the largest is the whole chart read of the 1-year range,
2,550 ms. The moment read (10 days back) took 6 ms and the comparison of two points (10 and 200 days back) 13 ms (first reads 66 and 130 ms).

## Network view

Criterion (issue #51, N4 and AC10): the chart action (the source list and the read of the states and programs) and, separately, the address
action (the table *Top remote addresses*) of a 30-day, a 1-year and a 1,095-day range, over one source with 1,095 days of hourly buckets at
the trimmed size and 30 days of 5-minute buckets, each finish within the views' 10-second deadline ([Network view](areas/web-ui-network-view.md),
*Limits and errors*). The two rollup reads of 1,095 days took 4,251 and 8,022 ms together on the reference host (*Connection rollups*), past one
deadline, which is why the page reads the table in an action of its own. Measured with the `--network-view` scenario of the storage benchmark. The
tool prints whether every median of five is under 10,000 ms. Only a run on the reference host counts against the criterion.

### Procedure

Publish the tool self-contained as for the retention steps and run it on the reference host, on the volume that holds the database (the SSD
volume):

```bash
dotnet publish tools/Vandox.StorageBenchmark -c Release -r linux-x64 --self-contained -p:DebugType=none -o publish-sc
publish-sc/Vandox.StorageBenchmark <existing folder on the data volume> --network-view
```

On a host with the .NET 11 runtime the tool runs as `dotnet publish/Vandox.StorageBenchmark.dll <existing folder> --network-view`.
`--network-view` takes no other option. Under a fixed clock (2026-12-01 12:00 UTC) and the default periods it writes, into a fresh database
and directly by SQL (not folded; the time of the write is printed), 1,095 days of hourly buckets at the trimmed size (26,280 buckets of 100
addresses, 13 states and 15 programs) and 30 days of 5-minute buckets (8,640 buckets of 50 addresses, 13 states and 15 programs), and two
regular connection snapshots with an inventory (one hour and 25 hours back) for the panel. For a range of 30 days, one of 365 days and one of 1,095 days ending
at the clock, at the step the page chooses for a chart 1,000 pixels wide (1 hour, 12 hours and 2 days), it times, each as the median of five:
the chart action (`NetworkChartReader`) and the address action (`NetworkAddressReader`) with the reads of the panel (`NetworkListenerReader`)
running beside it. It prints the verdict on the criterion. The database is deleted at the end.

### Results

| Host | Date | Volume | Data set | Range | Step | Chart action | Address action (beside the panel) | Panel reads | Verdict |
| ---- | ---- | ------ | -------- | ----- | ---- | -----------: | --------------------------------: | ----------: | ------- |
| development host (sandbox, Ubuntu 24.04, .NET 11, 4 logical CPUs), not the reference host | 2026-11-24 | local disk | written by SQL in 11,247 ms (3,363,840 hourly and 673,920 5-minute rows) | 30 days | 1 hour | 71 ms | 52 ms | 3 ms | order of magnitude only |
| development host (as above) | 2026-11-24 | local disk | (same database) | 1 year | 12 hours | 347 ms | 671 ms | 3 ms | order of magnitude only |
| development host (as above) | 2026-11-24 | local disk | (same database) | 1,095 days | 2 days | 962 ms | 1,958 ms | 3 ms | order of magnitude only |
| Reference host (Linux 4.4.302+, .NET 11.0.0, 4 logical CPUs) | 2026-11-25 | SSD volume `/volume/data` | written by SQL in 67,114 ms (3,363,840 hourly and 673,920 5-minute rows) | 30 days | 1 hour | 314 ms | 211 ms | 19 ms | **N4 met** |
| Reference host (as above) | 2026-11-25 | SSD volume `/volume/data` | (same database) | 1 year | 12 hours | 1,458 ms | 2,666 ms | 11 ms | **N4 met** |
| Reference host (as above) | 2026-11-25 | SSD volume `/volume/data` | (same database) | 1,095 days | 2 days | 4,214 ms | 8,034 ms | 10 ms | **N4 met** |

The development-host medians are of five reads each (30 days: chart action 131, 72, 56, 58, 71 ms, address action 79, 52, 51, 52, 57 ms, panel reads 5, 3, 3, 3, 3 ms; 1 year:
375, 347, 359, 339, 342 ms, 641, 692, 695, 643, 671 ms and 4, 3, 3, 3, 3 ms; 1,095 days: 982, 955, 960, 963, 962 ms, 1,943, 1,958, 1,961, 1,896, 2,038 ms and 3, 3, 4, 3, 2 ms). The panel reads ran the path with the comparison snapshot (the tool prints "panel read: 4 store calls (2 snapshots decoded), comparison snapshot read" before the timings and stops if the comparison is not read). The tool printed that all 6 medians are under 10,000 ms.

**Outcome on the reference host (Product Manager, 2026-11-25): N4 met.** The run, under one fixed clock and the default periods with the
database below `/volume/data/bench/496/` on the SSD volume, wrote the 26,280 hourly and 8,640 5-minute buckets directly into the tables (3,363,840 and 673,920
rows, not folded) in 67,114 ms and printed "panel read: 4 store calls (2 snapshots decoded), comparison snapshot read". At a width of 1,000
the three ranges had 720, 730 and 549 steps, each with 13 states, 11 program lines and 20 addresses shown. The medians are of five reads
each (30 days: chart action 628, 373, 314, 195, 203 ms, address action 275, 215, 206, 206, 211 ms, panel reads 21, 19, 19, 39, 11 ms; 1 year:
1,458, 1,533, 1,455, 1,463, 1,450 ms, 2,680, 2,643, 2,685, 2,659, 2,666 ms and 10, 11, 10, 11, 12 ms; 1,095 days: 4,250, 4,244, 4,166, 4,196,
4,214 ms, 8,028, 8,485, 8,065, 8,019, 8,034 ms and 10, 10, 10, 10, 11 ms). The tool printed that all 6 medians are under 10,000 ms, criterion
met; the largest is the address action of the 1,095-day range, 8,034 ms. The browser check on `/network` by the Product Manager covered all of the issue's checks (a dragged range zooms both stacked charts, a click loads the listener panel for that moment, the per-state and per-program charts stack correctly with a working legend); the Product Manager reported that everything works, so AC10 is met as well.

## Services view

Criterion (issue #52, N3 and AC10): the three actions of the services view, the services action (the restarts and the availability of the units), the
MariaDB action (the five metric lines, the status steps and their folds) and the thread snapshot action (the list of snapshots, then the snapshot shown), of a 30-day and
of a 1-year range finish within the views' 10-second deadline ([Services view](areas/web-ui-services-view.md), *Calls and deadline*). The workload
is the one of N3: 30 days of `mariadb_status` records at 30 seconds (86,400 records), of which one in 100 carries a thread snapshot close to the 1 MiB record
bound, beside `service_state` records of 256 units (the agent's cap) over a year and the metric workloads. Measured with the `--services-view`
scenario of the storage benchmark. The tool prints whether every median of five but one is under 10,000 ms: the 1-year services action at 256 units is printed and left out (E12, amended AC10). Only a run on the reference host counts against the criterion.

### Procedure

Publish the tool self-contained as for the retention steps and run it on the reference host, on the volume that holds the database (the SSD
volume):

```bash
dotnet publish tools/Vandox.StorageBenchmark -c Release -r linux-x64 --self-contained -p:DebugType=none -o publish-sc
publish-sc/Vandox.StorageBenchmark <existing folder on the data volume> --services-view
```

On a host with the .NET 11 runtime the tool runs as `dotnet publish/Vandox.StorageBenchmark.dll <existing folder> --services-view`.
`--services-view` takes no other option and needs about 2.2 GiB of free space on the volume. Under a fixed clock (2026-12-01 12:00 UTC) and the default periods it
creates the schema, drops the index `records_mariadb_status` of schema step 18 and writes, directly by SQL into the tables (the time of the write is printed):

- 2,242,560 `service_state` records, one per hour for each of 256 units over 365 days, with a restart per unit per day (so more than the 1,000 restarts the
  view reads in either range) and unit `unit001.service` failed for two hours a day;
- 86,400 `mariadb_status` records, one every 30 seconds for 30 days, `down` for 20 samples in every 24 hours, 864 of them (every 100th) with 60
  threads (two thirds not sleeping) of 16 KiB statements, the largest record 990,955 bytes;
- 86,400 `gap` records of the collector `systemd`, one per 30-second run of the last 30 days, each from the run's start over the interval, so that they touch edge to
  edge (the gap the collector writes on every run while it refuses one unit's state, [Agent services](areas/agent-services.md));
- the five metrics of the charts (`mariadb_memory_max_bytes`, `mem_total_bytes`, `mariadb_questions_per_second`, `mariadb_innodb_buffer_pool_used_percent`,
  `mariadb_innodb_buffer_pool_read_hit_percent`) as 432,000 raw values of the last 30 days at 30 seconds, their 5-minute rollups of those 30 days and their hourly rollups of the year, with the
  rollup watermark at the last raw value.

It then builds the index `records_mariadb_status` once over the stored status records and prints the time (schema step 18, [Storage](areas/storage.md), *Migration
steps*). For a range of 30 days and one of 365 days ending at the clock, with the chart width of 1,000 pixels, it times, each as the median of five: the services action
(`ServicesReader`), the MariaDB action (`MariaDbReader`), the thread snapshot action for the latest snapshot of the range and the thread snapshot action for a moment
(`ThreadSnapshotReader`, a moment one day back). It prints the verdict on the criterion. The database is deleted at the end.

### Results

| Host | Date | Volume | Data set | Range | Services action | MariaDB action | Thread snapshot action (latest, at a moment) | Verdict |
| ---- | ---- | ------ | -------- | ----- | --------------: | -------------: | -------------------------------------------: | ------- |
| development host (sandbox, Ubuntu 24.04, .NET 11, 4 logical CPUs), not the reference host | 2026-11-25 | local disk | written by SQL in 24 s, 2,208 MiB; index built in 1,044 ms | 30 days | 673 ms | 369 ms | 125 ms, 148 ms | order of magnitude only |
| development host (as above) | 2026-11-25 | local disk | (same database) | 1 year | 3,448 ms | 398 ms | 118 ms, 129 ms | order of magnitude only |
| Reference host (4 logical CPUs, .NET 11.0.0) | run by the Product Manager | SSD volume | written by SQL in 110 s, 2,208 MiB; index built in 3,277 ms | 30 days | 2,798 ms | 1,557 ms | 380 ms, 418 ms | under 10,000 ms |
| Reference host (as above) | run by the Product Manager | SSD volume | (same database) | 1 year | 13,944 ms (E12) | 1,598 ms | 377 ms, 414 ms | services action may pass 10,000 ms (E12, amended AC10); the other three under |

The development-host medians are of five reads each (30 days: services action 1,161, 770, 665, 673, 659 ms, MariaDB action 727, 369, 409, 323, 326 ms, thread snapshot action
183, 130, 125, 123, 123 ms and at a moment 156, 148, 147, 235, 148 ms; 1 year: 3,565, 3,257, 3,448, 3,371, 3,483 ms, 404, 262, 438, 398, 365 ms, 172, 96, 137, 118, 118 ms and 157, 102, 132, 127, 129 ms). Two earlier runs of the same
tool on the same host gave 3,401 and 3,576 ms for the 1-year services action, 673 and 840 ms for the 30-day one, and 1,134 and 1,055 ms for the index.
The tool (before the change of the verdict described below) printed that all 8 medians are under 10,000 ms. Both ranges list 256 units and 1,000 restarts (the cap) and print two notes (the `systemd` gaps, and `Restarts after <time> UTC are not counted.`); the thread panel lists 50 snapshots and 40 threads. The 1-year MariaDB action reads the same 30 days of status records, so it is as fast as the 30-day one and
says `unknown 91.7 %` of the range.

What the figures say, on this host only:

- **Schema step 18** (the index over 86,400 status records of 30 days, 864 of them near 1 MiB) took 1,044 ms (1,055 to 1,134 ms in three runs): seconds, not minutes (fact 19 of the plan). The step scans the
  `mariadb_status` records once, including the snapshots; the write cost is one index entry per stored status record.
- **The services action is the largest read**: it streams the `service_state` records of the range through the covering index `records_service_state` (2.24 million rows in the 1-year range)
  and merges a month of per-run gaps (86,400 records) into one span, and it grows with the records of the range, not with the 256 units. At 3.4 to 3.6 s for a year it has a factor of 2.8 to 2.9 to the deadline here.
- The thread snapshot actions read at most 51 snapshots' counts and 101 thread rows of one snapshot, about 0.1 s on the development host and about 0.4 s on the reference host, whatever the range; the `at` variant adds two index seeks.

The reference-host medians (30 days: services action 2,798 ms, MariaDB action 1,557 ms, thread snapshot action 380 ms for the latest snapshot and 418 ms at a moment; 1 year: 13,944 ms, 1,598 ms, 377 ms and 414 ms; index of schema step 18 built in 3,277 ms
over 86,400 status records; the workload written in 110 s, the database 2,208 MiB) are of the run of the Product Manager on the reference host, 4 logical CPUs under .NET 11.0.0.

- **E12 at the cap, measured.** **The 1-year services action at the agent's 256 units took 13,944 ms on the reference host, past the 10-second deadline: E12 (`Reading the services took longer than 10 seconds and was stopped.
  Narrow the range.`) is expected for a 1-year range of a server whose agent reports its full 256 units**, and not for 30 days (2,798 ms). The action grows with the records of the range, about 1.8 s plus 5.4 µs per `service_state` record on the reference host
  (one record per unit and hour), so a year fits within the 10 seconds with about 20 % margin only up to about 130 units. N3 and AC10 were amended accordingly (the Amendments of the feature's `spec.md`): the other seven medians are under 10,000 ms.
  Why availability is computed this way and what a faster one would take: [0227](decisions/0227-availability-is-the-time-a-recorded-state-holds-up-to-a-cap-and-gaps-are-unknown.md), option 6; the exact service availability
  over long ranges is the follow-up issue #503.
- **The tool's verdict.** The 365-day services action at 256 units is not in the list the tool compares with 10,000 ms: it prints `365-day range: services action at 256 units <median> ms: may pass 10000 ms (E12, amended AC10)`, and the
  verdict (`criterion met`, or `NOT met` only when one of the other seven medians reaches 10,000 ms) covers the other seven.

## Log templates

Criterion ([0095](decisions/0095-log-templates-token-rules-statistics-in-the-write-path-usual-level-from-covered-hours.md), from issue #22):
**1,000,000 log lines are written with their templates in under 10 minutes on the reference host**, in batches of 10,000 lines, one
transaction each. Writing a log line normalizes its message into a template and counts it under the template, the template's hour and the
source's hour in the same transaction ([Storage writing](areas/storage-writing.md), *Template statistics*), so this is the write cost on top of the log line and its full-text entry.
The same program measures the three template queries on the written database. Only a run on the reference host counts against the criterion.

### Procedure

Publish the tool as above and run it on the reference host, on the volume that holds the database (the SSD volume):

```bash
dotnet publish/Vandox.StorageBenchmark.dll <existing folder on the data volume> --log-lines 1000000 [--size N]
```

`--log-lines N` (1 to 10,000,000) cannot be combined with `--batches` or `--warmup`; `--size N` is the number of lines per batch (default 10,000,
the criterion's batch size). The lines are generated from the line index, without a random number generator, so two runs write the same lines:
24 message shapes modeled on real formats (Postfix connection, queue and delivery lines, Dovecot logins and logouts, the kernel OOM kill lines,
MariaDB aborted connections, nginx errors with client address and path, systemd and sshd lines, firewall lines) of the sources `syslog`,
`journal`, `mariadb` and `nginx`, with numbers, addresses, IDs, e-mail addresses and file names that vary with the index, and capture times in
order over 30 days (720 hours). On the development host the same measurement runs with
`dotnet run -c Release --project tools/Vandox.StorageBenchmark -- <folder> --log-lines 1000000`.

The program prints, in this order: the time to normalize the messages in memory; the write time (total, lines per second, the median, fastest and
slowest batch); the numbers of templates, template hours and source hours; the time of the new-templates query (the last 15 days, limit 10,000); the
usual-level query over the last 744 hours at the **default parameters** (baseline 168 hours, minimum baseline 24 hours, factor 3, minimum count
10) and at the **widest parameters** (baseline 2,160 hours, minimum baseline 1 hour, factor 1, minimum count 1, limit 10,000), each with its number
of **candidates** (the template hours of the range that reach the minimum count, all of which the query evaluates); the verdict for 1,000,000
lines with the default batch size; and then the **hostile case** in a second, fresh database: 100,000 lines (or all lines if fewer) whose messages
hold no digit and differ per line, so that every line is a template of its own and costs three upserts, with the write time and the widest
usual-level query on it; and finally the **concentrated case** in a third, fresh database: 2,160 hourly heartbeat lines of one source followed by as many such lines as the hostile case, all of that source in the next hour, with the write time and the widest usual-level query on it.

### Results

| Host | CPU | Date | Lines | Write, total | Lines per second | Median batch (ms) | Templates | Template hours | Verdict |
| ---- | --- | ---- | ----: | -----------: | ---------------: | ----------------: | --------: | -------------: | ------- |
| development host (4 vCPU, .NET 10.0.12) | Intel Xeon 2.10 GHz | 2026-10-12 | 1,000,000 | 52.6 s | 18,995 | 504 | 2,741 | 153,923 | not the reference host |
| Reference host (SSD volume; Linux 4.4, .NET 10.0.10, 4 CPUs) | Celeron J3455 | 2026-10-12 | 1,000,000 | 195.8 s (3.3 min) | 5,107 | 1,864 | 2,741 | 153,923 | **met** (limit 10 min) |

Normalizing the 1,000,000 messages alone, without the database, took 1.4 s on the development host and 4.1 s on the reference host. The
usual-level query ran on the same database (range of 744 hours ending after the last line). The statement used to sum the baseline per candidate;
it now sums it with a window function per template (record 0095, option 13) and returns the same rows. The development host ran both, the
reference host ran the first measurement with the old statement and a second one with the new statement (write time 195.5 s, 5,116 lines per
second, so the same as in the first run):

| Query | Candidates | Development host, per candidate | Development host, window | Reference host, per candidate | Reference host, window |
| ----- | ---------: | ------------------------------: | -----------------------: | ----------------------------: | ---------------------: |
| new templates (last 15 days, limit 10,000), 1,197 results | — | 8 ms | 9 ms | 27 ms | 35 ms |
| usual level, default parameters, 0 results | 12,960 | 572 ms | 497 ms | 1,464 ms | 1,424 ms |
| usual level, widest parameters, 10,000 results | 153,923 | 3,913 ms | 710 ms | **11,979 ms** | **1,963 ms** |
| hostile case, widest parameters, 10,000 results (below) | 100,000 | 203 ms | 306 ms | 571 ms | 898 ms |
| concentrated case, widest parameters, 10,000 results (below) | 100,743 | 275 ms | 338 ms | 970 ms | 1,009 ms |

The widest query on the reference host took 12.0 s with the baseline sum per candidate, above the 10 s line issue #208 set. The window function reads
each template's hours once instead of up to 2,160 counts per candidate and brings it to 2.0 s (6.1 times faster); the default parameters and the
concentrated case do not change. The hostile case, where every template has a single hour, is slower with the window (0.9 s against 0.6 s)
and stays below the 10 s line, so no cap on the candidates and no other query shape is needed.

The hostile case (100,000 lines, 100,000 templates, 100,000 template hours): write time 5.1 s (19,520 lines per second, median batch 509 ms) on
the development host and 20.4 s (4,903 lines per second, median batch 2,048 ms) on the reference host. The **concentrated case** puts the worst shape for the covered hours into one database:
2,160 hourly heartbeat lines of one source, then 100,000 digitless lines that differ per line, all of that source in the next hour, so one source-hour
holds 100,000 candidates with a baseline of 2,160 covered hours; the statement materializes the covered hours (`AS MATERIALIZED`), so they are
counted once for that source-hour and not once per candidate (without it SQLite flattens the statement and counts per candidate, which took
22.4 s on this shape). Writing took 5.1 s (20,071 lines per second) on the development host and 21.0 s (4,870 lines per second) on the reference host. The generated lines have no spikes (the counts per hour are even), so the default
query reports nothing; its time is the cost of the candidates. The reference host is about three to four times slower on the metric write (783 ms against 272 ms for a batch of 10,000) and 3.7 times on the
log write; the usual-level query time is not bounded by the range or the limit ([Log templates](areas/log-templates.md), *Limits and errors*), so a caller that serves a
user still narrows the range and runs it off the request path.

## Log search

Criterion (issue #26, decided in [0106](decisions/0106-logs-view-address-as-the-view-bounded-search-pages-template-lines-by-normalization.md)):
**every search case of the logs view answers in under 2,000 ms on the reference host** over 5,000,000 stored log lines. The cases (rare and
common words, filters, templates, context, the template list and crafted terms) are generated and timed by the benchmark tool, three runs each:

```bash
dotnet publish/Vandox.StorageBenchmark.dll <existing folder on the data volume> --search-lines 5000000
```

### Results

Reference host, **run 1** (SSD volume, Linux 4.4, .NET 10.0.10, 4 CPUs; scan bound and cap 12,000, before the changes of
this section; cases 1 to 12; 5,000,000 lines written in 1,087 s, 4,600 lines per second): **criterion not met.** Slowest of three runs, in milliseconds:

| Case | Mode | Result | First run | Slowest |
| ---- | ---- | ------ | --------: | ------: |
| 1 rare word | index | 100 lines | 30 | 30 |
| 2 word in 1 % | scan | 100 lines | 1,007 | 1,021 |
| 2b word in 0.33 % | scan | 40 lines, scan bound reached | 1,075 | 1,081 |
| 3 word in 33 % | scan | 100 lines | 41 | 42 |
| 4 / 4b with program and severity / with a source | scan | 100 lines | 44 / 41 | 44 / 42 |
| 5 two words, rare combination | index | 100 lines | 170 | 172 |
| 6 / 6b / 6c program only | scan | 100 / 1 / 2 lines | 9 / 26 / 35 | 9 / 26 / 35 |
| 7 one-day range | scan | 100 lines | 53 | 54 |
| 8 most frequent template | scan | 100 lines | 365 | 365 |
| 8b rare template | scan | 0 lines, scan bound reached | 877 | 889 |
| 9 scan bound, no match | scan | 0 lines, scan bound reached | **2,141** | **2,141** |
| 10 context | n/a | 5 + 5 lines | 21 | 21 |
| 11 / 11b template list (before the key-order statement) | n/a | 200 templates | 125 / 125 | 125 / 125 |
| 12 16 words, empty intersection | index | 0 lines | **2,203** | **2,229** |

Cases 9 and 12 were over 2,000 ms. Case 9 (12,000 examined lines) led to the scan bound of 8,000 (2,141 ms times 8/12 is about 1,430 ms); case 12 to the
time budget of the index check.

Development host (4 vCPU, Intel Xeon 2.10 GHz, Ubuntu 24.04, .NET 10.0.12), 5,000,000 lines written in 270 s (18,520 lines per second), database file
1,983 MiB, after the changes of this section (scan bound 8,000 divided by the word parts, one test per one-part word, the line index for terms of several parts, the page clock
of 1.5 s, the index check under a budget of 0.7 s, the index mode reads the lines by the IDs of the probe, the template list sums in key order). Times in milliseconds: the
first run, then the slowest of the three. `bound or clock` means that the page ended at the scan bound or at the page budget:

| Case | Mode | Result | First run | Slowest |
| ---- | ---- | ------ | --------: | ------: |
| 1 rare word | index | 100 lines | 41 | 41 |
| 2 word in 1 % | scan | 80 lines, bound or clock | 193 | 201 |
| 2b word in 0.33 % | scan | 27 lines, bound or clock | 145 | 177 |
| 3 word in 33 % | scan | 100 lines | 9 | 9 |
| 4 with program and severity | scan | 100 lines | 12 | 12 |
| 4b with a source | scan | 100 lines | 19 | 19 |
| 5 two words, rare combination | index | 100 lines | 139 | 139 |
| 6 program only (4 %) | scan | 100 lines | 3 | 3 |
| 6b rare program | scan | 1 line, bound or clock | 7 | 7 |
| 6c rare program in one source | scan | 2 lines, bound or clock | 11 | 11 |
| 7 one-day range | scan | 100 lines | 13 | 13 |
| 8 most frequent template | scan | 100 lines | 34 | 34 |
| 8b rare template | scan | 0 lines, bound or clock | 27 | 419 |
| 9 scan bound, no match | scan | 0 lines, bound or clock | 287 | 319 |
| 10 context | n/a | 5 + 5 lines | 18 | 18 |
| 11 template list, whole data | n/a | 200 templates | 93 | 93 |
| 11b template list, 30 days | n/a | 200 templates | 30 | 33 |
| 12 16 words, empty intersection | index | 0 lines | 752 | 752 |
| 13 eight words together, range without them | scan | 0 lines, bound or clock | 59 | 59 |
| 14 four-part term of common parts | index | 0 lines | 155 | 155 |
| 15 crafted 511-part term | scan, index check stopped | 0 lines, bound or clock | 752 | 752 |

**Verdict on the development host: every case is under 2,000 ms (slowest 752 ms), and every case but 12 and 15 is under the 350 ms target** (the 419 ms of case 8b is one run of three).
Cases 12 and 15 are over the target because the index check of case 12 takes up to its 0.7 s budget and case 15 is stopped by it. Case 12 with a **cold cache** (the file cache dropped with
`echo 3 > /proc/sys/vm/drop_caches` before each of two runs): 796 and 759 ms, in both the index check stopped by the budget and the scan page of sixteen one-word tests ended at its bound; the
third, warm run took 605 ms with the index check finishing in time. Case 15 and a 60-part term, cold: 771 and 715 ms.

| Host | Date | Slowest case | Verdict |
| ---- | ---- | ------------ | ------- |
| Reference host (SSD volume), run 1 | 2026-10-14 | case 12, 2,229 ms | **not met** (cases 9 and 12) |
| Reference host (SSD volume), run 2 | 2026-10-14 | case 9, 1,502 ms | **met** (every case under 2,000 ms) |

Reference host, **run 2** (SSD volume, Linux 4.4, .NET 10.0.10, 4 CPUs; build 38cc9a8 with scan bound 8,000, cap 12,000, probe budget 0.7 s, page
budget 1.5 s; cases 1 to 15; 5,000,000 lines written in 1,147 s, 4,358 lines per second; database 1,983 MiB). Run 1 above missed because of cases 9 (scan bound of 12,000 lines, 2,141 ms) and 12
(index check of 16 common words, 2,229 ms); this run is the one that counts against the criterion. Times in milliseconds, first run then slowest of three:

| Case | Mode | Result | First run | Slowest |
| ---- | ---- | ------ | --------: | ------: |
| 1 rare word | index | 100 lines | 28 | 28 |
| 2 word in 1 % | scan | 80 lines, bound or clock | 1,037 | 1,056 |
| 2b word in 0.33 % | scan | 27 lines, bound or clock | 938 | 938 |
| 3 word in 33 % | scan | 100 lines | 47 | 48 |
| 4 with program and severity | scan | 100 lines | 49 | 50 |
| 4b with a source | scan | 100 lines | 48 | 49 |
| 5 two words, rare combination | index | 100 lines | 169 | 175 |
| 6 program only (4 %) | scan | 100 lines | 10 | 10 |
| 6b rare program | scan | 1 line, bound or clock | 20 | 20 |
| 6c rare program in one source | scan | 2 lines, bound or clock | 27 | 28 |
| 7 one-day range | scan | 100 lines | 65 | 65 |
| 8 most frequent template | scan | 100 lines | 79 | 82 |
| 8b rare template | scan | 0 lines, bound or clock | 87 | 94 |
| 9 scan bound, no match | scan | 0 lines, bound or clock | **1,502** | **1,502** |
| 10 context | n/a | 5 + 5 lines | 21 | 21 |
| 11 template list, whole data | n/a | 200 templates | 123 | 126 |
| 11b template list, 30 days | n/a | 200 templates | 125 | 126 |
| 12 16 words, empty intersection | scan, index check stopped | 0 lines, bound or clock | 938 | 940 |
| 13 eight words together, range without them | scan | 0 lines, bound or clock | 241 | 241 |
| 14 four-part term of common parts | index | 0 lines | 623 | 644 |
| 15 crafted 511-part term | scan, index check stopped | 0 lines, bound or clock | 813 | 837 |

**Verdict on the reference host: criterion met.** Every case is under 2,000 ms; the slowest is case 9 (1,502 ms, the page clock of 1.5 s ending the scan of a common word's range where it does
not occur). Cases 12 and 15 ran as `scan, index check stopped`: the index check was given up at its 0.7 s budget and the scan page ended in 0.8 to 0.94 s in all. Case 14 stayed in index mode and took 623 ms.

### Tuning

The first development-host run used a scan bound of 50,000 and a cap of 20,000. With them the scan-bound case 9 took 1,758 to 1,970 ms (about 35 microseconds per examined
line, since every line of a common word's range is looked up in that word's index entry), the rare template 8b 611 to 688 ms and the case just below the cap
(2b, 16,667 lines, then in index mode) 291 to 327 ms for its first page, about 20 microseconds per candidate. A bound and a cap of 12,000 brought the
scan-bound case to 411 ms and every text search except case 12 under 500 ms, on a target that assumed the reference host to be 3 to 4 times slower. **Run 1 on the
reference host showed the factor to be 5** (case 9: 411 ms here, 2,141 ms there; case 12 warm: 440 against 2,220 ms), and the scan cost is linear in the bound, so the
bound is now **8,000** (the plan's range is 5,000 to 100,000) and the development-host target **350 ms**; the cap stays at 12,000. The scan bound is divided by the word
parts of the user's text, because the per-line test grows with them (in a scratch measurement 20 microseconds for one part, 99 for eight, 196 for sixteen), and the
scan tests only the user's text, not the words of a template. A smaller bound makes a search over a large range with few matches continue more often (case 2b finds
27 lines per 8,000 examined). `SearchBenchmark.ScanRows` in the benchmark tool is a copy of `LogsView.ScanRows` (the tool does not reference the backend): change both together.

**The index check budget** is 0.7 s (`LogFinder.ProbeBudget`): the Product Manager chose that every page answers in about two seconds, so a check that has not ended by then
is given up and the request goes through the range as a scan (case 12 on the reference host took 2.2 s). **The page budget** is 1.5 s (`LogFinder.PageBudget`), counted from the start of the
call and including the index check: a scan page ends after the line or chunk at which it runs out, with at least one line examined. **The chunk of the line index** is 64 lines or 262,144 characters
of messages: a chunk is inserted into an in-memory index and matched in a few milliseconds for ordinary lines (about 2.3 ms for a four-part phrase in 8,000 lines of 60 bytes, in a scratch measurement), and the limit keeps the
work and the memory of one match small. The budgets, the bound, the chunk and the cap are values of the code, not of the configuration.

### Notes

- **Case 12** probes the index for the record IDs of 16 words that each occur in 1,250,000 lines and have no line in common. FTS5 has to walk their whole
  entries to find that (about 0.45 s inside the full-text module on the development host). The progress handler runs there (gaps of 20 to 31 ms in a scratch
  measurement with terms of 4 to 511 parts, an interrupted probe ended at 0.71 s), so the check is stopped by the deadline or by the budget. Before the change
  of the index mode the query then walked the entries a second time (1,232 ms). On the development host the check ends within the budget when the cache is warm (434 to 621 ms); on the reference host it did not (2.2 s in run 1), and in run 2 it was stopped at the budget
  and the scan page answered in 938 ms.
- **The scan after a stopped check** was measured in an earlier build of this section to cost, per examined line in SQLite on the benchmark file, 497 ms for the 16 words of case 12 as one
  `MATCH` with `rowid = ?`, 375 ms for a four-part phrase of a word every line holds, 2.3 s for twenty parts and 8.1 s for sixty (case 15 did not finish in 10 s). The cause is that
  `rowid = …` does not bound the full-text work to one line: an AND of terms or a phrase walks on to the next matching row or the end of the index. The scan now tests every one-part
  word on its own (0.36 ms per line for the 16 words) and the terms of several parts in a private in-memory index of at most 64 examined lines, and its page ends at 1.5 s, so
  cases 12 and 15 end in under 1 s even when the index check is stopped (0.7 to 0.8 s on the development host; run 2 on the reference host: 938 and 813 ms).
- **The 234-second run of case 12** was the scan of the earlier build: the index check was stopped at its budget on the cold first run, and the scan then examined 500 lines (8,000 divided by 16)
  at about 470 ms each, about 235 seconds. The benchmark of that moment passed no deadline (`CancellationToken.None`); the 10-second deadline of the page in `SearchBenchmark` was added
  right after, in the next run, which is why the same case 15 then reported "stopped by the 10 s deadline".
- **Residual:** one `MATCH` in a chunk of the line index runs to its end; crafted messages can keep a chunk busy for about 0.3 s on the development host and about 1.5 s on the reference host (an estimate of the
  security review), so a page can take up to about 3 s. The benchmark generates no such lines.
- **Cases 11 and 11b:** the statement summed 374,020 template hours through the index on the hour with a lookup per row (0.65 to 0.9 s warm, up to 1.2 s cold). It now sums over
  the table in key order (`+hour` in the range conditions) and joins the 12,914 templates afterwards: 30 to 43 ms. It reads the whole table whatever the range
  (a one-day range took 12 ms against 21 ms before, in the SQLite library on the same file), so its cost grows with the stored template hours, not with the range.
  For all range, source and program combinations that were compared (whole data, 30 days, one day; no filter, a source, a source and a program; limits 200 and
  1,000; 18 combinations) the old and the new statement returned identical rows in identical order.
- The scan modes rely on the planner reading `records(kind, source, captured_at)` or `records(kind, captured_at)` in order without a hint; the times of cases 3 to 9
  (a few milliseconds for a page that needs a few hundred lines) show that it does, also with a source (cases 4b and 6c).

## Process snapshot

Criterion (issue #32): a snapshot of 250 processes takes under 100 ms. `BenchmarkProcesses_Collect`
(`internal/procstats/procstats_test.go`) runs one `Collect` per iteration over the host's own `/proc` and `/etc` with memory pressure mode
on, so every process is read (`stat`, `status`, `cmdline`, `smaps_rollup`) and listed; it asserts no duration.

### Procedure

On a host with at least 250 processes (start sleeping processes in a scratch shell until `/proc` lists 250, then stop them):

```bash
for i in $(seq 1 200); do sleep 600 & done
ls /proc | grep -E '^[0-9]+$' | wc -l
go test ./internal/procstats -run '^$' -bench Collect -count 10
kill $(jobs -p)
```

### Results

| Host | Kernel | CPU | Date | Processes | Median of ten (ms) |
| ---- | ------ | --- | ---- | --------: | -----------------: |
| development host (4 vCPU, sandbox) | 6.18.44 | Intel Xeon 2.80 GHz | 2026-10-17 | 273 | **48.9** |
| production server (1 core, 1,963 MB, root) | 5.15 | AMD EPYC Processor (with IBPB) | 2026-11-08 | 174 | **55.5** |

On the development host the ten runs took 48.0 to 55.6 ms. The development host is a sandbox: of its 273 processes the 190 sleepers started for the run
allowed reading `smaps_rollup`, while most of the sandbox's own processes (another user namespace) refused it, so the figure is for a
mix of processes with and without PSS; a host where all of them are readable costs somewhat more.

The row of the server is `BenchmarkProcesses_Collect` as the procedure runs it (pressure mode on, every process read including `smaps_rollup`) as root on the
production server (Ubuntu 22.04), the test binary built from `3e9611b` with Go 1.27.0 in the sandbox (linux/amd64, CGO off), `-test.count 10 -test.benchtime 5x`. The server listed **174 processes**, because no
sleepers were started: that is not the 250 of the criterion, so no verdict is stated for 250 processes there. The ten runs took 61.87, 67.29, 53.29, 54.58, 58.92, 55.02, 56.01,
54.07, 53.84 and 56.07 ms: median 55.5 ms, range 53.3 to 67.3 ms. One such snapshot every 15 seconds under memory pressure is 0.37 % of one core, in wall time (derived). The
agent's mean CPU on the server is 0.42 % of one core over 24 hours without sending (*Agent footprint*).
One episode of memory pressure mode on the server (2026-11-08 00:36:27 to 00:36:37, 10 s) shows that an episode occurs and ends by itself; its CPU cost cannot be separated from the
total, so it is evidence only, not a measurement of cost. The peak under sustained pressure is not yet confirmed by a long-term measurement on the server, and the thresholds are fixed
([Agent system metrics](areas/agent-system-metrics.md), *Processes*); a finding there is reported as an issue and then examined.

## Connection snapshot

Criterion (issue #33): a run over a server-sized `/proc` takes milliseconds, not seconds. `BenchmarkConnections_Collect`
(`internal/connstats/connstats_test.go`) runs one `Collect` per iteration over an in-memory `/proc` made of the captured (anonymized) tables
of the monitored server and 300 processes with 30 descriptors each (`fdinfo` files of the captured shape); every second run is a full snapshot.
It reads no file of the host and asserts no duration.

### Procedure

```bash
go test ./internal/connstats -run '^$' -bench Collect -benchmem
```

### Results

| Host | Go | CPU | Date | Processes × descriptors | Time per run | Memory per run | Allocations per run |
| ---- | -- | --- | ---- | ----------------------: | -----------: | -------------: | ------------------: |
| development host (4 vCPU, sandbox) | 1.27.0 | Intel Xeon 2.80 GHz | 2026-10-24 | 300 × 30 | **57.8 ms** | 2.02 MB | 26,484 |

Median of six runs of the benchmark's own report (56.4 to 62.4 ms) since a run also reads the user names (`/etc/passwd`, a captured file of 18 lines,
issue #279). The tree before that change, measured the same day on the same host: median 57.3 ms (55.3 to 59.2 ms), 1.99 MB and 26,310 allocations per run, so the read
adds about 0.03 MB and 174 allocations and its time is within the noise. A passwd of the largest size the agent reads (1 MiB, 115,968 users) costs one run about
20 MB of garbage and 4.6 MB of live data more ([Agent connections](areas/agent-connections.md), *Memory and speed*). The file system is in memory, so the figure leaves out the kernel's cost to
produce `fdinfo` files and to resolve a path in `/proc`; the time of one snapshot on the server (Ubuntu 22.04, kernel 5.15, 2 GB) is **not measured**; the agent's total CPU there is 0.42 % of one
core over 24 hours (*Agent footprint*).
The memory figures of a run (live data, garbage per line and per descriptor) are in [Agent connections](areas/agent-connections.md), *Memory and speed*.

## Listener reads

Criterion ([0116](decisions/0116-listeners-across-agent-starts-compared-when-stored.md), issue #278): the section *New
listeners* of the forensics report adds at most **5 seconds** to a run over a database with one more year of connection snapshots. It reads three
queries of the derived tables (`SqliteStore.ListenerTalliesAsync` and `ListenerFindingsAsync` for each kind, limit 20) and decodes no payload.

### Procedure

A database written only through `SqliteStore.WriteBatchAsync`: one agent, 525,600 connection snapshots (one a minute for a year) in batches of 1,440,
100 of them agent starts and 10,000 carrying agent findings (a new listener each), then the three reads, repeated for the cold and the warm
case. The program that wrote the database and timed the reads is not kept in the repository.

### Results

| Host | CPU | Date | Database | Write | Tallies | Start findings (limit 20) | Agent findings (limit 20) | All three, first run |
| ---- | --- | ---- | -------: | ----: | ------: | ------------------------: | ------------------------: | -------------------: |
| development host (4 vCPU, sandbox, Debug build) | Intel Xeon 2.10 GHz | 2026-10-18 | 762 MiB | 19.6 s | 101–155 ms (first run 124 ms) | 9 ms cold, then 1–2 ms | 3 ms cold, then 1–2 ms | **136 ms** |

The reads are far below the 5 seconds. The Debug build and the development host make the figure an order of magnitude, not a value for the
reference host; the counts of the tallies are the slowest read because they group every mark of the agent. The reference host is not measured.

## Spool open

Criterion (issue #38, NFR *Start-up time* of the agent spool): opening a spool filled to the default cap of 2 GiB, and one that holds 1,024 files,
each takes at most **5 seconds** on the development host. Opening lists the directory and reads each sealed data file's header, summary and first record, and scans frame by frame only the newest file and any file without a summary.

### Procedure

Two Go benchmarks in `internal/spool/open_test.go`: `BenchmarkOpen_Full` fills a spool to about 1.94 GiB under a cap of 2 GiB and times `Open`;
`BenchmarkOpen_ManyFiles` times `Open` of a spool that holds 1,024 files. Each run of the timed loop opens the existing directory afresh.

```bash
go test ./internal/spool -run '^$' -bench 'BenchmarkOpen_(Full|ManyFiles)' -benchtime 3x
```

### Results

| Host | Go | CPU | Date | Case | Time per open |
| ---- | -- | --- | ---- | ---- | ------------: |
| development host (4 vCPU, sandbox) | 1.27.0 | Intel Xeon 2.10 GHz | 2026-10-23 | `BenchmarkOpen_Full` (about 1.94 GiB in a cap of 2 GiB) | **26.2 ms** |
| development host (4 vCPU, sandbox) | 1.27.0 | Intel Xeon 2.10 GHz | 2026-10-23 | `BenchmarkOpen_ManyFiles` (1,024 files) | **15.9 ms** |
| production server (1 core, Ubuntu 22.04, kernel 5.15) | 1.27.0 (built in the sandbox from `3e9611b`, linux/amd64, CGO off) | AMD EPYC Processor (with IBPB) | 2026-11-09 | `BenchmarkOpen_Full` (about 1.94 GiB in a cap of 2 GiB) | **55.1 ms** |
| production server (1 core, Ubuntu 22.04, kernel 5.15) | 1.27.0 (built in the sandbox from `3e9611b`, linux/amd64, CGO off) | AMD EPYC Processor (with IBPB) | 2026-11-09 | `BenchmarkOpen_ManyFiles` (1,024 files) | **26.1 ms** |

All four are far below the 5 seconds. Each figure is the mean of three opens in one run (`-benchtime 3x`), not a median of several runs. The file system
of the sandbox is not the data volume of a monitored server. The rows of the server are the same two benchmarks, `spool.test` built from `3e9611b` and run there
(55,093,710 and 26,079,326 ns/op); the bound is stated for the development host.

## Agent footprint

Criterion (issue #44, as defined by [0133](decisions/0133-agent-footprint-measured-on-the-server-as-peak-rss-and-cpu-of-one-core.md)): the agent's
peak RSS (`VmHWM`) stays **under 30 MB**, and its cgroup CPU time over the elapsed time of the run stays **under 1 % of one core**, over 24 hours
on the monitored server. One agent instance was measured by the Product Manager on the production server.

### Procedure

The values were read from the running unit on the server, 2026-10-30 at 19:48:34 CET, after the instance had run 87,367 s (24 h 16 min 7 s;
`MainPID` 118256, `NRestarts=0`, restarted by hand 2026-10-29 at 19:32:27 CET):

- the host: Ubuntu 22.04, kernel 5.15.0-191, 1 core, 1,963 MB of RAM, 161 processes, load average 0.00 / 0.08 / 0.06;
- CPU: `CPUUsageNSec` of the unit (368,052,315,000 ns) divided by the elapsed 87,367 s;
- memory: `VmHWM`, `VmRSS` and the thread count from `/proc/<pid>/status`, and `Rss` and `Pss` from `/proc/<pid>/smaps_rollup`;
- the cgroup's `MemoryCurrent`; systemd's `MemoryPeak` and `IO*Bytes` were unavailable;
- `/proc/<pid>/io`, read earlier at 18:14 CET (22 h 42 min, 81,721 s into the run);
- the spool directory (`ls -l`, `du -sb`), read 2026-10-30 at about 19:58 CET.

No script is kept in the repository. The agent did not send during the run (see the deviations below).

### Results

| Host | Kernel | CPU | RAM | Date | Run | Processes | CPU (% of one core) | Peak RSS | RSS / PSS |
| ---- | ------ | --- | --- | ---- | --- | --------: | ------------------: | -------: | --------- |
| production server (monitored) | 5.15.0-191 | 1 core | 1,963 MB | 2026-10-30 | 24 h 16 min | 161 | **0.42** (368.05 s of 87,367 s) | **20.4 MB** (`VmHWM` 19,896 kB, unchanged since 22 h 42 min) | `VmRSS` 13.7 MB; `smaps_rollup` Rss and Pss 15.8 MB (Pss anonymous 10,220 kB, file 5,216 kB); 12 threads |

The cgroup's `MemoryCurrent` was 47.3 MiB (49,582,080 B). It includes the page cache of the spool files and is not the criterion. Systemd's
`MemoryPeak` and `IO*Bytes` are unavailable on kernel 5.15, so the peak is the process's own `VmHWM`.

The I/O counters are from the earlier reading at 18:14 CET (22 h 42 min, 81,721 s): `rchar` 2,725,637,213, `wchar` 186,489,754, `syscr` 19,125,487,
`syscw` 131,966, `read_bytes` 11,759,616, `write_bytes` 268,169,216 (11.8 MB an hour), `cancelled_write_bytes` 0.

The spool figures are from the reading at about 19:58 CET: the directory holds 331,265,645 B (`du -sb`), among them `spool-meta.json` (128 B), `agent-state.json`
(496 B) and the data files, which include those from before the restart. While the agent does not send, nothing is acknowledged and the spool only grows. The 19 sealed
data files of 16.75 to 16.78 MB span 2026-10-28 20:03 to 2026-10-30 18:07 CET, which is 46 h 4 min over 18 intervals, or 2 h 33 min 33 s a file: **about 157 MB a day**. The total
of the data files over the 50 h 20 min from the first file to the active one gives 158.0 MB a day. That is about 70 % of the 225 MB a day of the reference stream
(1,576,818,758 B over 7 days, `TestSpool_SevenDayOutageFullScale`), so the default cap of 2 GiB holds about 13.7 days of it.

**Verdict: both targets met.** Peak RSS 20.4 MB against 30 MB, CPU 0.42 % against 1 % of one core, over 24 h 16 min. Three deviations from the issue remain, and the
Product Manager accepted them on 2026-10-30 (0133):

- the server had 161 processes, not several hundred;
- the agent did not send: the backend of the server, `vandoxd` v0.1.0, has no ingest API and answers `404`, and the agent behaved as specified (shared backoff, records kept);
- the stats of the previous agent instance (before the restart on 2026-10-29) are lost.

The footprint while the agent sends and backfills is the run below; the peak under sustained memory pressure is not yet confirmed by a long-term measurement on the server.

### While sending

The same two targets, measured on the same production server with the agent sending to the backend. Setup:

- Agent `v0.2.0-rc.1` (Go version not recorded), `agent_id` `web`, `backend.url` the backend's tailnet address, the default
  `backend.backfill_bandwidth` of `256KiB`; the host: Ubuntu 22.04, kernel 5.15, 1 core, 1,963 MB, 174 processes.
- Backend `vandoxd` `v0.2.0-rc.1` (image `networlddev/vandox:0.2.0-rc.1`) in Docker on the NAS (Celeron J3455), memory limit 512 MiB, data on the volume of two M.2 SSDs
  (used as a normal volume, not a cache), reached over Tailscale.
- The values were read from the unit (`CPUUsageNSec`, `/proc/<pid>/status`, `smaps_rollup`, `/proc/<pid>/io`, `du` of the spool) and, for the backend, from `docker stats`.
  No script is kept in the repository.

**The run.** Process 117391 started 2026-11-07 at 21:29:57 CET (`NRestarts=0`). At the reading of 2026-11-09 09:20:00 CET it had run 129,003 s (35 h 50 min 3 s): `CPUUsageNSec`
626,511,432,000, `VmHWM` 28,164 kB (unchanged since the first backfill), `VmRSS` 15,308 kB, `smaps_rollup` Rss 17,024 kB and Pss 17,020 kB (Pss anonymous 11,796 kB, file 5,224 kB), 10 threads,
spool 13,256,510 B in 3 files. I/O at that reading: `rchar` 4,798,456,748, `wchar` 354,326,516, `read_bytes` 398,999,552, `write_bytes` 515,022,848, `cancelled_write_bytes` 0.
Earlier readings: 2026-11-07 21:39:15 (uptime 558 s) `CPUUsageNSec` 47,517,032,000, `VmHWM` 28,164 kB, `VmRSS` 18,148 kB, `wchar` 48.1 MB; 2026-11-08 10:57:39 (uptime 48,462 s)
`CPUUsageNSec` 258,403,348,000, `VmHWM` 28,164 kB, `VmRSS` 13,096 kB. Mean CPU over the whole run, the first backfill included: **0.49 % of one core** (626.51 s of 129,003 s, derived);
in live sending, without the first 558 s: 0.45 % ((626.51 − 47.52) s of (129,003 − 558) s, derived); at 48,462 s: 0.53 % (derived).

**First backfill, 2026-11-07.** The spool held about 1.5 GB (about 90 data files of 16.77 MB, 2026-10-28 to 2026-11-07), collected while backend `v0.1.0` had no ingest API. The backend
stored the first batch at 21:14:59 CET, sent by the previous agent process 96876 (a pre-release build). `v0.2.0-rc.1` was installed at 21:28:33; process 117228 started its backfill at 21:28:37
and was stopped by a manual restart at 21:29:55, after 82 s and 11.620 s of CPU. In process 117391 the journal shows `backfill started` at 21:30:01 and `backfill finished` at 21:35:34
with `records=1224755`. The backlog was sent over these three processes in about 20.5 minutes, and the spool fell to 15 MB in 3 files. 1,224,755 records in 333 s are **3,678 records a second**
(derived; process 117391's share only). The backend received a total of 178 MB by 21:39, about 141 KiB a second on average over the 20.5 minutes (derived). The CPU of process 117391 in the
backfill was about 46 s: about 14 % of one core for 333 s and 38 µs a record (derived, rough); process 117228 used 11.62 s over 82 s, 14.2 % (derived). The limit of 256 KiB a second was not
binding: `wchar` was 48.1 MB for the whole first 558 s of process 117391 (derived).

**Clean backfill, 2026-11-09 (the real rate).** Process 300777 started at 09:24:37 CET (a fresh `VmHWM`). `tailscaled` was stopped at 09:32:44 and started at 16:13:06; the agent kept
spooling. The journal shows the warning `backend not accepting batches` from 09:33:15; at 16:13:35 `backend accepting batches again` with `seconds=24019` (6 h 40 min) and `backfill started`; at 16:14:11
`backfill finished` with `records=126835`. Readings:

| Time (CET) | `CPUUsageNSec` | `VmHWM` (kB) | `VmRSS` (kB) | Spool (B / files) | `wchar` |
| ---------- | -------------: | -----------: | -----------: | ----------------- | ------: |
| 09:32:33 (uptime 476 s) | 3,235,278,000 | 14,888 | 14,028 | 14,658,477 / 3 | 1,177,485 |
| 16:11:57 | 103,253,278,000 | 19,188 | 16,104 | 58,251,759 / 6 | 50,639,190 |
| 16:13:51 (16 s into the backfill) | 105,797,105,000 | 26,796 | 24,760 | 24,994,522 / 4 | 53,295,548 |
| 16:14:14 | 108,054,525,000 | 28,168 (28.8 MB) | 18,052 | 8,256,715 / 3 | 55,895,822 |

36 s for 126,835 records are **3,523 records a second** (derived); a day's backlog of 544,560 records takes about 2 min 35 s at that rate (derived;
[Agent sending](areas/agent-sending.md) computed about 3 minutes at 3,207 records a second). During the outage (09:32:33 to 16:11:57, 23,964 s) the agent used 100.02 s of CPU, 0.42 % of one core,
and its spool grew by 43.59 MB, 6.55 MB an hour or 157 MB a day (all derived; the run of #44 also gave 157 MB a day). From 16:11:57 to 16:14:14 (137 s) it used 4.80 s of CPU; the backfill itself took about 12 % of one
core (derived, rough: 4.80 s minus the 0.42 % baseline over the 101 s outside the backfill, over 36 s), about 34 µs a record. At most 5.26 MB were written in those 137 s (`wchar`, which includes
every write of the process), about 41 bytes a record and about 143 KiB a second over the 36 s (all derived): the limit of 256 KiB a second was not binding in either backfill. The peak of 28,168 kB (28.8 MB)
is the same as in the first backfill.

**Memory pressure.** The journal of process 117391 shows one episode: `memory pressure mode on` on 2026-11-08 at 00:36:27 (`mem_available_bytes` 1,016,365,056, `memory_some_avg10` 11.44) and
`memory pressure mode off` at 00:36:37 (`mem_available_bytes` 1,018,392,576, `memory_some_avg10` 4.21), 10 s in all. `VmHWM` was 28,164 kB before (2026-11-07 21:39:15) and after (2026-11-09 09:20) the
episode. The episode's CPU cost cannot be separated from the total; it is evidence that an episode occurs and ends by itself, not a measurement. The cost of one process snapshot under pressure is in
*Process snapshot*.

| Host | Kernel | CPU | RAM | Date | Run | Processes | CPU (% of one core) | Peak RSS | RSS / PSS |
| ---- | ------ | --- | --- | ---- | --- | --------: | ------------------: | -------: | --------- |
| production server (monitored), sending | 5.15 | AMD EPYC Processor (with IBPB) | 1,963 MB | 2026-11-09 | 35 h 50 min 3 s | 174 | **0.49** (626.51 s of 129,003 s; 0.45 in live sending) | **28.8 MB** (`VmHWM` 28,164 kB, unchanged since the first backfill) | `VmRSS` 15,308 kB; `smaps_rollup` Rss 17,024 kB and Pss 17,020 kB (Pss anonymous 11,796 kB, file 5,224 kB); 10 threads |

The 28.8 MB follow from 28,164 kB the way the table above converts 19,896 kB to 20.4 MB (kB of 1,024 bytes, in MB of 10^6 bytes).

**Verdict while sending: peak RSS met, mean CPU met, the CPU of a backfill an accepted deviation.** Peak RSS 28.8 MB against 30 MB, with a margin of 1.2 MB (derived); mean CPU 0.49 % against 1 % of one core over
35 h 50 min (0.45 % in live sending). The agent used about 12 to 14 % of one core while a backfill lasted (the two measurements above, rough), for 36 s in the clean backfill and for the 333 s of the first one in process 117391. The criterion stays the mean over the run, and the Product Manager accepted the CPU of a backfill as a justified deviation on 2026-11-09 ([0195](decisions/0195-a-backfills-cpu-above-one-percent-of-one-core-is-an-accepted-deviation.md)).
The `--backfill` scenario of the storage benchmark has no criterion of its own, so its figures above need no verdict (the published-program run of 1369 ms median is in *Storage write throughput*). The run of #44 stands as it is.

**Backend (observation).** The backend's `docker stats` (30 s sampling) during the first backfill and the clean one: 70 % CPU and 322 MiB of 512 MiB right after the first backfill, and 185.8 MiB with 0.05 % CPU at 10:57 on
2026-11-08; on 2026-11-09 16:12:47 0.05 % and 231.7 MiB of 512 MiB, 16:13:24 0.04 % and 231.7 MiB, 16:13:56 (during the clean backfill) 59.25 % and 269.3 MiB. Idle memory was 185.8 MiB (2026-11-08 10:57),
199.4 MiB (2026-11-09 at about 09:20, 2.79 % CPU) and 231.7 MiB (2026-11-09 16:12). The Product Manager considers this not too much. It is an observation, not a finding, and no target or verdict applies.
The image ran server GC then (a misspelled build property, issue #511); the idle memory with workstation GC is to be re-measured (issue #516).
