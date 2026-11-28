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
