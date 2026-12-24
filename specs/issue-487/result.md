RESULT: DONE — tier `patch/security`, no `plan.md`; one exact edit in `.github/scripts/generate-sbom.sh`

**Tier: `patch/security`.** The edit replaces one string literal (tag and digest of a dependency that is already pinned) and changes no logic, permission, schema or new dependency. The file is in security area 13 (*Release pipeline and published artifacts*), so `squad-security` in mode `diff` does the review round.
**Security areas touched:** 13.

## Edit (owner: orchestrator)

`.github/scripts/generate-sbom.sh`, the only line starting with `syft_image=` (2 changed lines, limit 30).

Old:
```
syft_image='ghcr.io/anchore/syft:v1.57.1@sha256:03215d0e98b661d0ecbc8575dbc14d65be1743b5de5df6410aecb7e80f95b060'
```
New:
```
syft_image='ghcr.io/anchore/syft:v1.58.0@sha256:1be4f32a53fdf0e20751603b88a26853044648089a017cc5cad7f5778a9fda03'
```

Keep the literal `syft_image='...'` form, because the weekly check reads exactly that line.

## Acceptance criteria and their checks

- **AC1**: The constant names the newest syft release and the current index digest of exactly that tag.
  - Check: `.github/scripts/check-sbom-generator-pin.sh` exits 0 and its table has the single row `v1.58.0 | pinned | … | current`. It exits 3 on the unfixed head (I ran it), so it covers the edit. It needs no Docker daemon.
- **AC2**: `generate-sbom.sh` accepts the pin, and syft v1.58.0 produces both SBOMs that pass the script's content checks (SPDX-2.3, `stdlib`, main module, `pkg:nuget/`, at most 16 MiB).
  - Binding check: the CI job *Release build check*, which runs the script on the freshly built agent and image. `docs/CONTRIBUTING.md` (*SBOM generator*) names this job as the proof that a new pin works.
  - Local check first: see below.
- **AC3**: Nothing else changes outside `specs/`.
  - Check: `scope-check.py --tier patch` and the diff review.

**Gate stamp:** `python3 .squad/tools/gate-stamp.py specs/issue-487 --check ".github/scripts/check-sbom-generator-pin.sh"`. This also runs the *Analyzer gate* with `--lint-only` (shellcheck is installed).

**Local check of AC2 (owner: orchestrator, before the review round).** It runs the vendor container the documented procedure calls for, inside the script's own sandbox. I did not run it.
1. Start `dockerd --iptables=false --bridge=none &` as root.
2. Build the agent into the scratchpad: `CGO_ENABLED=0 GOOS=linux GOARCH=amd64 go build -trimpath -o <scratch>/vandox-agent-linux-amd64 ./cmd/vandox-agent`.
3. Get an image tarball without a build: `docker pull networlddev/vandox:0.2.0`, then `docker save networlddev/vandox:0.2.0 -o <scratch>/vandox-image.tar`. The tag exists on Docker Hub, and the change does not affect the image's contents.
4. Run `mkdir <scratch>/sbom`, then `.github/scripts/generate-sbom.sh <scratch>/vandox-agent-linux-amd64 <scratch>/vandox-image.tar v0.0.0-dryrun <scratch>/sbom`. Expect exit 0 and the line `SBOMs written and checked`.
5. Stop the daemon you started.

If the daemon does not start or a pull is refused, log that and leave AC2 to CI. If the script itself fails its content checks, that is a real finding: bring it back to me.

## Verified facts

| Fact | Evidence | Status |
| ---- | -------- | ------ |
| v1.58.0 is the newest syft release | `git ls-remote --tags` on `anchore/syft`: highest `vX.Y.Z` | verified |
| Its index digest is `sha256:1be4f32a…fda03` | Read from the ghcr.io registry API, not the issue text: the `docker-content-digest` header matches my SHA-256 of the manifest body. The repository's pin check reports the same through `buildx imagetools`. | verified |
| The digest is the multi-arch index, not one platform's manifest | Media type `application/vnd.oci.image.index.v1+json`, with linux/amd64 among 5 platforms | verified |
| The old pin's digest has not moved; it is only outdated | Same lookups for v1.57.1 | verified |
| The old tag and digest appear nowhere else outside `specs/` | `grep` over the tree: only the constant | verified |
| The syft update should not affect how the script calls it | Source diff v1.57.1..v1.58.0: no change to the `scan` command, its options, the SPDX format code or the .NET cataloger. Go changes concern `go.mod` parsing, not binaries. The dpkg cataloger now lists a package found in both `status` and `status.d` once, so the image SBOM's package count may differ. | verified by reading; the run is AC2 |

## Documentation and records

- **No documentation edit.** `docs/CONTRIBUTING.md`, `docs/ARCHITECTURE.md` and record 0037 describe the pin without a version, and they stay true.
- **No decision record.** This is the routine refresh record 0037 provides for.
- **No `CHANGELOG.md` entry.** Users see no change, and the last pin refresh (#533) had none either.
- **No unit test.** No Go or C# code changes, so the *Coverage gate* does not apply.

**Options considered:** one option, because the documented procedure fixes the target (newest release, index digest, ghcr.io only).

**Pull request:** suggested title `[CI] Refresh the SBOM generator pin`, with `Closes #487` in the body. *Release build check* must be green before merge.
