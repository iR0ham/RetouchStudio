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
    (~18 checks, all pre-load) and opt-in real-inference `[J]` group.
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

### 4a. Real-inference validation (opt-in `[J]`, from `phase4-inpaint-run.log`)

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
export RETOUCH_AI_WORKER="<worktree>/Windows/RetouchStudio.AI.Worker/bin/Release/net10.0/win-x64/RetouchStudio.AI.Worker.exe"
./RetouchStudio.AI.Tests.exe    # -> 632/0/4 PASS

# opt-in real inference adds:
export RETOUCH_AI_INPAINT_INFERENCE_MODEL="<temp>/rs-ai-inpaint-weights-1/migan_pipeline_v2.onnx"
export RETOUCH_AI_INPAINT_INFERENCE_MODEL_SHA256="6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b"
export RETOUCH_AI_INPAINT_INFERENCE_INPUT="<temp>/rs-ai-inpaint-fixture-1/image.png"
export RETOUCH_AI_INPAINT_INFERENCE_MASK="<temp>/rs-ai-inpaint-fixture-1/mask.png"
./RetouchStudio.AI.Tests.exe    # -> 662/0/2 PASS
```

Host regression (needs the Swift-built native core; see §6c):

```
cd <worktree>/Windows/RetouchStudio.Tests/bin/Release/net10.0-windows10.0.19041.0
# stage studioscore_core.dll + Swift runtime DLLs here, then:
RETOUCH_TESTS_ROOT="<worktree>" RETOUCH_AI_WORKER="<worker exe>" ./RetouchStudio.Tests.exe   # 1017 PASS
```

Packaging / payload rules:

```
cd <worktree>
python -I Tools/test-windows-payload.py    # 260 tests OK
```

Evidence-string equality (const == JSON ledger row):

```
python -I <scripts>/verify_evidence.py \
  <worktree>/Windows/RetouchStudio.AI/InpaintModel.cs \
  <worktree>/Windows/RetouchStudio.AI/capability-evidence.windows.json
# -> segments 12, C# len 824, JSON len 824, EQUAL: True
```

The synthetic fixture was produced by a dependency-free pure-zlib PNG writer
(`make_fixture.py`, kept in the disposable scripts dir, never in the repo).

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

b. **Offline during inference — proven.** A content search of the entire
   `Windows/RetouchStudio.AI` library shows no network client usage in the AI
   runtime path; inference runs entirely against the local ONNX file via ORT CPU.
   No image bytes leave the machine.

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
