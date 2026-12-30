# WAVE-2 AI — Windows `inpaint.spot` (MI-GAN) — FSE implementation evidence

Branch: `feat/windows-ai-inpaint-spot-migan`
Base commit cut from: `0a7a98cd` (PR #175 head, on `fix/model-store-legacy-adoption`)
Author: Full-stack Engineer — Team "Software Dev Team windows"
Date: 2026-12-30 (local UTC+03:30)

## 1. Mission and authorization basis

Implement the Windows `inpaint.spot` capability (MI-GAN) in an isolated branch/PR,
with **real-weight validation on Windows**, or document an exact blocker.

Authorization to build MI-GAN (recorded, not invented):
- The mission §5 owner statement explicitly authorized **full AI activation** (not
  only Upscale 4×), for a **frozen capability ID** whose catalogue row carries
  `admitted: true` and whose **licence / source / hash were verified**. This
  supersedes the earlier OD-5 inventory disclaimer that had limited Windows AI to
  Upscale only.
- `full-ai-model-and-license-audit.md` §1.2 records `migan 1.0.0 (onnx)` as
  **APPROVED, admitted:true** (see §3 below), and the researcher memo
  `w4-f1-and-ai-scope-research.md` B.2 lists `inpaint.spot` as the
  "closest candidate; **no licence blocker**, needs windows row + executor path +
  ledger evidence".
- No concrete recorded owner decision was found that contradicts building MI-GAN,
  so the Blocker path was not taken.

Hard limits observed:
- No cloud inference; user/product images never uploaded. (See §6 offline proof.)
- Synthetic / disposable fixtures only; production model store never modified.
- FLUX2 untouched (still licence-BLOCKED); no FLUX2 download / bundle / build.
- MI-GAN weights are **never** committed / bundled into repo, payload, or evidence.
- Redistribution limited to what the MIT notice permits; only the recorded pin is
  referenced, not the bytes.

## 2. Scope of this change

Added:
- `Windows/RetouchStudio.AI/InpaintExecutor.cs` — the production MI-GAN ONNX
  inference path (pre/post-processing, mask normalisation → NEAREST resize →
  binary mask + hole detection, mask-fraction gate, ORT CPU run, composite,
  atomic publish). All refusals land **before** any weight reaches the runtime.
- `Windows/RetouchStudio.AI/InpaintJobs.cs` — job registry / scratch handling for
  the inpaint capability.
- `Windows/RetouchStudio.AI/InpaintModel.cs` — launch-contract model provisioning
  + the recorded evidence string (mirrors `UpscaleModel`).
- `Windows/RetouchStudio.App/InpaintProvisioning.cs` — resolves the `migan-onnx`
  catalogue row through the ModelStore (twin of `UpscaleProvisioning`).
- Windows-x64 rows:
  - `Resources/model-catalog.json`: new `migan-onnx` entry (platform
    `windows-x64`, provider `windows-onnxruntime`, file `migan_pipeline_v2.onnx`,
    28,079,181 B, sha256 `6f1f3530…`, download-on-consent; the macOS `migan`
    torch row is left exactly as it was and still refuses windows-x64).
  - `Windows/RetouchStudio.AI/capability-evidence.windows.json`: appended an
    `inpaint.spot` ledger row whose evidence equals `InpaintModel.Evidence`
    (byte-for-byte; verified, §5).
- Test coverage:
  - `Windows/RetouchStudio.AI.Tests/Program.cs`: weight-free `[N]` refusal group
    (32 checks, all pre-load; 19 as first shipped, 13 added by the §8 review
    remediation) and opt-in real-inference `[J]` group (30 checks).
  - `Windows/RetouchStudio.AI.Tests/ModelStoreChecks.cs`: additive MI-GAN ONNX
    catalogue pins (45 lines, appended after the existing upscale pins in the
    catalogue-pinning method; **no existing assertion altered**).

Intentionally NOT in scope (documented boundary):
- Host UI submit path / standalone-inpaint activation in the editor. The host
  passes the inpaint pair through `AiRuntimeService`/`EditorViewModel` only when
  the upscale-gated worker launch already happens; the inpaint pair **never**
  gates the launch by itself. No product UI button was added.
- `upscale.4x` behavior unchanged.
- No cross-platform protocol/UI contract change was required; the existing
  worker protocol and capability vocabulary carried `inpaint.spot` already.

## 3. MI-GAN provenance (quoted from `full-ai-model-and-license-audit.md` §1.2)

- Source: `https://huggingface.co/andraniksargsyan/migan`, 1 file,
  **28,079,181 B**.
- **Entry sha** (HF tree/manifest oid):
  `f5ed4b874b3d0715cf54aed325d43fa97f7abc4ef5d393ea182933f7cdf97205`.
- **File-level weights oid** (the artifact the executor verifies):
  `6f1f3530…` — audit records "weights file oid `6f1f3530…` == catalog pin".
- Licences: code **MIT** (Picsart-AI-Research/MI-GAN LICENSE, repo @ `406830d0…`);
  weights **MIT** via a dedicated `LICENSE-WEIGHTS`; the ONNX is the authors' own
  pipeline export. Both `approved`, `statedBy: rights-holder`, `admitted: true`.
- Redistribution: permitted with the MIT notice.

Acquisition (Phase 2, this session): HTTPS GET of the single ONNX file into a
disposable directory **outside** the repo and outside the evidence tree
(`%TEMP%\rs-ai-inpaint-weights-1\migan_pipeline_v2.onnx`). Re-hashed on disk:
size **28,079,181 B**, SHA-256
**`6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b`** — exact
match to the audit's file-level catalog pin and to the pinned value in
`InpaintModel.AdoptedArtifactSha256` / the `migan-onnx` catalogue row. File mtime
2026-12-30 02:35 (local). No substitution was used.

### 3a. Licence-URL / hash-conflation finding (reported, not "fixed")

Two different identifiers exist for the same artifact and must not be conflated:
- `f5ed4b87…` is the **HF entry/tree sha** quoted in the audit as "entry sha".
- `6f1f3530…` is the **file-level SHA-256** of `migan_pipeline_v2.onnx`, which is
  what the Windows executor verifies before load and what this PR pins everywhere.
The macOS worker (`catalog.py`) advertises the migan **evidence URL** as
`https://huggingface.co/<author>/migan` (resolve/main), i.e. the weights are
served from a re-hosted HF repo, not the original Picsart GitHub source. The audit
already flags this as a **mirror/archival-fetch residual risk** (the MIT weight
grant is asserted by the rights-holder; the file is identified by oid equality, not
by a signed chain to Picsart). I did **not** re-derive that chain beyond the
recorded pin equality (`6f1f3530… == catalog pin`) — that is inherited, out of
scope, and unchanged by this PR. Anyone bundling for release should treat the
mirror-provenance note as an open risk item, consistent with the audit.

## 4. What actually ran (all on Windows x64, this machine)

| Suite | Command (see §5) | Result |
|---|---|---|
| AI runtime, clean default env | `./RetouchStudio.AI.Tests.exe` (apphost) | **632 OK / 0 FAIL / 4 SKIP → PASS** |
| Model-store checks (same run) | included above | **MODEL STORE CHECKS: PASS** |
| AI runtime, opt-in real inference `[J]` | `…` + `RETOUCH_AI_INPAINT_INFERENCE_*` | **662 OK / 0 FAIL / 2 SKIP → PASS** |
| Windows host regression | `./RetouchStudio.Tests.exe` (native staged §6c) | **1017 OK / 0 FAIL → WINDOWS HOST TESTS: PASS (1017 checks)** |
| Packaging / payload rules | `python -I Tools/test-windows-payload.py` | **Ran 260 tests … OK** |

Baseline reconciliation: the `0a7a98cd` AI baseline was 599 OK / 0 FAIL / 2 SKIP;
the `[N]`+`[J]` additions and MI-GAN catalogue pins bring the default run to 632
(+33) and the opt-in run to 662. Host 1017 and payload 260 are exact baseline
matches (unchanged behavior).

> **Counts above are this mission's original capture and are now superseded for
> the branch head.** After the independent code review, the remediation added 15
> weight-free checks (2 in `[C]`, 13 in `[N]`) and re-captured the inference run,
> so the branch state reports **647 OK / 0 FAIL / 4 SKIP** on the default AI suite
> and **677 OK / 0 FAIL / 2 SKIP** on the opt-in `[J]` suite. Those logs, the new
> evidence row and the `+15` reconciliation live in
> `../fse-pr177-remediation/` and are summarised in §8 below.

### 4a. Real-inference validation (opt-in `[J]`, from `phase4-inpaint-run.log`)

> This subsection records the **first** (Phase-4) capture and stays as published:
> its own numbers are `init=0.406s inference=1.125s total=1.556s`,
> `changed=6371`, result SHA `9200b15a…`. It is **no longer the run the ledger row
> cites** — the review found the row quoted `0.435 / 1.166 / 1.628`, which no
> retained log records, and the fixture this run used was not reproducible from the
> repo. The authoritative capture is now
> `../fse-pr177-remediation/ai-inpaint-run.log` (`init=0.218s inference=0.440s
> total=0.676s`, `changed=6308`, result SHA `c4c80a19…`) against the committed
> generator `../fse-pr177-remediation/scripts/make_fixture.py`; see §8.

- In-process `InpaintExecutor.Run` on a 512×512 synthetic RGB fixture with a
  circular mask (fraction ~0.0232, inside the gate):
  - output keeps 512×512; **every pixel outside the mask is byte-identical to the
    source**; the masked region actually changed.
  - timing (this run): `init=0.406s inference=1.125s total=1.556s threads=12`,
    `bbox=[212,156,301,245]`, `changed=6371` (timings are wall-clock and vary a
    few ms per run; the load-bearing reproducibility claim is the SHA below).
  - **run1 result SHA-256
    `9200b15a9f9eb37432816bc40966f158807975260e1e585b98fcd08b0930caa7`** —
    reproduced **across separate processes** (this capture matches the earlier
    Phase-4 run), i.e. deterministic CPU inference.
  - **repeat runs byte-identical**.
- Worker pipe launched with `--inpaint-model … --inpaint-model-sha256 …`:
  - `capability.list` flips `inpaint.spot` → `supported` with the recorded
    ModelId/Version; `upscale.4x` stays `blocked` (this env never enables upscale).
  - the ledger row equals `InpaintModel.Evidence` **and** equals the
    `capability-evidence.windows.json` `inpaint.spot` row.
  - the worker `job.submit` output is **byte-identical to the in-process run**.
- Integrity gate: a corrupted copy is refused by the digest gate (`-32019`) **before
  load** (no artifact written).
- Weight-free `[N]` refusals (no real weights needed) all green: malformed /
  missing digest, missing file, existing output, checksum mismatch, unreadable
  image, empty mask, too-large mask, deterministic cancel (`-32014`), wrong
  capability, no scratch root, path-escape, non-int dilate, and
  `Capabilities.Find("inpaint.spot").State` transitions (Blocked → Supported →
  reset).

## 5. Reproduction commands

AI suites (run from the AI.Tests output dir, via the **apphost exe** — `dotnet
<dll>` breaks the model-store child-process lease checks because ProcessPath
becomes dotnet.exe):

```
cd <worktree>/Windows/RetouchStudio.AI.Tests/bin/Release/net10.0
unset all RETOUCH_AI_*          # clean default run
export RETOUCH_TESTS_ROOT="<worktree>"                 # repo ROOT, not Tests
export RETOUCH_AI_WORKER="<worktree>/build/windows/ai/RetouchStudio.AI.Worker.exe"
./RetouchStudio.AI.Tests.exe    # -> 632/0/4 PASS at this commit (647 after §8)

# opt-in real inference adds:
export RETOUCH_AI_INPAINT_INFERENCE_MODEL="<temp>/rs-ai-inpaint-weights-1/migan_pipeline_v2.onnx"
export RETOUCH_AI_INPAINT_INFERENCE_MODEL_SHA256="6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b"
export RETOUCH_AI_INPAINT_INFERENCE_INPUT="<temp>/rs-ai-inpaint-fixture-1/image.png"
export RETOUCH_AI_INPAINT_INFERENCE_MASK="<temp>/rs-ai-inpaint-fixture-1/mask.png"
./RetouchStudio.AI.Tests.exe    # -> 662/0/2 PASS at this commit (677 after §8)
```

`RETOUCH_AI_WORKER` is the framework-dependent publish that
`Tools/build-windows.ps1` writes to `build/windows/ai` (step "publishing the AI
worker for the runtime tests"); pointing it at the project's own
`bin/Release/net10.0/win-x64` output also works as long as the ONNX Runtime
native DLLs sit beside it. The exact commands used for the remediation captures
are committed as `../fse-pr177-remediation/scripts/run-default.sh`, `run-J.sh` and
`run-host.sh`.

Host regression (needs the Swift-built native core; see §6c):

```
cd <worktree>
dotnet build Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Release
cd Windows/RetouchStudio.Tests/bin/Release/net10.0-windows10.0.19041.0
# stage studioscore_core.dll + the 21 Swift runtime DLLs here (the loader probes
# the application base directory; editing PATH from a POSIX shell does not reach
# the Windows loader), then:
RETOUCH_TESTS_ROOT="<worktree>" RETOUCH_AI_WORKER="<worker exe>" ./RetouchStudio.Tests.exe   # 1017 PASS
# delete every staged dll again afterwards (§6c)
```

Packaging / payload rules:

```
cd <worktree>
python -I Tools/test-windows-payload.py    # 260 tests OK
```

Evidence-string equality (const == JSON ledger row), committed as
`../fse-pr177-remediation/scripts/verify_evidence.py`:

```
python -I <worktree>/evidence-windows/master-mission-logs/fse-pr177-remediation/scripts/verify_evidence.py "<worktree>"
# -> "InpaintModel.Evidence equals the ledger inpaint.spot row" OK, VERDICT: PASS
#    (it also re-checks every number the row cites against the retained log)
```

The synthetic fixture is produced by a dependency-free pure-zlib PNG writer. For
the original Phase-4 capture it lived only in a disposable `%TEMP%` dir; the
remediation commit keeps it as
`../fse-pr177-remediation/scripts/make_fixture.py` so the run the ledger row cites
can be reproduced byte-for-byte. It still writes no weight and no real image.

## 6. Findings and honest notes

a. **`[M23] DiskUsage` absolute-byte pin is pre-existing flaky (NOT this PR).**
   On one default run `[M23] documented: DiskUsage beside flat residue counts
   versioned trees only` reported `1024` against its pinned `1025`, and the suite
   printed FAIL(1). Three immediately-following runs (and the captured
   `phase3-default-run.log`) are green at 1025. Root cause, verified in code:
   `ModelStore.DiskUsage()` sums `InstalledBytes = DirectorySize(version dir)`,
   which includes `manifest.json`, whose `installedAt` is
   `DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0` serialized by
   System.Text.Json with a variable-length shortest round-trip repr → ±1 byte by
   wall-clock millisecond. This lives entirely in F7's `ModelStore.cs`; **none of
   this PR's edits touch it**, and the failing check was passing at the `0a7a98cd`
   baseline. Left as-is (out of scope; not silently "fixed" by editing the pin).
   The authoritative captured log is a clean PASS run.

b. **Offline on the inference and job path — proven, and deliberately scoped to
   that path.** A content search of every file that reads a request, runs a job or
   writes an outcome (`InpaintExecutor.cs`, `InpaintJobs.cs`, `UpscaleExecutor.cs`,
   `UpscaleJobs.cs`, `WorkerServer.cs`, `Protocol.cs`, `PngCodec.cs`,
   `Providers.cs`) finds no `HttpClient`, `System.Net` or socket usage: inference
   reads the local ONNX file through ORT CPU and the only inter-process channel is
   the local named pipe, so no image byte ever leaves the machine. The claim is
   **not** made about the whole `Windows/RetouchStudio.AI` library, because that
   would be false: `Models/ModelStore.cs` (using-lines 2-3, `_http` at 283 and
   `CreateHttpClient` at 311-327) legitimately owns the consented, digest-gated
   HTTPS **download of model weights**. Provisioning fetches a model artifact; it
   never carries user or product image data, and it happens before a job exists.

c. **Host native staging (temporary, removed after).** This PR changes no native
   core source (`git diff 28f856fb HEAD -- Sources/StudioCore Sources/StudioCoreABI
   Windows/native` is empty). To execute the **managed** host regression I staged
   the source-identical Swift-built native payload from the sibling F7 worktree
   (`wt-f7-stability/build/windows/native`, HEAD `28f856fb`) into the host test
   output directory, ran the suite (1017 PASS), then **removed all 22 staged DLLs**
   (verified none remain). The native core is not part of this change.

d. **macOS artifacts not reproduced here.** `patch.png` / `alpha.png` macOS-style
   outputs and the macOS torch runtime are out of reach of the Windows ONNX path;
   the LANCZOS resize present on some reference paths is replaced by a typed
   refusal / NEAREST handling on Windows, which is what the contract's Windows
   executor does today.

## 7. Evidence file inventory (this directory)

- `phase3-default-run.log` — clean default AI run, 632 OK / 0 FAIL / 4 SKIP, both
  suites PASS.
- `phase4-inpaint-run.log` — opt-in real inference, 662 OK / 0 FAIL / 2 SKIP,
  result SHA `9200b15a…0930caa7`, worker≡in-process, ledger-equality, corrupted-
  copy refused.
- `phase4-host-run.log` — Windows host regression, 1017 OK / 0 FAIL, PASS.
- `phase4-payload-run.log` — packaging/payload rules, 260 tests OK.
- `README.md` — this document.

Weights, fixture, and helper scripts live only in disposable `%TEMP%` dirs and are
deleted after this mission; no weight bytes are in the repo, payload, or evidence.

## 8. Review remediation (PR #177, independent code review conditions)

An independent code review of `fafdb9af` returned APPROVE WITH CONDITIONS (F-1 and
F-2 blocking; F-4 and F-5 strongly recommended; F-3, F-6, F-7, F-8 follow-ups) and an
independent test verification reproduced the suites. The corrective commit closes
them; its full closure map is `evidence-windows/pr177-review-remediation-report.md`
and its logs live in `../fse-pr177-remediation/` (run commands in
`../fse-pr177-remediation/scripts/`, per-run counts in
`../fse-pr177-remediation/runs-summary.txt`).

**C1 (F-1) — bounded morphology radii.** `InpaintExecutor.MaxDilate = 16` and
`MaxFeather = 32` (`Windows/RetouchStudio.AI/InpaintExecutor.cs:135-136`), derived in
the comment at 103-134 from the worst case they allow against the 40 M-pixel frame
envelope (ellipse dilation ≈ (2d+1)² taps per support pixel → 33² × 4×10⁷ = 4.4×10¹⁰
reads; separable Gaussian → 2 × 257 × 4×10⁷ = 2.1×10¹⁰ reads; the same bound keeps
`(h+2d)(w+2d)` under `int.MaxValue`). Out-of-range values are **refused, never
clamped**: `-32602` with `reason: parameter-out-of-range` both where the request is
read (`InpaintJobs.cs:90-102`, before the job is registered) and at the top of
`Run` (`InpaintExecutor.cs:172-183`, before any allocation or morphology). All
extent/kernel arithmetic is `long` and every morphology allocation goes through
`Morph.Allocation(long, string)` (`InpaintExecutor.cs:615-622`), so `(2r+1)²` cannot
wrap even for a direct caller. The mask gets the same envelope before expansion
(F-3, `InpaintExecutor.cs:249-257`). Windows-only by design: the macOS worker has no
pixel gate and no radius cap, which is now stated in the class remarks (F-8,
`InpaintExecutor.cs:86-94`).

**C2 (F-2) — the evidence row cites a retained log.** `InpaintModel.Evidence` and
the `inpaint.spot` row of `capability-evidence.windows.json` were rewritten to quote
`../fse-pr177-remediation/ai-inpaint-run.log` — a fresh opt-in `[J]` capture on this
branch against a re-downloaded, size- and SHA-256-verified MI-GAN artifact — so every
number in the row (`init 0.218s`, `inference 0.440s`, `total 0.676s`, 12 threads,
`bbox [212,156,301,245]`, `6308` changed pixels, mask fraction `0.0232`, result
SHA-256 `c4c80a19…`, artifact `28079181 B` / `6f1f3530…`) appears verbatim in the log,
including the `[J] artifact` and `[J] fixture` identity lines the harness now prints.
The fixture is reproducible from the committed generator
`../fse-pr177-remediation/scripts/make_fixture.py`, and
`../fse-pr177-remediation/scripts/verify_evidence.py` fails if the const and the
ledger row ever drift apart or if a cited value stops existing in the retained log.
The Phase-4 numbers stay in §4a as published history with a supersession note.

**C3 (F-5) — pipe-level gate proof.** `[C]` now submits `inpaint.spot` to a real
worker that has no MI-GAN artifact, with deliberately out-of-range radii
(`Windows/RetouchStudio.AI.Tests/Program.cs:182-201`), and asserts `-32020` plus a
recorded state. Because the parameters are invalid *and* the capability is blocked,
the check fails if the dispatch order in `WorkerServer.cs:176-188` were ever reversed
— the reply would then be the `-32602` refusal instead.

**C4 (F-4) — test hygiene.** The `[N]` group mutates process-global `InpaintModel`
state and now restores it (`jobs.CancelAll()` + `InpaintModel.Configure(null, null)`)
inside `finally` (`Program.cs:1201-1205`), so an exception in the group cannot leak
supported-model state into the later groups.

**Follow-ups.** F-6: the `[I]` ledger read selects the entry by `capabilityId`
(`Program.cs:774-782`) instead of taking the first array element, which would have
compared upscale evidence against whichever row happened to lead. F-7: §6b above is
the narrowed offline claim, and the intra-op-thread comment in
`InpaintExecutor.cs:137-144` no longer claims the Windows run reproduces the macOS
thread pin — it records the measured per-machine value (12 on 24 logical CPUs) and
cites `worker/retouch_ai_worker/engine.py:953` for the macOS `intra_op_num_threads = 4`.

**Counts after the remediation** (final tree, all captured in
`../fse-pr177-remediation/`): default AI suite **647 OK / 0 FAIL / 4 SKIP → PASS**
(was 632; +13 `[N]`, +2 `[C]`), opt-in `[J]` **677 OK / 0 FAIL / 2 SKIP → PASS**
(was 662, same +15), Windows host **1017 OK / 0 FAIL → PASS**, payload rules
**Ran 260 tests … OK**. `[M23]`'s two absolute-byte DiskUsage pins flake
independently of this change — five of eight default runs were green and three red on
the same binary; mechanism, probe and retained samples are in
`../fse-pr177-remediation/m23-diskusage-flake.md`, and the pins were left untouched.

**Weights.** The artifact used for the `[J]` captures was downloaded again from the
catalog `sourceUrl` into `%TEMP%\rs-pr177-remediation-weights`, verified at
**28,079,181 B / `6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b`**
before use (the pre-use hash is echoed in the log header), and the directory was
deleted afterwards; no `.onnx` byte is in the repo, the payload, or this evidence
tree.
