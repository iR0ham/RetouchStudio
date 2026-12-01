import CryptoKit
import Foundation
import StudioCore

/// The cryptographic half of the update system. The portable rules live in
/// `StudioCore.UpdatePolicy`; this file only turns base64 into keys and bytes.
enum UpdateSignature {
    /// The release key. Its private half is kept outside the repository (see
    /// Docs/UPDATE_SYSTEM.md) and never ships; losing it only means the owner
    /// has to rotate the public key in a release, not that verification can be
    /// skipped.
    static let releasePublicKey = "jMAfiu36PqtRkYbgwFWjBbKJi59q7ICX7xegXZ1gz2g="

    static func verify(descriptor: String, signatureBase64: String,
                       publicKeyBase64: String = releasePublicKey) -> Bool {
        guard let signature = Data(base64Encoded: signatureBase64),
              let rawKey = Data(base64Encoded: publicKeyBase64),
              let key = try? Curve25519.Signing.PublicKey(rawRepresentation: rawKey)
        else { return false }
        return key.isValidSignature(signature, for: Data(descriptor.utf8))
    }
}

enum UpdateVerificationError: LocalizedError, Equatable {
    case wrongSize(expected: Int, actual: Int)
    case digestMismatch(expected: String, actual: String)

    var errorDescription: String? {
        switch self {
        case .wrongSize(let expected, let actual):
            return "The downloaded update is \(actual) bytes; the signed manifest says \(expected)."
        case .digestMismatch(let expected, let actual):
            return "The downloaded update hashes to \(actual); the signed manifest says \(expected)."
        }
    }
}

enum UpdateFileCheck {
    /// Size and SHA-256 are checked against the signed artifact before anything
    /// is unpacked or moved.
    static func verify(at file: URL, artifact: UpdateArtifact,
                       fileManager: FileManager = .default) throws {
        let attributes = try fileManager.attributesOfItem(atPath: file.path)
        let size = (attributes[.size] as? NSNumber)?.intValue ?? -1
        guard size == artifact.size else {
            throw UpdateVerificationError.wrongSize(expected: artifact.size, actual: size)
        }
        let digest = try AIRuntime.sha256(of: file)
        guard digest.lowercased() == artifact.sha256.lowercased() else {
            throw UpdateVerificationError.digestMismatch(expected: artifact.sha256.lowercased(),
                                                         actual: digest.lowercased())
        }
    }
}

/// What a swap leaves behind if the process dies mid-move. The journal is
/// written before the first rename and read on the next launch, so a crash
/// between the two renames is completed or undone instead of leaving half an
/// application on disk.
///
/// `version` is what tells a future reader that this record means what the
/// three paths below mean. It is optional rather than a plain `Int` for one
/// hard reason, measured rather than assumed: Swift's synthesized decoder only
/// treats a *missing* key as absent for optional properties, so a non-optional
/// `var version: Int = 1` would make every journal written by an older build
/// fail to decode. That would convert this tier's safest state — a real,
/// recoverable interrupted swap on disk — into a refusal at launch. So "no key"
/// is read as version 1 (`recover`), and a build only refuses what it can
/// positively see it does not understand.
struct UpdateJournal: Codable, Equatable {
    var version: Int?
    var current: String
    var staged: String
    var backup: String

    init(current: String, staged: String, backup: String, version: Int? = 1) {
        self.current = current
        self.staged = staged
        self.backup = backup
        self.version = version
    }
}

/// The boundaries of an in-progress install a user can be offered a stop at.
/// Named after the sequence `UpdateController.performInstall` actually runs, in
/// the order it runs it: make the staging directory, transfer the archive and
/// validate it, unpack it, then commit the journaled rename pair. `.commit` is
/// the boundary the owner's decision of 2026-11-30 names explicitly — once the
/// first rename has begun, the required behaviour is the defined completion or
/// rollback `UpdateInstaller.swap` already implements, never an interruption.
enum UpdateInstallStage: String, CaseIterable, Equatable {
    case prepare
    case download
    case unpack
    case commit
}

/// A cancellation request the update layer can hand into work that is not on the
/// main actor. One instance belongs to one install attempt: the About panel sets
/// it, and the stage gates, the `URLSession` delegate callbacks and the `ditto`
/// poll loop read it.
///
/// `NSLock` rather than actor state on purpose. The readers are URLSession's
/// delegate queue and a synchronous process-wait loop, where an `await` is either
/// impossible or the deadlock this type exists to avoid, and `Task.isCancelled`
/// is false in a closure a delegate queue invokes outside any task context. The
/// flag is therefore the signal that survives the thread hop, with
/// `Task.isCancelled` as the second half of the predicate for structured
/// cancellation.
final class UpdateCancelFlag: @unchecked Sendable {
    private let lock = NSLock()
    private var requested = false

    /// Record the request. Idempotent and never undone: an install that has been
    /// told to stop does not resume.
    func request() {
        lock.lock()
        requested = true
        lock.unlock()
    }

    var isRequested: Bool {
        lock.lock()
        defer { lock.unlock() }
        return requested
    }
}

enum UpdateInstallError: LocalizedError, Equatable {
    case notAnApp(String)
    case missingCurrent(String)
    case parentNotWritable(String)
    case differentVolumes(String, String)
    case swapFailed(String)
    case unreadableJournal(String)
    case unrecoverableJournal(String)
    case unpackFailed(String)
    case wrongBundle(String)
    /// The user stopped the update at `stage`. Not a failure: nothing was
    /// committed and the previously installed version is still the one on disk.
    /// Carried as an error because the install sequence is a `throws` sequence,
    /// and mapped back to `UpdateController.Phase.cancelled` at its only catch.
    case cancelled(UpdateInstallStage)
    /// A cancel was requested and the staging tree would not go away. The residue
    /// is named by path because it is real bytes the user is entitled to know
    /// about, and reporting a clean cancellation over it would be the false claim
    /// the owner's decision forbids.
    case stagingResidue(String)
    /// The launch-time recovery could not put a bundle back. Distinct from
    /// `unrecoverableJournal`, which means the journal names nothing that exists:
    /// here the bundles are there and the move itself failed, so the journal is
    /// kept for the next launch instead of being deleted over a restore that did
    /// not happen.
    case restoreFailed(String)

    var errorDescription: String? {
        switch self {
        case .notAnApp(let path): return "\(path) is not an application bundle."
        case .missingCurrent(let path): return "The installed application is missing at \(path)."
        case .parentNotWritable(let path):
            return "\(path) is not writable; move the application somewhere writable or install it manually."
        case .differentVolumes(let a, let b):
            return "\(a) and \(b) are on different volumes; a safe atomic swap is impossible."
        case .swapFailed(let reason): return "The update could not be swapped in: \(reason)"
        case .unreadableJournal(let path): return "The update journal at \(path) is unreadable."
        case .unrecoverableJournal(let path):
            return "The update journal at \(path) refers to missing bundles. Reinstall from the release DMG."
        case .unpackFailed(let reason): return "The update archive could not be unpacked: \(reason)"
        case .wrongBundle(let reason): return "The unpacked application is not the expected release: \(reason)"
        // Diagnostic English, like every sibling above: the user-facing sentence
        // for a cancellation is `L10n.updateCancelled`, which the About panel
        // resolves bilingually from `Phase.cancelled`. This text is what a log or
        // an `NSError` description would carry.
        case .cancelled(let stage):
            return "The update was cancelled during the \(stage.rawValue) stage; nothing was installed."
        case .stagingResidue(let path):
            return "The update was cancelled, but staging data remains at \(path). Remove it to reclaim the space."
        case .restoreFailed(let path):
            return "The previous version could not be restored at \(path). Reinstall from the release DMG."
        }
    }
}

enum UpdateRecovery: Equatable {
    /// No journal: nothing was interrupted.
    case none
    /// The new bundle is in place; a leftover backup was removed.
    case completed
    /// The old bundle is back in place.
    case rolledBack
    /// Nothing had moved yet; the journal was removed.
    case cleared
}

enum UpdateInstaller {
    /// The newest journal layout this build can interpret. Writing a higher
    /// number here without the matching reader is the mistake this constant
    /// exists to make visible: `recover` refuses anything above it rather than
    /// guessing, so a bump here is a deliberate, reviewable act.
    static let highestInterpretableJournalVersion = 1

    /// Puts a record's bytes on stable storage before the operations those bytes
    /// exist to make recoverable begin.
    ///
    /// `.atomic` only promises a reader never sees a half-written file. On a dirty
    /// shutdown the first rename can reach the directory while the journal is
    /// still in the drive's cache, and the next launch then finds a moved bundle
    /// and no record of why — the exact state `recover` cannot reconstruct. So
    /// the file is flushed and the directory that names it is flushed too, which
    /// is the same discipline `AIRuntimeTransaction.writeRecord` already pays for
    /// its own marker.
    ///
    /// Failure is swallowed on purpose. The record is already written, the swap is
    /// correct with it only in the cache, and refusing a working update because a
    /// volume will not answer `fsync` on directories — which network and fuse
    /// mounts commonly do not — would be the worse product. The conservative
    /// alternative (a hard refusal) is recorded as an owner decision item.
    private static func makeDurable(_ url: URL) {
        let file = open(url.path, O_RDONLY | O_NOFOLLOW)
        if file >= 0 {
            fsync(file)
            close(file)
        }
        let directory = open(url.deletingLastPathComponent().path, O_RDONLY)
        if directory >= 0 {
            fsync(directory)
            close(directory)
        }
    }

    static func isApplicationBundle(_ url: URL, fileManager: FileManager = .default) -> Bool {
        url.pathExtension.lowercased() == "app"
            && fileManager.fileExists(atPath: url.appendingPathComponent("Contents/Info.plist").path)
    }

    /// Unpacks a verified `zip` and returns its single `.app`. A bundle with
    /// another identifier or version is refused even when its signature and
    /// hash are valid: the manifest names the release, the payload must be it.
    ///
    /// `cancelled` is polled around the extraction, not only before it: `ditto` is
    /// a child process this tier started, and a user who asked to stop is entitled
    /// to have it stopped rather than to watch it finish writing a payload that is
    /// then thrown away. The default keeps every existing call site, including
    /// `Tests/EngineTests.swift`, behaving as it did before this parameter existed.
    static func unpack(archive: URL, into workspace: URL,
                       expectedVersion: String, bundleIdentifier: String,
                       fileManager: FileManager = .default,
                       cancelled: @escaping @Sendable () -> Bool = { false }) throws -> URL {
        try? fileManager.removeItem(at: workspace)
        try fileManager.createDirectory(at: workspace, withIntermediateDirectories: true)
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        // A downloaded archive carries `com.apple.quarantine`, and ditto copies
        // that flag onto every file it writes. The swapped-in bundle would then
        // be a quarantined, ad-hoc-signed application, which Gatekeeper and AMFI
        // treat as an unreviewed download the moment it relaunches. `--noqtn`
        // unpacks without carrying the flag across; it does not change what is
        // extracted, or the signature, size or SHA-256 checks around it — those
        // all run on the archive before this call.
        process.arguments = ["-x", "-k", "--noqtn", archive.path, workspace.path]
        do { try process.run() } catch {
            // `redact` even though the payload is a Foundation error: this is the one
            // place the tier surfaces a string it did not compose, and `ditto`'s launch
            // failure can echo the argument vector — which contains both the staging
            // path and, through the archive argument, a path the caller chose.
            throw UpdateInstallError.unpackFailed(UpdateRedaction.redact(in: error.localizedDescription))
        }
        // Polled, not `waitUntilExit()`. The child is extraction work this tier
        // started on the user's behalf, and an uninterrupted `ditto` over a release
        // archive is the longest single step of the install (measured on this
        // machine with the shipped binary: about 1.5 s for a payload of a few
        // thousand files, and unbounded for a real one). Waiting it out would make
        // the `.unpack` gate a claim about a moment that had already passed.
        //
        // The sleep is a 20 ms poll on the caller's thread, which is the same class
        // of blocking `waitUntilExit()` already did — and this function only ever
        // runs off the main actor, from the detached install task, so the panel
        // keeps painting while it spins. `terminate()` is SIGTERM to a process that
        // is only ever writing inside the staging directory, so a half-written
        // payload is thrown away with that directory rather than becoming a
        // partially installed bundle: the atomic step is `swap`, and it has not
        // started here.
        let extractionEnds = Date().addingTimeInterval(unpackDeadline)
        while process.isRunning && Date() < extractionEnds {
            if cancelled() {
                process.terminate()
                // Reaped before the refusal is raised, not after it: a `ditto` still
                // writing while the caller deletes the staging directory can make the
                // removal fail with the directory non-empty, which would turn an
                // honest cancellation into a residue fault. One signal is not enough
                // to claim the child is gone, and neither is a wait with no bound:
                // `reapExtraction` escalates and always answers.
                try reapExtraction(process, why: "was asked to stop")
                throw UpdateInstallError.cancelled(.unpack)
            }
            Thread.sleep(forTimeInterval: 0.02)
        }
        if process.isRunning {
            // Only the bound can let the loop fall through here; a child that finished
            // leaves through the condition. The stop is bounded and the refusal follows
            // whether or not the signals took, because an extraction abandoned halfway
            // has already told us it is not going to produce the payload. This is the
            // residual's whole user-visible symptom: the unbounded `waitUntilExit()`
            // this replaces left the install thread parked, so `phase` never resolved
            // and the panel kept painting "installing" over a payload that would never
            // arrive. Now it resolves in at most two `reapDeadline`s.
            try reapExtraction(process, why: "outlived \(Int(unpackDeadline))s of extraction")
            throw UpdateInstallError.unpackFailed("ditto did not finish unpacking within \(Int(unpackDeadline))s")
        }
        process.waitUntilExit()
        guard process.terminationStatus == 0 else {
            throw UpdateInstallError.unpackFailed("ditto exited \(process.terminationStatus)")
        }
        let contents = (try? fileManager.contentsOfDirectory(at: workspace,
                                                             includingPropertiesForKeys: nil))?
            .filter { $0.pathExtension.lowercased() == "app" } ?? []
        guard contents.count == 1, let app = contents.first,
              isApplicationBundle(app, fileManager: fileManager) else {
            throw UpdateInstallError.wrongBundle("the archive does not contain exactly one application")
        }
        let infoPath = app.appendingPathComponent("Contents/Info.plist")
        let info = (try? Data(contentsOf: infoPath))
            .flatMap { try? PropertyListSerialization.propertyList(from: $0, format: nil) }
            as? [String: Any]
        guard let info else { throw UpdateInstallError.wrongBundle("unreadable Info.plist") }
        // Both refusals below quote a value the archive chose. `redact(in:)` returns
        // a sentence with no `://` in it byte-for-byte unchanged, so a real bundle id
        // and a real version still read exactly as they did; what cannot reach the
        // panel any more is a plist whose identifier is itself a URL with a query,
        // which `errorDescription` (`:169`) used to splice into the disclosure verbatim.
        if !bundleIdentifier.isEmpty,
           (info["CFBundleIdentifier"] as? String) != bundleIdentifier {
            throw UpdateInstallError.wrongBundle(UpdateRedaction.redact(in: "bundle identifier \(info["CFBundleIdentifier"] ?? "missing")"))
        }
        guard (info["CFBundleShortVersionString"] as? String) == expectedVersion else {
            throw UpdateInstallError.wrongBundle(UpdateRedaction.redact(in: "version \(info["CFBundleShortVersionString"] ?? "missing"), expected \(expectedVersion)"))
        }
        return app
    }

    /// Whether an error that reached the install path means "the user stopped
    /// this" rather than "this went wrong". Four shapes can say it: structured
    /// cancellation of the enclosing `Task` (`CancellationError`), a cooperative
    /// abort raised inside this tier (`UpdateDownloadError.cancelled` or
    /// `UpdateInstallError.cancelled`), and a transport cancellation surfaced by
    /// URLSession as `URLError(.cancelled)`.
    ///
    /// This is the function that decides whether an attempt becomes
    /// `Phase.cancelled` or `Phase.failed`, so it is the function that has to be
    /// right for the owner's "cancellation is not a failure" requirement to mean
    /// anything on screen. It lives on `UpdateInstaller`, beside the stages it
    /// classifies, and `UpdateController` delegates to it rather than keeping its
    /// own copy of the list.
    static func isCancellation(_ error: Error) -> Bool {
        if error is CancellationError { return true }
        if let refusal = error as? UpdateDownloadError, refusal == .cancelled { return true }
        if let refusal = error as? UpdateInstallError, case .cancelled = refusal { return true }
        // URLSession does not raise `CancellationError`; it finishes the task with
        // `URLError(Code.cancelled)`. Without this clause a stop that the transport
        // noticed before this tier did would surface as a fault on the About panel,
        // which is precisely the "cancellation became an error" case the owner's
        // decision of 2026-11-30 rules out.
        if let transport = error as? URLError, transport.code == .cancelled { return true }
        return false
    }

    /// Remove a staging path and prove it went.
    ///
    /// Checked on purpose. `try? FileManager.default.removeItem` is what this tier
    /// used to do at every cleanup site, which is fine for a best-effort tidy and
    /// wrong for a cancellation claim: if the removal fails, the user is told the
    /// update was cancelled and nothing was installed while a staging archive or a
    /// half-unpacked payload is still on disk. So the removal is attempted, the
    /// path is re-checked, and a survivor is reported as
    /// `UpdateInstallError.stagingResidue`.
    static func discardStaging(at url: URL,
                              fileManager: FileManager = .default) throws {
        guard fileManager.fileExists(atPath: url.path) else { return }
        do {
            try fileManager.removeItem(at: url)
        } catch {
            // The error's own text can name a path this tier did not choose (a
            // symlink target, for instance), so the reported payload is the path
            // argument — the only thing the user can act on.
            throw UpdateInstallError.stagingResidue(url.path)
        }
        // A removal that reports success while leaving the directory behind is the
        // case the re-check exists for; it has been observed with a read-only child
        // on other tiers, and claiming a clean cancellation over surviving bytes is
        // the false statement this function was written to prevent.
        guard !fileManager.fileExists(atPath: url.path) else {
            throw UpdateInstallError.stagingResidue(url.path)
        }
    }

    /// Moves `stagedApp` over `currentApp` with a journal and a backup. The
    /// replacement must sit on the same volume; anything else would turn the
    /// final rename into a copy that can be interrupted halfway.
    static func swap(stagedApp: URL, over currentApp: URL, journalURL: URL,
                     fileManager: FileManager = .default) throws {
        guard isApplicationBundle(stagedApp, fileManager: fileManager) else {
            throw UpdateInstallError.notAnApp(stagedApp.path)
        }
        guard isApplicationBundle(currentApp, fileManager: fileManager) else {
            throw UpdateInstallError.missingCurrent(currentApp.path)
        }
        let parent = currentApp.deletingLastPathComponent()
        guard fileManager.isWritableFile(atPath: parent.path) else {
            throw UpdateInstallError.parentNotWritable(parent.path)
        }
        guard sameVolume(stagedApp, currentApp) else {
            throw UpdateInstallError.differentVolumes(stagedApp.path, currentApp.path)
        }

        let backup = parent.appendingPathComponent(".\(currentApp.lastPathComponent).backup-\(UUID().uuidString)")
        let journal = UpdateJournal(current: currentApp.path, staged: stagedApp.path,
                                    backup: backup.path)
        try JSONEncoder().encode(journal).write(to: journalURL, options: .atomic)
        // Flushed before the first rename, not after it: see `makeDurable`.
        makeDurable(journalURL)

        do {
            try fileManager.moveItem(at: currentApp, to: backup)
        } catch {
            try? fileManager.removeItem(at: journalURL)
            // Scrubbed, not echoed: the rename has two arguments and a Foundation
            // error can quote either as a `file:` URL, and a second-layer refusal
            // that reaches the panel must not be the one layer that skips the rule.
            throw UpdateInstallError.swapFailed(UpdateRedaction.redact(in: error.localizedDescription))
        }
        do {
            try fileManager.moveItem(at: stagedApp, to: currentApp)
        } catch {
            // The rollback below may itself have failed, and its text is the second
            // half of this refusal's payload. Same rule as the site above: whatever
            // Foundation quotes here, no URL-shaped token survives to the panel.
            if (try? fileManager.moveItem(at: backup, to: currentApp)) != nil {
                try? fileManager.removeItem(at: journalURL)
                throw UpdateInstallError.swapFailed(UpdateRedaction.redact(in: error.localizedDescription))
            }
            // The restore failed too, so this is the one swap outcome where nothing
            // may be tidied up: `current` does not exist and the only copy of the
            // previous bundle sits under a dotted name no other code looks for. The
            // journal is therefore the sole record that an install was interrupted
            // here at all — deleting it, as the shipped code did on the way out, made
            // `recover` short-circuit on the absent file (`:389`) and report `.none`
            // over a volume holding no application bundle. That is a self-inflicted
            // uninstall whose only symptom is a double-click that does nothing.
            //
            // Keeping it turns the state into one `recover` can finish: with the staged
            // bundle still present the promotion completes (`:409`), otherwise the
            // backup moves back (`:423`) and the journal clears itself. The refusal
            // names the half that failed, using the case `recover` already raises for
            // the same condition, so no new user-visible sentence class is introduced.
            throw UpdateInstallError.restoreFailed(currentApp.path)
        }
        try? fileManager.removeItem(at: backup)
        try? fileManager.removeItem(at: journalURL)
    }

    /// Called on launch. Decides from what exists on disk, not from a stored
    /// phase, so a journal written by an older build is still interpretable.
    @discardableResult
    static func recover(journalURL: URL, fileManager: FileManager = .default) throws -> UpdateRecovery {
        guard fileManager.fileExists(atPath: journalURL.path) else { return .none }
        guard let data = try? Data(contentsOf: journalURL),
              let journal = try? JSONDecoder().decode(UpdateJournal.self, from: data)
        else { throw UpdateInstallError.unreadableJournal(journalURL.path) }

        // Inertness, in the direction that matters: a record naming a layout this
        // build has never heard of must be refused *and kept*, not decoded into
        // whatever the old field names happen to match. Silently reading a v2
        // journal would let this build delete a record it does not understand and
        // report a clean launch over half an application. Absent means version 1,
        // which is the whole back-compat promise above.
        guard (journal.version ?? 1) <= UpdateInstaller.highestInterpretableJournalVersion else {
            throw UpdateInstallError.unreadableJournal(journalURL.path)
        }

        let current = URL(fileURLWithPath: journal.current)
        let staged = URL(fileURLWithPath: journal.staged)
        let backup = URL(fileURLWithPath: journal.backup)
        let hasCurrent = fileManager.fileExists(atPath: current.path)
        let hasStaged = fileManager.fileExists(atPath: staged.path)
        let hasBackup = fileManager.fileExists(atPath: backup.path)
        let removeJournal = { try? fileManager.removeItem(at: journalURL) }

        if hasCurrent && hasBackup {
            // The new bundle is in place; the backup is a leftover.
            try? fileManager.removeItem(at: backup)
            removeJournal()
            return .completed
        }
        if !hasCurrent && hasBackup {
            if hasStaged {
                do {
                    try fileManager.moveItem(at: staged, to: current)
                    try? fileManager.removeItem(at: backup)
                    removeJournal()
                    return .completed
                } catch {
                    // Deliberately not re-raised: a staged bundle that will not promote
                    // leaves the old one untouched, and restoring it is the other half of
                    // the same transaction. What matters is that the fallback below is
                    // checked, so this branch cannot end with nothing installed and no
                    // record of it.
                }
            }
            do {
                try fileManager.moveItem(at: backup, to: current)
            } catch {
                // The one place in this tier where deleting the journal would destroy
                // the only evidence of the interrupted install: the old bundle is still
                // sitting at `backup`, `current` does not exist, and the previous
                // `try? moveItem` + unconditional `removeJournal()` reported
                // `.rolledBack` over a restore that had not happened. So the journal is
                // kept — the next launch reaches this same branch and tries again — and
                // the failure is raised instead of being converted into a state the
                // filesystem does not show.
                throw UpdateInstallError.restoreFailed(current.path)
            }
            removeJournal()
            return .rolledBack
        }
        if hasCurrent && !hasBackup {
            // Either the swap never started or it finished and the backup was
            // already removed. The installed bundle is whole either way.
            removeJournal()
            return .cleared
        }
        throw UpdateInstallError.unrecoverableJournal(journalURL.path)
    }

    private static func sameVolume(_ a: URL, _ b: URL) -> Bool {
        func identifier(_ url: URL) -> Any? {
            try? url.resourceValues(forKeys: [.volumeIdentifierKey]).volumeIdentifier
        }
        guard let left = identifier(a), let right = identifier(b) else { return false }
        return String(describing: left) == String(describing: right)
    }

    /// Longest extraction this tier will wait for. `unpack`'s own comment records the
    /// measurement — about 1.5 s for a payload of a few thousand files on this machine —
    /// so this is not a throughput budget. It is the point past which the install must
    /// stop implying that it might still succeed. A `ditto` that finishes inside the
    /// bound behaves exactly as it did before the bound existed.
    static let unpackDeadline: TimeInterval = 900

    /// Longest wait for a single stop signal to take effect. The number only exists
    /// because `Process.terminate()` is SIGTERM, which a child is free to ignore.
    /// Measured here before it was written: a `/bin/sh` child trapping TERM kept
    /// `isRunning == true` through an unbounded wait, while `kill(pid, SIGKILL)`
    /// returned 0 and `isRunning` went false inside one poll interval.
    static let reapDeadline: TimeInterval = 60

    /// The reap's poll interval, deliberately the same as the extraction loop's so the
    /// wait is never coarser than the code that depends on it.
    static let reapPoll: TimeInterval = 0.02

    /// What happened to a child this tier asked to stop.
    enum UpdateChildOutcome: Equatable {
        /// SIGTERM took it. The ordinary case.
        case terminated
        /// SIGTERM was ignored and SIGKILL took it. The child is gone, but this tier
        /// had to break its own process to be entitled to say so.
        case forceKilled
        /// Neither signal took it inside its bound. Callers must refuse: a live writer
        /// under the staging tree forbids every clean claim made below it.
        case survived
    }

    /// Stops a child and proves it is gone, or reports that it could not.
    ///
    /// The three primitives arrive as closures rather than as a `Process` so every
    /// branch is reachable from the headless suite without leaving a stubborn real
    /// process behind: `.survived` in particular cannot be produced deterministically
    /// by any signal this tier is allowed to send a test child. `isRunning` is polled,
    /// never assumed.
    static func reapBounded(isRunning: () -> Bool,
                            terminate: () -> Void,
                            forceKill: () -> Void,
                            softBound: TimeInterval,
                            hardBound: TimeInterval,
                            poll: TimeInterval) -> UpdateChildOutcome {
        func gone(before deadline: Date) -> Bool {
            while isRunning() && Date() < deadline { Thread.sleep(forTimeInterval: poll) }
            return !isRunning()
        }
        terminate()
        if gone(before: Date().addingTimeInterval(softBound)) { return .terminated }
        forceKill()
        if gone(before: Date().addingTimeInterval(hardBound)) { return .forceKilled }
        return .survived
    }

    /// `Process`-shaped wrapper around the seam: it supplies the SIGKILL that
    /// Foundation does not expose. `kill`'s return value is ignored on purpose — the
    /// verdict is whether the child is still running, and a failure that means
    /// "already gone" is a success as far as this function is concerned.
    private static func stop(_ process: Process,
                             softBound: TimeInterval,
                             hardBound: TimeInterval) -> UpdateChildOutcome {
        reapBounded(isRunning: { process.isRunning },
                    terminate: { process.terminate() },
                    forceKill: { kill(process.processIdentifier, SIGKILL) },
                    softBound: softBound,
                    hardBound: hardBound,
                    poll: reapPoll)
    }

    /// Turns a reap verdict into the refusal it entitles the caller to raise, as a value.
    ///
    /// `reapBounded` is already testable through closures for the same reason: the branch
    /// where no signal works cannot be produced deterministically against a real child. That
    /// seam stops at the verdict, so the consequence of the verdict — the one place a live
    /// writer under the staging tree is turned into a refusal — would otherwise be reachable
    /// from the headless suite only by leaving a stubborn process behind. Returning the error
    /// instead of throwing it makes `.survived` → refusal, and the two non-refusals → nil,
    /// ordinary data.
    static func extractionRefusal(_ outcome: UpdateChildOutcome,
                                  why: String) -> UpdateInstallError? {
        guard case .survived = outcome else { return nil }
        return .unpackFailed(
            "ditto \(why) and survived SIGTERM and SIGKILL (\(Int(reapDeadline))s each)")
    }

    /// Turns "the extraction child would not stop" into a refusal this tier already
    /// owns. No new `UpdateInstallError` case: `unpackFailed` is what the callers'
    /// cleanup paths already know how to render, and the residue rules downstream are
    /// the same whether ditto refused a signal or never finished.
    ///
    /// Returns only when the child is gone, which is what makes the `waitUntilExit()`
    /// below it safe: that call is the unbounded wait this slice exists to remove, and
    /// it is now reachable solely for a process Foundation has already reaped.
    private static func reapExtraction(_ process: Process, why: String) throws {
        guard let refusal = extractionRefusal(
            stop(process, softBound: reapDeadline, hardBound: reapDeadline), why: why)
        else { return }
        throw refusal
    }
}

/// The single owner of URL disclosure in the update layer.
///
/// Order of the project (SEC-HYGIENE round 13, TASK #256, owner decision written
/// 2026-11-30): *"Never include the complete signed URL in rejection messages,
/// logs, or user-visible diagnostics. Redact query parameters and any tokens or
/// credentials. Safe host/path information may be retained where useful."* That
/// decision retired the exception `UpdateRedirectPolicy.decision` used to
/// document for its own downgrade refusal, so this type is now the only place
/// that decides what a URL looks like on its way to a human.
///
/// The rule is structural, never textual: a quoted URL keeps its scheme, host,
/// optional port and path **as it appeared on the wire**, and loses its query,
/// fragment and userinfo. Nothing is searched for by name, so a path segment
/// literally called `token` survives while a query whose value contains the word
/// `token`, an encoded `@` (`%40`), or an entire nested URL is discarded with the
/// rest of the query. Credentials are dropped twice over: `URL.user` and
/// `URL.password` are not copied into the rebuilt string, and a rebuilt value
/// that still carries an `@` is not quoted at all.
///
/// Idempotent by construction. A URL with nothing to strip is echoed verbatim, so
/// the texts that were already safe — `file:///etc/hosts`,
/// `ftp://release.example/b`, `cdn.evil/x.zip` — keep their exact pinned shape
/// when they pass through here a second time.
enum UpdateRedaction {
    /// What a refusal says when it cannot name the location safely at all. The
    /// absence is the disclosure; the value is never echoed as a fallback.
    static let unreadable = "an unreadable URL"

    /// A parsed URL, as far as it may be quoted.
    static func subject(_ url: URL) -> String {
        let carriesSecret = url.user != nil || url.password != nil
            || url.query != nil || url.fragment != nil || authorityCarriesAt(url)
        guard carriesSecret else {
            // Nothing to strip. Echoing the original keeps every refusal text that
            // was already safe byte-identical; a value without a scheme is not a
            // location anyone can act on, so it is not echoed at all.
            guard let scheme = url.scheme?.lowercased(), !scheme.isEmpty else {
                return unreadable
            }
            return url.absoluteString
        }
        guard let scheme = url.scheme?.lowercased(), !scheme.isEmpty else {
            return unreadable
        }
        let rebuilt: String
        if let host = url.host, !host.isEmpty {
            var head = "\(scheme)://\(host)"
            if let port = url.port { head += ":\(port)" }
            rebuilt = head + url.modelRedirectPath
        } else {
            // Hostless (file:, or an authority Foundation could not read): the path
            // is the only useful half, and only if it is not itself credentials. The
            // "//" is preserved exactly when the original carried one, so a
            // query-bearing `file:///etc/hosts?token=…` renders the same text the
            // query-free form always did instead of a second, near-identical
            // spelling. A hostless URL with nothing but "/" says nothing an operator
            // could act on, so it stays unquoted, as before.
            let path = url.modelRedirectPath
            let hadAuthority = url.absoluteString.lowercased().hasPrefix("\(scheme)://")
            if hadAuthority {
                rebuilt = "\(scheme)://\(path)"
            } else {
                rebuilt = path == "/" ? "" : "\(scheme):\(path)"
            }
        }
        return rebuilt.isEmpty || rebuilt.contains("@") ? unreadable : rebuilt
    }

    /// A URL that never parsed — the manifest's `url` field, an Info.plist feed
    /// entry. An unparseable string is disclosed as unreadable, never as itself.
    static func subject(_ raw: String) -> String {
        guard !raw.isEmpty, let url = URL(string: raw) else { return unreadable }
        return subject(url)
    }

    /// The shape `UpdateRedirectPolicy` has always quoted in a policy refusal:
    /// host and wire path, no scheme. Kept as its own entry point because the
    /// sentence it feeds already names the scheme as the thing that went wrong.
    static func hostPath(_ url: URL?) -> String {
        guard let url, let host = url.host, !host.isEmpty else {
            return "an unreadable Location"
        }
        return "\(host)\(url.modelRedirectPath)"
    }

    /// Free-form text that may embed a URL — an error's own `localizedDescription`
    /// on its way to the About panel. Each whitespace- or quote-delimited token
    /// that carries a scheme separator is replaced by its redacted subject; the
    /// rest of the sentence is untouched, so a refusal that names no URL reads
    /// exactly as it did.
    ///
    /// This is the belt to the throw sites' braces: the guards at
    /// `UpdateController.fetch` and `UpdateDownloader.download` redact at the
    /// source, and everything that reaches a label through `checkOutcome` or
    /// `performInstall` — including errors this tier does not own, such as a
    /// decoder failure or a URLSession transport error whose user info names the
    /// request URL — is scrubbed again here before it can be displayed.
    static func redact(in text: String) -> String {
        guard text.contains("://") else { return text }
        var output = ""
        var token = ""
        func flush(_ terminator: Character?) {
            if token.contains("://") {
                output += subject(token)
            } else {
                output += token
            }
            if let terminator { output.append(terminator) }
            token = ""
        }
        for character in text {
            if " \t\n\r\u{0}\"'<>,;()[]".contains(character) {
                flush(character)
            } else {
                token.append(character)
            }
        }
        flush(nil)
        return output
    }

    /// `URL.user` reports nil for some authorities that still carry credentials
    /// (an empty `user=` is the case that motivated the same check in
    /// `ModelCatalogEntry.isAllowedRedirectTarget`), so the raw authority is
    /// consulted too. At signs in a path or query are ordinary data; this looks at
    /// the authority only.
    private static func authorityCarriesAt(_ url: URL) -> Bool {
        let absolute = url.absoluteString
        guard let separator = absolute.range(of: "://") else { return false }
        let authority = absolute[separator.upperBound...].prefix { !"/?#".contains($0) }
        return authority.contains("@")
    }
}

enum UpdateDownloadError: LocalizedError, Equatable {
    case insecureURL(String)
    case badResponse(Int)
    case redirectedToInsecureURL(String)
    case redirectOffPolicy(String)
    case tooManyRedirects(Int)
    case tooLarge(Int)
    case emptyDownload
    /// The user stopped the transfer. Kept distinct from every refusal above so a
    /// cancellation is never rendered as a fault: no feed, host, byte count or
    /// token is named, because the reason for the stop is the user's own.
    case cancelled
    /// A cancelled transfer left staging bytes at this path. The residue is
    /// reported rather than hidden, so an honest cancellation cannot be claimed
    /// over bytes that survived the cleanup.
    case residueSurvived(String)

    var errorDescription: String? {
        switch self {
        // Every payload below is already a redacted subject at its throw site. The
        // `UpdateRedaction.redact` wrapper is the second gate, so a caller that
        // hands one of these cases a raw signed URL — a future site, or a test
        // replaying an old journal — still cannot put a token on a label.
        case .insecureURL(let url):
            return "The update URL is not HTTPS: \(UpdateRedaction.redact(in: url))"
        case .badResponse(let status): return "The update download returned HTTP \(status)."
        case .redirectedToInsecureURL(let url):
            return "The update download was redirected to \(UpdateRedaction.redact(in: url))."
        // The subject of a policy refusal is host + wire path only, never the
        // raw Location: the same reasoning as `ModelRedirectHop.display`, a
        // redirect target's query can be a signed token and its userinfo can
        // carry credentials, and this text reaches the About panel.
        case .redirectOffPolicy(let subject):
            return "The update download refused a redirect outside the release policy: "
                + "\(UpdateRedaction.redact(in: subject))."
        case .tooManyRedirects(let budget):
            return "The update download followed more than \(budget) redirects; it was stopped."
        case .tooLarge(let limit):
            return "The update is larger than the signed \(limit)-byte artifact; the download was stopped."
        case .emptyDownload: return "The update download finished without writing a file."
        // The two cancellation refusals name nothing at all. A stop is the user's
        // own decision, so there is no host, token or byte count to disclose, and
        // the residue case carries a local staging path this tier created — never a
        // URL — so it cannot smuggle a signed query into the About panel.
        case .cancelled: return "The update download was cancelled before it completed."
        case .residueSurvived(let path):
            return "The cancelled update download left staging bytes at \(path). Remove that folder to reclaim the space."
        }
    }
}

/// Where one followed-or-refused redirect landed. Kept apart from the delegate
/// so every clause can be driven by a test without a network, exactly the way
/// `ModelDownloadTransfer.redirectDecision` is (the docstring at
/// `ModelStore.swift` says it plainly: "kept apart from the delegate so a test
/// can drive every clause").
enum UpdateRedirectOutcome: Equatable {
    case follow(URL)
    case refuse(UpdateDownloadError)
}

/// The redirect policy of the update download. Before this existed the gate in
/// `BoundedDownload` was scheme-only: any HTTPS host was admitted at every hop,
/// which is strictly looser than the model downloader, whose catalog binds
/// host and path class, counts hops, and admits nothing when its list is
/// absent. This policy closes that gap on the update path with the same shape:
///
/// * the anchor is the artifact URL's own host — the one host the Ed25519
///   signature already covers (`UpdatePolicy.descriptor` carries `url=`), so
///   binding to it adds no new trust the manifest has not already signed;
/// * a documented Info.plist list (`RSUpdateRedirectHosts` /
///   `RSUpdateRedirectHost`) may add release hosts — for example a CDN the
///   owner puts in front of the artifact. An absent or malformed entry admits
///   nothing: fail-closed, as in `ModelCatalog.redirectAllowList`;
/// * a hop budget mirrors `ModelDownloadTransfer.maxRedirectHops`;
/// * refusals disclose host + path only, never the raw Location.
///
/// Severity bound, because the shipping build never runs this code:
/// `Resources/Info.plist` declares no feed key, `performCheck()` stops at the
/// empty-feed guard, and `release.yml` mints no manifest, so the whole update
/// network path is unactivated until the owner configures a feed and starts
/// signing (see the dated addendum in `Docs/UPDATE_SYSTEM.md`).
enum UpdateRedirectPolicy {
    /// Redirects one artifact download may follow. Each hop is re-admitted
    /// against the same rules, so a chain cannot launder a disallowed host.
    static let maxRedirectHops = 3
    /// Only these statuses are redirects this client follows — the same
    /// whitelist the model downloader enforces (`ModelStore.swift:1131`).
    static let redirectStatuses: [Int] = [301, 302, 303, 307, 308]

    /// The extra hosts Info.plist permits a redirect to land on. Both list and
    /// single forms are accepted, mirroring `RSUpdateFeedURLs`/`RSUpdateFeedURL`.
    /// Anything that is not a bare host is dropped rather than guessed, so a
    /// typo in the plist widens nothing.
    static func configuredHosts(from info: [String: Any]) -> [String] {
        let listed = info["RSUpdateRedirectHosts"] as? [String] ?? []
        let single = info["RSUpdateRedirectHost"] as? String
        return (listed + (single.map { [$0] } ?? [])).compactMap(normalizeHost)
    }

    /// One candidate host, or nil when it is not a bare host. Lowercasing
    /// matches the case-insensitive comparison at admission time; a value
    /// carrying a scheme, a port, a path, credentials, whitespace or a control
    /// character is a configuration mistake, and the safe reading of a mistake
    /// is "admits nothing".
    static func normalizeHost(_ raw: String) -> String? {
        let host = raw.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !host.isEmpty,
              !host.contains("@"), !host.contains(":"),
              !host.contains("/"), !host.contains("\\"),
              !host.contains(" "),
              host.rangeOfCharacter(from: .controlCharacters) == nil else { return nil }
        return host
    }

    /// The feed list from an Info.plist dictionary. This is the previous body
    /// of `UpdateController.feedURLs`, moved verbatim so a headless test can
    /// drive it without a bundle; the https filter is the policy.
    static func feedURLs(from info: [String: Any]) -> [URL] {
        let listed = info["RSUpdateFeedURLs"] as? [String] ?? []
        let single = info["RSUpdateFeedURL"] as? String
        return (listed + (single.map { [$0] } ?? []))
            .compactMap(URL.init(string:))
            .filter { $0.scheme?.lowercased() == "https" }
    }

    /// Host + path of a parsed target, the only form a refusal may quote. When
    /// even that cannot be read the message says so without echoing the value.
    /// The decision itself is `UpdateRedaction`'s, so one type owns every URL that
    /// leaves this tier; this wrapper only preserves the name the policy sentences
    /// and their pinned texts already use.
    static func boundedSubject(_ url: URL?) -> String {
        UpdateRedaction.hostPath(url)
    }

    /// Decide one proposed hop. Order mirrors `ModelStore.swift:1128-1186`:
    /// status whitelist, hop budget before anything is parsed, Location
    /// presence, resolution against the responding URL, wire-path safety,
    /// scheme, target shape, then host binding. Every clause fails closed.
    static func decision(statusCode: Int, location: String?, responseURL: URL?,
                         initialHost: String?, hopsUsed: Int,
                         extraHosts: [String], allowLocalHTTP: Bool) -> UpdateRedirectOutcome {
        guard redirectStatuses.contains(statusCode) else {
            return .refuse(.redirectOffPolicy("HTTP \(statusCode) is not a redirect this client follows"))
        }
        guard hopsUsed < maxRedirectHops else {
            return .refuse(.tooManyRedirects(maxRedirectHops))
        }
        guard let raw = location?.trimmingCharacters(in: .whitespacesAndNewlines),
              !raw.isEmpty else {
            return .refuse(.redirectOffPolicy("a redirect with no Location"))
        }
        guard raw.hasSafeRawModelRedirectPath else {
            return .refuse(.redirectOffPolicy("a Location with an unsafe path"))
        }
        guard let base = responseURL,
              let target = URL(string: raw, relativeTo: base)?.absoluteURL else {
            return .refuse(.redirectOffPolicy("a Location that does not resolve"))
        }
        let scheme = target.scheme?.lowercased() ?? ""
        let schemeAllowed = scheme == "https"
            || (allowLocalHTTP && scheme == "http" && ModelCatalogEntry.isLoopback(target))
        guard schemeAllowed else {
            // The downgrade keeps its own error case — it is the one refusal whose
            // subject is a scheme, not a policy list — but not its own disclosure
            // rule. Until 2026-11-30 this clause quoted `target.absoluteString`
            // and documented the reason: the operator wants to see which mirror
            // downgraded. A mirror's redirect target is a signed URL, so that
            // sentence put a live token on the About panel to explain a scheme.
            // The owner refused the exception (TASK #256), and the useful half of
            // the answer — `http://host/wire/path`, which is exactly which mirror —
            // is what `UpdateRedaction.subject` still names.
            return .refuse(.redirectedToInsecureURL(UpdateRedaction.subject(target)))
        }
        guard ModelCatalogEntry.isAllowedRedirectTarget(target, allowLocalHTTP: allowLocalHTTP) else {
            return .refuse(.redirectOffPolicy("\(boundedSubject(target)) leaves the allowed port or URL shape"))
        }
        // Host binding: the artifact's own signed host first, then the
        // configured release hosts. A missing initial host means nothing can be
        // on-policy, which is the fail-closed reading of a malformed manifest.
        guard let host = target.host, !host.isEmpty, let initialHost, !initialHost.isEmpty,
              host.caseInsensitiveCompare(initialHost) == .orderedSame
                || extraHosts.contains(where: { $0.caseInsensitiveCompare(host) == .orderedSame })
        else {
            return .refuse(.redirectOffPolicy("\(boundedSubject(target)) is not the signed release host"))
        }
        return .follow(target)
    }
}

/// Streams the artifact to disk and stops the transfer as soon as it passes the
/// signed byte count. The signature is only checked after the download, so an
/// unbounded transfer would let a hostile feed fill the disk before being
/// refused.
private final class BoundedDownload: NSObject, URLSessionDownloadDelegate, @unchecked Sendable {
    private let artifact: UpdateArtifact
    private let staged: URL
    private let initialHost: String?
    private let extraHosts: [String]
    private let allowLocalHTTP: Bool
    private let cancelled: @Sendable () -> Bool
    private let lock = NSLock()
    private var continuation: CheckedContinuation<URLResponse, Error>?
    private var finished = false
    /// The in-flight task, kept so a cancellation asked for on another thread can
    /// reach it. Before this existed the delegate never held the task at all —
    /// `session.downloadTask(with:).resume()` discarded it — so the only way this
    /// transfer could stop was the byte cap or the session being invalidated.
    private var task: URLSessionDownloadTask?
    /// A result that arrived before anyone was waiting for one. `onCancel` and the
    /// delegate can both beat the `withCheckedThrowingContinuation` body to the
    /// punch, and dropping their result would leave the await parked forever.
    private var pendingResult: Result<URLResponse, Error>?
    /// Redirects already followed. Counted here, not inferred, so the budget is
    /// the client's own assertion instead of URLSession's undocumented default.
    private var hops = 0

    init(artifact: UpdateArtifact, staged: URL, initialHost: String?,
         extraHosts: [String], allowLocalHTTP: Bool,
         cancelled: @escaping @Sendable () -> Bool = { false }) {
        self.artifact = artifact
        self.cancelled = cancelled
        self.staged = staged
        self.initialHost = initialHost
        self.extraHosts = extraHosts
        self.allowLocalHTTP = allowLocalHTTP
    }

    func run(session: URLSession, url: URL) async throws -> URLResponse {
        let request = URLRequest(url: url, timeoutInterval: 60)
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { continuation in
                lock.lock()
                // A stop can be asked for before this body ever runs — the handler's
                // `onCancel` fires on the cancelling thread the moment the task is
                // already cancelled. That result was parked in `pendingResult`; it is
                // delivered here and never overwritten, because resuming the
                // continuation twice is undefined and resuming it never is a hang.
                if finished {
                    let parked = pendingResult ?? .failure(UpdateDownloadError.cancelled)
                    pendingResult = nil
                    lock.unlock()
                    continuation.resume(with: parked)
                    return
                }
                self.continuation = continuation
                let transfer = session.downloadTask(with: request)
                // Held, not discarded: this is the only handle by which a stop asked
                // for on another thread can reach a transfer in flight.
                self.task = transfer
                lock.unlock()
                // No `cancelled()` poll here on purpose. `UpdateDownloader.download`
                // already refuses before it builds this object, so a stop asked for up
                // front never reaches a socket; re-asking at the last instant would
                // only move the refusal one line later and make the *transfer-time*
                // stop — the case this whole path exists for — unaddressable from a
                // schedule.
                transfer.resume()
            }
        } onCancel: {
            lock.lock()
            let transfer = task
            lock.unlock()
            // Both halves are needed. `cancel()` is what actually stops the socket —
            // the delegate's progress callbacks only notice the request, and if the
            // body is already complete nothing else will call them again. `finish` is
            // what turns the stop into this tier's own refusal instead of the
            // `URLError(.cancelled)` the transport would otherwise report.
            transfer?.cancel()
            finish(.failure(UpdateDownloadError.cancelled))
        }
    }

    private func finish(_ result: Result<URLResponse, Error>) {
        lock.lock()
        guard !finished else { lock.unlock(); return }
        finished = true
        let waiting = continuation
        continuation = nil
        if waiting == nil { pendingResult = result }
        lock.unlock()
        guard let waiting else { return }
        switch result {
        case .success(let response): waiting.resume(returning: response)
        case .failure(let error): waiting.resume(throwing: error)
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        lock.lock()
        let used = hops
        lock.unlock()
        // The decision re-derives the target from the response's own Location
        // and the responding URL instead of trusting the pre-resolved request,
        // exactly as the model transfer does, so resolution quirks cannot put a
        // different URL in front of the policy than the one that is followed.
        let outcome = UpdateRedirectPolicy.decision(
            statusCode: response.statusCode,
            location: response.value(forHTTPHeaderField: "Location"),
            responseURL: response.url,
            initialHost: initialHost,
            hopsUsed: used,
            extraHosts: extraHosts,
            allowLocalHTTP: allowLocalHTTP)
        switch outcome {
        case .refuse(let error):
            finish(.failure(error))
            completionHandler(nil)
        case .follow(let target):
            lock.lock()
            hops += 1
            lock.unlock()
            var follow = request
            follow.url = target
            completionHandler(follow)
        }
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask,
                    didWriteData bytesWritten: Int64, totalBytesWritten: Int64,
                    totalBytesExpectedToWrite: Int64) {
        // Order matters: the byte cap is the security control and gets first refusal,
        // so a hostile over-sized body is still reported as `tooLarge` even if a stop
        // was asked for on the same callback.
        if totalBytesWritten > Int64(artifact.size) {
            downloadTask.cancel()
            finish(.failure(UpdateDownloadError.tooLarge(artifact.size)))
            return
        }
        // This is the only delegate callback that runs while a body is arriving, so it
        // is the only place a stop can be noticed *during* the transfer rather than
        // after it. Without it the tier's cancellation points are all boundaries, and
        // a user who clicks stop on a slow mirror waits for the whole artifact.
        if cancelled() {
            downloadTask.cancel()
            finish(.failure(UpdateDownloadError.cancelled))
        }
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask,
                    didFinishDownloadingTo location: URL) {
        // The body is finished but the staged file does not exist yet, so a stop that
        // lands here still costs nothing: refusing now leaves no `.part` behind, which
        // is what makes the cancellation claim about the filesystem true rather than a
        // statement about a returned enum.
        if cancelled() {
            downloadTask.cancel()
            finish(.failure(UpdateDownloadError.cancelled))
            return
        }
        if let http = downloadTask.response as? HTTPURLResponse, http.statusCode != 200 {
            finish(.failure(UpdateDownloadError.badResponse(http.statusCode)))
            return
        }
        guard let response = downloadTask.response else {
            finish(.failure(UpdateDownloadError.emptyDownload))
            return
        }
        do {
            try? FileManager.default.removeItem(at: staged)
            try FileManager.default.moveItem(at: location, to: staged)
            finish(.success(response))
        } catch {
            finish(.failure(error))
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    didCompleteWithError error: Error?) {
        if let error {
            finish(.failure(error))
        } else {
            finish(.failure(UpdateDownloadError.emptyDownload))
        }
    }
}

enum UpdateDownloader {
    /// The update path's only `URLSession` construction site (SEC-HYGIENE F-A,
    /// dated 2026-11-28). The configuration has to be ephemeral: a redirect
    /// answer, a cookie, or a client certificate that outlives one attempt
    /// could satisfy a later `willPerformHTTPRedirection` admission from
    /// process state instead of from the signed manifest, which is the one
    /// decision this type exists to make. It is a factory rather than an
    /// inline literal so `Tests/UpdateNetworkTests.swift` section [8] can
    /// assert that isolation on the real object the downloader builds instead
    /// of re-reading the source. Measured on this machine (macOS 27.2,
    /// arm64 CLT Foundation): an ephemeral configuration reports PRIVATE
    /// non-nil cache/cookie/credential storages, not the process-wide
    /// `URLCache.shared` family and not `nil`, so object identity is the
    /// observable, and `nil` is accepted too because that is the documented
    /// reading and equally isolated.
    static func makeDownloadSession(delegate: URLSessionDelegate) -> URLSession {
        URLSession(configuration: .ephemeral, delegate: delegate, delegateQueue: nil)
    }
    /// Downloads through HTTPS only, admits a redirect only when
    /// `UpdateRedirectPolicy` does (scheme, shape, hop budget, and the host the
    /// signed manifest names or the configured release hosts), stops a transfer
    /// that passes the signed byte count, and does not hand the file back until
    /// size and SHA-256 match the signed manifest.
    ///
    /// `allowLocalHTTP` is the loopback-only test seam, identical in intent to
    /// `ModelStore.allowLocalHTTP`: production call sites never pass it, and it
    /// admits nothing beyond 127.0.0.1/localhost on plain HTTP. `redirectHosts`
    /// overrides the Info.plist release-host list for the same reason; nil
    /// reads the bundle, which is where a real deployment configures it.
    ///
    /// `cancelled` is the cooperative stop the owner approved on 2026-11-30. It is
    /// polled where the transfer can still be undone: on the delegate's progress
    /// callbacks, between the transfer and the digest, and after the digest. The
    /// default `{ false }` keeps every existing call site — including the whole of
    /// `Tests/UpdateNetworkTests.swift` section [5] and the model-download-free
    /// production path — behaving exactly as before.
    static func download(_ artifact: UpdateArtifact, to destination: URL,
                         allowLocalHTTP: Bool = false,
                         redirectHosts: [String]? = nil,
                         cancelled: @escaping @Sendable () -> Bool = { false }) async throws {
        guard ModelCatalogEntry.isAllowedSource(artifact.url,
                                                allowLocalHTTP: allowLocalHTTP),
              let url = URL(string: artifact.url) else {
            // The manifest's `url` is the signed string itself: an XET-style
            // release URL is one long query parameter of credentials. It is
            // redacted before it becomes a message, and nothing here writes it
            // anywhere else — this tier has no logger, and the refusal's text is
            // the only output it produces.
            throw UpdateDownloadError.insecureURL(UpdateRedaction.subject(artifact.url))
        }
        let hosts = redirectHosts
            ?? UpdateRedirectPolicy.configuredHosts(from: Bundle.main.infoDictionary ?? [:])
        let staged = destination.appendingPathExtension("part")
        try? FileManager.default.removeItem(at: staged)
        // Asked before the session exists, so a stop that was already wanted when the
        // caller entered this function costs no socket and writes no byte. It sits
        // after the scheme admission on purpose: a cancellation must never become a way
        // around a security check, so a manifest that names a plain-HTTP artifact is
        // still refused as an unsafe URL even while the user is cancelling.
        if cancelled() { throw UpdateDownloadError.cancelled }
        let collector = BoundedDownload(artifact: artifact, staged: staged,
                                        initialHost: url.host?.lowercased(),
                                        extraHosts: hosts,
                                        allowLocalHTTP: allowLocalHTTP,
                                        cancelled: cancelled)
        let session = makeDownloadSession(delegate: collector)
        defer { session.finishTasksAndInvalidate() }
        do {
            _ = try await collector.run(session: session, url: url)
        } catch {
            // An ordinary failure leaves the staged `.part` exactly as section [5]
            // pins it — that byte is the resume evidence and this tier does not
            // destroy it. A stop is the opposite claim: the user asked for nothing to
            // survive, so the staging bytes go first and only a removal that actually
            // failed is reported as residue.
            if UpdateInstaller.isCancellation(error) { try refuseCancelled(staged: staged) }
            throw error
        }
        // Polled again, between the transfer and the digest: `verify` reads the whole
        // file, and a stop that arrived while the last chunk was in flight has to be
        // honoured before more work is spent on it.
        if cancelled() { try refuseCancelled(staged: staged) }
        try UpdateFileCheck.verify(at: staged, artifact: artifact)
        // And once more after it, before the promotion. Past this line the artifact is
        // about to become the file the installer reads, so the last refusal point is
        // here — the commit itself has no stop, by the owner's decision.
        if cancelled() { try refuseCancelled(staged: staged) }
        try? FileManager.default.removeItem(at: destination)
        try FileManager.default.moveItem(at: staged, to: destination)
    }

    /// Never returns: clears the staging bytes of a cancelled transfer and raises the
    /// cancellation, or raises the residue the clear could not remove. Shared by the
    /// three refusal points above so a stop cannot be swallowed by whichever one of
    /// them happens to fire.
    private static func refuseCancelled(staged: URL) throws -> Never {
        do {
            try UpdateInstaller.discardStaging(at: staged)
        } catch {
            throw UpdateDownloadError.residueSurvived(staged.path)
        }
        throw UpdateDownloadError.cancelled
    }
}
