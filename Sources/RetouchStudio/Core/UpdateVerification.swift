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
struct UpdateJournal: Codable, Equatable {
    var current: String
    var staged: String
    var backup: String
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
    static func isApplicationBundle(_ url: URL, fileManager: FileManager = .default) -> Bool {
        url.pathExtension.lowercased() == "app"
            && fileManager.fileExists(atPath: url.appendingPathComponent("Contents/Info.plist").path)
    }

    /// Unpacks a verified `zip` and returns its single `.app`. A bundle with
    /// another identifier or version is refused even when its signature and
    /// hash are valid: the manifest names the release, the payload must be it.
    static func unpack(archive: URL, into workspace: URL,
                       expectedVersion: String, bundleIdentifier: String,
                       fileManager: FileManager = .default) throws -> URL {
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
            throw UpdateInstallError.unpackFailed(error.localizedDescription)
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
        if !bundleIdentifier.isEmpty,
           (info["CFBundleIdentifier"] as? String) != bundleIdentifier {
            throw UpdateInstallError.wrongBundle("bundle identifier \(info["CFBundleIdentifier"] ?? "missing")")
        }
        guard (info["CFBundleShortVersionString"] as? String) == expectedVersion else {
            throw UpdateInstallError.wrongBundle("version \(info["CFBundleShortVersionString"] ?? "missing"), expected \(expectedVersion)")
        }
        return app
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

        do {
            try fileManager.moveItem(at: currentApp, to: backup)
        } catch {
            try? fileManager.removeItem(at: journalURL)
            throw UpdateInstallError.swapFailed(error.localizedDescription)
        }
        do {
            try fileManager.moveItem(at: stagedApp, to: currentApp)
        } catch {
            try? fileManager.moveItem(at: backup, to: currentApp)
            try? fileManager.removeItem(at: journalURL)
            throw UpdateInstallError.swapFailed(error.localizedDescription)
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
            if hasStaged, (try? fileManager.moveItem(at: staged, to: current)) != nil {
                try? fileManager.removeItem(at: backup)
                removeJournal()
                return .completed
            }
            try? fileManager.moveItem(at: backup, to: current)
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
}

enum UpdateDownloadError: LocalizedError, Equatable {
    case insecureURL(String)
    case badResponse(Int)
    case redirectedToInsecureURL(String)
    case redirectOffPolicy(String)
    case tooManyRedirects(Int)
    case tooLarge(Int)
    case emptyDownload

    var errorDescription: String? {
        switch self {
        case .insecureURL(let url): return "The update URL is not HTTPS: \(url)"
        case .badResponse(let status): return "The update download returned HTTP \(status)."
        case .redirectedToInsecureURL(let url): return "The update download was redirected to \(url)."
        // The subject of a policy refusal is host + wire path only, never the
        // raw Location: the same reasoning as `ModelRedirectHop.display`, a
        // redirect target's query can be a signed token and its userinfo can
        // carry credentials, and this text reaches the About panel.
        case .redirectOffPolicy(let subject):
            return "The update download refused a redirect outside the release policy: \(subject)."
        case .tooManyRedirects(let budget):
            return "The update download followed more than \(budget) redirects; it was stopped."
        case .tooLarge(let limit):
            return "The update is larger than the signed \(limit)-byte artifact; the download was stopped."
        case .emptyDownload: return "The update download finished without writing a file."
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

    /// The initial artifact URL must have the shape a download may start from:
    /// HTTPS with no credentials and no fragment (or loopback HTTP under the
    /// test opt-in). Reuses the model path's rule object rather than writing a
    /// second, looser one.
    static func isAllowedDownloadURL(_ text: String, allowLocalHTTP: Bool) -> Bool {
        ModelCatalogEntry.isAllowedSource(text, allowLocalHTTP: allowLocalHTTP)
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
    static func boundedSubject(_ url: URL?) -> String {
        guard let url, let host = url.host, !host.isEmpty else {
            return "an unreadable Location"
        }
        return "\(host)\(url.modelRedirectPath)"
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
            // The plain downgrade keeps its own error and its full text, as it
            // always had: it is the one case where the target is not even
            // pretending to be secure, and the operator needs the URL to see
            // which mirror downgraded. (Presentation bidi-isolates it; see
            // `BidiSafe.untrusted`.)
            return .refuse(.redirectedToInsecureURL(target.absoluteString))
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
    private let lock = NSLock()
    private var continuation: CheckedContinuation<URLResponse, Error>?
    private var finished = false
    /// Redirects already followed. Counted here, not inferred, so the budget is
    /// the client's own assertion instead of URLSession's undocumented default.
    private var hops = 0

    init(artifact: UpdateArtifact, staged: URL, initialHost: String?,
         extraHosts: [String], allowLocalHTTP: Bool) {
        self.artifact = artifact
        self.staged = staged
        self.initialHost = initialHost
        self.extraHosts = extraHosts
        self.allowLocalHTTP = allowLocalHTTP
    }

    func run(session: URLSession, url: URL) async throws -> URLResponse {
        try await withCheckedThrowingContinuation { continuation in
            lock.lock()
            self.continuation = continuation
            lock.unlock()
            let request = URLRequest(url: url, timeoutInterval: 60)
            session.downloadTask(with: request).resume()
        }
    }

    private func finish(_ result: Result<URLResponse, Error>) {
        lock.lock()
        guard !finished else { lock.unlock(); return }
        finished = true
        let waiting = continuation
        continuation = nil
        lock.unlock()
        switch result {
        case .success(let response): waiting?.resume(returning: response)
        case .failure(let error): waiting?.resume(throwing: error)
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
        guard totalBytesWritten > Int64(artifact.size) else { return }
        downloadTask.cancel()
        finish(.failure(UpdateDownloadError.tooLarge(artifact.size)))
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask,
                    didFinishDownloadingTo location: URL) {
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
    static func download(_ artifact: UpdateArtifact, to destination: URL,
                         allowLocalHTTP: Bool = false,
                         redirectHosts: [String]? = nil) async throws {
        guard ModelCatalogEntry.isAllowedSource(artifact.url,
                                                allowLocalHTTP: allowLocalHTTP),
              let url = URL(string: artifact.url) else {
            throw UpdateDownloadError.insecureURL(artifact.url)
        }
        let hosts = redirectHosts
            ?? UpdateRedirectPolicy.configuredHosts(from: Bundle.main.infoDictionary ?? [:])
        let staged = destination.appendingPathExtension("part")
        try? FileManager.default.removeItem(at: staged)
        let collector = BoundedDownload(artifact: artifact, staged: staged,
                                        initialHost: url.host?.lowercased(),
                                        extraHosts: hosts,
                                        allowLocalHTTP: allowLocalHTTP)
        let session = makeDownloadSession(delegate: collector)
        defer { session.finishTasksAndInvalidate() }
        _ = try await collector.run(session: session, url: url)
        try UpdateFileCheck.verify(at: staged, artifact: artifact)
        try? FileManager.default.removeItem(at: destination)
        try FileManager.default.moveItem(at: staged, to: destination)
    }
}
