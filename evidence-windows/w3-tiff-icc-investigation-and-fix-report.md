# W3 — Windows TIFF exports embed the sRGB ICC profile: investigation and fix

Mission: PM seq 432 (Priority 2) — why Windows TIFF exports carry no ICC profile while
macOS exports do, and the justified Windows-side correction, end to end with evidence.
Role: Full-stack Engineer, Team "Software Dev Team windows".
Date: 2026-12-26. Host: Windows 10.0.26300, this machine only. **No macOS runtime was
executed here**; the macOS column is code-derived, as the mission directs.

## 0. Verdict summary

| Task | Verdict |
|---|---|
| 1. Inspect both export pipelines | DONE — exact preservation/loss points identified with file+line evidence |
| 2. Identify where ICC is preserved/transformed/discarded | DONE — Windows: never written (two gap sites); macOS: written implicitly by ImageIO from the image's sRGB color space |
| 3. Source profile vs internal representation vs final TIFF metadata | DONE — internally always sRGB; the old comment was truthful about pixels, wrong to leave the file untagged |
| 4. TIFF-specific or broader | DONE — TIFF-specific; HEIC is refused outright on Windows, JPEG/PNG were already correct |
| 5. Reproducible fixtures | DONE — probe driver + committed corpus (F01/F10/F11); all sha256 recorded |
| 6. Windows-side correction | DONE — append-only ICC splice, 3 files, +195/−17 |
| 7. Gated tests | DONE — 4 new checks (988 total, was 984), full host suite PASS rc=0; AI files untouched |
| 8. Independent verification | DONE — tifffile + Pillow + littlecms (imagecodecs LZW): tag present, pixels byte-identical to pre-fix, profile byte-identical to the JPEG/PNG profile, littlecms identity round-trip delta 0 |
| 9. Windows-vs-macOS comparison | DONE — table below; macOS runtime not executed on this host (stated, not claimed) |

## 1. Workspace

- Worktree: `C:/Users/roham/Documents/Projects/Retouch studio/dev-windows/wt-tiff-icc`
  (junction `C:\wt\tiff-icc`), branch **`feat/windows-export-metadata-icc`**, cut from
  develop tip **`d828eef730c4f5c1b5b2ef6f5c1a8b41da52df67`**.
- Base selection rationale: local `develop` (`421454af`) is an ancestor of `d828eef7`
  (empty `git log d828eef7..421454af`); the live-clone HEAD `ebd51e50` carries an older
  codec/tests state. The investigated files were read at `d828eef7`, so the worktree was
  cut there.
- No push, no PR, no merge, no tag; no existing worktree was written to (wt-ui1 is read
  from, see §7 native-payload provenance).

## 2. Windows pipeline — where the profile dies (Tasks 1–4)

Files read in full at the base commit; all line numbers are pre-change.

- `Windows/RetouchStudio.Imaging/WindowsImageCodec.cs`
  - `ColourModeFor` (~L188): `MetadataCarry.TryReadIcc(path, declared) &&
    declared.SequenceEqual(SrgbProfile.Bytes) ? DoNotColorManage : ColorManageToSRgb`.
    Every container not recognised as carrying *our* profile decodes through
    `ColorManageToSRgb` — WIC's default for untagged TIFF is "assume sRGB, convert to
    the working space", so **decoded pixels are sRGB by construction on this host**,
    in both the 8-bit (`DecodeAsync`) and 16-bit (`Decode16Async`) paths.
  - `EncodeAsync` (~L286–357) writes via `BitmapEncoder.CreateAsync(TiffEncoderId)`,
    sets BGRA8 + DpiOr96 + the measured WinRT property allowlist (keep mode), flushes,
    then calls `CarryBlocks(full, lower, metadata, strip, w, h)`.
  - **Gap site 1 — `CarryBlocks` L368–389**: `if (format is not ("png" or "jpeg" or
    "jpg")) return;` — a TIFF returns before any of `WritePng`/`WriteJpeg` runs, so it
    gets neither the EXIF/XMP/IPTC splice *nor* the `SrgbProfile.Bytes` that rides along
    with them. WIC's TIFF encoder itself never emits tag 34675. Net effect: the file is
    created, flushed, published — untagged.
  - `Encode16Async` (~L391–446) shares the same `CarryBlocks` tail, so 16-bit TIFF died
    at the same line.
- **Gap site 2 — `MetadataCarry.TryReadIcc` L631–662**: dispatch is
  `IsJpeg ? ReadJpegIcc : IsPng ? ReadPngIcc : null` — no TIFF branch, so even a TIFF
  that *did* carry 34675 was not recognised on re-import (`ColourModeFor` fell back to
  `ColorManageToSRgb`, which is still correct, just not self-recognising).
- Keep-mode TIFF metadata was never lost: the probe's baseline dump shows the kept
  camera key landing as inline IFD0 tag `0x0110` (Model) via the WinRT writer. Only the
  ICC tag was missing. This is why the fix is TIFF-specific and small.
- Scope question "TIFF-specific or broader": the app's only other supported output is
  JPEG/PNG (both embed the profile — verified `APP2 == iCCP`, sha prefix
  `977d75f4727191f7`) and HEIC, which `WindowsImageCodec` refuses with
  `NotSupportedException` rather than writing. Batch/upscale intermediates
  (`ExportRunner.RunUpscaledAsync` encodes temp PNGs) ride the fixed path too. So:
  **TIFF was the single container with the gap; there is no broader metadata-loss
  class** on the supported formats.

## 3. macOS pipeline — why macOS TIFFs have the profile (Task 1, read-only)

- `Sources/StudioCore/RenderPolicy.swift` L149 plans every 1.0 export with
  `colorSpace: .sRGB` (`RenderContract.swift` L108–115: *the* 1.0 output profile;
  `.source` is never chosen by the 1.0 plan).
- `Sources/RetouchStudio/Core/ImageProcessor.swift`: the render context's working space
  is extended-linear sRGB; `renderCGImage` (~L1124) creates the output CGImage with
  `colorSpace: colorSpace ?? defaultColorSpace`, and L107
  `defaultColorSpace = CGColorSpace(name: CGColorSpace.sRGB)`.
- `ImageProcessor.write` (~L1152–1215) hands that CGImage to `CGImageDestination`
  (UTType per format) and finalizes. **There is no explicit `kCGImagePropertyICC`
  anywhere in `Sources/`** — ImageIO embeds the profile of the CGImage's color space
  automatically. The same function *removes* source-describing properties
  (`...ColorModel`, `ProfileName`, dimensions; "These describe the source pixels, not
  the exported ones", ~L1190–1195) and forces orientation 1 — the same "describe the
  output, not the source" policy this fix implements on Windows.
- Conclusion: macOS TIFFs carry sRGB because the *image* is born in an sRGB color space
  and the container quotes it. Windows TIFFs lost it purely because the post-encode
  splice skipped the container. The pixel spaces agree on both platforms; only the
  declaration was missing.

## 4. Colour-correctness decision (mission's central constraint)

"Do not simply copy ICC metadata blindly. Ensure the embedded profile actually describes
the exported pixel values." — Resolved by embedding **the self-generated sRGB profile
that the JPEG and PNG exports already carry**, not any source profile:

1. `ColourModeFor` (§2) routes every non-sRGB-tagged source through
   `ColorManageToSRgb`; the suite check `a Display P3 photo is colour-managed to sRGB
   on decode` passed in this very run (post-fix log line 74), proving conversion really
   happens on this host.
2. The rendered document pixels handed to `EncodeAsync` are therefore sRGB.
3. The profile that states "these pixels are sRGB" is `SrgbProfile.Bytes` — already the
   JPEG APP2 / PNG iCCP payload. Embedding it in TIFF is the *same truth already
   asserted for the other containers*, not new metadata.
4. Blind copying would have embedded the source's profile; F11's source profile is sha
   `0ff6958f98684c61` (Display P3, 536 B) while the exported TIFF carries
   `977d75f4727191f7` (6,664 B sRGB) — **the tag is demonstrably not a copy** (§7, §8).
5. littlecms (external engine) treats the embedded profile and its built-in sRGB
   reference as identical for these pixels: max channel delta 0 both directions (§8).
6. The profile rides in *both* strip and keep modes — the profile is not privacy
   metadata, matching the existing JPEG/PNG policy (`stripping the source identity
   keeps the colour profile` was already gated; the TIFF equivalents are new checks).

## 5. Implementation (Tasks 5–7)

`Windows/RetouchStudio.Imaging/MetadataCarry.cs` (+167 lines of substance):

- `TagIccProfile = 34675`, `IsTiff` (classic version-42 TIFF only; BigTIFF 43 is
  deliberately never rewritten), `private readonly record struct TiffEntry`.
- `TryReadTiffDirectory(bytes, out little, out entries, out nextIfd)`: same validation
  style as `NormalizeExif` — magic 42, `ifd ≥ 8`, `count ≤ 4096`, directory + nextIFD
  pointer must fit the buffer; false otherwise ("skipped, never guessed").
- **`WriteTiffIcc(path, icc)`** — append-only splice:
  1. read the finished file; parse IFD0 via the walker (bail untouched on any doubt);
  2. copy every entry verbatim **except** a pre-existing 34675 (replace, never double);
  3. append the profile at the next even byte after the old EOF, then a rebuilt IFD
     (entries sorted ascending by tag) with tag `{34675, type 7 UNDEFINED,
     count=len, value=iccAt}` and the original nextIFD pointer;
  4. rewrite **only header bytes 4–7** (the directory pointer);
  5. guard the rebuilt size against the in-memory/uint range; write via the existing
     temp-sibling `Replace()`.
  Nothing moves, so every absolute offset WIC wrote (strips at 8, BitsPerSample,
  resolution rationals, keep-mode Model string) stays valid — the pixel data is
  byte-identical by construction, and provably so (§7–8).
- `TryReadIcc` gained the TIFF branch (`IsTiff ? ReadTiffIcc`) closing gap site 2; the
  head-window limitation for very large TIFFs is commented honestly (such files simply
  decode under the same policy as an untagged TIFF — no regression).

`Windows/RetouchStudio.Imaging/WindowsImageCodec.cs` (+13/−…): `CarryBlocks` now starts
with

```csharp
if (format is "tiff" or "tif")
{
    MetadataCarry.WriteTiffIcc(path, SrgbProfile.Bytes);
    return;
}
```

so both `EncodeAsync` and `Encode16Async` (and every caller funneling through them:
single, batch, upscaled intermediates) are covered by one wire-in; class doc updated to
state every export declares sRGB.

`Windows/RetouchStudio.Tests/Program.cs` (+32/−…): see §6. It also removes the stranded
stale `<summary>` above `Corpus` (claimed "PNG carries no EXIF on this host", contradicted
by the Carry section for months) and replaces the Colour-section line that printed
`colour TIFF (documented gap)` with the gated checks.

No other file changed (`git diff --stat`: 3 files, +195/−17). AI projects untouched.
Full patch: `evidence-windows/master-mission-logs/fse-w3-tiff-icc/change.patch`
(sha256 `6ec807a34b59b2d36ce6610bb284057da8bd90f90e44350e8c7c1b3e70986d01`).

## 6. Tests and suite runs (Task 6/step 6)

New gated checks (replacing the print-only gap line):

- `an exported TIFF declares the same profile bytes` — TIFF 34675 payload
  `SequenceEqual` to the JPEG APP2 payload of the same export (the test's own
  `TiffColourProfile` reader, which already existed for the print path, now gates it).
- `the TIFF profile carries the generated description` — `IccDescription ==
  SrgbProfile.Description`.
- `a kept-metadata TIFF still declares the colour profile` — strip-off export carries
  the same bytes (profile is not privacy metadata).
- `the tagged TIFF decodes to the same pixels as the PNG export` — pixel-stability
  guard through the app's own decoder.

Existing guards now exercising the splice (all were passing before; unchanged):
`keeping metadata works for TIFF` (line 225 — keep-mode WIC property survives the
rebuilt IFD), `a TIFF export stores 16 bits per sample` + sample equality (line 85),
the preview depth probe, and all JPEG/PNG carry checks. No test was weakened or edited
to pass; the only removed test text was the factually wrong orphan comment.

Runs on this host (exact commands → `host-suite-post-fix.log`):

| Command | Result |
|---|---|
| `dotnet build -c Release --nologo` (scratch probe → `C:\wt\tiff-icc\Windows\RetouchStudio.Imaging`) | rc=0, 0 errors |
| `dotnet build Windows/RetouchStudio.Tests/RetouchStudio.Tests.csproj -c Release` | rc=0, 0 warnings, 0 errors |
| `dotnet run --project Windows/RetouchStudio.Tests -c Release --no-build` (PATH prepended with the native dir, per `Tools/build-windows.ps1` step 5) | **`WINDOWS HOST TESTS: PASS (988 checks)`**, rc=0 |
| `tiffprobe.exe out post-fix` (encode+dump driver) | rc=0 — see §7 |

988 = 984 at base + 4 new checks; the suite prints the live count (no hardcoded total
gate exists in `Program.cs`). `RetouchStudio.AI.Tests` files were not modified and were
not run here (they need the published worker per `build-windows.ps1` §AI; nothing in this
diff touches the AI stack — proven by `git diff --stat`).

## 7. Empirical layout proof (scratch probe, pre vs post)

Driver: `verify_tiff_icc.py` + `Probe.cs` (kept in the log dir). Baseline copies of the
three TIFF shapes are stored (`probe8/probe8keep/probe16.tiff`, pre-fix) beside the
post-fix ones (`post-fix/…`).

Pre-fix layout (measured): little-endian `II`, magic 42, single page (nextIFD=0),
**no tag 34675**, keep-mode camera key inline at tag `0x0110`, Compression=5 (LZW),
BitsPerSample/resolution arrays out-of-line after the IFD, strips at offset 8.

Post-fix (probe dump): all three shapes now end `0x8773(34675) type=7 n=6664
val/off=<EOF-adjacent>`; `has34675(ICC)=True`.

| Measurement | tiff8 | tiff8keep | tiff16 |
|---|---|---|---|
| byte-diff vs pre-fix baseline | `changedBytes=2 at=[4,5] pastHeaderByte8=0` | same | same |
| app-decoder pixels (post vs pre) | `24377f3404989313` == `24377f3404989313` | n/a | `5e209fa6a89edfdb` == same |
| appended IFD accepted by WIC | decode ok | `CameraModel=RS-Probe` reads back | decode ok |
| JPEG byte sha | `d2a245d67a1c835c…` unchanged | — | — |
| PNG byte sha | `26ea8cab42979aa0…` unchanged | — | — |
| profile round-trip | `977d75f4727191f7`, `equalsGenerated=True` | — | `equalsGenerated=True` |

Only header bytes 4–5 differ (the directory pointer 134→7020 etc. needed two bytes for
these small files); zero changed bytes at offset ≥ 8 — the append-only claim is measured,
not asserted. JPEG/PNG outputs are byte-identical to their baseline hashes, so the
regression surface was untouched.

## 8. Independent verification (Task 8)

Tools: **tifffile 2026.12.12, Pillow 13.0.0, numpy 2.5.5, imagecodecs (LZW),
system littlecms via PIL.ImageCms** — none of the app's code. (No exiftool or
ImageMagick on this host; `convert.exe` present is the Windows disk tool. The venv and
the verifier script are preserved: `verify_tiff_icc.py`, full output
`independent-tifffile-pillow-littlecms.log`.)

Raw excerpt (trimmed):

```
== probe8.tiff (tifffile) ==
  tag 34675: present, count=6664, sha=977d75f4727191f7, class=mntr, space=RGB , pcs=XYZ ,
             profile_size_field=6664 actual=6664
  tifffile pixels: shape=(12, 16, 4) dtype=uint8 sha=ab38b0aa8d7ab8c2
  baseline pixels: shape=(12, 16, 4) sha=ab38b0aa8d7ab8c2 identical_to_postfix=True
  PIL icc_profile: sha=977d75f4727191f7 matches_tifffile=True
== probe16.tiff (tifffile) ==
  tag 34675: present, count=6664, sha=977d75f4727191f7 ...
  tifffile pixels: dtype=uint16 sha=5e209fa6a89edfdb  identical_to_postfix=True
== container parity ==
  jpeg: icc sha=977d75f4727191f7 len=6664    png: icc sha=977d75f4727191f7 len=6664
  TIFF profile byte-identical to JPEG/PNG profile: True
== littlecms identity round-trip ==
  profile name: 'sRGB (Retouch Studio)'
  embedded->lcms sRGB max channel delta = 0  mean = 0.0000
  sRGB->embedded round-trip max delta = 0  mean = 0.0000
```

Reading: two independent TIFF parsers find tag 34675 in the spliced files; the raw
sample decode (imagecodecs LZW, not WIC) is byte-identical to the pre-fix baseline in
all three shapes (8-bit RGBA samples sha `ab38b0aa8d7ab8c2`, 16-bit
`5e209fa6a89edfdb` — the latter also equal to the app decoder's hash, a cross-engine
pixel agreement); the profile bytes equal the JPEG/PNG profile exactly; and littlecms —
the colour engine many readers use — converts these exact pixels between the embedded
profile and its own sRGB reference with **zero** channel delta both ways. That is the
profile-pixel consistency the mission demanded, judged by third-party software.

Native payload provenance for the suite run: `studioscore_core.dll` (559,104 B) was
built **on this host** with Swift 6.4.2 in worktree `wt-ui1` @ `ffe66e22`;
`git diff ffe66e22..d828eef7 -- Sources/ Windows/native/` is **empty**, so the ABI the
suite exercised is byte-compatible with this branch's inputs (nothing was written into
wt-ui1; it was only prepended to PATH).

## 9. Windows vs macOS comparison (Task 9)

| Aspect | macOS (code-derived) | Windows before | Windows after |
|---|---|---|---|
| Working/output space | extended-linear sRGB context; plan `colorSpace: .sRGB` (RenderPolicy L149) | WIC decode `ColorManageToSRgb`; render in sRGB | unchanged |
| Who writes the TIFF ICC | ImageIO, implicitly, from the CGImage's sRGB `CGColorSpace` (no explicit `kCGImagePropertyICC` in Sources) | nobody — `CarryBlocks` early-return; WIC emits no 34675 | `MetadataCarry.WriteTiffIcc` appends the deterministic project profile |
| Profile content | Apple's system sRGB profile bytes | — | `SrgbProfile.Bytes` 6,664 B, identical to the JPEG/PNG payload |
| Source-profile copying | actively removed (`ProfileName` etc. stripped as "describes the source pixels") | n/a | never copied (F11 P3 ≠ emitted sRGB, littlecms delta 0) |
| Keep-mode privacy | allowlist + XMP passthrough | WinRT property allowlist (CameraModel/Iso) | same, plus ICC (profile is not privacy metadata) |
| 16-bit TIFF | RGBA16 CGImage, same implicit embed | untagged | tagged, pixels byte-identical |
| Round-trip recognition | n/a (ImageIO reads ICCs) | `TryReadIcc` had no TIFF branch | TIFF branch added; self-exports hit `DoNotColorManage` within the head window |

The platforms now share the policy *and* the outcome: the exported file declares the
space its pixels were written in. The profile bytes intentionally differ (Apple's system
sRGB vs the repo's deterministic generated one) — same colour space, different
encodings; the repo already made that choice for its JPEG/PNG exports on both platforms.

**macOS runtime was NOT executed on this host**; no macOS PASS is claimed here. The
macOS column cites Sources at the same base commit, corroborated by existing
cross-platform evidence referenced in the prior research report (Q3, TIFF gap).

## 10. Fixtures and artifact hashes (sha256)

Product/test files post-edit:

```
f31fe1ab893f902067fd454d58338ce88650044af082eb51a89f317f1dc68c67  Windows/RetouchStudio.Imaging/MetadataCarry.cs
a6b45b632dab8018991c8486c6190f2e1aa5c86d20c572180c7cdc05c7fd72a5  Windows/RetouchStudio.Imaging/WindowsImageCodec.cs
3b4175cd6c7fb78b053b08e4141f595d6ce5ea4df41cf25db4cf1cb9f27e4e76  Windows/RetouchStudio.Tests/Program.cs
```

Corpus fixtures used (existing binaries, unmodified):

```
8e0bdc284c5c62ca6728416b99fd17cc832158335f0108c444c6b1224de39867  Tests/Corpus/Fixtures/F01_portrait_srgb_8.png
4d3425f496edf636705a9016d7339ccadf311664f70ec387559a8a5381be0c63  Tests/Corpus/Fixtures/F10_exif_orient6.jpg
9aafb99ff2dcbe14b6c0d2a5e49ea2da6331cb01e057b31661c9343f1cb7b952  Tests/Corpus/Fixtures/F11_p3_16bit.png   (source ICC 0ff6958f98684c61, 536 B — the non-sRGB source)
```

Evidence logs (dir `evidence-windows/master-mission-logs/fse-w3-tiff-icc/`):

```
653b85c696af13c8843b16e32cebf3b29122be7082e5cc2b5470146e35fbf726  host-suite-post-fix.log
1c4a11c1a4f716c59c068ef4c0a79ebfa30e1ff00c7c490ad0cd557ba74235ff  independent-tifffile-pillow-littlecms.log
955a451c39e4f7524f1335945e49531d0fdd306ea5a1da933e0f0268acff9311  probe-baseline.txt
4b8d77fff01d5cafe4fc01633adc82db832a1f07d875d44885963334ea81f4b0  probe-post-fix.txt
bf47b376488edea41c7d596546752a6fd7533d75bde96fd48548e05f6b7ee085  verify_tiff_icc.py
6ec807a34b59b2d36ce6610bb284057da8bd90f90e44350e8c7c1b3e70986d01  change.patch
```

Probe artifacts — pre-fix baselines / post-fix:

```
0624703c2ee2a0d6707312f2f5cb14a301c83c604f4557ba89908371e9e55ec4  probe8.tiff        (pre)
14e96575da82fe8c70fd35305e15e7945b6c140cbfcb18ff4f6650a9e4c07a7a  probe8keep.tiff    (pre)
d53c9a3e80d9ca1ab129a8939dbf0f14a4122f7fd46a880f46649356f22fcab8  probe16.tiff       (pre)
df2d7c0fce88081d5c89599832b54922f1b5eee267196fecd49b7f4518ce7e88  post-fix/probe8.tiff
c232d5a30d7eb2e21fde060a9b3c25443eee7529d7b81d66e0553c8e36f2a8cc  post-fix/probe8keep.tiff
023ca1842d5fec022557895e4eaa70b0fefc740d41d827fc382d5825c53428d0  post-fix/probe16.tiff
d2a245d67a1c835cf1737da98076357e505858eb1035b3404cce4f6f7a5e284f  post-fix/probe.jpg  (== baseline, unchanged)
26ea8cab42979aa0a683891005b52a0c8b210bb42338460595a34aab76b9735a  post-fix/probe.png  (== baseline, unchanged)
```

## 11. Uncovered scope, limitations, risks

- **macOS runtime unverified here** — no macOS execution on this Windows host; the
  comparison is source-derived and should be closed by a macOS acceptance run (suggest:
  `sips -g profile <export.tiff>` or Preview's colour inspector on an export built from
  the same commit).
- **Very large TIFFs** (> ~4.3 MB head window): `TryReadIcc` won't spot the appended
  profile on re-import, so such files decode as before the change (`ColorManageToSRgb`,
  identity for sRGB pixels). The exported *file* is still tagged — only the in-app
  fast-path recognition has the window limit (commented in code).
- **Byte-level determinism**: a TIFF export's whole-file sha now differs from a
  pre-change build (2 header bytes + appended tail) while its decoded pixels do not;
  anything diffing export bytes (not a pattern in this repo's tests — verified by the
  suite passing) must compare decoded pixels instead.
- The rebuilt IFD leaves the original directory orphaned (harmless, spec-conformant;
  classic TIFF imposes no ordering); files grow by 6,666 ± 1 bytes.
- HEIC remains unsupported on Windows (`NotSupportedException`), unchanged.
- The 8→16-bit ×257 upscale hand-off limitation and the strip-mode property allowlist
  are pre-existing and untouched.
- GUI/AI suites not re-run (no code path overlap; `git diff --stat` proves the file set).

## 12. Suggested acceptance (for the Test Engineer)

1. Rebuild `Windows/RetouchStudio.Tests` Release; run per `build-windows.ps1` step 5 →
   expect `WINDOWS HOST TESTS: PASS (988 checks)`.
2. Export any photo to TIFF; check with an external tool (`sips`/exiftool/ImageMagick
   `identify -verbose`, or `python -m tifffile --json`) → tag 34675 present, 6,664 bytes.
3. Compare the TIFF profile bytes to a JPEG export's APP2 from the same project/session
   → identical (`977d75f4…` prefix).
4. Export from F11 (P3 source) → the TIFF profile is the sRGB one, never the source's
   `0ff6958f…`.
5. Keep-mode export → camera keys AND profile both present.
6. On macOS: confirm the TIFF profile there is Apple's sRGB *semantically equivalent*
   (expected difference noted in §9).
