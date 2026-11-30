import AppKit
import Combine
import Foundation
import StudioCore

/// The user-facing update flow: check a signed manifest, download only after
/// hash and signature verification, unpack, swap, and offer a relaunch. It
/// never installs without a signed plan and never replaces a bundle it cannot
/// write to. The About window owns the only entry point.
@MainActor
final class UpdateController: ObservableObject {
    enum Phase: Equatable {
        case idle
        case checking
        case upToDate(String)
        case available(UpdatePlan)
        case incompatible(String)
        case failed(String)
        case downloading(String)
        case readyToRelaunch(String)
    }

    @Published private(set) var phase: Phase = .idle

    /// The launch-time recovery refused to decide (SEC-HYGIENE round 13, item 6).
    /// Before this existed `init` wrote `try? UpdateInstaller.recover(...)`, which
    /// discarded an `.unreadableJournal` / `.unrecoverableJournal` failure
    /// completely: the app went on offering updates over a bundle the previous
    /// swap may have left half-replaced, and nothing on screen ever said so.
    /// The failure is now kept and surfaced by `check()` as its own refusal.
    private(set) var recoveryFailure: UpdateInstallError?

    static var journalURL: URL {
        let support = (try? FileManager.default.url(for: .applicationSupportDirectory,
                                                    in: .userDomainMask,
                                                    appropriateFor: nil,
                                                    create: true))
            ?? FileManager.default.temporaryDirectory
        return support.appendingPathComponent("RetouchStudio", isDirectory: true)
            .appendingPathComponent("update-journal.json")
    }

    /// The journal the swap uses. It is a parameter of `init` rather than a
    /// global so the headless suite can drive the real launch-time recovery with
    /// a journal it writes itself; the no-argument `init` keeps the shipped
    /// location, so `AboutView`'s `UpdateController()` is unchanged.
    init(journalURL: URL) {
        // A previous launch may have died between the two renames. Finish or
        // undo it before the editor opens, and remember it if that is impossible.
        if case .failure(let error) = Self.recoverInterruptedSwap(journalURL: journalURL) {
            recoveryFailure = error
        }
    }

    convenience init() {
        self.init(journalURL: Self.journalURL)
    }

    /// Run the launch-time recovery and return its failure instead of swallowing
    /// it. Nonisolated and separate from `init` so the shipped code path and a
    /// test drive the same function.
    nonisolated static func recoverInterruptedSwap(journalURL: URL) -> Result<UpdateRecovery, UpdateInstallError> {
        do {
            return .success(try UpdateInstaller.recover(journalURL: journalURL))
        } catch let error as UpdateInstallError {
            return .failure(error)
        } catch {
            // Nothing else is expected to be thrown here; an unexpected error
            // still must not read as "nothing was interrupted".
            return .failure(.unreadableJournal(journalURL.path))
        }
    }

    var isBusy: Bool {
        switch phase {
        case .checking, .downloading: return true
        case .idle, .upToDate, .available, .incompatible, .failed, .readyToRelaunch: return false
        }
    }

    func check() {
        guard !isBusy else { return }
        // A recovery that could not decide means the installed bundle may be the
        // half-finished product of an interrupted swap. Offering to write over it
        // is the one thing this controller must not do quietly, so the refusal is
        // the phase and no network request is made.
        if let recoveryFailure {
            phase = .failed(recoveryFailure.localizedDescription)
            return
        }
        phase = .checking
        Task { await performCheck() }
    }

    func installAvailableUpdate() {
        guard case .available(let plan) = phase else { return }
        phase = .downloading(plan.release.version)
        Task { await performInstall(plan) }
    }

    func relaunch() {
        NSWorkspace.shared.open(Bundle.main.bundleURL)
        NSApp.terminate(nil)
    }

    /// The byte ceiling `checkOutcome` applies to a fetched manifest. Named so the
    /// documented cap has one owner instead of a literal in a guard. `nonisolated`
    /// because `checkOutcome` is `nonisolated async`: as MainActor state these two
    /// constants turned every evaluation of the cap into an implicit actor hop,
    /// which is a needless round-trip in the app and a deadlock for any caller
    /// that parks the main thread while awaiting the outcome.
    nonisolated static let maxManifestBytes = 1_048_576
    /// The refusal the cap produces. It is the sentence the About panel showed
    /// before this constant existed and it has not changed.
    nonisolated static let manifestTooLargeMessage = "The update manifest is larger than 1 MB."

    /// The one funnel from an arbitrary error to text this tier may show a user.
    /// Both catch sites below receive errors this tier does not own — a JSON decoder
    /// failure, a URLSession transport error whose user info names the request — so
    /// this is where the owner's rule of 2026-11-30 ("never include the complete
    /// signed URL in rejection messages, logs, or user-visible diagnostics") is
    /// enforced for material the guards at `fetch` and at the downloader admission
    /// could not have touched. `UpdateRedaction.redact` is idempotent, so a payload a
    /// throw site already bounded passes through byte-identical.
    nonisolated static func diagnosticText(for error: Error) -> String {
        UpdateRedaction.redact(in: error.localizedDescription)
    }

    private func performCheck() async {
        phase = await Self.checkOutcome(feeds: Self.feedURLs,
                                        currentVersion: DeveloperProfile.version,
                                        currentBuild: Int(DeveloperProfile.build) ?? 0,
                                        platform: UpdatePolicy.macOS,
                                        architecture: Self.architecture,
                                        systemVersion: Self.systemVersion)
    }

    /// The whole "is there an update, and is this offer acceptable" decision, as
    /// one function the shipped `performCheck` calls and a headless suite can
    /// drive with feeds and a host profile it supplies. Every guard is the one
    /// that has always been here, in the same order: the empty-feed guard, the
    /// size cap, the HTTP status gate, the manifest decode, `UpdatePolicy` and —
    /// the gate that turns an accepted plan into an offer — the Ed25519 check of
    /// `plan.descriptor` against `UpdateSignature.releasePublicKey`. That last
    /// guard is the reason this function is not simply the policy call: the
    /// manifest is unsigned as a document, so the only thing that makes an offer
    /// authentic is the signature over the plan's descriptor bytes, and it must
    /// be checked with the shipped key and no other.
    nonisolated static func checkOutcome(feeds: [URL],
                                         currentVersion: String,
                                         currentBuild: Int,
                                         platform: String,
                                         architecture: String,
                                         systemVersion: String,
                                         redirectHosts: [String]? = nil,
                                         allowLocalHTTP: Bool = false) async -> Phase {
        guard !feeds.isEmpty else { return .failed(L10n.current.updateFeedMissing) }
        var lastError = L10n.current.updateFeedMissing
        for url in feeds {
            do {
                let (data, response) = try await fetch(url, allowLocalHTTP: allowLocalHTTP,
                                                        redirectHosts: redirectHosts)
                guard data.count <= maxManifestBytes else {
                    lastError = manifestTooLargeMessage
                    continue
                }
                if let http = response as? HTTPURLResponse, http.statusCode != 200 {
                    lastError = "The update feed returned HTTP \(http.statusCode)."
                    continue
                }
                let manifest = try JSONDecoder().decode(UpdateManifest.self, from: data)
                let decision = UpdatePolicy.evaluate(
                    manifest: manifest,
                    currentVersion: currentVersion,
                    currentBuild: currentBuild,
                    platform: platform,
                    architecture: architecture,
                    systemVersion: systemVersion)
                switch decision {
                case .upToDate(let current):
                    return .upToDate(current)
                case .incompatible(let reasons):
                    return .incompatible(reasons.joined(separator: "; "))
                case .available(let plan):
                    // The manifest is unsigned as a document; the plan carries
                    // the exact bytes the artifact signature covers.
                    guard UpdateSignature.verify(descriptor: plan.descriptor,
                                                 signatureBase64: plan.artifact.signature) else {
                        return .failed("The update manifest is not signed by the release key.")
                    }
                    return .available(plan)
                }
            } catch {
                // An error this function did not construct reaches a label only
                // through `diagnosticText`, which is what keeps the "never quote a
                // complete signed URL" promise enforceable rather than a hope about
                // what Foundation puts in a `localizedDescription`.
                lastError = Self.diagnosticText(for: error)
            }
        }
        return .failed(lastError)
    }

    /// Whether the payload a plan names may be consumed at all, decided before a
    /// single byte is staged. `performInstall` calls this first, so an offer the
    /// release key does not back never reaches the filesystem, the network, or
    /// `ditto`. The signature is re-checked here rather than trusted from
    /// `performCheck`: the plan sits in a view's state for as long as the panel
    /// is open, and what is installed must be what was verified.
    nonisolated static func installAdmission(_ plan: UpdatePlan, stagingParent: URL,
                                             fileManager: FileManager = .default) throws {
        guard fileManager.isWritableFile(atPath: stagingParent.path) else {
            throw UpdateInstallError.parentNotWritable(stagingParent.path)
        }
        guard UpdateSignature.verify(descriptor: plan.descriptor,
                                     signatureBase64: plan.artifact.signature) else {
            throw UpdateInstallError.unpackFailed("the artifact signature no longer verifies")
        }
    }

    /// The install sequence `installAvailableUpdate()` spawns. Internal rather than
    /// private so a headless suite can drive this exact function with a plan of its
    /// own and watch the controller's published phase: the admission call site below
    /// is the thing a check must be able to break, and a test that only called
    /// `installAdmission` directly would keep passing if the call were deleted.
    /// Nothing else about it changes — same staging parent, same journal, same order.
    func performInstall(_ plan: UpdatePlan) async {
        // Staging beside the installed bundle keeps the final rename on one
        // volume; a cross-volume move is a copy that a crash can interrupt.
        let parent = Bundle.main.bundleURL.deletingLastPathComponent()
        let workspace = parent.appendingPathComponent(".retouch-update-\(UUID().uuidString)",
                                                      isDirectory: true)
        defer { try? FileManager.default.removeItem(at: workspace) }
        do {
            // Admission first: a plan the release key does not back must not even
            // get a staging directory. `installAdmission` holds both guards that
            // used to sit inline here, in the same order.
            try Self.installAdmission(plan, stagingParent: parent)
            try FileManager.default.createDirectory(at: workspace, withIntermediateDirectories: true)
            let archive = workspace.appendingPathComponent("update.zip")
            try await UpdateDownloader.download(plan.artifact, to: archive)
            let app = try UpdateInstaller.unpack(archive: archive,
                                                 into: workspace.appendingPathComponent("payload"),
                                                 expectedVersion: plan.release.version,
                                                 bundleIdentifier: Bundle.main.bundleIdentifier ?? "")
            try FileManager.default.createDirectory(at: Self.journalURL.deletingLastPathComponent(),
                                                    withIntermediateDirectories: true)
            try UpdateInstaller.swap(stagedApp: app, over: Bundle.main.bundleURL,
                                     journalURL: Self.journalURL)
            phase = .readyToRelaunch(plan.release.version)
        } catch {
            phase = .failed(Self.diagnosticText(for: error))
        }
    }

    /// Fetch one feed. The scheme gate runs before anything else and admits
    /// nothing that is not HTTPS, so the manifest can never be pulled over plain
    /// text; `allowLocalHTTP` is the loopback-only test seam, identical in intent
    /// to `UpdateDownloader.download`'s parameter of the same name — production
    /// call sites never pass it and it admits nothing beyond 127.0.0.1/localhost.
    /// `redirectHosts` overrides the Info.plist release-host list for the same
    /// reason.
    nonisolated static func fetch(_ url: URL, allowLocalHTTP: Bool = false,
                                  redirectHosts: [String]? = nil) async throws -> (Data, URLResponse) {
        let secure = url.scheme?.lowercased() == "https"
        let loopbackTest = allowLocalHTTP && url.scheme?.lowercased() == "http"
            && ModelCatalogEntry.isLoopback(url)
        guard secure || loopbackTest else {
            // A feed URL is owner configuration, not signed material, but it is
            // still a URL that can carry a token and it still reaches the About
            // panel verbatim through `.failed`. Same redaction as the artifact
            // path, for the same reason.
            throw UpdateDownloadError.insecureURL(UpdateRedaction.subject(url))
        }
        var request = URLRequest(url: url)
        request.timeoutInterval = 20
        request.cachePolicy = .reloadIgnoringLocalCacheData
        return try await URLSession.shared.data(for: request)
    }

    /// Mirrors can be listed in Info.plist (`RSUpdateFeedURLs`); a single
    /// `RSUpdateFeedURL` is accepted too. No URL is compiled into the binary, so
    /// moving the feed never requires an update to find updates. The filtering
    /// rule lives in `UpdateRedirectPolicy.feedURLs` so a headless suite can
    /// drive it; the behaviour, including the https filter, is unchanged.
    private static var feedURLs: [URL] {
        UpdateRedirectPolicy.feedURLs(from: Bundle.main.infoDictionary ?? [:])
    }

    static var architecture: String {
        #if arch(arm64)
        return "arm64"
        #else
        return "x86_64"
        #endif
    }

    static var systemVersion: String {
        let version = ProcessInfo.processInfo.operatingSystemVersion
        return "\(version.majorVersion).\(version.minorVersion).\(version.patchVersion)"
    }
}
