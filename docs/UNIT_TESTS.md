# Unit Tests

This document describes how unit tests are written in this repository. It is binding for human
contributors and AI agents alike: **unit tests are mandatory for newly written code**, new tests follow the
conventions below, and existing tests are the reference implementation — when in doubt, look at a
neighboring test file before inventing a new pattern.

The repository has two languages (the Go agent, the .NET backend); each section below says which language it
covers, and the rules under *Code coverage* and the checklist apply to both.

## Test stack

- Go (agent): the standard `testing` package (plus `net/http/httptest` for handlers). No assertion or mocking
  library — hand-written fakes behind small interfaces, listed under *Test doubles*.
- .NET (backend): MSTest 4 (`[TestClass]`, `[TestMethod]`, `[DataRow]`) with the `MSTest` assertions, coverlet for
  coverage (`coverlet.runsettings`) and `Microsoft.Extensions.TimeProvider.Testing` for the clock. No mocking
  library either: hand-written fakes behind small interfaces (*Test doubles*).

## Where tests live

- .NET: one test project per production project under `tests/` (`src/Vandox.Core` → `tests/Vandox.Core.Tests`),
  one test class per class under test (`Foo.cs` → `FooTests.cs`, split by concern as *Naming* says) in the namespace `<Project>.Tests`. Internal
  members are tested through `InternalsVisibleTo`. Shared helpers (`TempDirectory`, fakes, builders) are
  `internal` classes of the test project.
  Every test project has a `MSTestSettings.cs` with `[assembly: DoNotParallelize]`, since heap, allocation and
  timing tests read process-wide state ([record 0206](/docs/decisions/0206-test-assemblies-run-their-tests-one-at-a-time-stated-explicitly.md));
  a new test project adds the same file.
- Go: colocated `_test.go` files, one per source file under test (`foo.go` → `foo_test.go`), in the same
  package (white-box) unless the test exercises only the exported API (`package foo_test`).

## Test doubles

Hand-written and reused (no mocking library); what each double does is in its own documentation comment.
Implemented unless marked planned. Reuse them before writing a new one, and add a new one to the table.

| Surface | Double (where) | Stands in for |
| ------- | -------------- | ------------- |
| `/proc`, `/sys` | `io/fs.FS` over `testdata/` or `fstest.MapFS`, blocking and erroring wrappers (collector tests) | kernel files |
| `statfs`, `adjtimex` | scripted functions in `Sources` (`internal/sysstats`) | system calls |
| notification socket | `unixgram` socket in `t.TempDir()`, recording `notifier` (`internal/sdnotify`, `internal/agent`) | `NOTIFY_SOCKET` |
| scheduler | scripted and hanging collectors, recording sink (`internal/scheduler`) | collectors, spool |
| systemd D-Bus | `fakeSystemd` (`internal/svcstats`); replaying bus server (`internal/sdbus`) | the system bus |
| journald | `internal/journal/journaltest` writer, `testdata/journal/`, `world` harness (`internal/logship`) | journal and log files |
| agent state | a real store in `t.TempDir()` (`internal/agentstate`) | `agent-state.json` |
| MariaDB socket | replaying fake server, `...FromDocs` builders (`internal/mariadb`) | the server |
| ingest port | `sender.BatchSender` fakes (`internal/sender`, `internal/agent`), `httptest` server | the backend |
| time | Go: injected clock, `testing/synctest` (0062); C#: `FakeTimeProvider`, `TimerSignalingClock`, `DisposeFailingClock`, `RefreshProbe`, `ReadHookClock` (runs an action of the test at each read of the time) (Backend tests), `CountingClock` (Storage tests) | the clock |
| database (C#) | real `SqliteStore` in `TempDirectory`; `FakeImportStore` (Import tests); `Recording*`, `Repeating*`, `Scripted*`, `*IncidentStore`, `FakeIncidentBrowser`, `FakeOverviewReader`, `FakeHistoryReader`, `FakeProgramRollupReader`, `FakeConnectionRollupReader`, `FakeServiceHistoryReader`, `FakeMariaDbHistoryReader`, `ListLogger`, `ScriptedMaintenanceStore` (scripted copies, vacuum steps and checkpoints, records its call order) (Backend tests) | store, readers |
| retention store (C#) | `ScriptedRetentionStore`, `AgentRecords` (Backend tests) | `IRetentionStore`, agent records |
| time-series reads (C#) | `CountingTimeSeriesReader` (Storage tests); `ProbeTimeSeriesReader`, `ScriptedTimeSeriesReader` (Backend tests) | `ITimeSeriesReader` |
| log parsers (C#) | `FakeParser`, `*Emitter`, `*Samples`, lazy streams (Core tests); `LineParser`, `ProbeParser` (Import tests) | parsers, input |
| files (C#) | `TempDirectory`, `RepositoryFiles.Path` (each test project) | directories, fixtures |
| Blazor (C#) | `ComponentTestRenderer`, `RecordingJsRuntime`, `*NavigationManager`, `FakeLogExplorer`, `*PageHarness`, `HistoryChartFixture`, `ReportPieces`, `WebSourceScanner` (Backend tests) | renderer, browser |
| web login (C#) | `BackendFixture`, `LoginTestClient`, `ScriptedPasswordVerifier`, `Fixed*` and `Unset*` providers (Backend tests) | service, browser |
| ingest (C#) | `IngestRig`, `IngestCall`, `RecordingRecordWriter`, `CountingBodyStream`, `StartingResponseBody` (Backend tests) | request, writer |
| Telegram Bot API | planned: a fake client | the Bot API |

- A double of an ASP.NET Core request or response stream behaves as Kestrel does: it refuses synchronous I/O, and a
  response stream starts the response on any flush, not only when a byte is written (`StartingResponseBody` is the
  reference). The ingest tests' `CountingBodyStream` is the one exception: it accepts synchronous reads, because the
  endpoint reads only asynchronously and answers with a status and headers only.
- `FakeServiceHistoryReader` and `FakeMariaDbHistoryReader` fake the `Vandox.Storage` readers: `Hold` and
  `Failure` (the MariaDB fake also per member: `HoldFor`, `FailFor`) and `Calls`; the answers are set as properties.
- Any other claim about server behavior that a double encodes is checked once against real Kestrel
  (`.squad/team.md`, *Test doubles that model a real component*): the header handling the ingest doubles encode
  (whitespace and duplicates, invalid bytes, `Content-Length`) is checked against the running service by
  `ServeTests.ServeIngestHeaderWhitespaceAndDuplicates`.
  A double once started the response only on a written byte, and only a review with a Kestrel probe found it.

## Deploy scripts (Go tests of shell scripts)

`deploy/agent` is a test-only Go package: its `_test.go` files test the shell scripts `common.sh`, `install.sh`
and `uninstall.sh` and the files they ship (`vandox-agent.service`, `agent.yaml`, `mariadb-user.sql`,
`mariadb-user-remove.sql`), and it holds no production Go code.

- **Harness.** `common_test.go` starts `bash`, sources the scripts and calls one function at a time
  (`parse_args`, `read_spool_directory`, `verify_checksum`, ...), then compares exit status, standard output and
  standard error exactly. Every external command (`curl`, `plesk`, `mariadb`, `systemctl`, `getent`, `useradd`,
  `setpriv`, ...) is a stub script on `PATH` that records its arguments and environment; `PATH` holds the stubs and
  a short list of real tools only, so a function that calls an unstubbed command fails. Nothing needs root, the
  network or systemd, and each bash run has a deadline.
- **Fixtures.** Bytes that an editor or formatter could change (a BOM, a tab, a CR, the ASCII escape, a
  backslash) are built from byte values in the test, never typed into the source. A stub that copies a real
  tool's output (`getent`, `id`, `passwd -S`) names its measurement in the test.
- **Install bundle and entry check.** The scripts ship in a release bundle, so the tests also cover its rules:
  `stat` is a stub keyed by path (`statTable`), which lets a test give any directory or file an owner and a mode
  without root. `TestEntryCheck_RefusesBeforeSourcing` runs a copy of `install.sh` as a program beside a stub
  `common.sh` that prints `sourced`, so a refusal is visible as the missing word; `TestCheckBundleDir_*` and
  `TestReadBundleVersion_*` call the functions directly; `TestEntryCheck_IsTheSameInBothScripts` compares the
  marked block of both scripts; `TestManifest_RefusesAnIncompleteOrChangedBundle` runs both scripts as programs on a bundle
  with a good `MANIFEST.sha256` and then with each missing, reordered, malformed or changed member; `TestInstallDocuments_UseTheReleaseBundle` reads the documented install chain.
- **Not unit-testable.** Systemd behavior (enabling and starting the unit, `Type=notify`, the restart loop, the
  address allow-list, `CapEff`, the seccomp filter, `systemd-analyze security`), the real user and file
  ownership changes and a real download need a systemd 249 host as root. The CI job `agent-install` runs
  `.github/scripts/check-agent-install.sh` for them: install, repeat install, uninstall, reinstall and purge on the
  runner, with exact message lines asserted. The Go tests are the local substitute, that script the authority.

## Naming

- .NET: `<TypeUnderTest><Behavior>` in plain English, e.g. `PingCheckerSharesRunningPingAndTimesOut`; every
  test method has an XML summary that states the behavior in one sentence. Async tests return `Task`.
  A type whose tests grow large is split by concern into `{TypeUnderTest}{Concern}Tests` (for example
  `ParserFailureTests`), one file each.
- Go: `TestFunction_Scenario` or `TestType_Method` with `t.Run` subtests named after the scenario, e.g.
  `t.Run("empty input returns error", …)`.

## Criterion ids

A test written for an acceptance criterion of a squad plan or spec carries the criterion's id, so that
`.squad/tools/plan-check.py --matrix` finds it by id after a rename or a split; a test that asserts several
criteria carries each id. The test name follows *Naming* unchanged.

- .NET: the id as a test category, `[TestCategory("AC3")]` on the test method.
- Go: the id at the start of the subtest name, `t.Run("AC3 empty input returns error", …)`, or as the last part of
  the test function's name, `TestParse_EmptyInput_AC3`.

## Structure

- .NET: `// Arrange`, `// Act`, `// Assert` comments in every test; several inputs through `[DataRow]` (or
  `[DynamicData]`); assertion messages name what is checked (`Assert.AreEqual(expected, actual, "kinds in
  order")`). Use the test's `TestContext.CancellationToken` for cancellation, `TempDirectory` for files,
  `RepositoryFiles.Path` for fixtures in the repository, `FakeTimeProvider` for time, and
  `Assert.ThrowsExactlyAsync` for expected exceptions. Never `Thread.Sleep` or a real delay to wait for a
  result: await the task or signal the fake; to advance a fake clock only once the code under test has armed its timer,
  use `TimerSignalingClock` (Backend tests), whose `WaitForTimersAsync` completes when the timers exist.
  Never wait through a fixed number of `Task.Yield` calls either. A check that something has not happened is
  made right after the signal (or synchronous call) that establishes the state ruling it out.
- The wire format is covered by a contract test: `WireContractTests` decodes the golden batch the Go encoder
  writes (`testdata/wire/all-kinds.jsonl`; [0075](decisions/0075-wire-contract-pinned-by-golden-fixtures.md)).
  Both decoders also run the shared decoder cases in `testdata/wire/decoder-cases.json` (Go
  `TestDecoder_SharedCases`, .NET `WireContractTests.DecodeSharedCaseGivesExpectedResult`); a new JSON-level
  decoding rule (key matching, duplicate keys, nesting, header shape) gets a case there, so both decoders are
  proven to read a line alike.
- Go: table-driven tests for several inputs: a slice of cases, one `t.Run` per case.
- Arrange / Act / Assert inside each case; one act per case.
- Failure messages state what was called, what came back and what was expected:
  `t.Errorf("Parse(%q) = %v, want %v", in, got, want)`.
- Leak tests (a secret must not appear in an error or log): keep the sentinel out of subtest names —
  `t.TempDir()` embeds the sanitized subtest name in the path, and an error that legitimately shows the
  path then contains the sentinel. Strip the file path from the error text before the leak check.
- Where the plan fixes an error format, assert the exact text instead of forbidding substrings; a
  forbidden substring must not overlap text the format requires.
- Go: benchmarks live in the `_test.go` file of the code they measure and never assert a duration; their
  reference-host results go into [`BENCHMARKS.md`](BENCHMARKS.md)
  ([0077](decisions/0077-storage-on-microsoft-data-sqlite-same-schema-and-rules.md)).
- Go: `t.Helper()` in helpers; `t.TempDir()` for files; no real network, no real clock (inject a clock or a
  fixture path); tests pass under `-race`. Loopback listeners, as `httptest` uses them, are the only network.
  A unix datagram socket bound in `t.TempDir()` (or an abstract name) stands in for the systemd notification socket,
  and a `net.Pipe` or a unix stream socket in `t.TempDir()` stands in for the system bus (`internal/sdbus`); both are
  local IPC, not network, and tests on them with real timers follow decision 0062 (below).
- Go: timeouts of `context` and `net/http` cannot be driven by an own fake clock, so
  [decision 0062](decisions/0062-timeout-tests-use-synctest-or-injected-durations.md) applies: without a
  network, test them in a `testing/synctest` bubble (fake time, `synctest.Wait`); over loopback listeners,
  inject short durations (where the timeout must fire) or a long one (where it must not), synchronize on
  channels and recorded events, never `time.Sleep`, and assert no elapsed time.
- One narrow exception to "no real clock", in both languages: a test that guards against a quadratic cost may
  compare two durations measured in the same test, never an absolute duration. It warms both sides up once,
  takes the best of three runs of each, and bounds the ratio of the code under test to a plain reference (Go
  `json.Unmarshal`, .NET `JsonDocument.Parse` of the same bytes) by at least three times the highest ratio
  measured for the correct code, instrumentation (race detector, coverage) included, so a loaded CI host does
  not make it flaky. The highest ratio is measured in the project's full coverage run as well as alone, because
  the reference runs faster once earlier tests have warmed it while the instrumented code under test does not,
  and the input is large enough that the faulty variant exceeds the bound ([0090](decisions/0090-wire-keys-matched-ignoring-ascii-case-duplicates-rejected-header-shape-malformed.md)).
  Where no plain reference fits, the same rules bound the ratio of the code under test on a multiple of the base
  input (for example twice the base input) to the same code on the base input.
- A second narrow exception, for a timeout that a library times itself on the real clock with no clock to inject
  (SQLite's busy timeout and Microsoft.Data.Sqlite's own retry of `SQLITE_BUSY`, fixed at the store's 5 seconds; the
  shutdown timeout of the host, `HostOptions.ShutdownTimeout`, which takes no `TimeProvider`): a test may let such a
  timer fire behind a bounded wait, set short and injected where the code under test takes it as a setting, and
  asserts no elapsed time. At most one test per timer may measure it, waiting at
  most twice the configured value and bounding the ratio of the measured to the configured duration to 0.9 to 2. This
  is a timer the code under test needs to fire, not a wait for a result, which stays forbidden
  ([0179](decisions/0179-ingest-writes-end-only-at-the-shutdown-deadline-and-are-drained-before-the-store-closes.md)).

## Load-dependent tests (Go)

The `Go stress` job (`.github/workflows/go-stress.yml`) runs on pull requests that change `internal/**`, `go.mod`, `go.sum`
or its own files, and on manual dispatch. It starts two busy-loop processes per CPU and runs the tests listed in
`.github/scripts/stress-go-tests.sh` 20 times under that load with `go test -race -count=20`
([0196](decisions/0196-load-dependent-go-tests-are-stress-run-from-a-list-in-a-path-filtered-workflow.md)). A Go test is listed
there when its verdict depends on a ratio of measured durations, on a heap size sampled while or after the code runs
(`runtime.ReadMemStats`, `runtime/metrics`), or on goroutine scheduling, or when it failed intermittently in CI. The script
fails when a listed test does not exist or a load process ends early. Run it locally from the repository root:
`bash .github/scripts/stress-go-tests.sh`.

## Tests that read repository documents

`.gitattributes` may check files out with CRLF (`*.md text eol=crlf`), so on a CI runner a document carries
`\r\n` where the repository blob has `\n`. A test or script that reads a repository document (`*.md`, and the
other files `.gitattributes` checks out with CRLF) normalizes `\r\n` to `\n` before it compares lines or feeds
them to a shell. The first such test also tests the normalizer with CRLF input.

## Linux-only tests (.NET)

The product runs on Linux, and CI runs the tests there. A .NET test that depends on Linux behavior (POSIX paths such
as the `storage.directory` check, `\n` line endings of the process output, file modes, signals) carries MSTest's
`[OSCondition(OperatingSystems.Linux)]`, on the method or, when every test of the class needs it, on the class. On
another operating system the test is then reported as skipped instead of failing, so a red test run on Windows
always means a real problem. Mark every new Linux-only test this way; do not leave it failing off Linux.

## Code coverage

**Threshold: at least 80 % coverage on new or changed production code, and at least 80 % line coverage overall** —
the same measure as SonarQube's "coverage on new code": covered lines and branch conditions together, so an
untested arm of a `switch` or an `if` counts on a changed line (C#; the Go report records no branch conditions, so
Go code counts its lines). Both values are set in `.squad/tools/squad_settings.py`
(`COVERAGE_THRESHOLD`, `COVERAGE_OVERALL_THRESHOLD`); the overall one may start lower in a repository adopted
with a coverage debt and is only ever raised. Check it locally before a push with *Test with coverage* and the
*Coverage gate* from [`.squad/stack.md`](../.squad/stack.md). The gate lists every changed production file with
its covered/coverable changed lines, the covered branch conditions on them (`+ m/n conditions`, C# only), the
uncovered line numbers and the lines with an uncovered condition (`conditions not covered`). Lines that genuinely
cannot be covered by a unit test (for example `main` wiring) need an explicit, recorded decision. The
measure covers Go and C# together (`*.go`, `*.cs`, `*.razor`; `.squad/tools/squad_settings.py`). The own
browser scripts (`src/Vandox.Backend/wwwroot/js/`) have no unit tests, as the project has no Node build;
SonarQube Cloud analyzes them but excludes them from its coverage measure (`sonar.coverage.exclusions`,
[0098](decisions/0098-web-ui-serves-only-its-own-static-web-assets.md)). In C#,
`Program.cs` only hands the process boundaries (arguments, environment, standard streams, cancellation) to a
testable entry method, and that top-level wiring is the accepted uncovered code
([0203](decisions/0203-two-language-toolchain-on-the-templates-shared-dotnet-rules.md)). In Go, a
binary's `main` therefore only calls `os.Exit(run(...))` with the process boundaries (context, arguments,
environment, standard streams and, for `vandoxd`, the listen function) as arguments; `run` is tested in the
package's `main_test.go`, and the `main` body is the accepted uncovered wiring
([decision 0072](decisions/0072-vandoxd-import-sub-command-output-and-exit-codes.md), which carries over
the pattern for `vandoxd`).

## Checklist for new tests

- [ ] New production code has accompanying unit tests — mandatory, not optional.
- [ ] The *Analyzer gate* passes.
- [ ] At least 80 % coverage (lines and branch conditions) on new/changed production code and 80 % line coverage
  overall (*Coverage gate*).
- [ ] Table-driven where there is more than one input; failure messages with got and want.
- [ ] A test for a squad acceptance criterion carries its id (*Criterion ids*).
- [ ] Go: passes with `-race`; no real network or clock except the ratio of two durations (see Structure; timeouts: `synctest` or injected durations, decision 0062). .NET: no real network, clock or sleep, again except such a ratio and a library timer that cannot be injected (see Structure); the whole solution builds without any analyzer diagnostic.
- [ ] .NET: a test that only works on Linux carries `[OSCondition(OperatingSystems.Linux)]` (*Linux-only tests (.NET)*).
- [ ] Go: a test of that kind is listed in `.github/scripts/stress-go-tests.sh` (*Load-dependent tests (Go)*).
- [ ] *Format* from `.squad/stack.md` run before committing.
