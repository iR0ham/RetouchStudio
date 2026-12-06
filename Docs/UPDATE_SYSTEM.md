# Retouch Studio Update System

Status: core implemented and tested on macOS arm64 and x86_64; **no production
feed is published**, so no end-to-end notification or install has been
exercised. Everything below is labelled by what was actually verified.

Scope note (2026-11-22): "tested" here means the unit checks in
`Tests/EngineTests.swift`, which run on macOS. Steps 1–9 are a macOS-only flow;
the Windows host ships no updater. See also step 9, whose trigger was
overstated in earlier revisions of this document.

## What exists

| Layer | File | Portable? |
| --- | --- | --- |
| Manifest, version rules, host selection | `Sources/StudioCore/UpdateManifest.swift` | yes (Foundation only) |
| Ed25519 verification, file checks, atomic swap, recovery | `Sources/RetouchStudio/Core/UpdateVerification.swift` | macOS host |
| Bounded HTTPS download, user flow | `Sources/RetouchStudio/Core/UpdateController.swift` | macOS host |
| About-window entry point | `Sources/RetouchStudio/Views/InfoViews.swift` | macOS host |

The split matters: the same selection rules will serve a future Windows host,
but the installer in this release only knows a macOS `.app` bundle.

## Manifest

```json
{
  "schema": 1,
  "channel": "stable",
  "generatedAt": "2026-11-13T00:00:00Z",
  "releases": [
    {
      "version": "1.1.0",
      "build": 2,
      "publishedAt": "2026-11-13T00:00:00Z",
      "notes": "…",
      "minimumSystemVersion": "14.0",
      "artifacts": [
        {
          "platform": "macos",
          "architecture": "arm64",
          "format": "zip",
          "url": "https://…/RetouchStudio-1.1.0-arm64.zip",
          "size": 12345678,
          "sha256": "…64 hex…",
          "signature": "…base64 Ed25519…"
        }
      ]
    }
  ]
}
```

Selection rules (`UpdatePolicy.evaluate`):

- an unknown `schema` or a channel other than the requested one is refused;
- only releases strictly newer than the installed version, or the same version
  with a higher build, are candidates; the newest version wins, then the highest
  build;
- `minimumSystemVersion` (two or three components, e.g. `14.0`, `10.0.22631`)
  above the host is reported as incompatible, never silently skipped;
- artifacts must match `platform`, and `architecture` must match or be
  `universal`; `format` must be `zip`;
- URL must be HTTPS, `sha256` must be 64 hex digits, `size` must be positive,
  and `signature` must be non-empty. Anything else is reported with a reason.

### What the signature covers

`UpdatePolicy.descriptor` joins, in this fixed order:

```
retouchstudio-update-v1
version=…
build=…
platform=…
architecture=…
format=…
size=…
sha256=…        (lowercased)
url=…
```

The Ed25519 signature over those UTF-8 bytes is what `signature` carries.
Changing the URL, hash, size, version, platform or architecture invalidates it;
a manifest that points at an unsigned or altered artifact can never become an
installable plan. `minimumSystemVersion`, `notes` and `publishedAt` are outside
the signature: tampering with them can only cause a refusal or different copy,
never a different install.

## Keys

- Public key: `UpdateSignature.releasePublicKey` at
  `Sources/RetouchStudio/Core/UpdateVerification.swift:12`
  (`jMAfiu36PqtRkYbgwFWjBbKJi59q7ICX7xegXZ1gz2g=`).
- Private key: **outside the repository**, at
  `~/.config/retouchstudio/update-signing-key.txt`, mode `600`. It is never
  committed, never copied into the bundle, and never read by the app.
- Losing the private key does not weaken verification; it requires rotating the
  public key in a new release. There is no "skip signature" path.

The keypair was generated in-process with CryptoKit (`Curve25519.Signing`)
because the Command Line Tools `openssl` (LibreSSL) has no Ed25519 support here.
Only a throwaway key is used inside the tests.

## Download and install

1. `UpdateController.check()` reads `RSUpdateFeedURLs` (array) and
   `RSUpdateFeedURL` (single) from `Info.plist`. Both must be HTTPS. No feed URL
   is compiled into the binary, so moving the feed never needs an update to
   find updates. The shipped `Resources/Info.plist` defines neither key, so the
   About window honestly reports that no feed is configured.
2. The manifest must decode, be at most 1 MB, and return HTTP 200 (20 s
   timeout).
3. The selected plan's descriptor signature is verified before the update is
   offered.
4. On install the signature is verified again, then the artifact is downloaded
   by `BoundedDownload`, which:
   - flushes any redirect that leaves HTTPS,
   - cancels the transfer as soon as it writes more than the signed `size`,
   - refuses a non-200 response,
   - verifies the finished file's size and SHA-256 against the signed values.
5. Staging happens in a hidden directory beside the installed bundle, so the
   final rename stays on one volume. A read-only parent is refused with an
   actionable message instead of a half-copy.
6. `/usr/bin/ditto -x -k --noqtn` unpacks the zip. `--noqtn` matters: ditto
   copies the archive's `com.apple.quarantine` attribute onto every file it
   writes, which would make the swapped-in bundle a quarantined, ad-hoc-signed
   download that Gatekeeper and AMFI can refuse at the next launch. The flag
   changes what is written, never what is checked — signature, size and SHA-256
   are all validated against the manifest before this step, and the identity
   guards below run after it. The result must contain exactly one
   `.app` whose `CFBundleIdentifier` matches the running app and whose
   `CFBundleShortVersionString` matches the manifest.
7. `UpdateInstaller.swap` writes a journal (current, staged, backup paths), then
   renames the installed app to a backup and the staged app into place. On any
   failure the old bundle is restored and the journal removed.
8. On success the backup and journal are removed and the About window offers a
   relaunch.
9. `UpdateInstaller.recover` is called from `init()` of the single
   `UpdateController`, and that controller is only ever built as the
   `@StateObject` of `AboutView` (`Sources/RetouchStudio/Views/InfoViews.swift`).
   As of 2026-11-22 it therefore does **not** run on every launch before the
   editor opens: nothing in `App.swift` or `AppDelegate` constructs an
   `UpdateController` or calls `recover(journalURL:)` (`App.swift:17-29` is the
   whole startup sweep), so recovery runs when the
   owner opens the About window (Retouch Studio → About) in that process, and
   not at startup. Re-verified 2026-11-23 against this tree: `UpdateController()`
   still occurs exactly once in `Sources/`, as that `@StateObject`
   (`InfoViews.swift:106`), reachable only through `InfoWindows.shared.showAbout()`
   from the app-menu item (`App.swift:210`). What an earlier revision of this
   document claimed — launch
   coverage — holds only for the early phase: `AppDelegate.attach(model:)` does
   run startup sweeps (`ModelManager.cleanupAtStartup()`,
   `AIWorker.cleanupJobsAtStartup()`), but those clean the model store and the
   helper's job folders and never touch the update journal. The decision logic
   itself is unchanged and still decides from what is on disk — completed (new
   bundle present, backup present), rolled back (new bundle missing, backup
   present) or cleared (journal only) — without a stored phase; only its trigger
   was overstated here. The consequence for a user: a swap interrupted between
   the two renames leaves the old bundle under
   its `.…backup-<uuid>` name and the journal at
   `~/Library/Application Support/RetouchStudio/update-journal.json`
   (`UpdateController.journalURL`, `UpdateController.swift:25-33`, written by
   `swap` at `UpdateVerification.swift:174`; the backup name comes from
   `UpdateVerification.swift:171`), and no
   later launch repairs that on its own — the app keeps running whatever bundle
   the rename left in place, and the backup folder and journal persist until an
   About panel is opened. Two further properties of this path are worth stating
   plainly: the call site is `try? UpdateInstaller.recover(...)`, so a thrown
   `unreadableJournal` (the journal exists but cannot be decoded) or
   `unrecoverableJournal` (neither the current nor the backup bundle is on disk)
   is discarded silently and nothing is reported to the owner; and when both the
   current and the staged bundle are absent, `recover` moves the backup into
   place and returns `.rolledBack` without checking whether that move actually
   succeeded.

Nothing is forced: an available update is only installed when the owner presses
the button, and a refused/incompatible update is reported rather than applied.
There is also no automatic background check, by design: the app makes no
outbound request until the owner presses Check, which matches the
no-background-requests claim in `Docs/PRIVACY_AUDIT.md`. The "notification" is
the status line and button in About.

**The updater is dormant in 2.0.0.** No feed URL is configured (step 1), so the
app never contacts anybody, and no signed release artifact exists; every layer
below is implemented and unit-tested code that a user cannot currently drive end
to end.

## Tests

`Tests/EngineTests.swift` (`[U]` section, run by `Tests/run.sh`) covers 34
checks: version and platform-version ordering; newest release/build selection;
up-to-date and no-downgrade decisions; missing host artifact, minimum system and
invalid artifact refusals; unknown schema; Ed25519 sign/verify with a throwaway
key; URL tampering; unreadable key; the shipped key's length; size and hash
mismatches; atomic swap; non-app refusal; three journal-recovery outcomes; and
zip unpack with a wrong-version refusal. All pass on arm64 and x86_64.

## Not verified / not implemented

- **End-to-end install from a real feed: NOT VERIFIED.** No feed is published
  and no signed release archive exists, so the network path (redirect handling,
  oversize cancellation, HTTP failure) is covered by code review only, not by an
  automated test.
- The feed must be hosted by the owner. The repository does not contain a
  publisher, server configuration or CDN.
- Windows updates are **not implemented on the Windows host**: the portable
  rules accept a `windows` artifact, and a Windows zip and MSI are built,
  installed, upgraded and uninstalled on CI. What is missing is the receiving
  half — `Windows/README.md` records that the Windows host has no updater and no
  update feed; a new version is a new MSI replacing the old one through the same
  `UpgradeCode`. (Corrected 2026-11-22: this bullet's claim that there is "no
  Windows host or installer yet" was stale.)
- Signature/notarization of the updated bundle is not checked by the updater;
  Gatekeeper evaluates the new bundle on first launch exactly as it does a
  fresh download. Signing is documented in `Docs/RELEASING.md`.
- Delta updates are not supported; every update is a full zip.

## Addendum 2026-11-28 — the redirect policy, and what the Swift tier now tests

Append-only entry; nothing above this line is rewritten. The "Not verified"
bullet's statement that the network path was covered "by code review only, not
by an automated test" recorded the truth at its writing date and is superseded
on coverage below — the end-to-end item itself stays NOT VERIFIED because no
real feed was involved.

**Severity bound first.** The shipping build configures no feed
(`Resources/Info.plist` carries no `RSUpdateFeed*`/`RSUpdateRedirect*` key,
pinned by a test now), and `release.yml` mints no manifest, so none of this code
runs in a user's session: it was untested code that was not yet reachable, not
an active vulnerability. The manifest itself needed no change — the Ed25519
descriptor already covers `url=`, so a substituted download URL has never been
possible, and tamper invalidity is asserted at `Tests/EngineTests.swift`
(`[U]`).

**What became tested.** `Tests/UpdateNetworkTests.swift` (registered in
`Tests/run.sh`, verdict pinned in `.github/workflows/ci.yml`; that literal read
`UPDATE NETWORK TESTS: PASS (77 checks)` when this section was written and reads
`PASS (83 checks)` since the dated 2026-11-28 follow-up added section [8] and the
in-suite count invariant) drives the real
`URLSession`/delegate/download path against a loopback fixture server, the same
method `Tests/ModelStoreTests.swift` uses: on-policy relative redirect followed
and promoted byte-exact; cross-host hop refused; configured-host acceptance of
the identical topology (the on/off pair); the three-hop budget proven by server
request counts, including a cycle; scheme-downgrade refusal; unsafe-path and
credential-bearing `Location` refusal; signed-query redaction (the refusal names
host + wire path, never the query); `tooLarge` cancellation with nothing
promoted; non-200 refusal including a Location-less 302 not masquerading as
content; mid-body transport failure; stale `.part` reclaimed by the next
attempt; and the digest-mismatch case proving no bytes reach the destination
until `UpdateFileCheck.verify` passes. Every clause was additionally proven
falsifiable by controlled mutation (each weakened individually → named RED)
before the green run.

**Host binding decision (implemented fail-closed).** Of the three candidates —
bind to the feed host, a config allow-list, or document the old scheme-only
gate — the shipped policy is anchor + optional list: a redirect may land only on
the artifact URL's own host (the one host the signature already names, so the
binding adds no new trust), plus any host in `RSUpdateRedirectHosts` (array) /
`RSUpdateRedirectHost` (single) for a CDN the owner fronts the release with.
An absent, malformed, or wrongly-typed plist entry admits nothing;
`normalizeHost` drops anything that is not a bare host. Hops are counted by the
client (`maxRedirectHops = 3`, mirroring `ModelDownloadTransfer`), each hop is
re-admitted against the full rules, and the decision function
(`UpdateRedirectPolicy.decision`) is pure and separate from the delegate so
every clause is testable — all four choices mirror the model downloader, which
was materially stricter than the old update gate. `allowLocalHTTP` is the
loopback-only test seam; production call sites never pass it, exactly like
`ModelStore.allowLocalHTTP`. A scheme downgrade deliberately keeps its own
`redirectedToInsecureURL` error with the full URL (the operator needs to see
which mirror downgraded); bounding that text like the model path's is disclosed
remaining work, not a regression.

**Presentation.** URL-bearing failure text reaches only labels (the About
panel's status line, the Model Manager verdict), is never logged or persisted,
and is now bidi-safe: `BidiSafe.sanitize` removes every explicit directional
control from the remote string (defeating an embedded RLO reorder or an early
PDI closing the isolation), and Persian wraps the run in one FSI…PDI pair via
`BidiSafe.untrusted`, the same convention as `Digits.pixelSize`. Applied at
`InfoViews.updateStatus` (`.failed` and `.incompatible`) and the
`ModelManagerView` verdict line; the composed-line shape is asserted headlessly
under `AppLanguage.languageOverride`.

**Activating this in production would require, in order (owner-authorized
steps; none taken):** 1) a release-signing run to mint a manifest and per-artifact
Ed25519 signatures over `UpdatePolicy.descriptor` with the private half of
`UpdateSignature.releasePublicKey` — today that procedure exists only as prose in
this document, and no CI workflow performs it; 2) hosting the manifest + zips +
MSI/DMG artifacts at HTTPS URLs matching what the manifest signs;
3) configuring `RSUpdateFeedURL`(/`RSUpdateFeedURLs`) — and, if a CDN is used,
the matching `RSUpdateRedirectHosts` — in the built app's `Info.plist`;
4) only after that, re-running this suite plus a live-app acceptance pass, which
would let the first bullet of "Not verified / not implemented" be closed by
evidence rather than prose.

## Addendum 2026-11-30 — the cancellation contract, and three claims above the code has outgrown

Append-only entry; nothing above this line is rewritten. Every number below is a printed
line from a run on this machine (macOS 27.2, arm64, CLT toolchain, `MacOSX26.5.sdk`), not
arithmetic: the suite's own F-C invariant (`no check site was silently skipped`) is what
makes the printed total trustworthy, and it reports `seen 391, expected 391`.

### Three corrections to the 2026-11-28 entry

**1. `PASS (83 checks)` at line 239 is stale, and the staleness is measurable.** The
`let checksBeforeInvariant` constant has one history, read from this branch with
`git log -L`: 82 (`014e997`) → 170 (`269af9e`) → 175 (`1ceb4d0`) → 176 (`beb6704`) →
270 (`136948a`) → 367 (`0bca09a`, the head this entry was written against) → 391 (this
entry's commit). The printed total is one more than the pinned value, because the invariant
check is itself a check: 83 → 171 → 176 → 177 → 271 → 368 → 392 → **413** (executed 2026-12-01 at head `addba1f2`). So the 2026-11-28
sentence was true at its writing date and is not now; it is left in place for exactly that
reason. *(Dated correction 2026-12-01, TASK R17-E3: the two sentences below state, in the present tense, that the 83-needle is live at `ci.yml:230`. That was true on 2026-11-28 and is not true at `addba1f2`; the supersession marker at the end of this paragraph carries the measured current state, so the wording below is a dated record and not a live claim.)* `.github/workflows/ci.yml:230` still greps
`UPDATE NETWORK TESTS: PASS \(83 checks\)` and was deliberately **not** edited: that needle
is task #264's scope, and converging one literal from two tasks at once is how literals get
lost. Stated plainly rather than hidden: since `269af9e` the CI step cannot match the suite
it runs, so a macOS Integration run fails at the pin and not at a test. Until #264 lands,
the trustworthy record of this tier's verdict is the suite's own output line. *(Superseded by measurement 2026-12-01: #264 landed, and the needle now reads `UPDATE NETWORK TESTS: PASS \(413 checks\)` at `.github/workflows/ci.yml:294`; no line in `ci.yml` greps `83 checks` any more, and `ci.yml:230` is the M3 fixture line. Executing the suite alone at head `addba1f2` printed `UPDATE NETWORK TESTS: PASS (413 checks)` with `UNIT_RC=0` and 0 `✗` lines, and `Tests/UpdateNetworkTests.swift:143` holds `let checksBeforeInvariant = 412`.)*

**2. The scheme-downgrade exception at lines 269-272 no longer exists — the disclosure it
mandated was closed, not merely deferred.** That entry wrote that a downgrade "deliberately
keeps its own `redirectedToInsecureURL` error with the full URL (the operator needs to see
which mirror downgraded)" and called bounding it "disclosed remaining work, not a
regression". `136948a` reversed that decision: the refusal is now constructed as
`.refuse(.redirectedToInsecureURL(UpdateRedaction.subject(target)))`
(`Sources/RetouchStudio/Core/UpdateVerification.swift:739`), where `subject` (`:462` for a
parsed URL, `:503` for a raw string that never parsed) yields host plus wire path with any
query, userinfo, fragment and `@` removed, and the message builder (`:593`) runs the payload
through `UpdateRedaction.redact(in:)` (`:530`) as a second gate — so a future call site, or a
test replaying an old journal, still cannot put a token on a label. The reason is recorded in
the code comment at `:732-738`: a mirror's redirect target is itself a signed URL, so the old
sentence printed a live token in order to explain a scheme. The owner refused the exception
under TASK #256. What the operator still sees is the actionable half — `host/wire/path`, which
does identify which mirror. That closes the site, not the class: S-4 (bounding every full URL
in the tier, including the non-redirect sites) stays open as its own item.

**3. "stale `.part` reclaimed by the next attempt" at line 249 needs its asymmetry written
down, because it is the difference between two user-visible promises.** A staged `.part`
survives an *ordinary failure* — a digest mismatch, a non-200, a transport error — and the
next attempt clears it at `UpdateVerification.swift:1000` before writing afresh. That file is
resume evidence and this tier deliberately does not destroy it. A *stop* is the opposite
claim, because the owner asked for nothing to survive: the mid-body callback
(`:903-906`) cancels the task and the throwing path routes it through `refuseCancelled`
(`:1022`), and the two post-transfer polls call it directly (`:1028`, `:1033`).
`refuseCancelled` (`:1042-1049`) deletes the staging bytes *first* and only then raises
`.cancelled`; if the delete itself fails it raises `residueSurvived` (`:1046`) instead of a
clean-cancellation sentence. There is a subtlety worth keeping: URLSession writes to its own
temporary location until `didFinishDownloadingTo` moves the file to the `.part` name, so a
mid-body stop has no staging bytes to clear and the `fileExists` guard at `:302` makes the
claim cheap rather than a delete of nothing — while a stop after the transfer really does
remove a file. A pre-session stop (`:1006`, deliberately placed *after* scheme admission so a
cancellation can never become a way around a security check) costs no socket and writes
nothing. Measured this round rather than inferred: an over-budget body stopped on the same
callback left `part=false`, and an in-budget body stopped mid-transfer left `part=false`
(`neither a cap refusal nor a cancellation promotes a destination file — over-cap part=false
cancelled part=false`).

### The cancellation contract as shipped

- **The affordance is a request, not a result.** `UpdateController.cancelInstallation()`
  (`Sources/RetouchStudio/Core/UpdateController.swift:145`) sets `installCancelFlag?.request()`
  and `installTask?.cancel()` — both, because the URLSession delegate callback and the `ditto`
  poll run with no task context — and leaves `phase` alone. Its only call site is the button at
  `Sources/RetouchStudio/Views/InfoViews.swift:254`, offered only while
  `phase == .downloading` (`:246`), which is the phase the whole attempt occupies
  (`UpdateController.swift:118`). So the status line still reads "downloading" for the one
  run-loop tick it takes the stage gate to answer.
- **The outcome is a distinct state with a distinct sentence.** `Phase.cancelled`
  (`UpdateController.swift:24`) maps to its own localization key at `InfoViews.swift:136`:
  English `"Update cancelled. Nothing was installed."` (`Localization.swift:946-947`) and
  Persian `"به‌روزرسانی لغو شد. چیزی نصب نشد."` (`PersianL10n.swift:898-899`). No reason text
  accompanies it, because a stop is not a fault; that separation is what makes "cancellation is
  distinguishable from failure in both state and message" true on screen and not only in the
  enum.
- **The commit stage refuses to stop, by construction.**
  `UpdateController.stops(for:cancelled:)` (`:321-324`) answers `false` for `.commit` however
  loudly a stop was asked. Between the two renames the installed bundle is literally
  half-moved, and the defined behaviour there is `UpdateInstaller.swap`'s completion or
  rollback — not an interruption that would report a cancellation the app did not perform. The
  function is `nonisolated`, pure, and computes the decision instead of receiving it, so no
  caller can make the commit stage interruptible by asking for it. A committed check asserts
  the neighbouring classification too: neither rename failure on the swap route is reclassified
  as the owner's stop, so a half-moved bundle can never be presented as a clean cancellation.

### What section [19] of the suite now witnesses (24 sites, 368 → 392)

`Tests/UpdateNetworkTests.swift` gained one section covering claims that were previously prose
or a throwaway probe:

- **`discardStaging`'s second gate had no witness at all.** Five checks drive the post-removal
  re-check (`UpdateVerification.swift:315-317`) through the `fileManager:` parameter the
  shipped function already takes, using a manager whose `removeItem` reports success and
  changes nothing — the shape the earlier suite could not produce, because its chmod trap
  throws *inside* `removeItem`, so control left at the first catch (`:305-310`) and the
  re-check was never consulted. The stub lies once and the path is looked at twice
  (`removeCalls=1 existsCalls=2`), the refusal is `stagingResidue`, it names the staged path
  the owner has to delete by hand, the payload bytes are unchanged, and the identical tree
  removed through the real manager goes away without a word.
- **The byte cap outranks a stop that was already wanted.** Two checks over loopback HTTP lock
  the ordering the comment at `:891-893` claims: a 65 536-byte body against an 8-byte signed
  size, with a stop that answers "yes" from its second consultation onward, still returns
  `tooLarge(8)` and consults the stop exactly once (`asks=1`, the pre-session check) — never
  `cancelled`, which would relabel a hostile over-sized body as the owner's choice. Its
  complement proves the tier is not simply ignoring stops: the same stop, inside the signed
  budget, returns `cancelled` after two consultations, mid-transfer rather than at a boundary.
- **Re-startability is committed rather than remembered.** Nine checks replace the acceptance
  round's probe: a throttled route (one byte per 60 µs) stopped while its body is still in
  flight, no destination and no `.part` left behind, then a full download on a fresh route, a
  successful retry of the *same* route whose connection was aborted (2 requests, 4 104 bytes
  served in total, first response witnessed dead mid-body), 9 999 foreign bytes planted under
  the `.part` name replaced rather than merged, the staging name consumed on success, and the
  same destination written twice without an error. The fixture server now records whether any
  request carried a `Range:` header and the run asserts `range-bearing requests=0`, so
  "re-startable" cannot silently become "resumed from a stale offset".
- Two checks witness both `swapFailed` rename branches (`:348`, `:355`) with an injected
  manager, asserting on the disk: journal removed, no `.backup-` sibling left, the previous
  bundle in place byte-for-byte.

Falsification was proven before the green run, on clonefile copies of this tree: mutation
**M4** (`:315` becomes `guard true`) and **M4DEL** (the guard deleted outright) each exit 1 and
name `RetouchStudio.app.staged survived a successful removal` plus the three `discardStaging
gate B:` claims; mutation **RH** (`:894` becomes `if !cancelled() && totalBytesWritten > …`)
exits 1 and names the two cap-priority checks. No production ordering was changed to make a
check pass — the committed order is what the new checks lock, and RH is the defect they catch.

### Still NOT VERIFIED

None of this is live-app evidence: no About-panel click, no relaunch, no `/Applications`
write, no real HTTPS feed (`Resources/Info.plist` carries no feed key, and activating the
updater remains owner-authorized), no signed manifest minted. So nothing here proves behaviour
against a real mirror. Residual raw-text surfaces on the disclosure path, recorded rather than
fixed in this entry: `UpdateInstaller.swap` interpolates Foundation's
`localizedDescription` into `swapFailed` (`:348`, `:355`) and `unpack` does the same for
`unpackFailed`, and `UpdateController.swift:109` publishes `recoveryFailure.localizedDescription`
from launch-time recovery without redaction — the one remaining unbounded label surface.
Bounding those, and S-4's full-URL sweep, are separate items from this closure.

## Addendum 2026-12-01 (TASK R17-E1) — the three residuals named above are closed, and the child
## that would not die now has a verdict

This section is append-only. Nothing in the 2026-11-28 or 2026-11-30 entries is edited; where this
round closes a claim they recorded as open, the closure and its measurement are written here.

**The closure of the raw-text disclosure list.** The 2026-11-30 entry's "Still NOT VERIFIED" block
left three surfaces publishing a foreign string verbatim: `UpdateInstaller.swap`'s two
`swapFailed` payloads (`:348`, `:355` then), and `UpdateController.swift:109`'s
`recoveryFailure.localizedDescription`. All three now reach their label through
`UpdateRedaction.redact(in:)`, and the file has grown above them, so the current positions are:

| site | then | now | what is emitted |
| --- | --- | --- | --- |
| `unpack`, ditto launch failure | (not listed) | `UpdateVerification.swift:213` | `unpackFailed(redact(...))` |
| `swap`, current→backup rename fails | `:348` | `:369` | `swapFailed(redact(...))` |
| `swap`, promotion fails after rollback | `:355` | `:379` | `swapFailed(redact(...))` |
| `UpdateController.check()` recovery refusal | `UpdateController.swift:109` | `:109` (unchanged) | `phase = .failed(Self.diagnosticText(for: recoveryFailure))`, and `diagnosticText` (`:190-192`) is the funnel; `:303` uses the same helper |

`Tests/UpdateNetworkTests.swift` section [20] witnesses the two swap branches from the outside:
`SignedURLRenameManager` (`:3745`) is a `FileManager` subclass whose `moveItem` failure text has
Foundation's shape and quotes a **signed URL** in each of two positions, which the section [19]
manager could not do because it composed its message from `lastPathComponent`. Eight checks assert
the case name, the move-call count, the exact bounded sentence, and the tree left behind (journal
removed, no `.backup-` residue, the installed bundle's fingerprint unchanged). The expectation is a
literal, not a value rebuilt through `redact(in:)`: rebuilding it would stay green if the helper
became an identity function, which is the failure this tier exists to prevent.

**One boundary is recorded rather than closed.** `redact(in:)` inspects a token only once the text
carries `"://"`, so a protocol-relative URL — the shape a signed CDN link takes when a proxy has
rewritten it — passes through with its query intact. `Tests/UpdateNetworkTests.swift:3848`-`:3850`
asserts that behaviour as a *recorded* boundary — one case of the S-4 class this file names at `:333` — so
that widening the precondition turns a line red
instead of changing what a user reads on a refusal by accretion. Widening it is an owner decision,
not gate hardening, and it is not taken in this slice.

**The bounded child reap.** `unpack` used to end in `process.waitUntilExit()`, which is a wait with
no verdict: an unstoppable `ditto` neither passed nor failed the suite, it just stopped returning.
The tier now owns the whole stop sequence:

* `UpdateInstaller.reapBounded` (`UpdateVerification.swift:493`) takes `isRunning`/`terminate`/
  `forceKill` as closures so every arm is reachable headlessly, waits `softBound` for SIGTERM,
  escalates with `kill(pid, SIGKILL)` — which Foundation does not expose — waits `hardBound`
  again, and returns `terminated` / `forceKilled` / `survived` (`:475`). Bounds:
  `reapDeadline = 60` s (`:468`), `reapPoll = 0.02` s (`:472`).
* `extractionRefusal` (`:534`) turns the verdict into the refusal, and `reapExtraction` (`:549`) is
  the only caller. No new error case: the refusal is `unpackFailed`, the case the callers' cleanup
  paths and the residue rules already render.
* Both fall-through exits from the polling loop run the reap (`:240`, `:254`), so the single
  remaining `waitUntilExit()` (`:257`) is reachable only for a process the reap already saw die.

Section [20]'s eight `reap gate` checks (`Tests/UpdateNetworkTests.swift:3561`-`:3670`) are the
witnesses: gates 1-3 drive the seam with scripted children and assert the *signal that ended it*
(`killCalls == 0` for the obedient child, so a seam that always escalated cannot pass), that a
TERM-trapping child is reported `forceKilled`, and that an unkillable child returns `survived` in
bounded time (`elapsed < 1.5 s` against a 0.4 s budget — a caller that looped instead of answering
would go red here rather than running forever). Gate 4 repeats it against a real `/bin/sh` that has
already installed `trap '' TERM`, and asserts `terminationStatus == 9`: SIGKILL did the work, not
the first signal. The readiness file in that gate is not decoration — this machine's `/bin/sh` is
bash 3.2 and must *execute* the trap builtin before TERM is ignorable, and a child launched and
signalled ten milliseconds apart dies during its own startup; measured on the first run of the
block, where the seam reported `.terminated` for a shell that never reached the trap. Gates 5-8 pin
the consequence of the verdict: `.survived` yields the exact sentence naming both signals and both
bounds, the refusal is `unpackFailed`, and neither `terminated` nor `forceKilled` raises anything.

**Line drift for pointers into these files.** `UpdateVerification.swift` gained **+124** lines in
seven hunks, at head positions `:209`, `:226`, `:233`, `:238`, `:348`, `:355`, `:430` (the
`git diff -U0` hunk headers). Every line above the first hunk is byte-identical and every line below
the last moved by exactly +124, so the 2026-11-30 entry's pointers stay as it wrote them and the map is:

| cited at 2026-11-30 | content | now |
| --- | --- | --- |
| `:462` | `static func subject(_ url: URL)` | `:586` |
| `:503` | `static func subject(_ raw: String)` | `:627` |
| `:530` | `static func redact(in text: String)` | `:654` |
| `:593` | `case .redirectedToInsecureURL(let url):` | `:717` |
| `:732-738` | the downgrade-rule comment | `:856-862` (uniform +124: the clause did not grow, only moved) |
| `:739` | the downgrade refusal | `:863` |

`Tools/make-dmg.sh:62` cites `UpdateVerification.swift:129`, which sits above the first insertion:
that is checked rather than assumed, and line 129 still reads
`/// the owner's decision forbids.` — the sentence that comment is about.

Nothing here is live-app evidence. `updater` ships disabled, no About-panel click, no relaunch, no
`/Applications` write, no real HTTPS feed, no signed manifest minted, and no `ditto` was ever left
running against a real release archive: the bound is proven against scripted children and one real
shell, not against a 400 MB extraction. Whether a real hung `ditto` behaves as gate 4's shell did is
**NOT VERIFIED**.
