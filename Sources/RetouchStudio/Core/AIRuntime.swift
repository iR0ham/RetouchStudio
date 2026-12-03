import CryptoKit
import Foundation

/// The optional local-AI runtime. A light release ships the editor alone and
/// fetches a protocol-v2 archive only when the owner asks for AI.
///
/// The official protocol-v2 package is not published yet. No URL, size or
/// checksum is invented here, and nothing falls back to the older `AI/runtime`
/// directory: until a real package is released and validated, the download path
/// stays disabled (`package == nil`) and a previously installed legacy runtime
/// is never read.
enum AIRuntime {

    struct Package: Equatable {
        let version: String
        let fileName: String
        let url: URL
        let bytes: Int64
        let sha256: String
        let protocolVersion: Int

        init(version: String, fileName: String, url: URL, bytes: Int64,
             sha256: String, protocolVersion: Int = HelperRegistry.protocolVersion) {
            self.version = version
            self.fileName = fileName
            self.url = url
            self.bytes = bytes
            self.sha256 = sha256
            self.protocolVersion = protocolVersion
        }

        var hashPrefix: String {
            String(sha256.prefix(16)) + "…"
        }
    }

    /// No official protocol-v2 runtime has been published. Fabricating its
    /// metadata would enable a download the app cannot verify, so this stays
    /// nil and the UI reports the runtime as unavailable.
    static var package: Package? { nil }

    static var installDirectory: URL {
        installDirectory(in: AIWorker.runtimeSupportDirectory)
    }

    static func installDirectory(in support: URL) -> URL {
        support.appendingPathComponent("protocol-v2", isDirectory: true)
    }

    static func backupDirectory(in support: URL) -> URL {
        support.appendingPathComponent("protocol-v2-backup", isDirectory: true)
    }

    /// A cheap layout check for display and for deciding whether any runtime
    /// exists. It never grants trust to the downloaded runtime; selection and
    /// transaction recovery use the functional contract.
    static var isStructurallyInstalled: Bool {
        package != nil && isStructurallyValid(root: installDirectory)
    }

    static func isStructurallyValid(root: URL) -> Bool {
        AIRuntimeValidation.structural(root: root).ok
    }

    /// The filesystem steps installation uses. Tests replace one of these to
    /// fail at a specific point; production uses the real file system.
    struct InstallHooks {
        /// The unpack step in the shape every existing fake installs. Assigning it also
        /// retires `extractCancellable`, and that is what the observer is for: a caller
        /// that replaces this seam owns the step, so the transaction must not run a
        /// second, real extractor above the fake it was handed. The failure mode is not
        /// hypothetical — the first version of this pair preferred the cancellable form
        /// whenever it was non-nil, so the installer's production wiring outranked
        /// `Tests/RuntimeTransferTests.swift` and 16 install rows began unpacking an
        /// 18-byte text fixture with the real `/usr/bin/ditto`.
        var extract: (URL, URL) throws -> Void = { archive, staging in
            try AIRuntime.extract(archive, into: staging)
        } {
            didSet { extractCancellable = nil }
        }
        /// The cancellation-aware form of the step above, and the reason it is a
        /// second seam rather than a wider `extract`: `extract`'s two-argument shape
        /// is what every existing fake in `Tests/ModelTests.swift` installs, and it
        /// cannot carry the token without breaking them. It is non-nil by default, which
        /// is what lets the token reach the unpack without any caller having to remember
        /// to install it — a stop pressed during a multi-minute unpack is noticed while
        /// it is still worth noticing, before the first destructive move — and it is
        /// exactly as bounded as `extract`, because both forms call the same function.
        /// Overriding `extract` above hands the step back to the two-argument form.
        var extractCancellable: ((URL, URL, () -> Bool) throws -> Void)? = {
            archive, staging, cancelled in
            try AIRuntime.extract(archive, into: staging, cancelled: cancelled)
        }
        var move: (URL, URL) throws -> Void = { source, destination in
            try FileManager.default.moveItem(at: source, to: destination)
        }
        var remove: (URL) throws -> Void = { url in
            try FileManager.default.removeItem(at: url)
        }
        var validateStructure: (URL) -> RuntimeValidationReport = { root in
            AIRuntimeValidation.structural(root: root)
        }
        var validateRuntime: (URL) throws -> RuntimeValidationReport = { root in
            AIRuntimeValidation.functional(root: root)
        }
        var checkpoint: (RuntimeInstallCheckpoint) throws -> Void = { _ in }
        /// How the failed-unpack path re-probes the destination volume.
        /// Production reads the same capacity the installer's gates read; a
        /// test replaces it to model a volume that answers 0 or nothing.
        var probeCapacity: (URL) -> Int64? = AIRuntimeDiskPreflight.availableCapacity
        /// Runs under the transaction lock before any file is touched. The app
        /// uses it to stop a running helper that still reads the old runtime.
        var beforeInstall: () throws -> Void = {}
    }

    static func sha256(of file: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: file)
        defer { try? handle.close() }
        var hasher = SHA256()
        while let chunk = try handle.read(upToCount: 4 << 20), !chunk.isEmpty {
            hasher.update(data: chunk)
        }
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    /// Installs through the durable transaction: staging is validated first,
    /// the previous runtime stays reachable as a backup until the new one has
    /// passed the full functional contract, and only a committed record allows
    /// the backup to be deleted.
    ///
    /// `package` is the identity the archive was downloaded as, and the size and digest
    /// check it makes possible is the only thing standing between a replaced download
    /// and the install directory. The default stays nil because
    /// `Tests/ModelTests.swift` drives fourteen installs that way to pin unrelated
    /// transaction behaviour — but no production route uses it: the installer threads the
    /// `AIRuntime.Package` it downloaded and verified, and the one caller-less convenience
    /// that used to forward the shipped nil package was deleted rather than kept as a
    /// shortcut around the check.
    static func install(archive: URL, support: URL, package: Package? = nil,
                        hooks: InstallHooks = InstallHooks(),
                        cancellation: AIRuntimeInstallCancellation? = nil,
                        lockTimeout: TimeInterval = RuntimeTransactionLock.defaultTimeout,
                        usageTimeout: TimeInterval = 10) throws {
        try AIRuntimeTransaction.install(archive: archive, support: support,
                                         package: package, hooks: hooks,
                                         cancellation: cancellation,
                                         lockTimeout: lockTimeout,
                                         usageTimeout: usageTimeout)
    }

    /// Finishes or undoes an interrupted installation. The result is explicit:
    /// a failure is never reported as a completed recovery.
    @discardableResult
    static func recoverInterruptedInstall(in support: URL = AIWorker.runtimeSupportDirectory,
                                          hooks: InstallHooks = InstallHooks(),
                                          lockTimeout: TimeInterval = RuntimeTransactionLock.defaultTimeout,
                                          usageTimeout: TimeInterval = 10)
        -> AIRuntimeRecoveryResult {
        AIRuntimeTransaction.recover(in: support, hooks: hooks,
                                     lockTimeout: lockTimeout,
                                     usageTimeout: usageTimeout)
    }

    /// How long this tier will let `/usr/bin/ditto` run before it stops implying the
    /// install may still finish. Not a throughput budget: a protocol-v2 payload is a
    /// few hundred MB and a healthy unpack of it takes well under a minute on the
    /// slowest supported disk, so the bound only ever fires on a child that is
    /// wedged — a stalled network-mounted volume, an archive that makes `ditto`
    /// loop. The app tier already refuses on exactly this shape
    /// (`UpdateInstaller.unpackDeadline`), and a runtime install that hung forever
    /// was the one place left where the download sheet could never leave.
    ///
    /// An unpack that finishes inside the bound behaves byte-for-byte as it did
    /// before the bound existed: the same arguments, the same diagnostics, the same
    /// success return.
    static let extractDeadline: TimeInterval = 900

    /// How long each of the two signals is given to take the child, and how often
    /// the tier looks. Both mirror the app tier: `ditto` is not a process that
    /// traps anything in practice, so one bound for both signals keeps the worst
    /// case — a child that answers neither — at twice this value rather than an
    /// unbounded `waitUntilExit()`.
    static let reapDeadline: TimeInterval = 60
    static let reapPoll: TimeInterval = 0.02

    /// The result of waiting for the extractor, as data rather than as a throw, so
    /// every branch — including the child that survived both signals — is reachable
    /// from the headless suite without leaving a stubborn real process behind.
    enum ExtractionWait: Equatable {
        /// `ditto` exited on its own. Its status is the verdict.
        case finished
        /// The token was set while it ran. The child is gone.
        case cancelled
        /// The bound expired. The child is gone.
        case timedOut
        /// Neither signal took it. Nothing below this point may claim the tree is
        /// clean, and the answer must not be dressed up as a cancellation.
        case survived
    }

    /// Waits for a running extractor, stops it as soon as waiting is no longer what
    /// the caller asked for, and returns only once the child is provably gone — except
    /// in the `.survived` case, which is the one the caller must refuse on.
    ///
    /// Separated from `extract` for the same reason the app tier separated its own
    /// reap: the "no signal worked" branch cannot be produced deterministically
    /// against a real child, so it has to be a function of closures. A cancellation
    /// that arrives *while* the child is dying is still a cancellation; only a child
    /// no signal takes changes the verdict, because then the staging tree has a live
    /// writer in it and "the user stopped this" would be a lie.
    static func waitForExtraction(isRunning: () -> Bool,
                                  terminate: () -> Void,
                                  forceKill: () -> Void,
                                  cancelled: () -> Bool,
                                  deadline: TimeInterval,
                                  softBound: TimeInterval,
                                  hardBound: TimeInterval,
                                  poll: TimeInterval) -> ExtractionWait {
        let endsAt = Date().addingTimeInterval(deadline)
        var stoppedFor: ExtractionWait?
        while isRunning() {
            if cancelled() { stoppedFor = .cancelled; break }
            if Date() >= endsAt { stoppedFor = .timedOut; break }
            Thread.sleep(forTimeInterval: poll)
        }
        guard let reason = stoppedFor else { return .finished }
        // Either way the child is stopped before anything is claimed about the tree it
        // was writing: a cancellation that leaves a live `ditto` unpacking into staging
        // turns "abandoned" into a half-written runtime nobody owns.
        let outcome = UpdateInstaller.reapBounded(isRunning: isRunning,
                                                 terminate: terminate,
                                                 forceKill: forceKill,
                                                 softBound: softBound,
                                                 hardBound: hardBound,
                                                 poll: poll)
        if case .survived = outcome { return .survived }
        return reason
    }

    /// Unpacks `archive` into `staging` with the shipped `/usr/bin/ditto` call, and
    /// refuses rather than waiting forever.
    ///
    /// Every bound below is a parameter with the production value as its default, and
    /// the reason is evidence, not flexibility: "a hung `ditto` ends in a classified
    /// failure, not a hang" cannot be shown against the real 900 s ceiling in a suite,
    /// and it must not be shown against a fake child either, because then nothing in the
    /// shipped function would have been exercised. Passing a short deadline makes the
    /// same code reach the same branch against the same real process.
    static func extract(_ archive: URL, into staging: URL,
                        cancelled: () -> Bool = { false },
                        deadline: TimeInterval = AIRuntime.extractDeadline,
                        softBound: TimeInterval = AIRuntime.reapDeadline,
                        hardBound: TimeInterval = AIRuntime.reapDeadline,
                        poll: TimeInterval = AIRuntime.reapPoll) throws {
        let unzip = Process()
        unzip.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
        // A downloaded archive carries `com.apple.quarantine`, and ditto copies
        // that flag onto every file it writes. A quarantined ad-hoc-signed
        // interpreter is killed by AMFI the moment the functional probe runs it,
        // so the runtime would install "successfully" and never start. `--noqtn`
        // unpacks without carrying the flag across; it does not change what is
        // extracted, or any hash, containment or validation check.
        unzip.arguments = ["-x", "-k", "--noqtn", archive.path, staging.path]
        // ditto says why it stopped on stderr, and a destination that filled up
        // is only visible there. The pipe is drained *as it fills*, not only once
        // at the end: the original single `readDataToEndOfFile()` before the wait
        // could not be used from a loop that has to keep checking on the child, and
        // a pipe nobody is reading is how a chatty `ditto` stalls a `waitUntilExit()`
        // that this function no longer performs.
        let errors = Pipe()
        unzip.standardError = errors
        let collected = StderrBox()
        let reader = errors.fileHandleForReading
        // Cleared on every way out, including the throws below: the handler retains
        // its block, and a handler left installed on a handle nobody waits for is a
        // queue entry that outlives the install attempt.
        defer { reader.readabilityHandler = nil }
        reader.readabilityHandler = { handle in
            let chunk = handle.availableData
            if !chunk.isEmpty { collected.append(chunk) }
        }
        try unzip.run()
        // The real `Process`, wrapped in the same three primitives the seam takes, so
        // the shipped path and the tested path are the same code. Foundation gives
        // SIGTERM; `kill` supplies the SIGKILL it does not, and its return value is
        // ignored on purpose — the verdict is whether the child is still running, and
        // a failure that means "already gone" is a success here.
        let verdict = waitForExtraction(isRunning: { unzip.isRunning },
                                        terminate: { unzip.terminate() },
                                        forceKill: { kill(unzip.processIdentifier, SIGKILL) },
                                        cancelled: cancelled,
                                        deadline: deadline,
                                        softBound: softBound,
                                        hardBound: hardBound,
                                        poll: poll)
        switch verdict {
        case .survived, .timedOut:
            // A live writer under the staging tree, or an unpack this tier has stopped
            // believing in. Neither may be reported as a cancellation, and neither
            // carries a `terminationStatus`: the child either never exited or is still
            // running, so the number would be a fabrication. `underlying` is left nil
            // deliberately — that is the shape `unpackFailure` re-probes the destination
            // volume for, so a `ditto` hung on a full disk still ends in the disk answer.
            let stderr = collected.text.trimmingCharacters(in: .whitespacesAndNewlines)
            let why = verdict == .survived
                ? "ditto outlived \(Int(hardBound))s of SIGTERM and SIGKILL"
                : "ditto outlived \(Int(deadline))s of extraction"
            throw AIRuntimeFailure(code: .extract,
                                   detail: stderr.isEmpty ? why : "\(why): \(stderr)")
        case .cancelled:
            // The child is gone (a `.survived` reap would have replaced the verdict
            // above), so the staging tree is safe to abandon and the ordinary
            // cancellation path — `abandonPreparation`, not a retryable failure — is
            // what the caller's catch arms already expect.
            throw AIRuntimeInstallCancelled()
        case .finished:
            break
        }
        // Only a child that has exited can leave its pipe to drain to EOF; reading to
        // end of file against a live process is the stall this rewrite exists to avoid.
        reader.readabilityHandler = nil
        if !unzip.isRunning { collected.append(reader.readDataToEndOfFile()) }
        unzip.waitUntilExit()
        guard unzip.terminationStatus == 0 else {
            let stderr = collected.text
            throw AIRuntimeFailure(
                code: .extract,
                detail: stderr.isEmpty ? nil : stderr.trimmingCharacters(
                    in: .whitespacesAndNewlines),
                underlying: AIRuntimeUnpackDiagnostics(
                    exitStatus: unzip.terminationStatus, stderr: stderr))
        }
    }

    /// The bytes a `ditto` wrote to stderr while it ran, collected off the pipe's
    /// own queue.
    final class StderrBox: @unchecked Sendable {
        private let lock = NSLock()
        private var bytes = Data()

        func append(_ chunk: Data) {
            lock.lock()
            bytes.append(chunk)
            lock.unlock()
        }

        var text: String {
            lock.lock()
            defer { lock.unlock() }
            return String(decoding: bytes, as: UTF8.self)
        }
    }
}

enum RuntimeInstallCheckpoint: String {
    case beforeBackupMove
    case afterBackupMove
    case afterLiveMove
    case beforeCommit
    case afterCommit
    case duringRollback
}

/// Tests throw this from a checkpoint to model a process that died before it
/// could run rollback. Production code never throws it.
struct SimulatedRuntimeCrash: Error {}

struct AIRuntimeFailure: LocalizedError {
    enum Kind: Equatable {
        case extract
        case checksum
        case install
        case validation
        case recovery
        case busy
    }

    /// What happened to the runtime that was installed before this attempt.
    /// The installation message must not promise a previous copy when there
    /// was none, or when rolling back failed.
    enum PreviousRuntime: Equatable {
        case kept
        case none
        case lost
        case preserved
    }

    let code: Kind
    var previous: PreviousRuntime
    var detail: String?
    /// The system error this failure wrapped, when one exists. Classification
    /// reads it to keep a full disk a disk problem instead of blaming the
    /// archive that could not be unpacked.
    var underlying: Error?

    init(code: Kind, previous: PreviousRuntime = .none, detail: String? = nil,
         underlying: Error? = nil) {
        self.code = code
        self.previous = previous
        self.detail = detail
        self.underlying = underlying
    }

    var errorDescription: String? {
        switch code {
        case .checksum: return L10n.current.aiRuntimeChecksumFailed
        case .extract: return L10n.current.aiRuntimeExtractFailed
        case .recovery: return L10n.current.aiRuntimeRecoveryFailed
        case .busy: return L10n.current.aiRuntimeBusy
        case .install, .validation:
            switch previous {
            case .kept: return L10n.current.aiRuntimeInstallFailed
            case .none: return L10n.current.aiRuntimeInstallFailedNothing
            case .lost: return L10n.current.aiRuntimeInstallFailedRollback
            case .preserved: return L10n.current.aiRuntimeInstallFailedPreserved
            }
        }
    }
}

/// What `/usr/bin/ditto` said about an unpack that failed.
///
/// The text is kept verbatim because the lines disagree with each other: a
/// destination that fills up mid-expansion produces
/// `ditto: <path>: No space left on device` followed by
/// `ditto: Couldn't read pkzip signature.` (measured on a real bounded HFS+
/// volume). The second line alone reads as a corrupt archive, which is the
/// wrong answer and an invitation to retry the same file forever.
struct AIRuntimeUnpackDiagnostics: Error, Equatable, CustomStringConvertible {
    let exitStatus: Int32
    let stderr: String

    /// The phrase ditto writes for ENOSPC (the `strerror` text). Matched
    /// case-insensitively so a localised system message cannot hide it.
    static let outOfSpacePhrase = "No space left on device"

    var isOutOfSpace: Bool {
        stderr.range(of: Self.outOfSpacePhrase, options: .caseInsensitive) != nil
    }

    var description: String {
        "ditto exited \(exitStatus): "
            + stderr.trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

/// The destination volume was at or under the unpack safety margin when an
/// unpack failed. Attached after the failure from a fresh capacity probe, so a
/// volume that lost its last space while ditto was writing still ends in the
/// disk answer even when ditto's own message names something else. A probe
/// that cannot answer produces no such error: judgement is withheld instead.
struct AIRuntimeLowDiskSpace: Error, Equatable {
    let freeBytes: Int64
    let marginBytes: Int64
}
