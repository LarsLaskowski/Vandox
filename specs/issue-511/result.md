Tier: **patch/security**. Issue #511 needs one renamed property in a build file plus a guard line in the Dockerfile: a configuration value and a script line, with no production logic, dependency, permission or schema change, about 19 changed lines. It is `/security` because both edits are build configuration, and `deploy/backend/Dockerfile` is a path of security area 2. No `plan.md` written. No decision record: the change carries out the workstation-GC intent already written in `deploy/backend/docker-compose.yml:59`, and picks nothing new.

**Security areas touched:** 2 (Tailscale ACL and port binding; only its path `deploy/backend/Dockerfile` is touched, and no exposure changes) and build configuration (`src/Vandox.Backend/Vandox.Backend.csproj`). Review round: `squad-security` in mode `diff`.

## Verified facts (checked by reading, SDK 11.0.100 as pinned in `global.json`)

1. `src/Vandox.Backend/Vandox.Backend.csproj:13` reads `<ServerGarbageCollector>false</ServerGarbageCollector>`. The SDK targets never read that name. **Verified.**
2. The issue says "the SDK writes `System.GC.Server` only when `ServerGarbageCollection` is set". That is literally true but leaves out the cause:
   - `Microsoft.NET.Sdk.targets:586-588` adds `System.GC.Server` when `'$(ServerGarbageCollection)' != ''`.
   - `Microsoft.NET.Sdk.Web.ProjectSystem.props:20` sets `ServerGarbageCollection` to `true` whenever it is empty.
   - So the misspelled property leaves the Web SDK's default in place, and the published `vandoxd.runtimeconfig.json` has `"System.GC.Server": true`.
   - **Verified** by reading. The orchestrator's negative check below confirms it on a real publish.
3. `ConcurrentGarbageCollection` is spelled correctly. `Microsoft.NET.Sdk.targets:582-584` turns it into `"System.GC.Concurrent": false`. **Verified.**
4. `docker-compose.yml:59` says "workstation GC, no server GC". This is the contradiction the issue names. **Verified.**
5. Nothing else picks the GC mode:
   - Neither the Dockerfile `ENV` nor the compose environment sets `DOTNET_gcServer` or `DOTNET_GC*`.
   - No other `.csproj` or `Directory.Build.props` sets a GC property.
   - **Verified** by grep.
6. `GarbageCollectionAdaptationMode` (Web SDK targets:52) is only set for `PublishAot`, so the fix leaves it alone. **Verified.**
7. The backend's idle figures in `docs/BENCHMARKS.md:999-1001` (185.8 to 231.7 MiB of 512 MiB, image `v0.2.0-rc.1` on the NAS) were taken with server GC. **Verified**: that release has the same csproj line.

No related defect found.

## Exact edits (the orchestrator applies them)

**E1 — `src/Vandox.Backend/Vandox.Backend.csproj`, line 13.** Replace

```
    <ServerGarbageCollector>false</ServerGarbageCollector>
```

with

```
    <ServerGarbageCollection>false</ServerGarbageCollection>
```

**E2 — `deploy/backend/Dockerfile`.** Insert directly after the `dotnet publish` RUN that ends at line 39 (`-p:VandoxVersion=... -p:VandoxDate="${DATE}"`), before the blank line and the comment `# Empty data directory, ...`:

```

# The service runs workstation GC without background GC (Vandox.Backend.csproj), so its heap fits the compose file's mem_limit.
# The build stops when the published runtime configuration says otherwise: a misspelled property once let the Web SDK's default of
# server GC through (issue #511).
RUN if ! grep -Eq '"System\.GC\.Server"[[:space:]]*:[[:space:]]*false' /out/vandoxd.runtimeconfig.json \
      || ! grep -Eq '"System\.GC\.Concurrent"[[:space:]]*:[[:space:]]*false' /out/vandoxd.runtimeconfig.json; then \
      echo "vandoxd.runtimeconfig.json must set System.GC.Server and System.GC.Concurrent to false" >&2; exit 1; \
    fi
```

- The guard fails closed: a missing file or key, `true`, or a string value all make the build fail.
- It uses `if !` rather than `a && b || c`, so shellcheck's SC2015 does not fire under hadolint.
- A backslash inside a Dockerfile line is literal (only a backslash at the end of a line continues it). If `\.` lost its backslash, `.` would match any character, so the guard would get looser but never pass a wrong value. The guard that fails on a wrong value is the `false` literal, which C2 below exercises.

**E3 — `docs/areas/backend-host.md`, section *Container image*.** Append a bullet after the `HEALTHCHECK` bullet (lines 144-145), wrapped like its neighbours:

```
- The service runs with workstation garbage collection without background GC (`ServerGarbageCollection` and
  `ConcurrentGarbageCollection` set to `false` in `src/Vandox.Backend/Vandox.Backend.csproj`; the Web SDK's default would be server GC).
  The image build fails unless the published `vandoxd.runtimeconfig.json` sets `System.GC.Server` and `System.GC.Concurrent` to `false`.
```

This adds about 55 words to an area document of about 3,491 (limit 5,000).

**E4 — `CHANGELOG.md`.** Add a new section at the end of `## [Unreleased]`, directly before `## [0.2.0] - 2026-11-13`:

```
### Fixed

- **Workstation garbage collection in the image** (issue #511): `vandoxd` now runs with workstation GC without background GC, as the
  compose file states; a misspelled build property had left it on the .NET Web SDK's default of server GC. The image build now fails
  when the published runtime configuration selects another GC.
```

**E5 — `docs/BENCHMARKS.md`, paragraph *Backend (observation)* (lines 999-1001).** Append after "...It is an observation, not a finding, and no target or verdict applies.":

```
The image ran server GC then (a misspelled build property, issue #511); the idle memory with workstation GC is to be re-measured (issue #<N>).
```

`<N>` is the follow-up issue below. The orchestrator creates it first and fills in its number.

## Acceptance criteria and their checks

- **AC1** — The image build's published `vandoxd.runtimeconfig.json` has `"System.GC.Server": false` and still has `"System.GC.Concurrent": false`.
  - Check (orchestrator, on the edited head): the *Image build check* from `.squad/stack.md`. Use `docker build -f deploy/backend/Dockerfile .` if `dockerd` starts (as root, per *An artifact the Product Manager cannot build*). Otherwise use the restore-order reproduction, then `grep -E '"System\.GC\.(Server|Concurrent)"' "$scratch"/publish/vandoxd.runtimeconfig.json`, which must show both `false`.
  - In CI: the *Release build check* step "Build and verify image", where E2's guard runs.
- **AC2** — The image build fails when the published runtime configuration does not set both values to `false`.
  - Check (orchestrator, negative first): on the unfixed csproj (before E1), run the restore-order reproduction and then E2's `if ... fi` command against `"$scratch"/publish/vandoxd.runtimeconfig.json` (or `docker build` with E2 alone). It must exit 1 with the message. This also confirms fact 2 (`true` in the file).
  - After E1, the same command (or the full `docker build`) must exit 0.
- **AC3** — The documentation states the GC mode and the guard (E3, E4, E5).
  - Check: *Format check* and the review round.

Gates of a patch (step 7):
- Dockerfile row: *Analyzer gate* `--lint-only` (hadolint), plus AC1 and AC2 above.
- csproj, as a configuration file: the check named in AC1.
- Markdown: *Format check*.

No Tester launch: the csproj edit is a configuration value covered by AC1 and AC2, not production logic. No new test file. Existing tests are unaffected: they run in the test host's own runtime configuration.

## Options considered

1. **Guard as a RUN step in the Dockerfile (chosen).** It runs in every image build: CI, `release.yml` (`--no-cache`) and an operator's own build. It fails before an image exists and needs no new script.
2. **Check in `smoke-test-backend.sh` on the exported `/app/vandoxd.runtimeconfig.json`.** It reads the final artifact, but runs only in the CI job and adds script code. Lost to 1.
3. **Unit test reading the backend's runtimeconfig from the test output.** It checks a Debug build rather than the image. That the referenced Exe's runtimeconfig is copied there is unverified. Lost.
4. **`ENV DOTNET_gcServer=0` in the Dockerfile.** It leaves the csproj wrong and sets the GC mode in two places. Lost.

## Split: idle-memory re-measurement

The issue also asks to re-measure the idle service's memory. That figure is only comparable to the `BENCHMARKS.md` observation on the NAS, with its data, on an image built from `main`. A sandbox container with an empty database gives a number that cannot be compared with it. So it goes to a follow-up issue, which the orchestrator creates:

- **Title:** `[Backend] Re-measure the backend's idle memory with workstation GC`
- **Body:** Issue #511 switched the image from server GC (the Web SDK's default, left in place by the misspelled property `ServerGarbageCollector`) to workstation GC without background GC. The backend observation in `docs/BENCHMARKS.md` (*While sending*, *Backend (observation)*: idle 185.8 to 231.7 MiB of 512 MiB with image `v0.2.0-rc.1`) was taken with server GC. Re-measure the idle service's memory with `docker stats` (30 s sampling, idle and during a backfill) on the NAS, with the first release image that contains #511. Then update the observation and remove the "to be re-measured" sentence #511 added.

Files to touch: `/home/user/Vandox/src/Vandox.Backend/Vandox.Backend.csproj`, `/home/user/Vandox/deploy/backend/Dockerfile`, `/home/user/Vandox/docs/areas/backend-host.md`, `/home/user/Vandox/CHANGELOG.md`, `/home/user/Vandox/docs/BENCHMARKS.md`. Work folder: `/home/user/Vandox/specs/issue-511` (only `log.md`; this result becomes `result.md`).

RESULT: DONE
