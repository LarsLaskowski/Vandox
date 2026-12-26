**Tier: patch/security**, issue #515 (bug fix). No `plan.md`.

**Justification:** one literal changes in one file (1 line replaced, 2 changed lines, limit 30). No logic, dependency declaration, permission or schema changes. `deploy/backend/Dockerfile` is a build file and belongs to security area 13.

**Security areas touched:** 13, *Release pipeline and published artifacts* (`deploy/backend/Dockerfile`, a pinned build input).

## Claims checked
All checks ran today, 2026-12-26.

| Claim | Status | Evidence |
| ----- | ------ | -------- |
| The `BASE_BUILD` pin `sha256:c1d04c8a…` is stale | confirmed | `.github/scripts/check-base-image-digests.sh` exits 3 |
| The current `sdk:11.0` digest is `sha256:2a660309…` (issue table) | outdated; do not use this value | The script and `docker buildx imagetools inspect mcr.microsoft.com/dotnet/sdk:11.0` both give `sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831`. It is the multi-arch index (amd64, arm/v7, arm64), the kind `docs/CONTRIBUTING.md` asks for. |
| The `BASE_RUNTIME` pin is current | confirmed | same script run |
| The refresh changes no .NET version | confirmed | The linux/amd64 image config of the old and new digest both say SDK 11.0.101 and runtime 11.0.1. `global.json` asks for 11.0.101 with `latestFeature`. The images were created 2026-12-15 and 2026-12-21. |
| The old digest appears nowhere else outside `specs/` | confirmed | repository search |
| The Dockerfile carries no diagnostic today | confirmed | `hadolint` exits 0; the pinning and builder-version scripts exit 0 |

**Root cause:** Microsoft rebuilt the image behind the tag after the last refresh (#533). Record 0041 describes this as routine, because Dependabot cannot read these arguments. There is no defect in the check or the workflow.

## Exact edit (owner: orchestrator)
`deploy/backend/Dockerfile`, the `ARG BASE_BUILD_DIGEST` line:

```diff
-ARG BASE_BUILD_DIGEST="sha256:c1d04c8abb2a222dbf822f04d7bdf9d7a5149d28ca58f3be4309d101b3b3ce65"
+ARG BASE_BUILD_DIGEST="sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831"
```

Nothing else in the file changes.

**If a tag moves again:** run the digest script right before the edit.
- **`sdk:11.0` moved:** write the index digest the script reports then, provided that image's `DOTNET_SDK_VERSION` is still 11.0.x and at least 11.0.101. Log the value.
- **The runtime tag moved too:** refresh `BASE_RUNTIME_DIGEST` in the same way.
- **A move after the gate stamp:** this is no reason to rework the pull request. CI only warns, and the weekly workflow reports it.

## Acceptance criteria
| Criterion | Check | Owner |
| --------- | ----- | ----- |
| **AC1** Each pinned digest equals the current index digest of its tag at the time of the gate stamp | `.github/scripts/check-base-image-digests.sh` exits 0 with both rows `current`. It exits 3 on the unfixed head, which is the failing state before the fix. | orchestrator (gate stamp); Security re-reads the digest from the registry in its diff review |
| **AC2** Every `FROM` stays digest-only, and the tags still name the .NET version of the target framework | `.github/scripts/check-base-image-pinning.sh` and `.github/scripts/check-builder-dotnet-version.sh` exit 0 | orchestrator (gate stamp) |
| **AC3** The image builds from the refreshed base and the backend starts from it | *Image build check* before the review (below), then the CI job *Release build check*, steps "Build and verify image" and "Smoke test backend container" | orchestrator locally; CI is authoritative |

**Tests:** none. No production or test code changes, and the scripts above cover the edit, so no Tester launch and no coverage gate.

**Gate stamp:**

```bash
python3 .squad/tools/gate-stamp.py issue-515 \
  --check ".github/scripts/check-base-image-digests.sh" \
  --check ".github/scripts/check-base-image-pinning.sh" \
  --check ".github/scripts/check-builder-dotnet-version.sh"
```

**Image build check (AC3):** the `docker` CLI and `dockerd` are installed and the session is root, but no daemon answered. Start one and build as `.squad/orchestration.md` describes (*An artifact the Product Manager cannot build*). Stop only that daemon afterwards. I did not run the build. If the daemon does not start or the build cannot get through the proxy, log "not verified locally, Release build check". The restore-order reproduction is no substitute here, because it uses the local SDK and never the new base image.

## Documentation updates
None.
- `docs/CONTRIBUTING.md` (*Base image digests*), `docs/ARCHITECTURE.md`, `docs/areas/backend-host.md` and record 0041 describe the procedure and name no digest value, so they stay true.
- No changelog entry: only the builder image moves, with the same SDK and runtime versions, so users see no change. The previous refresh (#533) also changed only the Dockerfile.
- No decision record: this applies 0041 unchanged.

## Options considered
One option: the documented manual refresh. Record 0041 already settles automating it.

## Pull request
- Suggested title: `[Docker] Refresh the builder base image digest`, with `Closes #515`.
- Say in the description that the digest is newer than the one in the issue because the tag moved again.

RESULT: DONE
