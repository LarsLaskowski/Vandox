# Result: issue #545, tier `patch/security`

**Tier.** `patch/security`. The change edits only `.squad/stack.md`, but it changes a command the pipeline runs (*Image build check*). `.squad/routing.md` (*Tiers*) excludes that from `docs` and makes it `patch/security` within the line budget. The diff is 25 changed lines (21 added, 4 removed; limit 30). On a scratch worktree with the edits, `scope-check.py --tier patch` and `config-check.py` passed.

**Security areas touched:** none of the numbered areas of `.squad/project.md`. The change concerns a build command that handles a CA certificate, so step 8 is `squad-security` in mode `diff`.

**Steps skipped:** no Tester launch (no production code), no decision record, no area document, no changelog entry (nothing user-visible).

## Verified facts

I started a daemon here as root, ran everything below in scratch copies, then stopped the daemon, removed the tagged test images and removed the worktree.

| Fact | Evidence | Status |
| ---- | -------- | ------ |
| `stack.md` wrongly says Docker does not run in cloud sessions. | `dockerd --iptables=false --bridge=none` started as root, and the image built. | verified |
| The build does not fail with `UntrustedRoot` in every cloud session. | Here the backend image built **without** the CA (exit 0). The proxy passes `api.nuget.org` and `mcr.microsoft.com` through with their Microsoft certificates, and re-signs `github.com`. | verified; the issue's claim is conditional, and the new text says "can" |
| The failure is real when the proxy re-signs the package source. | `dotnet restore` in the pinned SDK image against a source on `github.com` failed with `NU1301 … UntrustedRoot`. | verified |
| The documented way fixes it. | Same probe with the documented `RUN --mount=type=secret … SSL_CERT_FILE=/run/secrets/ca` prefix: no TLS error, an HTTP 403 from the server instead. | verified |
| The documented block works as written. | Extracted from the edited file and run: all four projects restored, `image build exit code: 0`, daemon stopped, only `.squad/stack.md` modified in the worktree. | verified |
| The CA does not stay in the image. | `/run/secrets` does not exist in the probe image built with the secret. | verified |
| A missing secret stops the build. | `secret ca: not found`. | verified |
| `--network host` is needed with this daemon. | Without it: `network bridge not found`. | verified |
| The failure in the #543 run had this cause. | The #543 working record only says that a scratch Dockerfile added the session proxy CA. The quoted error is in the issue text alone. | unverified; the edits do not depend on it |

## Exact edits

There are four edits, all in `/home/user/Vandox/.squad/stack.md`, owned by the orchestrator. They are also a ready patch: `git apply /tmp/claude-0/s/429363332722/scratchpad/stack.patch`. `git apply --check` passes on the current tree. The working copy has CRLF line endings (`eol: crlf`), so confirm afterwards that the file is still CRLF throughout and that `git diff --stat` shows 21 insertions and 4 deletions.

**Edit 1**, *Image build check* row of the command table. Replace

`` `docker build -f deploy/backend/Dockerfile .` where Docker runs, otherwise ``

with

`` `docker build -f deploy/backend/Dockerfile .` where Docker runs (in a cloud session the block with the proxy CA under *Image build check* below), otherwise ``

**Edit 2**, *Not checkable in a cloud session*, Dockerfile row. Replace

``image contents | a Docker daemon (`hadolint` runs in the *Analyzer gate* on the Dockerfile) | the *Image build check* (restore-order reproduction below),``

with

``image contents | a running Docker daemon until one is started (`hadolint` runs in the *Analyzer gate* on the Dockerfile) | the *Image build check* below,``

**Edit 3**, section *Image build check*. Replace

```
missing from the image, because no `.razor` file existed at restore time). Where Docker runs, build the image.
Where it does not (the cloud sessions), reproduce the Dockerfile's order in a scratch directory; every change
```

with

```
missing from the image, because no `.razor` file existed at restore time). Where Docker runs, build the image
(cloud sessions: the second block below). Where it does not, reproduce the Dockerfile's order in a scratch directory; every change
```

**Edit 4**, end of the same section. Insert between "is open." and `## Coverage gate`, with one blank line on each side:

````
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
````

The printed exit code is the build's result. The block's own exit status is that of `kill`.

## Acceptance criteria and checks

Gate for all edits: *Format check* (*Gates of a patch*, documentation only). No `--check` is needed.

| Criterion | Check and owner |
| --------- | --------------- |
| **AC1** The *Image build check* section names the symptom (`NU1301`, `UntrustedRoot`), its cause (the proxy's CA is not trusted in the build stage) and that it can occur, not that it always does. | Security reads the diff. |
| **AC2** The documented block, copied from the edited file with carriage returns removed, builds the backend image in a cloud session, prints `image build exit code: 0`, and leaves `deploy/backend/Dockerfile` unchanged. | The orchestrator runs it once on the edited head and logs the printed line and `git status --short`. My run used the same text; this one confirms the committed file. |
| **AC3** The CA reaches only the restore step, as a build secret; no file of the repository holds it, and certificate verification stays on. | Security reads the block; evidence is in *Verified facts*. |
| **AC4** `stack.md` no longer says that Docker cannot run in cloud sessions; the restore-order reproduction remains as the fallback when the daemon does not start. | Security reads edits 1 to 4. |

## Options considered

- **Build secret on a derived Dockerfile (chosen).** Nothing to clean up, nothing in a layer, and no change to the Dockerfile or `.dockerignore`.
- **Scratch copy of the Dockerfile with `COPY <CA>` (the #543 way).** Rejected: `.dockerignore` is an allow-list, so the CA would also need a changed build context, and the CA lands in a build-stage layer.
- **CA support in the repository's Dockerfile.** Rejected: the issue rules it out, and it would put a session detail into the release build.

## For step 12: `squad-upstream` issue

The same gap is in the template-managed `.squad/orchestration.md`, which this pull request must not edit.

**Title:** `[Squad] The cloud-session docker build command lacks the session proxy CA`

**Body:**

> `.squad/orchestration.md` (*An artifact the Product Manager cannot build*) gives a `docker build` command for cloud sessions, and `.squad/routing.md` (*Criteria verified only in CI*) points to it. The command passes `HTTPS_PROXY` but not the session proxy's CA. When the proxy re-signs TLS for a host the build contacts, the build stage does not trust it. Measured with `dotnet restore` in the .NET SDK image against a re-signed host: `NU1301 … UntrustedRoot`. Which hosts are re-signed differs, so the same command can work in one session and fail in another.
>
> Proposal: add that the CA is passed as a build secret, `--secret id=ca,src=/root/.ccr/ca-bundle.crt`, to the step that needs the network, through a Dockerfile derived on standard input (`-f -`). For .NET that step becomes `RUN --mount=type=secret,id=ca,required=true SSL_CERT_FILE=/run/secrets/ca dotnet restore …`; other toolchains use their own CA variable. The repository's Dockerfile stays unchanged and no layer holds the CA. The stack's *Image build check* section can hold the exact command, with `orchestration.md` pointing to it.
>
> Lesson of #545.

RESULT: DONE
