import Darwin
import Foundation
import StudioCore

// The runtime installer used to answer "what is happening" with six flat cases
// and, on cancel, collapsed straight back to `.missing` — the same answer a
// machine that never had a runtime gives. This suite pins the explicit state
// machine (every legal move, every rejected one), the failure classes the card
// must distinguish, and the transaction behaviour behind a cancel during
// `.installing`: the install stops, and the previously installed runtime is
// still the live one.
//
// Everything here is offline. No test opens a URLSession or fetches a package;
// the archive fixtures are local files and the extract hook is a copy.

var failures: [String] = []
var checks = 0

func check(_ condition: Bool, _ label: String, _ detail: String = "") {
    checks += 1
    if condition {
        print("  ✓ \(label)\(detail.isEmpty ? "" : " — \(detail)")")
    } else {
        print("  ✗ \(label)\(detail.isEmpty ? "" : " — \(detail)")")
        failures.append(label)
    }
}

let reducer = AIRuntimeInstallReducer.self

func reduce(_ phase: AIRuntimeInstallPhase,
            _ event: AIRuntimeInstallEvent) -> AIRuntimeInstallPhase? {
    reducer.reduce(current: phase, event: event)
}

// MARK: - The legal chain

print("\n[RI] the phase cycle is explicit and ordered")

let consent = reduce(.notInstalled, .consentRequested)
check(consent == .awaitingConsent,
      "not installed asks for consent first")
let granted = consent.flatMap { reduce($0, .consentGranted(totalBytes: 1_000)) }
check(granted == .downloading(receivedBytes: 0, totalBytes: 1_000),
      "consent starts a download with the declared size")
let halfway = granted.flatMap {
    reduce($0, .downloadProgress(receivedBytes: 400, totalBytes: 1_000))
}
check(halfway == .downloading(receivedBytes: 400, totalBytes: 1_000),
      "progress keeps received and total")
let verifiedDownload = halfway.flatMap { reduce($0, .downloaded) }
check(verifiedDownload == .verifying,
      "a finished transfer moves to verifying")
let verified = verifiedDownload.flatMap { reduce($0, .verified) }
check(verified == .installing,
      "a matching hash moves to installing")
let installed = verified.flatMap { reduce($0, .installed) }
check(installed == .ready,
      "a committed install is ready")

check(reduce(.notInstalled, .consentRequested) == .awaitingConsent
        && reduce(.awaitingConsent, .consentDeclined) == .notInstalled,
      "declining consent returns to not installed, not to a failure")

// MARK: - Progress arithmetic

print("\n[RI] progress cannot invent a size or run backwards")

check(reduce(.downloading(receivedBytes: 10, totalBytes: 100),
             .downloadProgress(receivedBytes: 10, totalBytes: 0))
        == .downloading(receivedBytes: 10, totalBytes: 100),
      "a server that sends no total keeps the declared size")
check(reduce(.downloading(receivedBytes: 0, totalBytes: 100),
             .downloadProgress(receivedBytes: 10, totalBytes: 0))
        == .downloading(receivedBytes: 10, totalBytes: 100),
      "the same holds after the first callback")
check(reduce(.downloading(receivedBytes: 0, totalBytes: 100),
             .downloadProgress(receivedBytes: 200, totalBytes: 100)) == nil,
      "more bytes than the total is rejected")
check(reduce(.downloading(receivedBytes: 0, totalBytes: 100),
             .downloadProgress(receivedBytes: -1, totalBytes: 100)) == nil,
      "a negative count is rejected")
// URLSession reports -1 when the server declares no length; a negative total
// therefore means "unknown" and must not erase the declared size.
check(reduce(.downloading(receivedBytes: 0, totalBytes: 100),
             .downloadProgress(receivedBytes: 5, totalBytes: -100))
        == .downloading(receivedBytes: 5, totalBytes: 100),
      "an unknown (negative) total keeps the declared size")

// MARK: - Cancellation

print("\n[RI] cancel stops work and lands in cancelled")

for busy in [AIRuntimeInstallPhase.downloading(receivedBytes: 5, totalBytes: 10),
             .verifying, .installing] {
    check(reduce(busy, .cancelRequested) == .cancelled,
          "cancel from \(busy) is cancelled")
    check(!(reduce(busy, .cancelRequested) ?? .ready).isBusy,
          "cancel from \(busy) leaves no work running")
}
check(reduce(.cancelled, .retryRequested) == .awaitingConsent,
      "a retry after a cancel asks for consent again")
check(reduce(.cancelled, .installed) == .ready,
      "a commit that beat the cancel is still ready")
check(reduce(.cancelled, .downloadProgress(receivedBytes: 1, totalBytes: 2)) == nil,
      "a late progress callback cannot revive a cancelled download")

// MARK: - Rejected moves

print("\n[RI] illegal moves are refused instead of forced")

let illegal: [(AIRuntimeInstallPhase, AIRuntimeInstallEvent, String)] = [
    (.notInstalled, .downloaded, "not installed cannot skip to verifying"),
    (.notInstalled, .installed, "not installed cannot become ready"),
    (.notInstalled, .verified, "not installed cannot verify"),
    (.notInstalled, .cancelRequested, "there is nothing to cancel yet"),
    (.awaitingConsent, .downloadProgress(receivedBytes: 1, totalBytes: 2),
     "no transfer runs before consent"),
    (.awaitingConsent, .verified, "consent was never granted"),
    (.awaitingConsent, .installed, "consent was never granted to install"),
    (.downloading(receivedBytes: 5, totalBytes: 10), .verified,
     "a download must finish before it can verify"),
    (.downloading(receivedBytes: 5, totalBytes: 10), .installed,
     "a download must be verified and installed"),
    (.verifying, .installed, "verifying must pass first"),
    (.downloading(receivedBytes: 5, totalBytes: 10), .consentGranted(totalBytes: 10),
     "a second consent cannot restart a running download"),
    (.ready, .consentRequested, "ready does not re-open consent"),
    (.ready, .retryRequested, "ready has nothing to retry"),
    (.ready, .cancelRequested, "ready has nothing to cancel"),
    (.awaitingConsent, .retryRequested, "the prompt is already open"),
    (.awaitingConsent, .recoveryFinished(installed: true),
     "startup recovery does not override an open prompt"),
]
for (phase, event, label) in illegal {
    check(reduce(phase, event) == nil, label, "\(phase) + \(event)")
}

// In-place reduction must leave the phase untouched when it refuses.
var guarded = AIRuntimeInstallPhase.downloading(receivedBytes: 5, totalBytes: 10)
let acceptedStale = reducer.reduce(current: guarded, into: &guarded, event: .verified)
check(!acceptedStale && guarded == .downloading(receivedBytes: 5, totalBytes: 10),
      "a refused event does not move the published phase")
var acceptedValid = AIRuntimeInstallPhase.notInstalled
check(reducer.reduce(current: acceptedValid, into: &acceptedValid,
                     event: .consentRequested) && acceptedValid == .awaitingConsent,
      "an accepted event moves the published phase")

// MARK: - Terminal and busy predicates

print("\n[RI] the phase answers the questions the view asks")

check(AIRuntimeInstallPhase.downloading(receivedBytes: 1, totalBytes: 2).isBusy
        && AIRuntimeInstallPhase.verifying.isBusy
        && AIRuntimeInstallPhase.installing.isBusy,
      "the three working phases are busy")
check(!AIRuntimeInstallPhase.notInstalled.isBusy
        && !AIRuntimeInstallPhase.awaitingConsent.isBusy
        && !AIRuntimeInstallPhase.ready.isBusy
        && !AIRuntimeInstallPhase.cancelled.isBusy
        && !AIRuntimeInstallPhase.failed(.init(kind: .network, message: "x")).isBusy,
      "no other phase claims to be busy")
check(AIRuntimeInstallPhase.ready.isTerminal
        && AIRuntimeInstallPhase.cancelled.isTerminal
        && AIRuntimeInstallPhase.failed(.init(kind: .install, message: "x")).isTerminal,
      "ready, cancelled and failed are terminal")
check(AIRuntimeInstallPhase.downloading(receivedBytes: 1, totalBytes: 2).isCancellable
        && AIRuntimeInstallPhase.installing.isCancellable
        && !AIRuntimeInstallPhase.notInstalled.isCancellable
        && !AIRuntimeInstallPhase.ready.isCancellable,
      "only running work is cancellable")

// MARK: - Failure classes

print("\n[RI] failures are classified, not flattened")

let english = L10n.shared
let persian = PersianL10n.table
let cases: [(Error, AIRuntimeInstallFailure.Kind, String)] = [
    (AIRuntimeFailure(code: .checksum), .hashMismatch, "a bad hash is a hash mismatch"),
    (AIRuntimeFailure(code: .extract), .incompatibleRuntime, "a failed extract is incompatible"),
    (AIRuntimeFailure(code: .validation), .incompatibleRuntime, "a rejected runtime is incompatible"),
    (AIRuntimeFailure(code: .install, previous: .kept), .install, "an install failure is install"),
    (AIRuntimeFailure(code: .recovery), .install, "a recovery failure is install"),
    (AIRuntimeFailure(code: .busy), .install, "a busy helper is install"),
    (NSError(domain: NSPOSIXErrorDomain, code: Int(ENOSPC)), .insufficientDisk,
     "a full disk is insufficient disk"),
    (NSError(domain: NSURLErrorDomain, code: NSURLErrorNotConnectedToInternet), .network,
     "an offline transfer is network"),
    (NSError(domain: NSPOSIXErrorDomain, code: Int(ECONNRESET)), .network,
     "a reset connection is network"),
    (NSError(domain: "test", code: 1), .install, "anything else is install"),
]
for (error, kind, label) in cases {
    let failure = AIRuntimeInstallFailure.classify(error)
    check(failure.kind == kind, label, "\(failure.kind)")
    check(!failure.message.isEmpty, "\(label): has a sentence")
}

let wrappedDisk = NSError(domain: NSURLErrorDomain, code: NSURLErrorCannotWriteToFile,
                          userInfo: [NSUnderlyingErrorKey:
                                        NSError(domain: NSPOSIXErrorDomain,
                                                code: Int(ENOSPC))])
check(AIRuntimeInstallFailure.classify(wrappedDisk).kind == .insufficientDisk,
      "a disk-full error wrapped inside a URL error is still disk full")

check(AIRuntimeInstallFailure.classify(AIRuntimeFailure(code: .install, previous: .kept),
                                       l10n: english).message
        == english.aiRuntimeInstallFailed,
      "an install failure that kept the old runtime says so")
check(AIRuntimeInstallFailure.classify(AIRuntimeFailure(code: .install, previous: .lost),
                                       l10n: english).message
        == english.aiRuntimeInstallFailedRollback,
      "a failed rollback says the previous runtime was lost")
check(!AIRuntimeInstallFailure.classify(AIRuntimeFailure(code: .checksum),
                                        l10n: persian).message.isEmpty
        && AIRuntimeInstallFailure.classify(AIRuntimeFailure(code: .checksum),
                                            l10n: persian).message
            != english.aiRuntimeChecksumFailed,
      "the Persian table has its own sentence")

let failedPhase = reduce(.downloading(receivedBytes: 5, totalBytes: 10),
                         .failed(.init(kind: .hashMismatch, message: "bad")))
check(failedPhase == .failed(.init(kind: .hashMismatch, message: "bad")),
      "a download failure lands in failed(kind)")
check(reduce(.verifying, .failed(.init(kind: .install, message: "x"))) != nil
        && reduce(.installing, .failed(.init(kind: .install, message: "x"))) != nil,
      "verify and install failures are accepted too")
check(reduce(.notInstalled, .failed(.init(kind: .install, message: "x"))) != nil,
      "startup recovery can fail before any consent")
check(reduce(.failed(.init(kind: .install, message: "x")),
             .failed(.init(kind: .network, message: "y"))) == nil,
      "a failure does not overwrite itself")
check(reduce(.failed(.init(kind: .install, message: "x")), .retryRequested)
        == .awaitingConsent,
      "a retry after a failure asks for consent again")

// MARK: - The cancellation token

print("\n[RI] the token is the one cancellation signal the transaction reads")

let token = AIRuntimeInstallCancellation()
check(!token.isCancelled, "a fresh token is not cancelled")
token.cancel()
check(token.isCancelled, "cancel is visible to the transaction")
token.cancel()
check(token.isCancelled, "cancelling twice is harmless")

// MARK: - The transaction under cancellation (offline fixtures)

print("\n[RI] cancelling an install leaves the previous runtime live")

let installTestRoot = FileManager.default.temporaryDirectory
    .appendingPathComponent("retouch-installtests-\(UUID().uuidString)",
                            isDirectory: true)
try? FileManager.default.createDirectory(at: installTestRoot,
                                         withIntermediateDirectories: true)

func installTestSupport(_ label: String) -> URL {
    let url = installTestRoot.appendingPathComponent("\(label)-\(UUID().uuidString)",
                                                     isDirectory: true)
    try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
    return url
}

func installTestFakeRuntime(at root: URL, marker: String) throws {
    let manager = FileManager.default
    try manager.createDirectory(at: root.appendingPathComponent("bin"),
                                withIntermediateDirectories: true)
    let python = root.appendingPathComponent("bin/python3")
    try Data("#!/bin/sh\nexit 0\n".utf8).write(to: python)
    try manager.setAttributes([.posixPermissions: 0o755], ofItemAtPath: python.path)
    let worker = root.appendingPathComponent("retouch_ai_worker", isDirectory: true)
    try manager.createDirectory(at: worker, withIntermediateDirectories: true)
    for name in ["__main__.py", "server.py", "engine.py"] {
        try Data("# fake\n".utf8).write(to: worker.appendingPathComponent(name))
    }
    try manager.createDirectory(at: root.appendingPathComponent("site-packages",
                                                                isDirectory: true),
                                withIntermediateDirectories: true)
    try manager.createDirectory(
        at: root.appendingPathComponent("Python.framework/Versions/3.13",
                                        isDirectory: true),
        withIntermediateDirectories: true)
    try Data(marker.utf8).write(to: root.appendingPathComponent("marker.txt"))
}

func installTestCopy(_ source: URL, into destination: URL) throws {
    let manager = FileManager.default
    for item in try manager.contentsOfDirectory(at: source,
                                                 includingPropertiesForKeys: nil) {
        try manager.copyItem(at: item,
                             to: destination.appendingPathComponent(item.lastPathComponent))
    }
}

func installTestMarker(at root: URL) -> String? {
    guard let data = try? Data(contentsOf: root.appendingPathComponent("marker.txt"))
    else { return nil }
    return String(data: data, encoding: .utf8)
}

func installTestState(in support: URL) -> String? {
    let url = support.appendingPathComponent("runtime-transaction.json")
    guard let data = try? Data(contentsOf: url),
          let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any]
    else { return nil }
    return object["state"] as? String
}

func installTestHasDirectory(in support: URL, prefix: String) -> Bool {
    let entries = (try? FileManager.default.contentsOfDirectory(
        at: support, includingPropertiesForKeys: nil)) ?? []
    return entries.contains { $0.lastPathComponent.hasPrefix(prefix) }
}

let fixtureOld = installTestRoot.appendingPathComponent("fixture-old", isDirectory: true)
let fixtureNew = installTestRoot.appendingPathComponent("fixture-new", isDirectory: true)
let archiveNew = installTestRoot.appendingPathComponent("archive-new.zip")
do {
    try installTestFakeRuntime(at: fixtureOld, marker: "old")
    try installTestFakeRuntime(at: fixtureNew, marker: "new")
    try Data("archive".utf8).write(to: archiveNew)
} catch {
    check(false, "runtime fixtures written", "\(error)")
}

func installTestInjectLive(_ support: URL) {
    let install = AIRuntime.installDirectory(in: support)
    try? FileManager.default.createDirectory(at: install, withIntermediateDirectories: true)
    try? installTestCopy(fixtureOld, into: install)
}

func installTestHooks(token: AIRuntimeInstallCancellation? = nil,
                      cancelAtExtract: Bool = false,
                      cancelAtCheckpoint: RuntimeInstallCheckpoint? = nil,
                      failingProbes: [String] = []) -> AIRuntime.InstallHooks {
    var hooks = AIRuntime.InstallHooks()
    hooks.extract = { _, staging in
        try installTestCopy(fixtureNew, into: staging)
        if cancelAtExtract { token?.cancel() }
    }
    hooks.validateRuntime = { root in
        // Only the staging copy is probed here: the seeded runtime must stay
        // valid so startup recovery lets the install begin.
        if failingProbes.contains("functional"),
           root.lastPathComponent.contains("-installing-") {
            return RuntimeValidationReport.failure(.functional, "probe", "the runtime did not start")
        }
        let layout = AIRuntimeValidation.structural(root: root)
        guard layout.ok else { return layout }
        return RuntimeValidationReport.success(.functional)
    }
    if let cancelAtCheckpoint {
        hooks.checkpoint = { point in
            if point == cancelAtCheckpoint { token?.cancel() }
        }
    }
    return hooks
}

// A. A token cancelled before the transaction starts changes nothing.
let beforeSupport = installTestSupport("before")
installTestInjectLive(beforeSupport)
let beforeToken = AIRuntimeInstallCancellation()
beforeToken.cancel()
do {
    try AIRuntime.install(archive: archiveNew, support: beforeSupport,
                          hooks: installTestHooks(), cancellation: beforeToken)
    check(false, "A: a pre-cancelled install does not run")
} catch is AIRuntimeInstallCancelled {
    check(true, "A: a pre-cancelled install reports cancellation")
} catch {
    check(false, "A: a pre-cancelled install reports cancellation", "\(error)")
}
check(installTestMarker(at: AIRuntime.installDirectory(in: beforeSupport)) == "old",
      "A: the old runtime is still the live one")
check(!installTestHasDirectory(in: beforeSupport,
                               prefix: AIRuntime.installDirectory(in: beforeSupport)
                                   .lastPathComponent + "-installing-"),
      "A: no staging directory survives")
check(AIRuntime.isStructurallyValid(root: AIRuntime.installDirectory(in: beforeSupport)),
      "A: the live runtime is still valid")

// B. A cancel that arrives during extraction (before any destructive move)
//    abandons the staging tree and keeps the old runtime untouched.
let extractSupport = installTestSupport("extract")
installTestInjectLive(extractSupport)
let extractToken = AIRuntimeInstallCancellation()
do {
    try AIRuntime.install(archive: archiveNew, support: extractSupport,
                          hooks: installTestHooks(token: extractToken, cancelAtExtract: true),
                          cancellation: extractToken)
    check(false, "B: cancelling during extraction stops the install")
} catch is AIRuntimeInstallCancelled {
    check(true, "B: cancelling during extraction is a cancellation, not a failure")
} catch {
    check(false, "B: cancelling during extraction is a cancellation", "\(error)")
}
check(installTestMarker(at: AIRuntime.installDirectory(in: extractSupport)) == "old",
      "B: the old runtime was never moved")
check(!installTestHasDirectory(in: extractSupport,
                               prefix: AIRuntime.installDirectory(in: extractSupport)
                                   .lastPathComponent + "-installing-"),
      "B: extraction staging is removed")
// The live runtime was seeded without a marker; recovery adopts it and writes
// a committed record before the install starts. Abandoning preparation must
// restore that record, not leave the aborted attempt's `preparing` behind.
check(installTestState(in: extractSupport) == "committed",
      "B: the record says the old runtime is committed",
      installTestState(in: extractSupport) ?? "none")
check(AIRuntime.isStructurallyValid(root: AIRuntime.installDirectory(in: extractSupport)),
      "B: the live runtime is still valid")

// C. The fixed defect: cancel after the new runtime is already live. The
//    backup must become live again before the cancel is reported.
for point in [RuntimeInstallCheckpoint.afterLiveMove, .beforeCommit] {
    let swapSupport = installTestSupport("swap-\(point.rawValue)")
    installTestInjectLive(swapSupport)
    let swapToken = AIRuntimeInstallCancellation()
    do {
        try AIRuntime.install(archive: archiveNew, support: swapSupport,
                              hooks: installTestHooks(token: swapToken,
                                                      cancelAtCheckpoint: point),
                              cancellation: swapToken)
        check(false, "C(\(point.rawValue)): cancel during the swap stops the install")
    } catch is AIRuntimeInstallCancelled {
        check(true, "C(\(point.rawValue)): cancel during the swap is a cancellation")
    } catch {
        check(false, "C(\(point.rawValue)): cancel during the swap is a cancellation",
              "\(error)")
    }
    let live = AIRuntime.installDirectory(in: swapSupport)
    check(installTestMarker(at: live) == "old",
          "C(\(point.rawValue)): the previous runtime is live again")
    check(AIRuntime.isStructurallyValid(root: live),
          "C(\(point.rawValue)): the previous runtime is still valid")
    check(!installTestHasDirectory(in: swapSupport,
                                   prefix: live.lastPathComponent + "-installing-"),
          "C(\(point.rawValue)): no staging remains")
    check(!FileManager.default.fileExists(
            atPath: AIRuntime.backupDirectory(in: swapSupport).path),
          "C(\(point.rawValue)): no backup remains")
    check(installTestState(in: swapSupport) == "committed",
          "C(\(point.rawValue)): the record says the old runtime is committed")
}

// D. A deliberate hash mismatch is refused before extraction and classified.
let mismatchSupport = installTestSupport("mismatch")
installTestInjectLive(mismatchSupport)
let archiveBytes = (try? Data(contentsOf: archiveNew).count) ?? 0
let badPackage = AIRuntime.Package(version: "test", fileName: "runtime.zip",
                                   url: URL(fileURLWithPath: "/nonexistent"),
                                   bytes: Int64(archiveBytes),
                                   sha256: String(repeating: "0", count: 64))
var mismatchError: Error?
do {
    try AIRuntime.install(archive: archiveNew, support: mismatchSupport,
                          package: badPackage, hooks: installTestHooks())
} catch {
    mismatchError = error
}
if let failure = mismatchError as? AIRuntimeFailure {
    check(failure.code == .checksum, "D: a bad hash is refused as a checksum failure")
    check(AIRuntimeInstallFailure.classify(failure).kind == .hashMismatch,
          "D: the checksum failure is the hash-mismatch class")
} else {
    check(false, "D: a bad hash is refused", "\(String(describing: mismatchError))")
}
check(installTestMarker(at: AIRuntime.installDirectory(in: mismatchSupport)) == "old",
      "D: a refused archive leaves the old runtime live")
check(!installTestHasDirectory(in: mismatchSupport,
                               prefix: AIRuntime.installDirectory(in: mismatchSupport)
                                   .lastPathComponent + "-installing-"),
      "D: nothing is staged for a refused archive")

// E. A failing final move rolls back and classifies as an install failure.
let moveSupport = installTestSupport("move")
installTestInjectLive(moveSupport)
var moveHooks = installTestHooks()
moveHooks.move = { source, destination in
    if source.lastPathComponent.contains("-installing-") {
        throw NSError(domain: "test", code: 1)
    }
    try FileManager.default.moveItem(at: source, to: destination)
}
var moveError: Error?
do {
    try AIRuntime.install(archive: archiveNew, support: moveSupport, hooks: moveHooks)
} catch {
    moveError = error
}
if let failure = moveError as? AIRuntimeFailure {
    check(failure.code == .install, "E: a failing staging move is an install failure")
    check(failure.previous == .kept, "E: the old runtime was kept by the rollback")
    check(AIRuntimeInstallFailure.classify(failure).kind == .install,
          "E: it classifies as the install kind")
} else {
    check(false, "E: a failing staging move is an install failure",
          "\(String(describing: moveError))")
}
check(installTestMarker(at: AIRuntime.installDirectory(in: moveSupport)) == "old",
      "E: the old runtime is live again")

// F. A runtime that fails the functional probe is refused as incompatible.
let probeSupport = installTestSupport("probe")
installTestInjectLive(probeSupport)
var probeError: Error?
do {
    try AIRuntime.install(archive: archiveNew, support: probeSupport,
                          hooks: installTestHooks(failingProbes: ["functional"]))
} catch {
    probeError = error
}
if let failure = probeError as? AIRuntimeFailure {
    check(failure.code == .validation, "F: a runtime that does not start is a validation failure")
    check(AIRuntimeInstallFailure.classify(failure).kind == .incompatibleRuntime,
          "F: it classifies as incompatible")
} else {
    check(false, "F: a runtime that does not start is refused",
          "\(String(describing: probeError))")
}
check(installTestMarker(at: AIRuntime.installDirectory(in: probeSupport)) == "old",
      "F: the old runtime is untouched")
check(!installTestHasDirectory(in: probeSupport,
                               prefix: AIRuntime.installDirectory(in: probeSupport)
                                   .lastPathComponent + "-installing-"),
      "F: the rejected staging tree is removed")

// H. An unpack failure re-probes the destination through the install hooks.
//     A 0 answer names the disk; a probe that cannot answer keeps the
//     unpacker's own error, so an unreadable volume is never guessed full.
let lowDiskSupport = installTestSupport("unpack-lowdisk")
installTestInjectLive(lowDiskSupport)
var lowDiskHooks = installTestHooks()
lowDiskHooks.extract = { _, _ in throw NSError(domain: "test", code: 7) }
var lowDiskProbed: [URL] = []
lowDiskHooks.probeCapacity = { url in
    lowDiskProbed.append(url)
    return 0
}
var lowDiskError: Error?
do {
    try AIRuntime.install(archive: archiveNew, support: lowDiskSupport,
                          hooks: lowDiskHooks)
} catch {
    lowDiskError = error
}
if let failure = lowDiskError as? AIRuntimeFailure {
    check(failure.code == .extract, "H: the failed unpack is still an extract failure",
          "\(failure.code)")
    check(AIRuntimeInstallFailure.classify(failure).kind == .insufficientDisk,
          "H: a 0 from the re-probe says the disk filled, not the archive")
    check((failure.underlying as? AIRuntimeLowDiskSpace)?.freeBytes == 0,
          "H: and the low-disk wrapper keeps the probe's numbers")
} else {
    check(false, "H: the failed unpack reports an AIRuntimeFailure",
          "\(String(describing: lowDiskError))")
}
check(lowDiskProbed.contains {
        $0.lastPathComponent.contains("-installing-")
      },
      "H: the re-probe asked about the staging destination")
check(installTestMarker(at: AIRuntime.installDirectory(in: lowDiskSupport)) == "old",
      "H: the old runtime is untouched")

let unknownSupport = installTestSupport("unpack-unknown")
installTestInjectLive(unknownSupport)
var unknownHooks = installTestHooks()
unknownHooks.extract = { _, _ in throw NSError(domain: "test", code: 7) }
unknownHooks.probeCapacity = { _ in nil }
var unknownError: Error?
do {
    try AIRuntime.install(archive: archiveNew, support: unknownSupport,
                          hooks: unknownHooks)
} catch {
    unknownError = error
}
if let failure = unknownError as? AIRuntimeFailure {
    check(failure.code == .extract, "H: with no capacity answer the unpack stays an extract failure")
    check(AIRuntimeInstallFailure.classify(failure).kind == .incompatibleRuntime,
          "H: an unreadable re-probe never invents an insufficient-disk verdict")
    check(!(failure.underlying is AIRuntimeLowDiskSpace),
          "H: and attaches no low-disk wrapper")
} else {
    check(false, "H: an unreadable re-probe still reports the unpack failure",
          "\(String(describing: unknownError))")
}

// G. The whole cancellation cycle as the installer would drive it: a cancel
//    during installing is `.cancelled`, and a retry goes back through consent.
var cycle = AIRuntimeInstallPhase.notInstalled
_ = reducer.reduce(current: cycle, into: &cycle, event: .consentRequested)
_ = reducer.reduce(current: cycle, into: &cycle, event: .consentGranted(totalBytes: 1_000))
_ = reducer.reduce(current: cycle, into: &cycle,
                   event: .downloadProgress(receivedBytes: 1_000, totalBytes: 1_000))
_ = reducer.reduce(current: cycle, into: &cycle, event: .downloaded)
_ = reducer.reduce(current: cycle, into: &cycle, event: .verified)
let duringInstall = cycle
_ = reducer.reduce(current: cycle, into: &cycle, event: .cancelRequested)
check(cycle == .cancelled && duringInstall == .installing,
      "G: a cancel during installing publishes cancelled, not missing")
check(cycle.isTerminal && !cycle.isBusy, "G: cancelled is a settled answer")
_ = reducer.reduce(current: cycle, into: &cycle, event: .retryRequested)
check(cycle == .awaitingConsent, "G: retry asks for consent again")

// I. The runtime archive arrives as a download, so the file carries
//    `com.apple.quarantine`; ditto copies that flag onto every file it writes,
//    and AMFI then kills the ad-hoc-signed interpreter the runtime ships. The
//    production extractor must not carry the flag across. The fixture is a real
//    archive holding a real compiled executable, the unpack goes through
//    InstallHooks' default closure (the production path, `AIRuntime.extract`),
//    and the extracted binary is executed. The control run shows the same
//    archive leaking the flag when ditto is called without `--noqtn`, so the
//    assertion fails if the flag ever leaves the arguments.
print("\n[RI] a downloaded archive's quarantine never reaches the runtime")

let quarantineAttribute = "com.apple.quarantine"

func installTestQuarantine(_ path: String) -> String? {
    var size = getxattr(path, quarantineAttribute, nil, 0, 0, 0)
    guard size > 0 else { return nil }
    var buffer = [UInt8](repeating: 0, count: size)
    size = getxattr(path, quarantineAttribute, &buffer, size, 0, 0)
    guard size > 0 else { return nil }
    return String(decoding: buffer.prefix(size), as: UTF8.self)
}

/// Every path under `root` that carries the quarantine flag, relative to it.
func installTestQuarantinedPaths(_ root: URL) -> [String] {
    guard let enumerator = FileManager.default.enumerator(
        at: root, includingPropertiesForKeys: nil) else { return [] }
    var found: [String] = []
    for case let url as URL in enumerator where installTestQuarantine(url.path) != nil {
        found.append(url.path.replacingOccurrences(of: root.path + "/", with: ""))
    }
    return found
}

func installTestPaths(_ root: URL) -> [String] {
    guard let enumerator = FileManager.default.enumerator(
        at: root, includingPropertiesForKeys: nil) else { return [] }
    var found: [String] = []
    for case let url as URL in enumerator {
        found.append(url.path.replacingOccurrences(of: root.path + "/", with: ""))
    }
    return found
}

/// Name set of everything under `root`, relative to it. `installTestPaths` above is the
/// pre-existing helper and is left alone; it strips the *literal* root, and under a
/// temporary directory the enumerator answers with the canonical `/private/var/...`
/// spelling, so that strip leaves the unmatched `/private` glued onto every name. A row
/// that compares against an expected set of relative paths needs the resolved root, and
/// that is all this adds. Both spellings name the same tree.
func installTestRelativeNames(_ root: URL) -> Set<String> {
    let base = root.resolvingSymlinksInPath().path + "/"
    guard let enumerator = FileManager.default.enumerator(
        at: root, includingPropertiesForKeys: nil) else { return [] }
    var names: Set<String> = []
    for case let url as URL in enumerator {
        let full = url.resolvingSymlinksInPath().path
        names.insert(full.hasPrefix(base) ? String(full.dropFirst(base.count))
                                          : url.lastPathComponent)
    }
    return names
}

/// Runs a real subprocess and answers (exit status, stdout, timed out). stderr
/// is a pipe of its own so a diagnostic cannot block the child on a full
/// buffer, and the child is killed at the deadline: a quarantined binary waits
/// for a Gatekeeper decision that never comes on a headless run, and a suite
/// must report that instead of hanging.
func installTestRun(_ executable: URL, arguments: [String] = [],
                    timeout: TimeInterval = 20) -> (Int32, String, Bool)? {
    let process = Process()
    process.executableURL = executable
    process.arguments = arguments
    let out = Pipe()
    process.standardOutput = out
    process.standardError = Pipe()
    do { try process.run() } catch { return nil }
    let deadline = Date().addingTimeInterval(timeout)
    while process.isRunning && Date() < deadline {
        usleep(20_000)
    }
    var timedOut = false
    if process.isRunning {
        timedOut = true
        process.terminate()
        usleep(200_000)
        if process.isRunning { kill(process.processIdentifier, SIGKILL) }
    }
    let data = out.fileHandleForReading.readDataToEndOfFile()
    process.waitUntilExit()
    return (process.terminationStatus, String(decoding: data, as: UTF8.self), timedOut)
}

let quarantineRoot = installTestSupport("quarantine")
do {
    let source = quarantineRoot.appendingPathComponent("payload", isDirectory: true)
    try FileManager.default.createDirectory(at: source, withIntermediateDirectories: true)
    let cSource = source.appendingPathComponent("main.c")
    try Data("#include <stdio.h>\nint main(void) { printf(\"RUNS\\n\"); return 0; }\n".utf8)
        .write(to: cSource)
    let built = source.appendingPathComponent("probe")
    let compile = installTestRun(URL(fileURLWithPath: "/usr/bin/cc"),
                                 arguments: ["-O0", "-o", built.path, cSource.path])
    check(compile?.0 == 0, "the fixture executable compiles",
          compile.map { "cc exited \($0.0)" } ?? "cc did not start")

    let archive = quarantineRoot.appendingPathComponent("runtime.zip")
    let packed = installTestRun(URL(fileURLWithPath: "/usr/bin/ditto"),
                                arguments: ["-c", "-k", source.path, archive.path])
    check(packed?.0 == 0, "the fixture archive is written like a downloaded runtime")
    let marked = installTestRun(URL(fileURLWithPath: "/usr/bin/xattr"),
                                arguments: ["-w", quarantineAttribute,
                                            "0081;00000000;Test;1", archive.path])
    check(marked?.0 == 0 && installTestQuarantine(archive.path) != nil,
          "the archive carries com.apple.quarantine before extraction",
          installTestQuarantine(archive.path) ?? "absent")

    // Control: the unmodified ditto call is what the defect looked like. It
    // must leak the flag, otherwise the check below proves nothing.
    let control = quarantineRoot.appendingPathComponent("control", isDirectory: true)
    try FileManager.default.createDirectory(at: control, withIntermediateDirectories: true)
    let plain = installTestRun(URL(fileURLWithPath: "/usr/bin/ditto"),
                               arguments: ["-x", "-k", archive.path, control.path])
    let controlAll = installTestPaths(control)
    let leaked = installTestQuarantinedPaths(control)
    check(plain?.0 == 0 && !leaked.isEmpty,
          "control: bare `ditto -x -k` copies the flag onto every extracted file",
          "\(leaked.count) of \(controlAll.count) paths")

    // The production path: the default hook is the closure the transaction and
    // the installer both use.
    let staging = quarantineRoot.appendingPathComponent("staging", isDirectory: true)
    try FileManager.default.createDirectory(at: staging, withIntermediateDirectories: true)
    var extractError: Error?
    do {
        try AIRuntime.InstallHooks().extract(archive, staging)
    } catch {
        extractError = error
    }
    check(extractError == nil, "the production extractor unpacks the quarantined archive",
          extractError.map { "\($0)" } ?? "")
    let extracted = installTestPaths(staging)
    let carried = installTestQuarantinedPaths(staging)
    check(!extracted.isEmpty && carried.isEmpty,
          "no extracted file carries com.apple.quarantine",
          "\(carried.count) of \(extracted.count) paths")

    let probe = staging.appendingPathComponent("probe")
    let launched = installTestRun(probe)
    check(launched.map { $0.0 == 0 && !$0.2 && $0.1 == "RUNS\n" } ?? false,
          "the extracted executable runs",
          launched.map { $0.2 ? "killed after 20 s without finishing"
                              : "exit \($0.0), stdout \($0.1.trimmingCharacters(in: .newlines))" }
              ?? "the process did not start")
} catch {
    check(false, "the quarantine fixture is written", "\(error)")
}

// ── [RI-J] TASK R18-F / MF-2 + MF-7: the extraction wait, every branch ───────────────
//
// The shipped extractor used to end in `waitUntilExit()`, so a `ditto` that never
// returned hung the install forever and a cancel pressed during it changed nothing.
// The wait is now a function of four closures, which is what makes the two branches a
// real child cannot produce reachable: the child that ignores SIGTERM *and* SIGKILL, and
// the verdict that arrives after the caller already stopped believing in the process.
// The rows below assert the branch AND the signals it had to send, because a wait that
// returned the right name without ever touching the child would leak a live writer into
// the staging tree — the exact state the whole fix exists to prevent.
print("\n[RI] a stopped extractor is classified, and never dressed up as a cancellation")

final class InstallTestChild {
    var alive: Bool
    let ignoresTerm: Bool
    let ignoresKill: Bool
    var termCalls = 0
    var killCalls = 0
    init(alive: Bool, ignoresTerm: Bool = false, ignoresKill: Bool = false) {
        self.alive = alive
        self.ignoresTerm = ignoresTerm
        self.ignoresKill = ignoresKill
    }
    func isRunning() -> Bool { alive }
    func terminate() { termCalls += 1; if !ignoresTerm { alive = false } }
    func forceKill() { killCalls += 1; if !ignoresKill { alive = false } }
}

func installTestWait(_ child: InstallTestChild, cancelled: Bool,
                     deadline: TimeInterval = 30) -> AIRuntime.ExtractionWait {
    AIRuntime.waitForExtraction(isRunning: { child.isRunning() },
                                terminate: { child.terminate() },
                                forceKill: { child.forceKill() },
                                cancelled: { cancelled },
                                deadline: deadline,
                                softBound: 1,
                                hardBound: 1,
                                poll: 0.01)
}

do {
    // J1. The success path pays nothing: no signal, no reap, `.finished`.
    let done = InstallTestChild(alive: false)
    check(installTestWait(done, cancelled: false) == .finished && done.termCalls == 0
            && done.killCalls == 0,
          "J1: an extractor that exits on its own is finished and is never signalled",
          "term=\(done.termCalls) kill=\(done.killCalls)")

    // J2. A cancel while it runs stops it and stays a cancellation.
    let stopped = InstallTestChild(alive: true)
    check(installTestWait(stopped, cancelled: true) == .cancelled && stopped.termCalls == 1
            && stopped.killCalls == 0 && !stopped.alive,
          "J2: cancelling during extraction sends SIGTERM and reports the cancel it was asked for",
          "term=\(stopped.termCalls) kill=\(stopped.killCalls) alive=\(stopped.alive)")

    // J3. The bound expiring is its own verdict, not a cancellation.
    let expired = InstallTestChild(alive: true)
    check(installTestWait(expired, cancelled: false, deadline: 0) == .timedOut
            && expired.termCalls == 1 && !expired.alive,
          "J3: an extraction that outlives its bound returns a verdict instead of hanging",
          "term=\(expired.termCalls) alive=\(expired.alive)")

    // J4/J5. MF-7 — the late verdict. A child that dies only to SIGKILL is still the
    // cancellation that was asked for, and the escalation is what bought that answer.
    let hard = InstallTestChild(alive: true, ignoresTerm: true)
    check(installTestWait(hard, cancelled: true) == .cancelled && hard.termCalls == 1
            && hard.killCalls == 1 && !hard.alive,
          "J4: a child that ignores SIGTERM is escalated, and the cancel still wins",
          "term=\(hard.termCalls) kill=\(hard.killCalls) alive=\(hard.alive)")

    // J6. And the one that answers neither must NOT be reported as a clean cancellation.
    //     This is the row the fix is really about: `abandonPreparation` on a live writer
    //     deletes a staging tree something is still writing into, and the user is told the
    //     previous runtime is intact while a half-written helper is unlinked under it.
    let zombie = InstallTestChild(alive: true, ignoresTerm: true, ignoresKill: true)
    let zombieWait = installTestWait(zombie, cancelled: true)
    check(zombieWait == .survived && zombie.termCalls == 1 && zombie.killCalls == 1,
          "J6: a child that survives both signals is `.survived`, never `.cancelled`",
          "wait=\(zombieWait) term=\(zombie.termCalls) kill=\(zombie.killCalls)")

    // J7. A timeout whose child also refuses to die is a survival, not a timeout: the
    //     difference is whether anything is still writing under the destination.
    let stubbornExpired = InstallTestChild(alive: true, ignoresTerm: true, ignoresKill: true)
    let stubbornWait = installTestWait(stubbornExpired, cancelled: false, deadline: 0)
    check(stubbornWait == .survived,
          "J7: a timed-out extraction whose child survives is reported as survival",
          "wait=\(stubbornWait) term=\(stubbornExpired.termCalls) kill=\(stubbornExpired.killCalls)")
}

// J8–J11. The same function against the real `/usr/bin/ditto`. A FIFO with no writer is
// the deterministic hung child: `ditto` blocks in `open()` before it can look at any
// signal, so it stays running for as long as the test asks and then dies on SIGTERM.
// These rows exist because the seam above proves only that the *wait* is bounded; the
// caller's classification — which error type, whether the child was reaped, whether the
// wall clock actually stopped — is only visible through `extract`.
do {
    let fifoSupport = installTestSupport("fifo")
    let fifo = fifoSupport.appendingPathComponent("never-arrives")
    let made = installTestRun(URL(fileURLWithPath: "/usr/bin/mkfifo"), arguments: [fifo.path])
    check(made?.0 == 0, "J8-fixture: mkfifo created a source no reader will ever finish",
          made.map { "mkfifo exited \($0.0)" } ?? "mkfifo did not start")

    let timedStaging = fifoSupport.appendingPathComponent("staging-timed", isDirectory: true)
    let timedStart = Date()
    var timedError: Error?
    do {
        try AIRuntime.extract(fifo, into: timedStaging, cancelled: { false },
                              deadline: 2, softBound: 5, hardBound: 5, poll: 0.02)
    } catch {
        timedError = error
    }
    let timedElapsed = Date().timeIntervalSince(timedStart)
    if let failure = timedError as? AIRuntimeFailure {
        check(failure.code == .extract && timedElapsed < 30,
              "J8: a hung `ditto` ends as a bounded extract failure, not as a hang",
              "code=\(failure.code) elapsed=\(String(format: "%.2f", timedElapsed))s "
              + "detail=\(failure.detail ?? "nil")")
        check(!(failure.underlying is AIRuntimeLowDiskSpace) && failure.underlying == nil,
              "J9: the timeout carries no invented exit status, so the volume probe still runs",
              "underlying=\(String(describing: failure.underlying))")
    } else {
        check(false, "J8: a hung `ditto` reports an AIRuntimeFailure",
              "\(String(describing: timedError)) after \(timedElapsed)s")
        check(false, "J9: the timeout carries no invented exit status", "no failure to inspect")
    }

    let cancelStaging = fifoSupport.appendingPathComponent("staging-cancel", isDirectory: true)
    let cancelStart = Date()
    var cancelError: Error?
    do {
        try AIRuntime.extract(fifo, into: cancelStaging, cancelled: { true },
                              deadline: 60, softBound: 5, hardBound: 5, poll: 0.02)
    } catch {
        cancelError = error
    }
    check(cancelError is AIRuntimeInstallCancelled
            && Date().timeIntervalSince(cancelStart) < 30,
          "J10: a cancel pressed against a real hung `ditto` is a cancellation that returns",
          "error=\(String(describing: cancelError))")

    // J11. The untouched path: a real archive still unpacks into the same tree with the
    //      same names. Everything above is only admissible because this stays true.
    let realSource = fifoSupport.appendingPathComponent("payload", isDirectory: true)
    try? FileManager.default.createDirectory(
        at: realSource.appendingPathComponent("bin"), withIntermediateDirectories: true)
    for name in ["bin/python3", "retouch_ai_worker/__main__.py", "marker.txt"] {
        let url = realSource.appendingPathComponent(name)
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(),
                                                 withIntermediateDirectories: true)
        try? Data("x".utf8).write(to: url)
    }
    let realArchive = fifoSupport.appendingPathComponent("runtime.zip")
    let packed = installTestRun(URL(fileURLWithPath: "/usr/bin/ditto"),
                                arguments: ["-c", "-k", realSource.path, realArchive.path])
    let realStaging = fifoSupport.appendingPathComponent("staging-real", isDirectory: true)
    var realError: Error?
    do { try AIRuntime.extract(realArchive, into: realStaging) } catch { realError = error }
    let produced = installTestRelativeNames(realStaging)
    check(packed?.0 == 0 && realError == nil
            && produced == Set(["bin", "bin/python3", "retouch_ai_worker",
                                "retouch_ai_worker/__main__.py", "marker.txt"]),
          "J11: an extraction that finishes inside the bound unpacks exactly what it did before",
          "error=\(String(describing: realError)) paths=\(produced.sorted())")

    // J12. A real non-zero exit still arrives with its diagnostics: the pipe is drained
    //      while the child runs, so a `ditto` that writes a wall of stderr cannot stall
    //      the wait, and the exit status is not lost by the rewrite.
    let goneStaging = fifoSupport.appendingPathComponent("staging-gone", isDirectory: true)
    var goneError: Error?
    do {
        try AIRuntime.extract(fifoSupport.appendingPathComponent("absent.zip"),
                              into: goneStaging)
    } catch { goneError = error }
    if let failure = goneError as? AIRuntimeFailure {
        let diagnostics = failure.underlying as? AIRuntimeUnpackDiagnostics
        check(failure.code == .extract && diagnostics != nil && diagnostics?.exitStatus != 0,
              "J12: a `ditto` that exits non-zero keeps its exit status and its stderr",
              "code=\(failure.code) diagnostics=\(String(describing: diagnostics?.exitStatus)) "
              + "stderr=\(String(describing: diagnostics?.stderr.prefix(80)))")
        // The bytes are what the readability handler collects *while* the child runs, and a
        // refusal can carry the right code with an empty explanation. Asserted apart from the
        // classification so that dropping the handler — or leaving it installed and never
        // reading the rest — is a row that goes red rather than a diagnostic nobody notices.
        check(diagnostics?.stderr.isEmpty == false && failure.detail?.isEmpty == false,
              "J12: and the stderr text really arrived, so the drain-while-running path is "
              + "what filled the refusal",
              "stderrChars=\(diagnostics?.stderr.count ?? -1) "
              + "detailChars=\(failure.detail?.count ?? -1)")
    } else {
        check(false, "J12: a missing archive reports an AIRuntimeFailure",
              "\(String(describing: goneError))")
    }
    try? FileManager.default.removeItem(at: fifoSupport)
}

// J13. The transaction must actually reach the cancellable seam: the token lives on the
// install call, the extractor lives two layers below it, and the only place they meet is
// `installLocked` preferring `extractCancellable`. A wiring mistake here is invisible in
// every other row — the install still fails, still rolls back, and the user's stop
// button is silently a no-op until the unpack finishes on its own.
do {
    let seamSupport = installTestSupport("seam")
    installTestInjectLive(seamSupport)
    let seamToken = AIRuntimeInstallCancellation()
    var seamRan = false
    var plainRan = false
    var seamHooks = installTestHooks()
    seamHooks.extract = { _, staging in
        plainRan = true
        try installTestCopy(fixtureNew, into: staging)
    }
    seamHooks.extractCancellable = { _, _, cancelled in
        seamRan = true
        seamToken.cancel()
        if cancelled() { throw AIRuntimeInstallCancelled() }
    }
    var seamError: Error?
    do {
        try AIRuntime.install(archive: archiveNew, support: seamSupport,
                              hooks: seamHooks, cancellation: seamToken)
    } catch { seamError = error }
    check(seamRan && !plainRan && seamError is AIRuntimeInstallCancelled,
          "J13: the transaction prefers the cancellable extractor, so the token can reach the unpack",
          "seam=\(seamRan) plain=\(plainRan) error=\(String(describing: seamError))")
    check(installTestMarker(at: AIRuntime.installDirectory(in: seamSupport)) == "old",
          "J13: a cancel delivered inside the cancellable extractor moved nothing")
    check(!installTestHasDirectory(in: seamSupport,
                                   prefix: AIRuntime.installDirectory(in: seamSupport)
                                       .lastPathComponent + "-installing-"),
          "J13: and the staging tree of that attempt is gone")

    // J14. Compatibility control: a caller that installs only the two-argument shape —
    //      which is every existing fake, including `Tests/ModelTests.swift` — still runs,
    //      so the seam is additive rather than a new requirement.
    let fallbackSupport = installTestSupport("seam-fallback")
    installTestInjectLive(fallbackSupport)
    var fallbackHooks = installTestHooks()
    var fallbackExtracted = false
    fallbackHooks.extract = { _, staging in
        fallbackExtracted = true
        try installTestCopy(fixtureNew, into: staging)
    }
    var fallbackError: Error?
    do {
        try AIRuntime.install(archive: archiveNew, support: fallbackSupport,
                              hooks: fallbackHooks)
    } catch { fallbackError = fallbackError ?? error }
    check(fallbackExtracted && fallbackError == nil
            && installTestMarker(at: AIRuntime.installDirectory(in: fallbackSupport)) == "new",
          "J14: an install with only the two-argument extractor still installs",
          "extracted=\(fallbackExtracted) error=\(String(describing: fallbackError))")
}

// J16. Who owns the seam pair. The cancellable form has to be non-nil on a freshly built
//      hook set — that default is the production wiring, and it is the only reason the
//      cancellation token can reach the unpack without a caller remembering to install it.
//      And assigning the two-argument form has to retire it, because a caller that replaces
//      `extract` owns the step: a second, real extractor preferred above that fake does not
//      fail loudly, it unpacks the fixture with `/usr/bin/ditto`. Both rows below were the
//      regression, and neither is visible from J13/J14 — those go through `AIRuntime.install`,
//      which never carried the wiring. The transfer suite felt it instead: 16 rows turned
//      into `.extract` failures while this suite stayed green at 160 checks.
do {
    var seamDefaults = AIRuntime.InstallHooks()
    check(seamDefaults.extractCancellable != nil,
          "J16: a fresh hook set carries the cancellable extractor, so no layer must wire it",
          "extractCancellable=\(seamDefaults.extractCancellable == nil ? "nil" : "present")")
    seamDefaults.extract = { _, _ in }
    check(seamDefaults.extractCancellable == nil,
          "J16: replacing the two-argument extractor retires the cancellable default",
          "extractCancellable=\(seamDefaults.extractCancellable == nil ? "nil" : "present")")

    let anchorRoot = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let installerLines = ((try? String(contentsOf: URL(fileURLWithPath: anchorRoot)
        .appendingPathComponent("Sources/RetouchStudio/Core/AIRuntimeInstaller.swift"))) ?? "")
        .components(separatedBy: "\n")
    let installerAssignments = installerLines.enumerated()
        .compactMap { installerLines[$0.offset].contains("extractCancellable") ? $0.offset + 1 : nil }
    check(installerAssignments.isEmpty,
          "J16: the installer layer never touches the extractor seam, so it cannot outrank a fake",
          "lines=\(installerAssignments)")
    let transactionLines = ((try? String(contentsOf: URL(fileURLWithPath: anchorRoot)
        .appendingPathComponent("Sources/RetouchStudio/Core/AIRuntimeTransaction.swift"))) ?? "")
        .components(separatedBy: "\n")
    let preferAt = transactionLines.firstIndex { $0.contains("if let cancellable = hooks.extractCancellable") }
    check(preferAt != nil,
          "J16: the transaction still prefers the cancellable form when the caller supplied one",
          "prefer=\(String(describing: preferAt.map { $0 + 1 }))")
}

// J15. Source anchor for the shape the rows above cannot see: an unbounded wait put back
//      *behind* a condition still passes every behavioural row on a machine where the
//      child cooperates, so the shape itself is pinned. `extract` may wait, but only
//      through the bounded helper, and its one `waitUntilExit()` must come after it.
do {
    let root = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let runtimeLines = ((try? String(contentsOf: URL(fileURLWithPath: root)
        .appendingPathComponent("Sources/RetouchStudio/Core/AIRuntime.swift"))) ?? "")
        .components(separatedBy: "\n")
    let extractAt = runtimeLines.firstIndex { $0.contains("static func extract(_ archive: URL") }
    let waitAt = runtimeLines.firstIndex { $0.contains("let verdict = waitForExtraction(") }
    let blockedAt = runtimeLines.firstIndex { $0.contains("unzip.waitUntilExit()") }
    check(extractAt != nil && waitAt != nil && blockedAt != nil && waitAt! < blockedAt!
            && runtimeLines.filter({ $0.contains(".waitUntilExit()") }).count == 1,
          "J15: the extractor waits through the bounded helper before it waits on the child",
          "extract=\(String(describing: extractAt)) wait=\(String(describing: waitAt)) "
          + "blocking=\(String(describing: blockedAt))")
    let defaultAt = runtimeLines.firstIndex {
        $0.contains("deadline: TimeInterval = AIRuntime.extractDeadline")
    }
    let forwardedAt = runtimeLines.firstIndex { $0.contains("deadline: deadline,") }
    check(defaultAt != nil && forwardedAt != nil && defaultAt! < forwardedAt!,
          "J15: the shipped 900 s ceiling is the parameter's default and the wait is what "
          + "receives it, so no test seam can be mistaken for the production bound",
          "default=\(String(describing: defaultAt)) forward=\(String(describing: forwardedAt))")
}

// ── [RI-K] TASK R18-F / MF-3: verification happens before anything is deleted ─────────
//
// The shipped order was: take the lease, remove the previous install's backup and every
// stale staging tree, then read the archive's size and digest. So the most common real
// failure — a truncated or replaced download — cost the tree that made the *previous*
// runtime restorable, and a `removeLeftovers` that itself failed reported `.install`
// where the honest verdict was `.checksum`. Verification is a pure read, so it now runs
// first and the destructive step only on its success.
print("\n[RI] a refused archive cannot delete anything")

do {
    let orderSupport = installTestSupport("verify-order")
    installTestInjectLive(orderSupport)
    let live = AIRuntime.installDirectory(in: orderSupport)
    let stale = orderSupport.appendingPathComponent(live.lastPathComponent + "-installing-leftover")
    try? FileManager.default.createDirectory(at: stale, withIntermediateDirectories: true)
    try? Data("previous attempt".utf8)
        .write(to: stale.appendingPathComponent("marker.txt"))

    var removeCalls = 0
    var orderHooks = installTestHooks()
    orderHooks.remove = { url in
        removeCalls += 1
        try FileManager.default.removeItem(at: url)
    }
    let orderBytes = (try? Data(contentsOf: archiveNew).count) ?? 0
    let orderPackage = AIRuntime.Package(version: "test", fileName: "runtime.zip",
                                         url: URL(fileURLWithPath: "/nonexistent"),
                                         bytes: Int64(orderBytes),
                                         sha256: String(repeating: "a", count: 64))
    var orderError: Error?
    do {
        try AIRuntime.install(archive: archiveNew, support: orderSupport,
                              package: orderPackage, hooks: orderHooks)
    } catch { orderError = error }
    let failure = orderError as? AIRuntimeFailure
    check(failure?.code == .checksum,
          "K1: the mismatched archive is refused as a checksum failure",
          "\(String(describing: failure?.code)) / \(String(describing: orderError))")
    check(removeCalls == 0,
          "K2: and the refusal deleted nothing, because verification runs before the sweep",
          "removeCalls=\(removeCalls)")
    check(FileManager.default.fileExists(atPath: stale.path),
          "K3: the previous attempt's staging tree is still there for the next recovery to judge",
          stale.path)
    check(installTestMarker(at: live) == "old"
            && AIRuntime.isStructurallyValid(root: live),
          "K4: the live runtime is exactly as untouched as it was before the call")
    try? FileManager.default.removeItem(at: stale)

    // K5. The ordering itself, at the call site. K2 already fails on a revert, and this
    //     row is here for the variant that would not: a fix that keeps the call but moves
    //     it back below the sweep behind an early-return guard. The needle stops before the
    //     closing parenthesis because TASK R18-F4 gave the call a `previous:` argument; the
    //     assertion is about order, not about the argument list.
    let root = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let lines = ((try? String(contentsOf: URL(fileURLWithPath: root)
        .appendingPathComponent("Sources/RetouchStudio/Core/AIRuntimeTransaction.swift"))) ?? "")
        .components(separatedBy: "\n")
    let verifyAt = lines.firstIndex { $0.contains("verifyArchive(archive, matches: package") }
    let sweepAt = lines.firstIndex { $0.contains("try removeLeftovers(in: support, hooks: hooks)") }
    check(verifyAt != nil && sweepAt != nil && verifyAt! < sweepAt!,
          "K5: the archive is verified above the cleanup it makes unnecessary",
          "verify=\(String(describing: verifyAt)) sweep=\(String(describing: sweepAt))")
}

// ── [RI-L] TASK R18-F / MF-5: what the residue sweep is allowed to delete ─────────────
//
// A rollback that cannot restore sets the failed tree aside as
// `<runtime>-rejected-<id>`, and nothing ever read those names back: they accumulated one
// per failed attempt forever, while `hasArtifacts` answered "no artifacts" for a support
// directory whose only contents were that preserved copy. The sweep now covers both
// prefixes on one clock, keeps exactly one inspection copy, and refuses to delete anything
// whose age it cannot read. The retention number itself is an owner decision and is listed
// as such in the evidence document.
print("\n[RI] rejected trees are counted, retained, and swept on one clock")

func installTestRejected(_ support: URL, _ suffix: String,
                         age: TimeInterval) throws -> URL {
    let prefix = AIRuntime.installDirectory(in: support).lastPathComponent
    let url = support.appendingPathComponent("\(prefix)-rejected-\(suffix)")
    try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
    try Data("kept for inspection".utf8).write(to: url.appendingPathComponent("marker.txt"))
    try FileManager.default.setAttributes(
        [.modificationDate: Date().addingTimeInterval(-age)], ofItemAtPath: url.path)
    return url
}

do {
    let prefix = AIRuntime.installDirectory(in: installTestSupport("prefix-probe"))
        .lastPathComponent

    // L1–L2. The truthful answer. A directory holding only an inspection copy is not empty,
    //        and a directory holding a stranger's files is still none of this tier's business.
    let alone = installTestSupport("rejected-alone")
    _ = try? installTestRejected(alone, "only", age: 60)
    check(AIRuntimeTransaction.hasArtifacts(in: alone),
          "L1: a support directory holding only a preserved rejected tree reports artifacts",
          "\(prefix)-rejected-only")
    let foreign = installTestSupport("foreign-only")
    try? FileManager.default.createDirectory(
        at: foreign.appendingPathComponent("SomeOtherApp"), withIntermediateDirectories: true)
    check(!AIRuntimeTransaction.hasArtifacts(in: foreign),
          "L2: and a directory holding only somebody else's data still reports none")

    // L3. The sweep: two aged rejected trees go, the newest stays, an aged staging tree goes,
    //     a young staging tree stays, and an unsafe entry is neither deleted nor followed.
    let sweepSupport = installTestSupport("sweep")
    // Three rejected trees, all past the hour, at clearly different ages: only the
    // relative "newest" rule can tell them apart, so a tie could not hide in the fixture.
    let oldA = try installTestRejected(sweepSupport, "a", age: 6 * 3600)
    let oldB = try installTestRejected(sweepSupport, "b", age: 4 * 3600)
    let newest = try installTestRejected(sweepSupport, "c", age: 3_700)
    let oldStaging = sweepSupport.appendingPathComponent("\(prefix)-installing-old")
    let youngStaging = sweepSupport.appendingPathComponent("\(prefix)-installing-young")
    for stale in [oldStaging, youngStaging] {
        try FileManager.default.createDirectory(at: stale, withIntermediateDirectories: true)
    }
    try FileManager.default.setAttributes(
        [.modificationDate: Date().addingTimeInterval(-3 * 3600)],
        ofItemAtPath: oldStaging.path)
    try FileManager.default.setAttributes(
        [.modificationDate: Date().addingTimeInterval(-60)],
        ofItemAtPath: youngStaging.path)
    let outside = sweepSupport.appendingPathComponent("victim-outside")
    try FileManager.default.createDirectory(at: outside, withIntermediateDirectories: true)
    let link = sweepSupport.appendingPathComponent("\(prefix)-rejected-symlink")
    try? FileManager.default.createSymbolicLink(at: link, withDestinationURL: outside)

    var removed: [URL] = []
    var sweepHooks = installTestHooks()
    sweepHooks.remove = { url in
        removed.append(url)
        try FileManager.default.removeItem(at: url)
    }
    let sweepResult = AIRuntimeTransaction.recover(in: sweepSupport, hooks: sweepHooks)
    let names = removed.map { $0.lastPathComponent }.sorted()
    check(sweepResult.isSuccess, "L3-fixture: recovery on a markerless directory succeeded",
          sweepResult.logLine)
    check(!FileManager.default.fileExists(atPath: oldA.path)
            && !FileManager.default.fileExists(atPath: oldB.path)
            && FileManager.default.fileExists(atPath: newest.path),
          "L3: aged rejected trees are swept and the newest one is kept for inspection",
          "removed=\(names)")
    check(!FileManager.default.fileExists(atPath: oldStaging.path)
            && FileManager.default.fileExists(atPath: youngStaging.path),
          "L3: the staging rule is unchanged — old goes, young stays, on the same clock as rejected",
          "removed=\(names)")
    check(FileManager.default.fileExists(atPath: outside.path)
            && !removed.contains { $0.lastPathComponent == link.lastPathComponent },
          "L3: a rejected entry that is a symbolic link is neither deleted nor followed to its target",
          "removed=\(names)")
    check(sweepResult.warnings.contains { $0.contains("ignored unsafe rejected entry") },
          "L3: and the refusal is reported rather than swallowed",
          sweepResult.warnings.joined(separator: " | "))
    try? FileManager.default.removeItem(at: link)

    // L4. The retention promise itself: a single rejected tree, hopelessly old, is still
    //     there. "Old" is not the rule — "old, and not the one copy left" is. A sweep that
    //     deleted it would destroy the only surviving copy of a helper this build refused to
    //     roll back, which is the promise `Tests/ModelTests.swift` case M pins.
    //     The young staging tree is not part of the claim; it is what puts recovery on the
    //     mutating branch, because a directory holding nothing this tier can move is
    //     classified read-only and never reaches the sweep at all. That limitation is named
    //     in the evidence document rather than fixed here: sweeping on the read-only path
    //     would mean taking the exclusive lease at every startup.
    let keeper = installTestSupport("rejected-keeper")
    let ancient = try installTestRejected(keeper, "alone", age: 30 * 24 * 3600)
    let keeperStaging = keeper.appendingPathComponent("\(prefix)-installing-live-attempt")
    try FileManager.default.createDirectory(at: keeperStaging, withIntermediateDirectories: true)
    var keeperRemoved: [URL] = []
    var keeperHooks = installTestHooks()
    keeperHooks.remove = { url in
        keeperRemoved.append(url)
        try FileManager.default.removeItem(at: url)
    }
    let keeperResult = AIRuntimeTransaction.recover(in: keeper, hooks: keeperHooks)
    check(keeperResult.isSuccess && FileManager.default.fileExists(atPath: ancient.path)
            && keeperRemoved.isEmpty,
          "L4: one month old, on a branch that does sweep, and still the only inspection copy — kept",
          "removed=\(keeperRemoved.map { $0.lastPathComponent }) "
          + "result=\(keeperResult.logLine)")

    // L5. The age gate on its own, isolated from the newest-kept rule. L3 and L4 can both be
    //     satisfied by a sweep that keeps only the newest rejected tree and deletes every other
    //     one the moment it is not the newest: in L3 the two deleted trees are old, and in L4 the
    //     kept tree is the newest. This fixture has two rejected trees that are BOTH inside the
    //     retention window, so the only rule that can save the older of them is the age test.
    //     Without these two rows, `>= residueAgeSeconds` could be replaced by `>= 0` and the
    //     suite would stay green while an in-flight attempt lost an inspection copy.
    let young = installTestSupport("rejected-age-gate")
    let minuteOld = try installTestRejected(young, "minute-old", age: 120)
    let secondsOld = try installTestRejected(young, "thirty-seconds", age: 30)
    let gateStaging = young.appendingPathComponent("\(prefix)-installing-live")
    try FileManager.default.createDirectory(at: gateStaging, withIntermediateDirectories: true)
    var gateRemoved: [URL] = []
    var gateHooks = installTestHooks()
    gateHooks.remove = { url in
        gateRemoved.append(url)
        try FileManager.default.removeItem(at: url)
    }
    let gateResult = AIRuntimeTransaction.recover(in: young, hooks: gateHooks)
    let gateNames = gateRemoved.map { $0.lastPathComponent }
    check(FileManager.default.fileExists(atPath: minuteOld.path)
            && FileManager.default.fileExists(atPath: secondsOld.path),
          "L5: two rejected trees inside the retention window both survive, so the age test — not "
          + "only the newest-kept rule — is what protects them",
          "removed=\(gateNames) result=\(gateResult.logLine)")
    check(gateRemoved.isEmpty,
          "L5: a young rejected tree is not deleted merely because a newer one exists",
          "removed=\(gateNames)")
} catch {
    check(false, "L3-fixture: the residue fixture is writable", "\(error)")
}

// ── [RI-M] TASK R18-F4 / MF-3: a refusal records the runtime it left behind ──────────
//
// Rows K1–K5 closed the destructive half of MF-3: verification now runs above the cleanup
// it makes unnecessary. This block closes the honest-record half. `verifyArchive` threw
// `previous: .none` at both of its guards, so a refused archive on a machine that had a
// live runtime reported "there was no previous runtime" — the one claim the type's own
// documentation forbids ("The installation message must not promise a previous copy when
// there was none, or when rolling back failed", AIRuntime.swift:375). The stronger form
// the brief named — refusing a metadata-free archive outright — is blocked, not skipped:
// Tests/ModelTests.swift drives fourteen nil-package installs on purpose (5390, 5408,
// 5482, 5505, 5536, 5566, 5596, 5641, 5670, 5707, 5753, 6077) and rows A/B require the
// swap to *succeed* with no metadata, and that file is on the byte-for-byte preserve list.
// What is enforceable instead is that no production route can arrive without metadata,
// which rows M5–M7 pin as shape.
print("\n[RI] a refused archive reports the runtime it left behind")

func installTestCaptureAIRuntimeFailure(_ body: () throws -> Void) -> AIRuntimeFailure? {
    do { try body(); return nil }
    catch let failure as AIRuntimeFailure { return failure }
    catch { return nil }
}

do {
    let anchorRoot = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let archiveSize = Int64((try? Data(contentsOf: archiveNew).count) ?? 0)
    let archiveDigest = (try? AIRuntime.sha256(of: archiveNew)) ?? ""

    func declaredPackage(bytes: Int64, sha256: String) -> AIRuntime.Package {
        AIRuntime.Package(version: "test", fileName: "runtime.zip",
                          url: URL(fileURLWithPath: "/nonexistent"),
                          bytes: bytes, sha256: sha256)
    }
    // A support tree holding a live, structurally valid old runtime: the state in which a
    // refusal has something to lose, so the record must not say otherwise.
    func refusedWithLive(_ package: AIRuntime.Package) -> AIRuntimeFailure? {
        let support = installTestSupport("refusal-record")
        installTestInjectLive(support)
        return installTestCaptureAIRuntimeFailure {
            try AIRuntime.install(archive: archiveNew, support: support,
                                  package: package, hooks: installTestHooks())
        }
    }

    // M1–M2. The two guard sites, one row each, so deleting the fix at either site is a
    //        detected change rather than a passing suite.
    let sizeRefusal = refusedWithLive(declaredPackage(bytes: archiveSize + 4096,
                                                      sha256: archiveDigest))
    check(sizeRefusal?.code == .checksum && sizeRefusal?.previous == .kept,
          "M1: an archive of the wrong size is refused as a checksum failure that knows a runtime was kept",
          "code=\(String(describing: sizeRefusal?.code)) previous=\(String(describing: sizeRefusal?.previous))")
    let digestRefusal = refusedWithLive(declaredPackage(bytes: archiveSize,
                                                        sha256: String(repeating: "a", count: 64)))
    check(digestRefusal?.code == .checksum && digestRefusal?.previous == .kept,
          "M2: an archive with the wrong digest is refused by the second guard, which reports the same truth",
          "code=\(String(describing: digestRefusal?.code)) previous=\(String(describing: digestRefusal?.previous))")

    // M3. The canary: with no runtime on disk the same guard must still answer `.none`.
    //     Without this row, hardcoding `.kept` at both sites passes M1–M2.
    let bareSupport = installTestSupport("refusal-record-bare")
    let firstRefusal = installTestCaptureAIRuntimeFailure {
        try AIRuntime.install(archive: archiveNew, support: bareSupport,
                              package: declaredPackage(bytes: archiveSize + 4096,
                                                       sha256: archiveDigest),
                              hooks: installTestHooks())
    }
    // The case is spelled out because a bare `.none` here is `Optional.none`, not the
    // enum case, and would then pass on a nil failure and fail on the real answer.
    check(firstRefusal?.code == .checksum
            && firstRefusal?.previous == AIRuntimeFailure.PreviousRuntime.none,
          "M3: a first install still records that there was no previous runtime, so this is a measurement not a constant",
          "code=\(String(describing: firstRefusal?.code)) previous=\(String(describing: firstRefusal?.previous))")

    // M4. The refusal class the card shows is unchanged: the record got more honest, the
    //     taxonomy did not move.
    check(sizeRefusal.flatMap { AIRuntimeInstallFailure.classify($0).kind } == .hashMismatch
            && digestRefusal.flatMap { AIRuntimeInstallFailure.classify($0).kind } == .hashMismatch,
          "M4: both refusals still classify as a hash mismatch for the UI",
          "size=\(String(describing: sizeRefusal.flatMap { AIRuntimeInstallFailure.classify($0).kind })) "
          + "digest=\(String(describing: digestRefusal.flatMap { AIRuntimeInstallFailure.classify($0).kind }))")

    // M5–M7. Shape: the metadata-free route that shipped in production code is gone, the
    //        one production caller still threads a package, and the tier itself stays
    //        dormant.
    let runtimeText = (try? String(contentsOf: URL(fileURLWithPath: anchorRoot)
        .appendingPathComponent("Sources/RetouchStudio/Core/AIRuntime.swift"))) ?? ""
    let deadRouteLine = runtimeText.components(separatedBy: "\n")
        .firstIndex { $0.contains("static func install(archive: URL)") }
    check(!runtimeText.contains("static func install(archive: URL) throws"),
          "M5: the caller-less route that forwarded the shipped nil package is deleted",
          "declared=\(String(describing: deadRouteLine))")
    let installerText = (try? String(contentsOf: URL(fileURLWithPath: anchorRoot)
        .appendingPathComponent("Sources/RetouchStudio/Core/AIRuntimeInstaller.swift"))) ?? ""
    check(installerText.contains("package: package,"),
          "M6: the only production install call passes the package it downloaded, so metadata is never absent there",
          "")
    check(runtimeText.contains("static var package: Package? { nil }"),
          "M7: the shipped build still publishes no runtime package, so this tier stays off by default",
          "")
}

try? FileManager.default.removeItem(at: installTestRoot)

print("")
if failures.isEmpty {
    print("RUNTIME INSTALL TESTS: PASS (\(checks) checks)")
    exit(0)
} else {
    print("RUNTIME INSTALL TESTS: FAIL (\(failures.count))")
    for failure in failures { print("   - \(failure)") }
    exit(1)
}
