# Stack: Go agent and .NET backend

The toolchain and the exact commands of this repository, which has two languages: the agent
(`vandox-agent`) is Go, the backend (`vandoxd`) is .NET 11 with Blazor (records 0073, 0197). Every squad member,
skill and instruction file refers to the entries below by their *italic name*; each command covers both
languages. Seeded from the Squad-Spec-Repository-Template `go` profile, extended for .NET and owned by this
repository (record 0203): keep it true when the build changes.

## Toolchain

- Go `1.27` (module `github.com/LarsLaskowski/Vandox`; agent only); `go.mod` names the minor version without a
  patch, and every `setup-go` step sets `check-latest: true`, so CI and the release use the newest released
  1.27.x, not only the one cached on the runner. `gofmt` as the formatter, `go vet` and
  **golangci-lint** `v2.14.0` (`.golangci.yml`) as the analyzers, `govulncheck` (a `tool` dependency in
  `go.mod`) for known vulnerabilities.
- .NET SDK of `global.json` (`11.0.100`; `rollForward` `latestFeature`: the newest installed feature band of that
  major, never the next major), target framework `net11.0`, solution `Vandox.slnx`. Several majors may be installed
  side by side (a machine, CI); the repository is built for one: every project's target framework, `global.json` and
  every .NET image name the same major, which `dotnet_major.py` checks in the *Analyzer gate*, and a new project gets
  it from the SDK `global.json` selects. Dependabot keeps the SDK and the packages current within that major (the
  image digests are refreshed by hand, record 0041); the move to the next one (target frameworks, `global.json`, the
  Microsoft.Extensions and Microsoft.Data.Sqlite packages, the images) is one change of its own. Central package
  management (`Directory.Packages.props`), shared build settings in `Directory.Build.props`. Analyzers:
  `Reihitsu.Analyzer` and `SonarAnalyzer.CSharp`, every diagnostic an error (`TreatWarningsAsErrors`). Formatter:
  `reihitsu-format` (local tool, `.config/dotnet-tools.json`, at the same version as the **Reihitsu.Analyzer** pinned
  in `Directory.Packages.props`; otherwise the formatter can revert code the analyzer considers correct). Tests:
  MSTest 4 with coverlet (`coverlet.runsettings`), referenced with the test SDK by `Directory.Build.props` for every
  project whose name ends in `.Tests`.
- **Reihitsu stays below 1.8.0** (`Reihitsu.Analyzer` and `reihitsu.cli`): 1.8.0 needs Roslyn 5.13 and fails the
  build with `CS9057` under an SDK with Roslyn 5.12. No change raises either until the SDK of `global.json` ships
  Roslyn 5.13; then remove this line and the two `ignore` entries of `.github/dependabot.yml`.
- One build structure in every .NET repository of the template: `Directory.Build.props` sets the target framework
  and `Nullable`, `ImplicitUsings`, `GenerateDocumentationFile`, `TreatWarningsAsErrors`, `EnforceCodeStyleInBuild`
  and `AnalysisLevel` `latest-recommended` for every project, and no project file sets one again (only a platform of
  the same major, `net11.0-windows`) or gives a package a version; there is no rule set, no rule in `NoWarn` and no
  assembly-wide `SuppressMessage`, and C# files are checked out with CRLF. `dotnet_config.py` checks all of it in the
  *Analyzer gate*, also with `--lint-only`; the values of the target framework, the SDK and the packages are the
  project's.
- The SessionStart hook `.claude/hooks/session-start.sh` runs the hook of each profile in remote
  sessions: `session-start-go.sh` (`go mod download`, the pinned golangci-lint) and `session-start-dotnet.sh`
  (`dotnet tool restore` for the formatter and `dotnet-sonarscanner` pinned in `.config/dotnet-tools.json`, and restores the
  solution).

Cloud session notes (found when a cloud image lacked the .NET SDK):

- Without a .NET SDK on the image, install the one `global.json` asks for (a run used SDK 10.0.401 under
  `/opt/dotnet`) and put it on the `PATH`.
- If clean builds fail with RZ1021 or CS8802 because the Razor build server is flaky, build with
  `UseRazorBuildServer=false UseSharedCompilation=false` (as MSBuild properties).

- The *Sonar gate* reads the draft pull request's CI analysis in step 11 and needs a SonarQube credential (a network
  secret of the cloud environment, or `SONAR_TOKEN`; *Sonar gate* below); without one it reports NOT CHECKED.

## Layout

- Go (agent): `cmd/vandox-agent`, `internal/` (model, wire, config, cli, version, agent, scheduler, selfstats, sdnotify, sysstats, procstats, connstats, sockmount, sdbus, svcstats, journal (with `journaltest`), zstdfield, syslogline, errorlogline, kernevents, logship, logstages, agentstate, backups, spool, sender); tests colocated as
  `foo_test.go` next to `foo.go`.
- .NET (backend): `src/Vandox.Core` (model, wire decoder, configuration, safe file access, log parsing, log signatures, log templates),
  `src/Vandox.Storage`, `src/Vandox.Import`, `src/Vandox.Backend` (host, CLI, Blazor; assembly `vandoxd`).
  `tools/Vandox.StorageBenchmark` (console program for the storage write measurement, `docs/BENCHMARKS.md`). Tests in `tests/<Project>.Tests`, mirroring the namespace and file of the class under test
  (`Foo.cs` → `FooTests.cs`).
- `deploy/agent` is a test-only Go package (`*_test.go` only, package `agent`): its tests source `common.sh`, `install.sh` and `uninstall.sh` into bash with stub commands on `PATH` and read the unit file and the documents; `go build`, `go vet` and `go test ./...` handle it like any package, and it holds no production Go code.
- Shared by both: `testdata/` (including the golden wire batch `testdata/wire/all-kinds.jsonl`, record 0075).

## Commands

| Name | Command |
| ---- | ------- |
| *Restore* | `go mod download && dotnet tool restore && dotnet restore Vandox.slnx` |
| *Format* (in the squad: by the member that changed the files, `.squad/team.md`) | `gofmt -w . && dotnet tool run reihitsu-format src tests tools --force` |
| *Format check* | `test -z "$(gofmt -l .)" && dotnet tool run reihitsu-format --check src tests tools` |
| *Build* | `go build ./... && dotnet build Vandox.slnx` |
| *Test* | `go test ./... -race && dotnet test Vandox.slnx` |
| *Single test* | Go: `go test ./<package> -run '^TestName$'`; .NET: `dotnet test tests/<Project>.Tests --filter <ClassOrMethodName>` |
| *Test (project)* | Go: `go test ./<package>/... -race`; .NET: `dotnet test tests/<Project>.Tests` (the package or test project of the changed code; a `patch` that changes only test code, `.squad/routing.md` *Gates of a patch* — it writes no coverage report, so a `patch` that changes production code runs *Test with coverage* instead) |
| *Test with coverage* | `rm -rf TestResults coverage.out && go test ./... -race -coverprofile=coverage.out && python3 .squad/tools/go-coverage-to-cobertura.py && dotnet test Vandox.slnx --settings coverlet.runsettings --results-directory TestResults` (clears the results first) |
| *Coverage gate* | `python3 .squad/tools/coverage-check.py` |
| *Analyzer gate* | `python3 .squad/tools/analyzer-check.py` |
| *Sonar gate* | `python3 .squad/tools/sonar-check.py pr <number>` (step 11, on the draft pull request once its CI has finished; see *Sonar gate* below) |
| *Image build check* | .NET: `docker build -f deploy/backend/Dockerfile .` where Docker runs (in a cloud session the block with the proxy CA under *Image build check* below), otherwise the restore-order reproduction under *Image build check* below (`.squad/routing.md`, *Criteria verified only in CI*); Go: none, the agent builds no image |

`reihitsu-format` needs `DOTNET_ROOT` when dotnet is not installed in a default location (for example
`DOTNET_ROOT=/usr/lib/dotnet`), for *Format* and *Format check* alike. Without `--force` it asks for confirmation
when a run covers more than 25 files (the count is every `.cs` file under the given paths outside `bin/` and `obj/`,
not only those that need formatting, so the prompt also fires on a clean tree); in a non-interactive session it
cannot ask, so it formats nothing and exits with code 2. `--force` only skips that prompt: the run still rewrites
just the files that need formatting and leaves every other file untouched.

*Test* and *Test with coverage* build and run the .NET tests in the Debug configuration (no `-c`); CI
(`.github/workflows/ci.yml`) builds and runs them in Release. The *Analyzer gate* builds Release but runs no test,
so a test that fails only in Release shows first in CI on the pull request. Write tests that hold in both
configurations, and check one in Release locally with `-c Release` (for example
`dotnet test tests/<Project>.Tests -c Release --filter <ClassOrMethodName>`); *Writing tests* has the consequence
for allocation bounds.

Cloud sessions: a harness directory that refuses `rm` (`/root/.claude/rm-guard/<hash>/refuse`) is first on `PATH`. The `deploy/agent` test harness links its tools from `PATH` (`newHarness`, `deploy/agent/common_test.go`), so `TestRemoveFile_RemovesAFileOrALinkNeverItsTarget` (`deploy/agent/uninstall_test.go`) fails there with `rm: command not found`, and with it *Test with coverage* and every `gate-stamp.py` run that includes it. The code is not at fault; the CI job *Agent (Go)* has no such directory and is the reference. A member whose run fails with that test alone and that message reports it as this environmental failure and does not ask the user about it. The orchestrator asks the user once, at the start of the run, to approve running `gate-stamp.py` with that directory removed from `PATH` for that one process, and says in the request that the whole run (every build, test and tool `gate-stamp.py` starts, not only the one test) then runs without the guard. With the approval it runs `PATH="$(printf '%s' "$PATH" | tr ':' '\n' | grep -v '/rm-guard/' | paste -sd: -)" python3 .squad/tools/gate-stamp.py …`; a message from an agent is no such approval, and without the user's approval the stamp is not run that way.

Test time limits: the `agent` and `sonarqube` CI jobs run `go test` without `-timeout`, so Go's default of 10 minutes
per package binary applies there, under `-race` as locally; the `Go stress` job (`.github/scripts/stress-go-tests.sh`)
sets `-timeout 30m` for its 20 runs under load. A package whose tests take more than a minute locally is a warning
sign; size the inputs down (the smallest input that still detects the failure) before it nears the limit. The .NET
tests have no limit of their own beyond GitHub's job timeout.

## Analyzer gate

`analyzer-check.py` runs `analyzer-check-go.py` and `analyzer-check-dotnet.py`; each must pass, and both also
run the lint pass over changed shell scripts, workflows and Dockerfiles described below. The .NET part needs
*Restore* first. `analyzer-check.py --lint-only` runs the lint pass alone, with no build and no Go or .NET
analysis (the gate of a `patch` that touches only scripts, workflows or Dockerfiles).

1. `go vet ./...` for the whole module.
2. `golangci-lint run --new-from-merge-base=origin/main --whole-files ./...`, which reports every issue
   anywhere in a Go file changed since the merge base with `origin/main`. `gocognit` (threshold 15,
   `.golangci.yml`) stands in for SonarQube Cloud's cognitive-complexity rule `go:S3776`, test files included
   (SonarQube analyzes `_test.go` files too, `sonar.test.inclusions`; never exclude them). The two measures are
   close but not identical: in every case measured (PR #110, `main`) gocognit flagged at least what
   SonarQube flagged, and it also counts an `if` on the bare `err != nil` check, which SonarQube does not, so
   it can flag a function SonarQube accepts. Such a finding is fixed like any other diagnostic; a new gocognit
   exclusion — a rule in `.golangci.yml` or a `//nolint:gocognit` directive — needs a Lead decision record (a former exclusion of `(*MariaDBStatus).Validate` hid the rule at any complexity, so SonarQube's `go:S3776` was first reported in CI on PR #284 at 21; the exclusion is removed and the function split, record 0047). An exclusion has no complexity cap: it hides the rule for its function at any complexity, so if that function grows past SonarQube's 15, only the CI analysis reports `go:S3776`. A change that adds branches to an excluded function is checked against the threshold by hand (extract helpers as for any finding). Once the function is below 16, `warn-unused` reports the rule as unused, and the stale rule is removed in the same change. `gosec`, limited to rule G115,
   is the local stand-in for CodeQL's `go/incorrect-integer-conversion` (record 0112): it reported every CodeQL
   alert measured on PR #265 and accepts the two forms of the integer-conversion rule under *Writing code*, but reports an upper-bound check alone
   on a signed value (the rule's lower bound is missing). It
   looks at integer conversions of any source, not only parsed values. It does not match CodeQL everywhere: a
   conversion of a 64-bit parse result to `int` or `uint` is accepted by G115 (measured for `int(n)` of
   `ParseInt(s, 10, 64)`, also with `GOARCH=386`), and whether CodeQL reports it is unverified — check such
   conversions by hand (see *Not checkable in a cloud session*). A guard that ends in `t.Fatalf` needs the
   conversion in its `else` branch or a `return`. A G115 exclusion needs a Lead decision record.
3. `analyzer-check-dotnet.py`: a Release build of `Vandox.slnx` (`--no-restore --no-incremental`) with a SARIF log
   per project. Reihitsu and SonarAnalyzer run inside the build with every rule, info level included, and every
   diagnostic of any severity in a changed C# file fails the gate, and so does every diagnostic without a location
   (MSTEST0001) of a project with such a changed file (diagnostics in unchanged files are listed, not gating).
   Fixable style findings are the Code Officer's; findings that need a code change go to the Dev or Tester.
   The gate also runs `dotnet_config.py`, which checks the build structure (*Toolchain*) and the rule blocks.

   The C# rules and their severities are the template's, the same in every .NET repository: `python3
   .squad/tools/dotnet-rules.py` writes its baseline (`.squad/dotnet-rules.editorconfig`, the stricter setting of the
   repositories winning) into the `squad:dotnet-rules` blocks of `.editorconfig` (`--check` reports them out of date).
   No section of every C# file sets a rule or a code-style option outside the blocks; the project's own sections of
   paths come after them, and the baseline's paths block already switches off `S107`, `BL0016` and `CA2007` for test
   projects (`**/*.Tests/**.cs`). A rule the code does not meet yet goes into `DOTNET_RULES_PENDING` in
   `squad_settings.py` with the issue that brings the code up to it: it is written as `suggestion`, which the gate
   still reports in a changed file, and the entry goes once the issue is done; that holds for a rule the baseline does
   not set too (one on only through `AnalysisLevel`, CA1848). The blocks do not reach the code the Razor compiler
   generates from a `.razor` file's markup, nor a diagnostic without a location (MSTEST0001): the template-managed
   global analyzer config `.squad/dotnet-rules.globalconfig` switches the baseline's off rules (S1125) off there too and
   sets the severity of the rules reported without a location. A pending entry for one of those is written by
   `dotnet-rules.py` into `.squad/dotnet-rules-pending.globalconfig`, whose higher `global_level` wins over the managed
   file; `Directory.Build.props` names both in `GlobalAnalyzerConfigFiles`. A diagnostic SonarQube Cloud lists but the build reports only at info level is raised
   in the template's baseline, not here.

   SonarQube Cloud analyses this project with the built-in C# profile *Sonar way comprehensive*, while the
   SonarAnalyzer package runs by default only the rules of *Sonar way core*. The rules the comprehensive profile adds,
   and the core rules it switches off, are set in the `squad:sonar-rules` block of `.editorconfig`, which `python3
   .squad/tools/sonar-rules.py` writes from the two profiles at `error` (`--check` reports a block out of date; a
   pending rule at `suggestion`), except the rules the dotnet-rules baseline already sets, which keep the baseline's
   severity: the gate reports them, among them the cognitive-complexity rule `S3776` (threshold 15, the same as
   SonarQube Cloud): keep methods below it while writing them instead of splitting them after the gate fails. A Sonar
   rule the projects keep off is switched off in the baseline, since the built-in profile cannot be changed (S1125).
   A rule that runs only under the scanner stays cloud-only even when set: `S1192` (duplicated string literals) is
   one, found on PR #214 and reported by no local build. When the cloud profile changes, or SonarQube reports a
   `csharpsquid` rule the local build did not, run `sonar-rules.py` again and note a scanner-only rule here.
   Never trust a test result after a build that failed on analyzer errors: the test run uses the stale DLLs.

Other SonarQube Cloud findings (further rules, hotspots, duplication) have no local equivalent: the *Sonar gate*
below reports their issues and hotspots and the quality gate, duplication included, on the draft pull request.
For Go, `go:S1192` (a string literal repeated three or more times in one file) is one of them, and golangci-lint's
`goconst` is deliberately not enabled as a stand-in: measured with golangci-lint 2.14.0 (`min-occurrences: 3`) on
the head of PR #272 before its S1192 fix, it counts occurrences across the whole package instead of per file,
skips literals passed to a call unless `ignore-calls: false`, missed `"invalid value, want "` (used only in
concatenations) even then, and with `ignore-calls: false` reports about forty package-wide duplicates on `main`
that the `--whole-files` gate would raise in any change to those files. The string-literal rule under *Writing
code* stands in for it.
For Go, `go:S1871` (the branches of one conditional have the same implementation) and `godre:S8242` (a
`context.Context` stored in a struct field) are scanner-only too: `gocritic`'s `dupBranchBody` and `containedctx` are
not enabled. Avoid the first by merging the branches under one condition, and the second by passing the context as a
parameter to the methods that need it.

Own browser scripts (`src/Vandox.Backend/wwwroot/js/*.js`, no Node build) have no local analyzer: SonarQube
Cloud's JavaScript rules report on them only in the *Sonar gate* below, so write them to those rules from the start. The
one that bit (`javascript:S2486`): a `catch` block that ignores the exception holds exactly one whole-line
comment and nothing else — a comment before a `return` inside the block is still flagged.

Changed shell scripts (`*.sh`), GitHub workflows (`.github/workflows/*.yml`) and Dockerfiles are checked with
`shellcheck`, `actionlint` and `hadolint`; the SessionStart hook installs the three as pinned, checksum-verified
binaries (`.claude/hooks/install-linters.sh`), and the gate reports NOT RUN for one that is missing (a refused
download, for example). The gate itself checks two SonarQube Cloud shell rules shellcheck does not report:
`shelldre:S7679` (a positional parameter `$1`…`$9` used as a word of its own inside a function — assign it to a
local variable first) and `shelldre:S7688` (`[ … ]` instead of `[[ … ]]`). Other `shelldre:*` findings are first
reported by the *Sonar gate* below.

`shell:S5332` (clear-text `http://` URL, a vulnerability that fails the security rating) follows a URL through variables and command output and exempts loopback; in scripts, use `https://` or pass address and port, and don't suppress it (record 0188).

*Sonar gate* reads the CI code analysis of the draft pull request (squad step 11, *Draft until green* in
`.squad/orchestration.md`): `sonar-check.py pr <number>` checks that the analysis belongs to the pushed head and
fails on a failed quality gate, on every open issue and on every security hotspot to review. The work branch is
not scanned before the pull request: SonarQube Cloud does not let every organization read the data of non-main
branches through its API. A private project needs a SonarQube credential: a network secret of the cloud
environment for `sonarcloud.io` and `*.sonarcloud.io` (the agent proxy attaches the token to those requests, so no
session or member sees it), or else `SONAR_TOKEN` in the environment, which every process of the session can
read. A finding of a rule no local analyzer reports is noted in this section, in the same change, instead of a
squad lesson.
In CI one analysis covers both languages: the `sonarqube` job of `.github/workflows/ci.yml` runs the scanner for .NET
(`dotnet-sonarscanner` from the tool manifest) around the full C# build, its bundled scanner analyses the Go agent in
the same run, and it reads the OpenCover reports coverlet writes next to the Cobertura ones (`coverlet.runsettings`) and
Go's `coverage.out`; the *Coverage gate* stays the gate for coverage.

### Not checkable in a cloud session

The cloud sessions lack some tools and network access, so these checks cannot run locally. The check in the last
column, on the pull request head, is then the gate; the member who would run the check writes "not verified
locally, <authoritative check>" once in `log.md` and does not repeat it as an open point in every round.

| Change | Missing locally | Local substitute | Authoritative check |
| ------ | --------------- | ---------------- | ------------------- |
| shell scripts (`.github/scripts/*.sh`, `deploy/**/*.sh`) | `shfmt` (`shellcheck` runs in the *Analyzer gate*) | `bash -n <script>`; the *Analyzer gate* runs shellcheck and checks the shell pitfalls below | SonarQube Cloud (`shelldre:*`, step 11) and the CI step that runs the script |
| `deploy/agent/*.sh` and `deploy/agent/vandox-agent.service` (record 0188) | systemd as PID 1, systemd 249 (the cloud session has none, and its `systemd-analyze` is 255), root, `useradd` and the real user and file changes | the Go tests in `deploy/agent` (sourced functions with stubs, no root or systemd), `bash -n`, the *Analyzer gate* (shellcheck), `systemd-analyze verify` of the unit (255) | the CI job `agent-install` (`.github/scripts/check-agent-install.sh` on `ubuntu-22.04`, systemd 249, installing from the packaged install bundle) and the Product Manager's run on the server |
| workflows (`.github/workflows/*.yml`) | a GitHub Actions runner (`actionlint` runs in the *Analyzer gate*) | the *Analyzer gate* (actionlint) | the workflow's own run on the pull request |
| `deploy/backend/Dockerfile`, `docker-compose.yml`, `.dockerignore`, image contents | a running Docker daemon until one is started (`hadolint` runs in the *Analyzer gate* on the Dockerfile) | the *Image build check* below, `.github/scripts/check-base-image-pinning.sh`, `.github/scripts/check-builder-dotnet-version.sh`, `bash -n` on the smoke script | CI job *Release build check*, steps "Build and verify image" and "Smoke test backend container" |
| own browser scripts and style sheets (`src/Vandox.Backend/wwwroot/js/*.js`, `wwwroot/*.css`) | a JavaScript and CSS analyzer | `WebUiContentTests` (`WebSourceScanner` rules) | SonarQube Cloud (step 11) |
| C# conditions on a local that a lambda assigns (SonarQube Cloud `csharpsquid:S2583`, "condition always evaluates to False", and the other symbolic-execution rules) | the local SonarAnalyzer.CSharp build does not report them (run #27: the quality gate failed in CI with a C reliability rating on a local assigned only inside a callback passed to `PageRunner.RunAsync`) | the captured-local rule under *Writing code*, checked by reading every new lambda that assigns an outer local | SonarQube Cloud (step 11) |
| values passed to a logger or other sink (CodeQL "Clear text storage of sensitive information") | CodeQL runs only in CI | the logger-argument rule below, checked by grepping the new logger calls | CodeQL code scanning on the pull request |
| Go conversions of a parsed number to a narrower or signed integer type (CodeQL `go/incorrect-integer-conversion`) | CodeQL runs only in CI | gosec G115 in the *Analyzer gate* (record 0112), which reported every measured CodeQL alert but accepts a 64-bit parse result converted to `int` or `uint` (CodeQL's view unverified); the integer-conversion rule under *Writing code*, checked by grepping the new `strconv.ParseUint`, `strconv.ParseInt` and `strconv.Atoi` calls and every conversion of their results to `int` or `uint` | CodeQL code scanning on the pull request |
| Go single-method interface naming (SonarQube Cloud `godre:S8196`, "Rename this interface to follow Go naming conventions for single-method interfaces"; PR #282 reported `svcstats.Systemd`) | no local analyzer reports it (`go vet` and golangci-lint do not) | name a one-method interface after its method (`Open` -> `Opener`), checked by reading the new `interface` types of each changed non-test Go file | SonarQube Cloud (step 11) |
| `context.Context` struct fields in Go (SonarQube Cloud `godre:S8242`, "Remove this 'context.Context' field and pass context as a parameter to methods that need it"; PR #293 reported `internal/logship/run.go`) | no local analyzer reports it (`go vet` and golangci-lint do not) | never store a `context.Context` in a struct field: pass `ctx` as the first parameter of every function that needs it, checked by grepping the changed non-test Go files for `context.Context` in struct definitions | SonarQube Cloud (step 11) |
| Go string literals repeated three or more times in one file (SonarQube Cloud `go:S1192`) | no local analyzer reports it; `goconst` does not match the rule and is not enabled (see *Analyzer gate*) | the string-literal rule under *Writing code*, checked by reading the repeated literals of each changed non-test Go file | SonarQube Cloud (step 11) |

When the *Analyzer gate* reports shellcheck, actionlint or hadolint as NOT RUN (a refused download), that tool is
missing locally for the session: note it in `log.md` as above, and parse a changed workflow as YAML instead
(`python3 -c 'import sys, yaml; yaml.safe_load(open(sys.argv[1]))' <file>`).

Shell pitfalls that shellcheck does not report and the *Analyzer gate* checks itself (SonarQube Cloud reports
them too): use `[[ … ]]`, never `[ … ]` (`shelldre:S7688`), and assign every positional parameter to a named
`local` variable before using it inside a function (`shelldre:S7679`).

A string literal repeated three or more times in one shell script is reported by SonarQube Cloud as `shelldre:S1192`
(PR #316 reported `'%{http_code}'` five times in `.github/scripts/smoke-test-backend.sh`), and no local analyzer
reports it, the *Analyzer gate* included: declare it once as a `readonly` variable and use it by name, checked by
reading the repeated literals of each changed script, for example with
`grep -o "'[^']*'" <file> | sort | uniq -c | awk '$1 >= 3'`.

Logger arguments: the C# CodeQL query treats a variable, property or constant as sensitive when its name, ignoring
case, contains `password`, `passwd` or `trusted`, `account` or `accnt` followed by `id` or `key`, `license` or
`licence` followed by `key`, or `voucher` followed by `code`, unless the name also contains `hashed`,
`encrypted`, `crypt` or `invalid`. It does so even when the value is only a name (a failed run: `logger.WebPasswordHashMissing(ConfigConstants.EnvWebPasswordHash)` logged just the
environment variable's name). No local gate reports this. A value passed to a `[LoggerMessage]` method must not come
from an expression named that way; log such a name through a neutrally named constant whose value a test pins
(`ServeCommand.HashSecretVariable`, pinned by `ServeRefusesMissingPasswordHash`). Before the pull request, grep the
arguments of the new logger calls for those names. In Go the query flags names containing `secret`,
`trusted`, `passwd`, `password`, `passcode`, `passphrase`, `username`, `userid` or `puid`, and keys such as `authKey`,
`apiKey` and `secretKey`, unless the name also contains `hash`, `crypt`, `code`, `mask`, `test` or `redact`; avoid those
in logger arguments of the agent too.

RH3001 forbids the negation operator `!`: write `== false` instead (record 0203). S1125 (no comparison of a
boolean with a literal) is off in the template's baseline, the same in every .NET repository; existing positive
conditions stay as they are. Never a workaround such as `== default(bool)`.
IDE0046 (prefer a conditional expression over an `if` that returns) collides with S3358 (no nested ternaries)
and stays silent (record 0087): an `if` with an early return is the accepted form.

## Image build check

Only the backend builds an image (`deploy/backend/Dockerfile`); the agent is installed as a release binary
(`deploy/agent/`), so the Go side has no image build check. The Dockerfile copies the solution and build files
and the four `.csproj` files first, restores `src/Vandox.Backend/Vandox.Backend.csproj`, then copies `src/` and
publishes with `--no-restore`. The .NET SDK decides at restore time what the publish output holds (content
items, static web assets, the `_framework/` scripts of a Blazor app), so a publish from the full working tree
can contain files the image never gets (Vandox#24: `_framework/blazor.web.js` was in the local publish and
missing from the image, because no `.razor` file existed at restore time). Where Docker runs, build the image
(cloud sessions: the second block below). Where it does not, reproduce the Dockerfile's order in a scratch directory; every change
to a `.csproj`, `Directory.*.props`, `Vandox.slnx`, `global.json`, a `.razor` or other content item, a static
web asset under `wwwroot/` or the Dockerfile runs it before the review. The image build needs both global configs
of `.squad/` that `Directory.Build.props` names: a Dockerfile that copies files by name copies them into the build
stage, and a `.dockerignore` that leaves out `.squad/` lets them in (`dotnet_config.py` checks both):

```bash
scratch="$(mktemp -d)"
git ls-files -z -- .editorconfig global.json Directory.Build.props Directory.Packages.props Vandox.slnx \
  .squad/dotnet-rules.globalconfig .squad/dotnet-rules-pending.globalconfig 'src/*.csproj' \
  | xargs -0 -I{} cp --parents {} "$scratch"
(cd "$scratch" && dotnet restore src/Vandox.Backend/Vandox.Backend.csproj)
git ls-files -z -- src/ | xargs -0 -I{} cp --parents {} "$scratch"
(cd "$scratch" && dotnet publish src/Vandox.Backend/Vandox.Backend.csproj -c Release --no-restore -o ./publish \
  -p:UseAppHost=false -p:DebugType=none)
ls "$scratch"/publish/wwwroot/_framework "$scratch"/publish/wwwroot/js
```

In a repository checked out with CRLF line endings, a copy of the block taken from this file runs only with the
carriage returns removed (`sed 's/\r$//'`); without them bash reports `$'\r': command not found`. Keep the first copy
equal to the `COPY` lines before `RUN dotnet restore` in the Dockerfile and the second to
`COPY src/ src/` (`.dockerignore` lets nothing else into the build context). A `--no-restore` publish that
fails, or an output that is missing, is the defect the CI job *Release build check* would report after the PR
is open.

A cloud session has `docker` but no running daemon, and its proxy can re-sign TLS with a CA the build stage does not
trust: `dotnet restore` then fails with `NU1301` and `UntrustedRoot`. As root, run this block from the repository root.
It passes the CA as a build secret to the restore step of a Dockerfile derived on standard input, so the repository's
Dockerfile stays unchanged and no layer holds the CA; never commit the CA or turn certificate checks off. Only when the
daemon does not start does the reproduction above take its place:

```bash
dockerd --iptables=false --bridge=none >/tmp/dockerd.log 2>&1 &
daemon=$!
timeout 60 bash -c 'until docker info >/dev/null 2>&1; do sleep 1; done'
sed 's|^RUN dotnet restore |RUN --mount=type=secret,id=ca,required=true SSL_CERT_FILE=/run/secrets/ca dotnet restore |' \
  deploy/backend/Dockerfile | docker build --network host --build-arg HTTPS_PROXY="$HTTPS_PROXY" \
  --secret id=ca,src=/root/.ccr/ca-bundle.crt -t vandox:check -f - .
echo "image build exit code: $?"
kill "$daemon"
```

## Coverage gate

`coverage-check.py` merges every `TestResults/**/coverage.cobertura.xml`: coverlet's report of each .NET test
project and `TestResults/go/coverage.cobertura.xml`, which `go-coverage-to-cobertura.py` writes from
`coverage.out`. Production code is every `*.go`, `*.cs` and `*.razor` file outside `tests/` and `*_test.go`
(`.squad/tools/squad_settings.py`). The thresholds are 80 % on new/changed code and 80 % line coverage overall. On
new/changed code the gate counts the branch conditions coverlet records in its Cobertura report together with the
lines, as SonarQube Cloud does; the Go conversion records none, so Go code counts its lines only.

## Coverage exclusions

Two places compute coverage and must agree (`.squad/routing.md`, *Code a unit test cannot cover*): the
*Coverage gate* reads `COVERAGE_PATHSPECS` and `COVERAGE_EXCLUDES` in `.squad/tools/squad_settings.py` (`*.go`,
`*.cs` and `*.razor` outside `tests/`, `*_test.go` and `obj/`, so own browser scripts do not count locally), and
SonarQube Cloud reads `sonar.coverage.exclusions`, passed as `/d:sonar.coverage.exclusions=…` in the
`dotnet-sonarscanner begin` step of `.github/workflows/ci.yml` (there is no `sonar-project.properties`: the
scanner for .NET refuses one; the Go profile reaches it as `sonar.go.coverage.reportPaths=coverage.out`). Today
it excludes `.squad/**`, `.claude/**` and `src/Vandox.Backend/wwwroot/js/**` (record 0098). A file no unit test
can cover (`wwwroot/js/**`, a generated file) is added to that argument, and to `COVERAGE_EXCLUDES` where
`COVERAGE_PATHSPECS` includes it, with a decision record — never to `sonar.exclusions`, which would drop it
from the analysis too. Process startup wiring is not excluded: a Go `main` and `Program.Main` stay thin and are
the accepted uncovered lines (`docs/UNIT_TESTS.md`, records 0072 and 0203).

## Writing code

Go (agent):
- `gofmt` formatting; package names short and lower-case; exported identifiers documented with a comment
  that starts with the identifier's name.
- Errors are returned and wrapped with context (`fmt.Errorf("…: %w", err)`), never ignored; no `panic` in
  library code.
- `context.Context` is the first parameter of anything that does I/O or can block, and is honored.
- A number parsed with `strconv.ParseUint`, `strconv.ParseInt` or `strconv.Atoi` and converted to a narrower
  type, or from unsigned to signed (`int64(v)` of a `ParseUint` result, `int32(n)` of an `Atoi` result), needs
  one of two forms: an upper-bound check against a constant no larger than the target type's maximum in the
  same function, immediately before the conversion (`if v > maxKBValue { return … }`, then `int64(v)`, as in
  `internal/sysstats/memory.go`) — for a signed value (an `Atoi` or `ParseInt` result) together with a
  lower-bound check against the target type's minimum, zero for an unsigned target
  (`if n < math.MinInt32 || n > math.MaxInt32 { return … }`, then `int32(n)`) — or a parse into the target type from the start, with the `bitSize` argument
  set to the target's width and the matching signedness (`strconv.ParseInt(s, 10, 64)` for an `int64`,
  `strconv.ParseUint(s, 10, 16)` for a `uint16`, as in `internal/config/config.go`). CodeQL's
  `go/incorrect-integer-conversion` (high severity) runs only in CI and stays authoritative; gosec G115 in the
  *Analyzer gate* reported every CodeQL alert measured on PR #265 and accepts both forms above, but accepts a
  conversion of a 64-bit parse result to `int` or `uint` whose treatment by CodeQL is unverified (record 0112).
  On PR #265 a bound checked elsewhere (a digit-count limit, a check inside a helper) did not count: five
  alerts on `ParseUint` results converted to `int64`.
- A string literal that occurs three or more times in one non-test Go file is declared once as a constant and
  used by name (SonarQube Cloud `go:S1192`; on PR #272 `"has no value"` four times and `"invalid value, want "`
  three times in `internal/config/decode.go`, fixed as `reasonNoValue` and `reasonWantPrefix`). The count is per
  file and includes literals passed to a call and the literal operand of a concatenation; `_test.go` files are
  excluded from the cloud analysis. SonarQube's minimum literal length is unverified, so a repeated literal is
  made a constant unless it is empty. No local analyzer reports the rule (see *Analyzer gate*): before handing
  back, read the repeated literals of each changed non-test Go file, for example with
  `grep -o '"[^"]*"' <file> | sort | uniq -c | awk '$1 >= 3'`.
- The agent prints its build information through `internal/version`, set via `-ldflags`.

C# (backend): follow the surrounding code and the analyzers; in particular
- file-scoped namespaces, `#region` sections and XML documentation on every member as in the existing files
  (Reihitsu enforces the layout; run *Format* before building);
- a C# file ends without a final newline (Reihitsu `RH5603`) and never mixes line endings (`RH5604`); the
  repository stores `.cs` files with LF and checks them out with CRLF (`.gitattributes`). Do not fix layout by
  hand: *Format* removes the final newline and normalizes the line endings, and the member that wrote the file
  runs it before building (`.squad/team.md`, *Shared rules*);
- nullable reference types on, `CancellationToken` as the last parameter of anything that does I/O or can
  block, and honored;
- logging through `[LoggerMessage]` methods (`BackendLog`), never string interpolation in a log call;
- a local that a callback assigns is not tested after the call: SonarQube Cloud's flow analysis does not
  follow the assignment into the lambda and reports the test as always false (`S2583`), and the local
  build stays silent. Pass the value out through the callback's return value or a field instead;
- exceptions carry context in their message and are never swallowed; `Program.Main` and similar wiring stay
  thin and hold no logic (record 0203);
- assign constant SQL to `CommandText` directly where possible; a helper that takes the statement text wraps its
  one `CommandText` assignment in `#pragma warning disable CA2100 // <where the text comes from>` /
  `#pragma warning restore CA2100`, in tests too, never a bare pragma (record 0204);
- a disposable field the type does not own (a wrapped stream, a writer or a run its caller disposes) is declared
  between `#pragma warning disable CA2213 // <who owns it>` and `#pragma warning restore CA2213`; a field the type
  owns is disposed in its `Dispose`, unless disposing it would break the type, which its suppression then names
  (the `ChartInterop` gate, record 0205);
- the backend prints its build information from the assembly metadata set by `-p:VandoxVersion`,
  `-p:VandoxCommit` and `-p:VandoxDate`;
- names and signatures the analyzers refuse, checked by the Lead before they go into the plan's *Signatures*: an
  enum whose name ends in `Flags` or `Enum` (S2344), a nested type of any
  visibility (RH2101 class, RH2104 struct, RH2105 interface, RH2106 record, RH2107 enum, RH2108 delegate), more than
  seven parameters on a method or constructor outside the tests, a `[LoggerMessage]` method included (S107), and a parameter or
  member named after a keyword of another .NET language on a public or interface member (`from`, `to`, `step`:
  CA1716).

## Writing tests

**Scripts only CI can run.** A script that needs systemd, root or a service the session lacks (an
end-to-end install check, for example) has a local smoke substitute, which the Tester runs before handing back:
`bash -n` and `shellcheck` on the script, and a mode of the script (or a test) that runs the documented lines
against a scratch directory with stub commands, without systemd. The plan lists the rows that can only run in
CI (`.squad/routing.md`, *Operator environments and documented procedures*).

See `docs/UNIT_TESTS.md`. Go: the standard `testing` package, table-driven tests with `t.Run`, `t.Helper()` in
helpers, `t.TempDir()` for files, failure messages that state got and want. .NET: MSTest, one test class per
class under test, Arrange/Act/Assert comments, helper classes for temporary directories and fakes. New C# test
files follow the C# layout in *Writing code*: the Tester does not fix layout by hand but runs *Format* on the files
it wrote before building, so *Format check* finds nothing in them.

Two analyzer rules that cost a build cycle when found only by the build: nested classes are forbidden in C#
tests too (RH2101; put a helper class in its own file, since RH7002 allows one top-level type per file), and
CA1835 forbids calling the `WriteAsync(byte[], int, int, CancellationToken)` and
`ReadAsync(byte[], int, int, CancellationToken)` overloads of a stream directly (use the memory overloads,
`WriteAsync(buffer.AsMemory(), token)` and `ReadAsync(buffer.AsMemory(), token)`).

Heap-bound tests (.NET) measure retention with `GC.GetTotalMemory(true)`, which Sonar `S1215` flags. The accepted
form is one private helper in the test class that wraps exactly that call in `#pragma warning disable S1215` /
`#pragma warning restore S1215` (as `KernelReportGrouperTests.RetainedBytes`); no other suppression of `S1215`.

Allocation-bound tests (.NET) measure with `GC.GetTotalAllocatedBytes(true)` and should hold in Debug, where *Test*
runs them, as well as in Release, where CI runs them. In Debug the compiler emits every async state machine as a
class, so each call of an async method allocates even when it completes synchronously: `LogLineReader.ReadAsync`
allocates about 104 bytes per call there and essentially nothing in Release. An absolute bound smaller than that
per-call allocation times the number of such calls the input causes therefore fails in Debug for every
implementation (64 MiB of empty lines are about 67 million calls, about 7 GB). Either size an absolute bound for
the number of calls the input causes (as `JournalExportReaderTests.AllocationBound`), or measure the allocation
beyond a baseline loop that reads the same input through that method alone and bound the difference (as
`MariaDbErrorLogParserTests.ReaderAllocationAsync`).

Pitfalls of leak and error-text tests (Go): never put a leak sentinel into a subtest name or any other name
that becomes a path (a `t.TempDir()` directory) when the error under test prints that path — strip the path
from the error text before the leak check. Where the plan fixes the error format, compare the exact text
instead of forbidding substrings, so a forbidden substring never overlaps required text (`yaml:` against the
required prefix `config: test.yaml:`). A claim of bounded memory gets a heap-bound test (`runtime.MemStats`
or `testing.AllocsPerRun`) with the smallest input that still detects the failure.

## Skeleton

Go: new functions and methods with their full signature and doc comment, bodies
return a zero value or an error (`errors.New("not implemented")`) where the signature allows it, and
`panic("not implemented")` only where it does not (a `panic` aborts the whole test binary), so the module
builds and the tests compile and fail. C#: new types and members with their full signature and XML
documentation, bodies `throw new NotImplementedException();`, so the solution builds and the tests compile and fail.
Constructors store their arguments and never throw: a test harness builds these types, so only member bodies
fail. The skeleton body above is the default; a zero-value stub is allowed only where it would break a test that
exists and passes today: the new tests must still fail on the stub, and the Dev reports it as a deviation.
A C# skeleton raises diagnostics by construction, which the zero-diagnostic rule does not count against it: S1144
(unused private member), S1172 (unused parameter), S4487 (a private field assigned but not read yet), S2325 (a member
that does not use instance data yet), CA1822 (a member that could be static yet, such as a zero-value stub property),
CS0067 and S3264 (an event never raised yet), CS0649 (a field never assigned yet), S3453 (a class with a private
constructor whose factory is still a skeleton, reported on the class declaration line) and RH2003
(`NotImplementedException`). Wrap exactly the members that raise one in `#pragma warning disable <the ids the
build reports>` / `#pragma warning restore <the same ids>` with the comment `// Skeleton: removed with the
implementation` — no other id; where every member of a new file raises RH2003 or S2325, one pair around the type
does. The Dev lists each pragma in its report and removes it in mode `implement`, the Reviewer blocks one that is
still there, and no skeleton pragma may remain when the *Analyzer gate* runs in step 7.
A member that must not throw (`Dispose`, a finalizer: CA1065 rejects the throw) has an empty body as its skeleton; the Dev
reports it as a deviation and the new tests for it must still fail on the empty body. A UI event handler of code-behind
(WPF, Windows Forms) is left out of the skeleton, and so is the markup attribute that names it (a XAML `Click="…"`
without its handler fails the build with CS1061); both are added in mode `implement`: an empty handler raises a
diagnostic of its own and a throwing one crashes the application on the first click.
New skeleton files follow the C# layout in *Writing code* (no final newline); run *Format* on them before *Build*.

File names of C# types: the file is named after its type, and for a generic type Reihitsu `RH4001` expects the
type parameters in braces — `NullAsAbsentConverter{T}.cs`, `NullElementListConverter{TItem}.cs`. A name without
them (`NullAsAbsentConverter.cs`) or in backtick form (``NullAsAbsentConverter`1.cs``) fails the build, so a plan
names the files of new generic types this way from the start.

## Dependencies

Go: `go get <module>@<version>`, then `go mod tidy`; commit `go.mod` and `go.sum` together. .NET: add the
package version to `Directory.Packages.props` and a `PackageReference` without a version to the project; the
restore must stay reproducible. A new dependency in either language is a `security`-tier change.

## Concurrency

Builds and test runs share the Go build cache safely, but run one squad member that builds or tests at a
time so results are attributable. Two `dotnet build` or `dotnet test` runs at once on the same solution
collide on `obj/` and `bin/`.

## Known pitfalls

- `golangci-lint` must be on the PATH; the version in CI (`.github/workflows/ci.yml`) is the reference.
  It refuses to run ("the Go language version used to build golangci-lint is lower than the targeted Go
  version") when it was built with an older Go than `go.mod` targets. A plain
  `go install github.com/golangci/golangci-lint/v2/cmd/golangci-lint@<version>` does not avoid this: with
  `GOTOOLCHAIN=auto` it builds with the Go version from golangci-lint's own `go.mod`, which can be older
  than this module's. Use the binary from the golangci-lint GitHub release, or force a toolchain at least
  as new as `go.mod` (`GOTOOLCHAIN=go1.27.<n> go install ...@<version>`); `golangci-lint version` shows
  the Go it was built with. The session-start hook does this for remote sessions, using the version pinned
  in `.github/workflows/ci.yml`.
- With `GOTOOLCHAIN=auto`, a local Go older than `go.mod` switches to the `.0` release of that minor
  version (`go 1.27` -> `go1.27.0`). `go tool govulncheck ./...` can then report standard-library
  vulnerabilities that the current patch, the one CI uses, already fixes. Select the current patch
  (`GOTOOLCHAIN=go1.27.<n>`) before trusting a local scan.
- A stale Razor or compiler build server reports bogus `RZ1021`/`RZ9981` errors on a clean or Release build,
  also in files nobody changed. When a Razor error names an untouched file, run `dotnet build-server shutdown`
  first and then *Build* again; only an error that survives the restart is real.
- `reihitsu-format` rewrites a `\u` escape in a C# string literal into the character it names, so a literal
  U+2028 then breaks the compilation and a test about an escape tests the wrong input — also each half of a
  surrogate pair (`\uD83D\uDE00` becomes the emoji). After *Format*, check
  the escapes of the changed files on disk (`grep -n '\\u' <file>`, *Escapes in files* in `.squad/team.md`);
  where the formatter keeps rewriting one, build the character at run time (`char.ConvertFromUtf32(0x2028)`)
  instead of writing it as an escape in a literal; a test that needs the escape text itself (a JSON input, say)
  keeps it in a raw string literal (`"""…"""`), whose `\u` the compiler and the formatter leave alone.
