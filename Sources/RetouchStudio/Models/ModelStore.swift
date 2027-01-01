import CryptoKit
import Darwin
import Foundation

/// Errors the model store reports with a stable code, so the UI never has to
/// guess from a message.
struct ModelStoreError: LocalizedError, Equatable, CustomStringConvertible {
    let code: String
    let detail: String

    var errorDescription: String? { detail }
    var description: String { "\(code): \(detail)" }

    static func leased(_ model: String, _ version: String) -> ModelStoreError {
        ModelStoreError(code: "E_MODEL_LEASED",
                        detail: "\(model) \(version) is in use by a running job or another window")
    }
    static func unverified(_ detail: String) -> ModelStoreError {
        ModelStoreError(code: "E_MODEL_UNVERIFIED", detail: detail)
    }
    static func missing(_ detail: String) -> ModelStoreError {
        ModelStoreError(code: "E_MODEL_MISSING", detail: detail)
    }
    static func invalid(_ detail: String) -> ModelStoreError {
        ModelStoreError(code: "E_INVALID_INPUT", detail: detail)
    }
    static func cancelled() -> ModelStoreError {
        ModelStoreError(code: "E_CANCELLED", detail: "the download was cancelled; nothing was installed")
    }
}

struct ModelManifestFile: Codable, Equatable {
    let path: String
    let sizeBytes: Int
    let sha256: String
}

struct ModelManifest: Codable, Equatable {
    static let schemaName = "retouchstudio.model-manifest/1"

    let schema: String
    let modelId: String
    let version: String
    let catalogVersion: String
    let manifestSha256: String
    let files: [ModelManifestFile]
    let installedAt: Double
}

struct ModelActivePointer: Codable, Equatable {
    static let schemaName = "retouchstudio.model-active/1"

    let schema: String
    let modelId: String
    let version: String
    let manifestSha256: String
    let activatedAt: Double
}

struct ModelTransferProgress: Equatable {
    let file: String
    let receivedBytes: Int64
    /// `nil` means the total is genuinely unknown and the UI must show an
    /// indeterminate bar instead of a percentage.
    let totalBytes: Int64?
    let fileIndex: Int
    let fileCount: Int
}

/// Where one downloaded file actually ended up after redirects.
///
/// Only the host and path are ever carried, because Hugging Face's XET
/// `Location` contains a signed query string. Anything that prints a hop — the
/// audit trail or a refusal message — gets a value that cannot leak credentials.
struct ModelRedirectHop: Equatable {
    let statusCode: Int
    let host: String
    let path: String

    var display: String { "\(host)\(path)" }

    init(statusCode: Int, url: URL) {
        self.statusCode = statusCode
        self.host = url.host ?? ""
        self.path = url.modelRedirectPath
    }
}

struct ModelVerifyReport: Equatable {
    struct Problem: Equatable {
        let file: String
        let reason: String
    }
    let modelId: String
    let version: String
    let checked: Int
    let problems: [Problem]
    var ok: Bool { problems.isEmpty }
}

struct ModelVersionState: Identifiable, Equatable {
    var id: String { version }
    let version: String
    let active: Bool
    let installedBytes: Int64
    let manifestOK: Bool
    let installedAt: Date?
}

enum ModelAvailability: Equatable {
    case ready
    case notInstalled
    case unsupportedPlatform
    case unverifiable(String)
}

struct ModelRecord: Identifiable, Equatable {
    let entry: ModelCatalogEntry
    let versions: [ModelVersionState]
    let activeVersion: String?
    let availability: ModelAvailability
    let installedBytes: Int64

    var id: String { entry.id }
    var isVerifiable: Bool { entry.isVerifiable }
    var active: ModelVersionState? { versions.first { $0.active } }
    var latestInstalled: ModelVersionState? {
        versions.max { $0.version.compare($1.version, options: .numeric) == .orderedAscending }
    }
    var catalogVersionInstalled: Bool { versions.contains { $0.version == entry.version } }
}

struct ModelCleanupDecision: Equatable {
    let directory: String
    let action: String
    let reason: String
}

/// One OS-backed lease on a model version. The store never trusts an in-memory
/// set: `LockFile` is the authority, and the kernel drops the lock on exit.
final class ModelLease {
    private let file: LockFile

    private init(file: LockFile) { self.file = file }

    static func acquire(store: ModelStore, model: String, version: String,
                        exclusive: Bool, timeout: TimeInterval = 0) throws -> ModelLease {
        try ModelCatalogEntry.requireComponent(model, field: "model id")
        try ModelCatalogEntry.requireComponent(version, field: "model version")
        let url = store.layout.lockURL(model: model, version: version)
        let file = try LockFile.open(url)
        do {
            try file.acquire(exclusive: exclusive, timeout: timeout,
                             busyMessage: "\(model) \(version) is leased")
        } catch {
            file.close()
            throw ModelStoreError.leased(model, version)
        }
        return ModelLease(file: file)
    }

    static func acquireInstallGate(store: ModelStore, timeout: TimeInterval = 0) throws
        -> ModelLease {
        let file = try LockFile.open(store.layout.installGateURL)
        do {
            try file.acquire(exclusive: true, timeout: timeout,
                             busyMessage: "another model install is running")
        } catch {
            file.close()
            throw ModelStoreError(code: "E_MODEL_LEASED",
                                  detail: "another model install is already running")
        }
        return ModelLease(file: file)
    }

    /// The worker takes this shared while it reads a flat install; adoption
    /// takes it exclusive before moving any file. Same file on every host.
    static func acquireLegacy(store: ModelStore, model: String, exclusive: Bool,
                              timeout: TimeInterval = 0) throws -> ModelLease {
        try ModelCatalogEntry.requireComponent(model, field: "model id")
        let file = try LockFile.open(store.layout.legacyLockURL(model))
        do {
            try file.acquire(exclusive: exclusive, timeout: timeout,
                             busyMessage: "\(model)'s flat installation is leased")
        } catch {
            file.close()
            throw ModelStoreError(
                code: "E_MODEL_LEASED",
                detail: "\(model)'s flat installation is in use by a running job")
        }
        return ModelLease(file: file)
    }

    func release() { file.close() }
    deinit { release() }
}

/// Filesystem model store: catalog in, verified immutable versions out.
///
/// Every mutation that can race a reader takes an OS lease first. Downloads
/// write only under `.staging`; a version directory appears by one atomic
/// rename, and `active.json` is replaced by one atomic rename.
final class ModelStore: @unchecked Sendable {
    struct Layout {
        let root: URL

        var staging: URL { root.appendingPathComponent(".staging", isDirectory: true) }
        var quarantine: URL { root.appendingPathComponent(".quarantine", isDirectory: true) }
        var locks: URL { root.appendingPathComponent(".locks", isDirectory: true) }
        var installGateURL: URL { locks.appendingPathComponent("install") }

        func modelDirectory(_ id: String) -> URL {
            root.appendingPathComponent(id, isDirectory: true)
        }
        func versionDirectory(model: String, version: String) -> URL {
            modelDirectory(model).appendingPathComponent(version, isDirectory: true)
        }
        func manifestURL(model: String, version: String) -> URL {
            versionDirectory(model: model, version: version)
                .appendingPathComponent("manifest.json")
        }
        func activeURL(_ id: String) -> URL {
            modelDirectory(id).appendingPathComponent("active.json")
        }
        func lockURL(model: String, version: String) -> URL {
            locks.appendingPathComponent("\(model)-\(version)")
        }
        /// A flat install has no version, so it gets a distinct identity. `@`
        /// cannot appear in a model id or version, so this can never collide
        /// with a versioned lock.
        func legacyLockURL(_ id: String) -> URL {
            locks.appendingPathComponent("\(id)@legacy")
        }
    }

    static let defaultGrace: TimeInterval = 24 * 60 * 60
    static let requiredReserve: Int64 = 32 * 1024 * 1024

    let layout: Layout
    let catalog: ModelCatalog
    let platform: String
    /// Tests point at a local HTTP listener; production accepts HTTPS only.
    let allowLocalHTTP: Bool
    private let sessionConfiguration: URLSessionConfiguration

    init(root: URL, catalog: ModelCatalog, platform: String = ModelPlatform.current,
         allowLocalHTTP: Bool = false,
         sessionConfiguration: URLSessionConfiguration = .ephemeral) {
        self.layout = Layout(root: root.standardizedFileURL)
        self.catalog = catalog
        self.platform = platform
        self.allowLocalHTTP = allowLocalHTTP
        self.sessionConfiguration = sessionConfiguration
    }

    static func production(catalog: ModelCatalog? = nil) throws -> ModelStore {
        let catalog = try catalog ?? ModelCatalog.bundled()
        return ModelStore(root: AIWorker.modelsDirectory, catalog: catalog)
    }

    // MARK: - Snapshot

    func records() -> [ModelRecord] {
        catalog.entries.map { entry in
            let availability: ModelAvailability
            if !entry.supports(platform: platform) {
                availability = .unsupportedPlatform
            } else if let problem = entry.verificationProblem {
                availability = .unverifiable(problem)
            } else {
                availability = .ready
            }
            let versions = installedVersions(of: entry)
            let pointerVersion = (try? activePointer(entry.id))?.version
            let active = versions.contains { $0.version == pointerVersion }
                ? pointerVersion : nil
            return ModelRecord(entry: entry, versions: versions,
                               activeVersion: active, availability: availability,
                               installedBytes: versions.reduce(0) { $0 + $1.installedBytes })
        }
    }

    func installedVersions(of entry: ModelCatalogEntry) -> [ModelVersionState] {
        let modelDir = layout.modelDirectory(entry.id)
        guard let names = try? FileManager.default.contentsOfDirectory(atPath: modelDir.path) else {
            return []
        }
        let active = (try? activePointer(entry.id))?.version
        return names.compactMap { name -> ModelVersionState? in
            guard name != "active.json", !name.hasPrefix(".") else { return nil }
            let directory = modelDir.appendingPathComponent(name, isDirectory: true)
            var isDirectory: ObjCBool = false
            guard FileManager.default.fileExists(atPath: directory.path, isDirectory: &isDirectory),
                  isDirectory.boolValue else { return nil }
            let manifest = try? readManifest(in: directory)
            if manifest == nil, Self.isCatalogParentSegment(entry: entry, name: name) {
                return nil
            }
            let bytes = directorySize(directory)
            return ModelVersionState(
                version: name,
                active: active == name,
                installedBytes: bytes,
                manifestOK: manifest?.modelId == entry.id && manifest?.version == name,
                installedAt: manifest.map { Date(timeIntervalSince1970: $0.installedAt) })
        }
        .sorted { $0.version.compare($1.version, options: .numeric) == .orderedDescending }
    }

    /// True when `name` is only the parent directory of a nested catalog file
    /// path — `onnx` for `onnx/model.onnx`, `text_encoder` for
    /// `text_encoder/model.safetensors` — and therefore cannot be a version.
    ///
    /// The pre-versioning CLI wrote each catalog file under
    /// `models/<id>/<file.path>`, so an entry with a strict sub-path leaves a
    /// real directory such as `onnx/` inside the model directory with no
    /// `manifest.json` of its own. Counting that directory as an installed
    /// version hid the flat tree from `legacyBytes(_:)` (which only answers
    /// when there is no installed version), so `migrateLegacy(_:)` refused a
    /// genuine flat install, disk usage counted the same bytes twice and
    /// `deleteAll(_:)` could quarantine a file tree no version manifest owns.
    /// A manifest-less directory named exactly like the first segment of a
    /// catalog file is never reported as a version; every directory that does
    /// carry a readable manifest still counts, so installed versions keep
    /// working, and directories that are neither (dot directories,
    /// `active.json`, unrelated names) keep their existing behaviour. This is
    /// the macOS counterpart of `ModelStore.IsLegacyFlatParent` in
    /// `Windows/RetouchStudio.AI/Models/ModelStore.cs` (PR #175); it does not
    /// need the flat file to exist to classify the segment, because the
    /// directory is not a version either way.
    private static func isCatalogParentSegment(entry: ModelCatalogEntry, name: String) -> Bool {
        let lowered = name.lowercased()
        return entry.files.contains { file in
            let normalized = file.path.replacingOccurrences(of: "\\", with: "/")
            guard let slash = normalized.firstIndex(of: "/") else { return false }
            let parent = String(normalized[..<slash])
            let remainder = normalized[normalized.index(after: slash)...]
            return !parent.isEmpty && !remainder.isEmpty && parent.lowercased() == lowered
        }
    }

    func activePointer(_ id: String) throws -> ModelActivePointer? {
        let url = layout.activeURL(id)
        guard FileManager.default.fileExists(atPath: url.path) else { return nil }
        let pointer = try JSONDecoder().decode(ModelActivePointer.self, from: Data(contentsOf: url))
        guard pointer.schema == ModelActivePointer.schemaName, pointer.modelId == id else {
            throw ModelStoreError.unverified("\(id)'s active pointer is invalid")
        }
        return pointer
    }

    func diskUsage() -> Int64 {
        catalog.entries.reduce(0) { total, entry in
            total + installedVersions(of: entry).reduce(0) { $0 + $1.installedBytes }
        }
    }

    func availableBytes() -> Int64? {
        let values = try? layout.root.resourceValues(
            forKeys: [.volumeAvailableCapacityForImportantUsageKey])
        return values?.volumeAvailableCapacityForImportantUsage
    }

    // MARK: - Install

    /// Installs one immutable catalog version. The install gate serialises
    /// whole installs; the version lease blocks a reader (or delete) from
    /// touching a version that a previous install already published.
    func install(_ entry: ModelCatalogEntry,
                 progress: @escaping (ModelTransferProgress) -> Void = { _ in })
        async throws -> ModelVersionState {
        try validate(entry)
        try prepareLayout()
        guard entry.supports(platform: platform) else {
            throw ModelStoreError.invalid("\(entry.name) is not available on this platform")
        }
        try Task.checkCancellation()

        let gate = try ModelLease.acquireInstallGate(store: self)
        defer { gate.release() }

        let lease = try ModelLease.acquire(store: self, model: entry.id,
                                           version: entry.version, exclusive: true)
        defer { lease.release() }

        let versionDir = layout.versionDirectory(model: entry.id, version: entry.version)
        if FileManager.default.fileExists(atPath: versionDir.path) {
            let report = try verify(entry, version: entry.version, full: true,
                                    lease: lease)
            guard report.ok else {
                throw ModelStoreError.unverified(
                    "\(entry.id) \(entry.version) is installed but \(report.problems.first?.file ?? "its files") failed verification")
            }
            try activate(entry, version: entry.version, lease: lease)
            return versionState(entry: entry, version: entry.version)
        }

        guard let total = entry.sizeBytes else {
            throw ModelStoreError.unverified(entry.verificationProblem ?? "the total size is unknown")
        }
        if let available = availableBytes(),
           available < Int64(total) + Self.requiredReserve {
            throw ModelStoreError.invalid(
                "not enough disk space: \(available) bytes available, \(total) bytes needed plus a reserve")
        }

        let staging = layout.staging.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try createPrivateDirectory(staging)
        do {
            var received: Int64 = 0
            for (index, file) in entry.files.enumerated() {
                try Task.checkCancellation()
                guard let size = file.sizeBytes, let hash = file.sha256 else {
                    throw ModelStoreError.unverified("\(file.path) has no exact size or SHA-256")
                }
                let destination = staging.appendingPathComponent(file.path)
                try createPrivateDirectory(destination.deletingLastPathComponent())
                var fileReceived: Int64 = 0
                try await download(file.sourceUrl, to: destination, entry: entry,
                                   expectedBytes: size,
                                   onProgress: { written, expected in
                    fileReceived = written
                    progress(ModelTransferProgress(
                        file: file.path, receivedBytes: received + written,
                        totalBytes: Int64(total), fileIndex: index + 1,
                        fileCount: entry.files.count))
                    _ = expected
                })
                fileReceived = max(fileReceived, Int64(size))
                received += fileReceived
                try verifyFile(destination, path: file.path, size: size, sha256: hash)
            }
            let manifest = ModelManifest(
                schema: ModelManifest.schemaName, modelId: entry.id,
                version: entry.version, catalogVersion: catalog.catalogVersion,
                manifestSha256: entry.sha256 ?? "",
                files: entry.files.compactMap { file in
                    guard let size = file.sizeBytes, let hash = file.sha256 else { return nil }
                    return ModelManifestFile(path: file.path, sizeBytes: size, sha256: hash)
                },
                installedAt: Date().timeIntervalSince1970)
            try writeJSON(manifest,
                          to: staging.appendingPathComponent("manifest.json"), fsync: true)
            testCrashPoint("after-verify")
            try Task.checkCancellation()

            try createPrivateDirectory(layout.modelDirectory(entry.id))
            try FileManager.default.moveItem(at: staging, to: versionDir)
            testCrashPoint("after-rename")
        } catch {
            try? FileManager.default.removeItem(at: staging)
            if error is CancellationError { throw ModelStoreError.cancelled() }
            throw error
        }

        try writePointer(entry, version: entry.version)
        return versionState(entry: entry, version: entry.version)
    }

    // MARK: - Verify / activate / delete

    func verify(_ entry: ModelCatalogEntry, version: String, full: Bool,
                lease: ModelLease? = nil) throws -> ModelVerifyReport {
        let held = try lease ?? ModelLease.acquire(
            store: self, model: entry.id, version: version, exclusive: false)
        defer { if lease == nil { held.release() } }

        let directory = layout.versionDirectory(model: entry.id, version: version)
        guard FileManager.default.fileExists(atPath: directory.path) else {
            throw ModelStoreError.missing("\(entry.id) \(version) is not installed")
        }
        var problems: [ModelVerifyReport.Problem] = []
        let manifest: ModelManifest
        do {
            manifest = try readManifest(in: directory)
        } catch {
            return ModelVerifyReport(modelId: entry.id, version: version, checked: 0,
                                     problems: [.init(file: "manifest.json",
                                                      reason: "missing or unreadable")])
        }
        if manifest.modelId != entry.id || manifest.version != version {
            problems.append(.init(file: "manifest.json", reason: "identity mismatch"))
        }
        if manifest.manifestSha256 != (entry.sha256 ?? "") {
            problems.append(.init(file: "manifest.json", reason: "catalog digest mismatch"))
        }
        let recorded = Dictionary(uniqueKeysWithValues: manifest.files.map { ($0.path, $0) })
        let expected = Set(entry.files.map(\.path))
        if Set(recorded.keys) != expected {
            problems.append(.init(file: "manifest.json", reason: "file list mismatch"))
        }

        var checked = 0
        for file in entry.files {
            guard let size = file.sizeBytes, let hash = file.sha256 else {
                problems.append(.init(file: file.path, reason: "catalog metadata incomplete"))
                continue
            }
            if let record = recorded[file.path],
               record.sizeBytes != size || record.sha256 != hash {
                problems.append(.init(file: file.path, reason: "manifest metadata mismatch"))
            }
            let target = directory.appendingPathComponent(file.path)
            guard FileManager.default.fileExists(atPath: target.path) else {
                problems.append(.init(file: file.path, reason: "missing"))
                continue
            }
            let actualSize = (try? target.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? -1
            if Int64(actualSize) != Int64(size) {
                problems.append(.init(file: file.path, reason: "size"))
                continue
            }
            if full {
                let digest = (try? sha256File(target)) ?? ""
                if digest != hash {
                    problems.append(.init(file: file.path, reason: "checksum"))
                }
            }
            checked += 1
        }
        return ModelVerifyReport(modelId: entry.id, version: version,
                                 checked: checked, problems: problems)
    }

    /// Rollback and update both end here. The target is fully hashed first, so
    /// a corrupt version is never made active.
    func activate(_ entry: ModelCatalogEntry, version: String,
                  lease: ModelLease? = nil) throws {
        let held = try lease ?? ModelLease.acquire(
            store: self, model: entry.id, version: version, exclusive: false)
        defer { if lease == nil { held.release() } }
        let report = try verify(entry, version: version, full: true, lease: held)
        guard report.ok else {
            throw ModelStoreError.unverified(
                "\(entry.id) \(version) failed verification: \(report.problems.first?.reason ?? "unknown")")
        }
        try writePointer(entry, version: version)
    }

    private func removeActivePointerIfNeeded(_ id: String, version: String) {
        let url = layout.activeURL(id)
        var pointer: ModelActivePointer?
        do { pointer = try activePointer(id) } catch { pointer = nil }
        // A corrupt pointer has no owner; removing it here is the repair, and
        // it cannot name a different valid version.
        if pointer?.version == version || (pointer == nil &&
            FileManager.default.fileExists(atPath: url.path)) {
            try? FileManager.default.removeItem(at: url)
        }
    }

    private func writePointer(_ entry: ModelCatalogEntry, version: String) throws {
        let pointer = ModelActivePointer(
            schema: ModelActivePointer.schemaName, modelId: entry.id,
            version: version, manifestSha256: entry.sha256 ?? "",
            activatedAt: Date().timeIntervalSince1970)
        try writeJSON(pointer, to: layout.activeURL(entry.id), fsync: true)
    }

    func delete(_ entry: ModelCatalogEntry, version: String) throws {
        try prepareLayout()
        let lease = try ModelLease.acquire(store: self, model: entry.id,
                                           version: version, exclusive: true)
        defer { lease.release() }

        let directory = layout.versionDirectory(model: entry.id, version: version)
        guard FileManager.default.fileExists(atPath: directory.path) else {
            throw ModelStoreError.missing("\(entry.id) \(version) is not installed")
        }
        removeActivePointerIfNeeded(entry.id, version: version)
        testCrashPoint("after-pointer-removal")
        let quarantine = layout.quarantine.appendingPathComponent(UUID().uuidString,
                                                                  isDirectory: true)
        try createPrivateDirectory(layout.quarantine)
        try FileManager.default.moveItem(at: directory, to: quarantine)
        // Quarantine is a recovery marker: if this delete fails, startup
        // cleanup finds the complete directory and removes it later.
        try? FileManager.default.removeItem(at: quarantine)
    }

    func deleteAll(_ entry: ModelCatalogEntry) throws {
        try prepareLayout()
        var leases: [ModelLease] = []
        defer { leases.forEach { $0.release() } }
        let versions = installedVersions(of: entry)
        for version in versions {
            leases.append(try ModelLease.acquire(
                store: self, model: entry.id, version: version.version, exclusive: true))
        }
        for version in versions {
            let directory = layout.versionDirectory(model: entry.id, version: version.version)
            removeActivePointerIfNeeded(entry.id, version: version.version)
            try createPrivateDirectory(layout.quarantine)
            let quarantine = layout.quarantine.appendingPathComponent(UUID().uuidString,
                                                                      isDirectory: true)
            try FileManager.default.moveItem(at: directory, to: quarantine)
            try? FileManager.default.removeItem(at: quarantine)
        }
    }

    // MARK: - Legacy flat installs

    /// Bytes held by the pre-versioning flat layout, when no version exists.
    /// The old CLI wrote `models/<id>/<file>`; the worker still reads it until
    /// a version is active.
    func legacyBytes(_ entry: ModelCatalogEntry) -> Int64? {
        guard installedVersions(of: entry).isEmpty else { return nil }
        let directory = layout.modelDirectory(entry.id)
        var total: Int64 = 0
        for file in entry.files {
            let target = directory.appendingPathComponent(file.path)
            guard let values = try? target.resourceValues(
                forKeys: [.fileSizeKey, .isRegularFileKey]),
                  values.isRegularFile == true else { return nil }
            total += Int64(values.fileSize ?? 0)
        }
        return total
    }

    /// Adopts a flat install after hashing every file against the catalog.
    /// Files are moved, not copied; a failure puts the moved files back so the
    /// model never ends up half flat and half versioned.
    func migrateLegacy(_ entry: ModelCatalogEntry,
                       progress: @escaping (ModelTransferProgress) -> Void = { _ in })
        async throws -> ModelVersionState {
        try validate(entry)
        try prepareLayout()
        guard legacyBytes(entry) != nil else {
            throw ModelStoreError.missing("\(entry.id) has no flat installation to adopt")
        }
        try Task.checkCancellation()
        let gate = try ModelLease.acquireInstallGate(store: self)
        defer { gate.release() }
        // The flat lease is what the worker holds while it reads this install.
        // It is taken before hashing and released only after the files moved or
        // were put back, so a reader never sees a half-moved tree.
        let legacyLease = try ModelLease.acquireLegacy(store: self, model: entry.id,
                                                       exclusive: true)
        defer { legacyLease.release() }
        let lease = try ModelLease.acquire(store: self, model: entry.id,
                                           version: entry.version, exclusive: true)
        defer { lease.release() }
        let versionDir = layout.versionDirectory(model: entry.id, version: entry.version)
        guard !FileManager.default.fileExists(atPath: versionDir.path) else {
            throw ModelStoreError.invalid("\(entry.id) \(entry.version) is already versioned")
        }

        let directory = layout.modelDirectory(entry.id)
        var received: Int64 = 0
        for (index, file) in entry.files.enumerated() {
            try Task.checkCancellation()
            guard let size = file.sizeBytes, let hash = file.sha256 else {
                throw ModelStoreError.unverified("\(file.path) has no exact size or SHA-256")
            }
            let source = directory.appendingPathComponent(file.path)
            let actualSize = (try? source.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? -1
            guard actualSize == size, (try? sha256File(source)) == hash else {
                throw ModelStoreError.unverified(
                    "\(file.path) does not match the catalog; it is left where it is")
            }
            received += Int64(size)
            progress(ModelTransferProgress(file: file.path, receivedBytes: received,
                                           totalBytes: entry.sizeBytes.map { Int64($0) },
                                           fileIndex: index + 1, fileCount: entry.files.count))
        }

        let staging = layout.staging.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try createPrivateDirectory(staging)
        var moved: [(from: URL, to: URL)] = []
        do {
            for file in entry.files {
                let source = directory.appendingPathComponent(file.path)
                let target = staging.appendingPathComponent(file.path)
                try createPrivateDirectory(target.deletingLastPathComponent())
                try FileManager.default.moveItem(at: source, to: target)
                moved.append((source, target))
            }
            let manifest = ModelManifest(
                schema: ModelManifest.schemaName, modelId: entry.id,
                version: entry.version, catalogVersion: catalog.catalogVersion,
                manifestSha256: entry.sha256 ?? "",
                files: entry.files.compactMap { file in
                    guard let size = file.sizeBytes, let hash = file.sha256 else { return nil }
                    return ModelManifestFile(path: file.path, sizeBytes: size, sha256: hash)
                },
                installedAt: Date().timeIntervalSince1970)
            try writeJSON(manifest, to: staging.appendingPathComponent("manifest.json"),
                          fsync: true)
            try FileManager.default.moveItem(at: staging, to: versionDir)
        } catch {
            for item in moved.reversed() {
                try? FileManager.default.moveItem(at: item.to, to: item.from)
            }
            try? FileManager.default.removeItem(at: staging)
            if error is CancellationError { throw ModelStoreError.cancelled() }
            throw error
        }
        try writePointer(entry, version: entry.version)
        removeEmptyDirectories(in: directory)
        return versionState(entry: entry, version: entry.version)
    }

    private func removeEmptyDirectories(in root: URL) {
        let keys: [URLResourceKey] = [.isDirectoryKey]
        guard let enumerator = FileManager.default.enumerator(
            at: root, includingPropertiesForKeys: keys) else { return }
        var directories: [URL] = []
        for case let url as URL in enumerator {
            if (try? url.resourceValues(forKeys: Set(keys)).isDirectory) == true {
                directories.append(url)
            }
        }
        for directory in directories.sorted(by: { $0.path.count > $1.path.count }) {
            let contents = try? FileManager.default.contentsOfDirectory(atPath: directory.path)
            if contents?.isEmpty == true { try? FileManager.default.removeItem(at: directory) }
        }
    }

    // MARK: - Startup cleanup

    /// Removes staging and quarantine trees older than the grace period. It
    /// skips locked trees and any tree whose identity cannot be read; an
    /// unexplained directory is never deleted.
    func cleanup(now: Date = Date(), grace: TimeInterval = ModelStore.defaultGrace)
        -> [ModelCleanupDecision] {
        var decisions: [ModelCleanupDecision] = []
        guard (try? prepareLayout()) != nil else {
            return [.init(directory: "store", action: "keep",
                          reason: "store layout is not a set of private directories")]
        }
        for (parent, kind) in [(layout.staging, "staging"), (layout.quarantine, "quarantine")] {
            guard let children = try? FileManager.default.contentsOfDirectory(
                at: parent, includingPropertiesForKeys: [.contentModificationDateKey]) else {
                continue
            }
            for child in children {
                let age = now.timeIntervalSince(
                    (try? child.resourceValues(forKeys: [.contentModificationDateKey])
                        .contentModificationDate) ?? now)
                guard age >= grace else {
                    decisions.append(.init(directory: "\(kind)/\(child.lastPathComponent)",
                                           action: "keep", reason: "younger than the grace period"))
                    continue
                }
                // A staging tree without a manifest is still wholly ours. The
                // install gate proves no install is writing it; a quarantine
                // tree without identity is kept, because that state is only
                // reachable if something outside the store put it there.
                guard let manifest = try? readManifest(in: child) else {
                    if kind == "staging" {
                        if let gate = try? ModelLease.acquireInstallGate(store: self) {
                            try? FileManager.default.removeItem(at: child)
                            gate.release()
                            decisions.append(.init(
                                directory: "\(kind)/\(child.lastPathComponent)",
                                action: "removed",
                                reason: "stale staging with no manifest and no install running"))
                        } else {
                            decisions.append(.init(
                                directory: "\(kind)/\(child.lastPathComponent)",
                                action: "keep", reason: "an install holds the install gate"))
                        }
                    } else {
                        decisions.append(.init(
                            directory: "\(kind)/\(child.lastPathComponent)",
                            action: "keep", reason: "identity is not readable"))
                    }
                    continue
                }
                guard let lease = try? ModelLease.acquire(
                    store: self, model: manifest.modelId, version: manifest.version,
                    exclusive: true) else {
                    decisions.append(.init(directory: "\(kind)/\(child.lastPathComponent)",
                                           action: "keep", reason: "a live lease holds it"))
                    continue
                }
                try? FileManager.default.removeItem(at: child)
                lease.release()
                decisions.append(.init(directory: "\(kind)/\(child.lastPathComponent)",
                                       action: "removed", reason: "older than 24 hours and unlocked"))
            }
        }
        for decision in decisions {
            NSLog("[RetouchStudio] model cleanup %@: %@ (%@)", decision.directory,
                  decision.action, decision.reason)
        }
        return decisions
    }

    // MARK: - Helpers

    func validate(_ entry: ModelCatalogEntry) throws {
        do {
            try entry.validate(allowLocalHTTP: allowLocalHTTP)
        } catch {
            throw ModelStoreError.invalid("\(error)")
        }
        if let problem = entry.verificationProblem {
            throw ModelStoreError.unverified(problem)
        }
        for file in entry.files {
            guard Self.isAllowedSource(file.sourceUrl, entry: entry,
                                       allowLocalHTTP: allowLocalHTTP) else {
                throw ModelStoreError.invalid("\(file.sourceUrl) is not the recorded HTTPS source")
            }
        }
    }

    static func isAllowedSource(_ url: String, entry: ModelCatalogEntry,
                                allowLocalHTTP: Bool) -> Bool {
        ModelCatalogEntry.isRecordedFileSource(url, entrySource: entry.sourceUrl,
                                               allowLocalHTTP: allowLocalHTTP)
    }

    private func download(_ url: String, to destination: URL,
                          entry: ModelCatalogEntry, expectedBytes: Int,
                          onProgress: @escaping (Int64, Int64?) -> Void) async throws {
        try await download(url, to: destination, entry: entry, expectedBytes: expectedBytes,
                           redirectAllowList: catalog.redirectAllowList,
                           onProgress: onProgress, redirectHops: nil)
    }

    /// Same as `download`, with the two hooks the tests use: an explicit
    /// allow-list (so a refusal can be exercised without rewriting the shipped
    /// catalog) and a hop recorder (the audit trail).
    func download(_ url: String, to destination: URL,
                  entry: ModelCatalogEntry, expectedBytes: Int,
                  redirectAllowList: [ModelRedirectRule],
                  onProgress: @escaping (Int64, Int64?) -> Void,
                  redirectHops: (@Sendable (ModelRedirectHop) -> Void)?) async throws {
        guard let parsed = URL(string: url),
              Self.isAllowedSource(url, entry: entry, allowLocalHTTP: allowLocalHTTP) else {
            throw ModelStoreError.invalid("refusing an unrecorded source")
        }
        let origin = ModelRedirectHop(statusCode: 0, url: parsed)
        redirectHops?(origin)
        let transfer = ModelDownloadTransfer(destination: destination,
                                             expectedBytes: expectedBytes,
                                             onProgress: onProgress,
                                             allowLocalHTTP: allowLocalHTTP,
                                             rules: redirectAllowList,
                                             onRedirect: redirectHops)
        try await transfer.run(url: parsed, configuration: sessionConfiguration)
    }

    #if RETOUCH_TESTING
    /// Test-only access to the transfer boundary. Install has earlier cancellation
    /// checks; this exercises cancellation before the transfer installs its
    /// continuation without changing production behavior.
    func downloadForTesting(_ url: String, to destination: URL,
                            entry: ModelCatalogEntry, expectedBytes: Int,
                            afterContinuationInstall: (() -> Void)? = nil,
                            beforeTaskResume: (() -> Void)? = nil,
                            onProgress: @escaping (Int64, Int64?) -> Void = { _, _ in },
                            progressGate: (() -> Void)? = nil,
                            afterProgress: (() -> Void)? = nil) async throws {
        guard let parsed = URL(string: url),
              Self.isAllowedSource(url, entry: entry, allowLocalHTTP: allowLocalHTTP) else {
            throw ModelStoreError.invalid("refusing an unrecorded source")
        }
        let transfer = ModelDownloadTransfer(destination: destination,
                                             expectedBytes: expectedBytes,
                                             onProgress: onProgress,
                                             allowLocalHTTP: allowLocalHTTP,
                                             rules: [])
        #if RETOUCH_TESTING
        transfer.afterContinuationInstall = afterContinuationInstall
        transfer.beforeTaskResume = beforeTaskResume
        transfer.progressGate = progressGate
        transfer.afterProgress = afterProgress
        #endif
        try await transfer.run(url: parsed, configuration: sessionConfiguration)
    }
    #endif

    private func verifyFile(_ url: URL, path: String, size: Int, sha256: String) throws {
        let actualSize = (try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize) ?? -1
        guard actualSize == size else {
            throw ModelStoreError.unverified("\(path) has \(actualSize) bytes, expected \(size)")
        }
        let digest = try sha256File(url)
        guard digest == sha256 else {
            throw ModelStoreError.unverified("\(path) failed its SHA-256 check")
        }
    }

    private func readManifest(in directory: URL) throws -> ModelManifest {
        let url = directory.appendingPathComponent("manifest.json")
        let manifest = try JSONDecoder().decode(ModelManifest.self, from: Data(contentsOf: url))
        guard manifest.schema == ModelManifest.schemaName else {
            throw ModelStoreError.unverified("unrecognised version manifest")
        }
        return manifest
    }

    private func versionState(entry: ModelCatalogEntry, version: String) -> ModelVersionState {
        let active = (try? activePointer(entry.id))?.version
        let directory = layout.versionDirectory(model: entry.id, version: version)
        let manifest = try? readManifest(in: directory)
        return ModelVersionState(
            version: version, active: active == version,
            installedBytes: directorySize(directory),
            manifestOK: manifest?.modelId == entry.id && manifest?.version == version,
            installedAt: manifest.map { Date(timeIntervalSince1970: $0.installedAt) })
    }

    private func createPrivateDirectory(_ url: URL) throws {
        var isDirectory: ObjCBool = false
        if FileManager.default.fileExists(atPath: url.path, isDirectory: &isDirectory) {
            let values = try? url.resourceValues(forKeys: [.isSymbolicLinkKey, .isDirectoryKey])
            guard isDirectory.boolValue, values?.isSymbolicLink != true else {
                throw ModelStoreError.invalid(
                    "\(url.lastPathComponent) is not a private directory")
            }
            return
        }
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: true,
                                                attributes: [.posixPermissions: 0o700])
    }

    /// The three store-managed subdirectories must be real directories. This
    /// is checked before any mutation, so a symlink planted at `.staging`
    /// cannot redirect a download outside the store.
    private func prepareLayout() throws {
        try createPrivateDirectory(layout.root)
        for directory in [layout.staging, layout.quarantine, layout.locks] {
            try createPrivateDirectory(directory)
        }
    }

    /// Test builds let a child process die at a named boundary so crash
    /// recovery is exercised by a real `_exit`, never by a mocked flag.
    private func testCrashPoint(_ name: String) {
        #if RETOUCH_TESTING
        if ProcessInfo.processInfo.environment["RETOUCH_MODEL_TEST_CRASH"] == name {
            _exit(86)
        }
        #endif
    }

    private func writeJSON<T: Encodable>(_ value: T, to url: URL, fsync: Bool) throws {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys]
        let data = try encoder.encode(value)
        let temporary = url.deletingLastPathComponent().appendingPathComponent(
            ".\(url.lastPathComponent).\(UUID().uuidString).tmp")
        try data.write(to: temporary, options: [.atomic])
        if fsync, let handle = try? FileHandle(forWritingTo: temporary) {
            try? handle.synchronize()
            try? handle.close()
        }
        guard rename(temporary.path, url.path) == 0 else {
            try? FileManager.default.removeItem(at: temporary)
            throw ModelStoreError.invalid("could not publish \(url.lastPathComponent)")
        }
        if fsync, let directory = try? FileHandle(forReadingFrom: url.deletingLastPathComponent()) {
            try? directory.synchronize()
            try? directory.close()
        }
    }

    private func sha256File(_ url: URL) throws -> String {
        let handle = try FileHandle(forReadingFrom: url)
        defer { try? handle.close() }
        var hasher = SHA256()
        while autoreleasepool(invoking: {
            let block = try? handle.read(upToCount: 1 << 20)
            guard let block, !block.isEmpty else { return false }
            hasher.update(data: block)
            return true
        }) {}
        return hasher.finalize().map { String(format: "%02x", $0) }.joined()
    }

    private func directorySize(_ directory: URL) -> Int64 {
        guard let enumerator = FileManager.default.enumerator(
            at: directory, includingPropertiesForKeys: [.fileSizeKey, .isRegularFileKey]) else {
            return 0
        }
        var total: Int64 = 0
        for case let url as URL in enumerator {
            let values = try? url.resourceValues(forKeys: [.fileSizeKey, .isRegularFileKey])
            if values?.isRegularFile == true {
                total += Int64(values?.fileSize ?? 0)
            }
        }
        return total
    }
}

/// Bridges `URLSessionDownloadDelegate` progress into async/await. One
/// transfer owns one session; cancellation closes the session and resumes the
/// continuation exactly once.
private final class ModelDownloadTransfer: NSObject, URLSessionDownloadDelegate,
                                          @unchecked Sendable {
    /// Redirects a single file may follow. Each hop is re-checked against the
    /// allow-list, so a longer chain cannot launder a disallowed destination.
    static let maxRedirectHops = 3

    private let destination: URL
    private let expectedBytes: Int
    private let onProgress: (Int64, Int64?) -> Void
    private let allowLocalHTTP: Bool
    private let rules: [ModelRedirectRule]
    private let onRedirect: ((@Sendable (ModelRedirectHop) -> Void)?)
    private let lock = NSLock()
    private var continuation: CheckedContinuation<Void, Error>?
    private var session: URLSession?
    private var task: URLSessionDownloadTask?
    private var cancelled = false
    private var finished = false
    private var hops = 0
    /// Set by `refuse` for the single hop the delegate is answering; cleared when
    /// a redirect is admitted or a refusal is delivered.
    private var pendingRefusal: ModelStoreError?
    /// The scratch file this transfer was handed, while it still occupies the name.
    ///
    /// `URLSessionDownloadTask` reuses one temporary name for every hop of a
    /// redirect, and this path moves that file to its destination inside
    /// `didFinishDownloadingTo`. URLSession only removes the name itself when the task
    /// is cancelled or fails, so after a *successful* download — redirected or not —
    /// the name survives in the shared temporary directory, and the next download task
    /// in the process is handed that same occupied path and fails its move with "file
    /// exists". So the name is recorded as soon as the delegate sees it, dropped once
    /// the move has happened, and `finish` clears the name from disk before
    /// invalidating the session. A refusal before any body leaves the scratch file
    /// under the session's own control, which is why nothing else deletes it.
    private var unreleasedTempFile: URL?

    /// Set once the scratch file has been moved to its destination: from then on the
    /// name belongs to this transfer, not to URLSession.
    private var tempFileMoved = false
    #if RETOUCH_TESTING
    fileprivate var afterContinuationInstall: (() -> Void)?
    fileprivate var beforeTaskResume: (() -> Void)?
    fileprivate var progressGate: (() -> Void)?
    fileprivate var afterProgress: (() -> Void)?
    #endif

    init(destination: URL, expectedBytes: Int,
         onProgress: @escaping (Int64, Int64?) -> Void,
         allowLocalHTTP: Bool, rules: [ModelRedirectRule],
         onRedirect: ((@Sendable (ModelRedirectHop) -> Void)?) = nil) {
        self.destination = destination
        self.expectedBytes = expectedBytes
        self.onProgress = onProgress
        self.allowLocalHTTP = allowLocalHTTP
        self.rules = rules
        self.onRedirect = onRedirect
    }

    func run(url: URL, configuration: URLSessionConfiguration) async throws {
        try await withTaskCancellationHandler(operation: {
            try await withCheckedThrowingContinuation { (continuation: CheckedContinuation<Void, Error>) in
                lock.lock()
                if cancelled {
                    lock.unlock()
                    continuation.resume(throwing: CancellationError())
                    return
                }
                self.continuation = continuation
                lock.unlock()
                #if RETOUCH_TESTING
                afterContinuationInstall?()
                #endif
                let session = URLSession(configuration: configuration, delegate: self,
                                         delegateQueue: nil)
                let task = session.downloadTask(with: url)
                lock.lock()
                if cancelled || finished {
                    lock.unlock()
                    task.cancel()
                    session.invalidateAndCancel()
                    return
                }
                self.session = session
                self.task = task
                lock.unlock()
                #if RETOUCH_TESTING
                beforeTaskResume?()
                #endif
                task.resume()
            }
        }, onCancel: {
            self.cancel()
        })
    }

    private func cancel() {
        lock.lock()
        cancelled = true
        let session = self.session
        let task = self.task
        lock.unlock()
        task?.cancel()
        session?.invalidateAndCancel()
        finish(.failure(CancellationError()))
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask,
                    didWriteData bytesWritten: Int64, totalBytesWritten: Int64,
                    totalBytesExpectedToWrite: Int64) {
        #if RETOUCH_TESTING
        progressGate?()
        #endif
        // A delegate may already be on its callback stack when cancellation or a
        // later transfer wins. Only the active session and task may publish bytes.
        lock.lock()
        let isActive = !cancelled && !finished
            && session === self.session && task === self.task
        lock.unlock()
        if isActive {
            onProgress(totalBytesWritten,
                       totalBytesExpectedToWrite > 0 ? totalBytesExpectedToWrite : nil)
        }
        #if RETOUCH_TESTING
        afterProgress?()
        #endif
    }

    /// Follow a redirect only when the catalog admits its destination.
    ///
    /// The owner approved one recorded source per file; Hugging Face's XET CDN
    /// answers that source with a redirect, so refusing every redirect refuses
    /// the whole catalog. The allow-list is the reconciling object: it is data in
    /// the same catalog, it names host *and* path class, and the consent sheet
    /// prints it before the download starts. Everything this method rejects stays
    /// rejected — fail-closed, as before — and a refusal never quotes the full
    /// `Location`, because its query string is signed.
    func urlSession(_ session: URLSession, task: URLSessionTask,
                    willPerformHTTPRedirection response: HTTPURLResponse,
                    newRequest request: URLRequest,
                    completionHandler: @escaping (URLRequest?) -> Void) {
        guard let target = redirectDecision(statusCode: response.statusCode,
                                            location: response.value(
                                                forHTTPHeaderField: "Location"),
                                            from: response.url) else {
            lock.lock()
            let refused = pendingRefusal
            pendingRefusal = nil
            lock.unlock()
            completionHandler(nil)
            finish(.failure(refused ?? ModelStoreError.invalid(
                "the download refused a redirect")))
            return
        }
        lock.lock()
        hops += 1
        let hop = ModelRedirectHop(statusCode: response.statusCode, url: target)
        pendingRefusal = nil
        lock.unlock()
        onRedirect?(hop)
        NSLog("[RetouchStudio] model download redirect %d -> %@",
              response.statusCode, hop.display)
        var follow = request
        follow.url = target
        completionHandler(follow)
    }

    /// The rule, kept apart from the delegate so a test can drive every clause
    /// without a network. Returns the URL to follow, or nil after recording why
    /// the redirect was refused.
    private func redirectDecision(statusCode: Int, location: String?,
                                  from responseURL: URL?) -> URL? {
        // 1. Only a real redirect status is a redirect.
        guard [301, 302, 303, 307, 308].contains(statusCode) else {
            return refuse(statusCode: statusCode, url: nil,
                          reason: "is not a redirect this client follows")
        }
        // 6. Hop budget, checked before anything else is parsed.
        lock.lock()
        let used = hops
        lock.unlock()
        guard used < Self.maxRedirectHops else {
            return refuse(statusCode: statusCode, url: nil,
                          reason: "exceeds the \(Self.maxRedirectHops)-redirect budget")
        }
        // 2. A Location must exist and resolve against the URL that produced this
        //    response. HF sends relative Locations (the same-host 307 to
        //    /api/resolve-cache/), so resolution is part of the rule.
        guard let raw = location?.trimmingCharacters(in: .whitespacesAndNewlines),
              !raw.isEmpty else {
            return refuse(statusCode: statusCode, url: nil,
                          reason: "carried no Location")
        }
        guard let base = responseURL else {
            return refuse(statusCode: statusCode, url: nil,
                          reason: "has no request URL to resolve against")
        }
        guard let target = URL(string: raw, relativeTo: base)?.absoluteURL else {
            return refuse(statusCode: statusCode, url: nil,
                          reason: "has a Location that does not resolve")
        }
        guard raw.hasSafeRawModelRedirectPath else {
            return refuse(statusCode: statusCode, url: target,
                          reason: "has an unsafe Location path")
        }
        // 3. The destination must satisfy the rules the request URL had to pass.
        guard ModelCatalogEntry.isAllowedRedirectTarget(target, allowLocalHTTP: allowLocalHTTP)
        else {
            return refuse(statusCode: statusCode, url: target,
                          reason: "leaves the recorded source scheme, port or shape")
        }
        // 4 + 5. Host AND path class, from the catalog's allow-list. An empty
        //        list — the absent-key default — admits nothing.
        guard let host = target.host, !host.isEmpty else {
            return refuse(statusCode: statusCode, url: target,
                          reason: "names no host")
        }
        let path = target.modelRedirectPath
        guard rules.contains(where: {
            $0.host.caseInsensitiveCompare(host) == .orderedSame && path.hasPrefix($0.pathPrefix)
        }) else {
            return refuse(statusCode: statusCode, url: target,
                          reason: "is not an allowed redirect host and path")
        }
        return target
    }

    /// Records a refusal whose text names host and path only. Never the query:
    /// the XET `Location` carries a signed URL, and a fragment or userinfo could
    /// carry credentials too, so only the re-parsed host and path are quoted.
    private func refuse(statusCode: Int, url: URL?,
                        reason: String) -> URL? {
        // A raw Location may contain signed queries or userinfo. Quote only a
        // successfully parsed host and wire path; otherwise disclose no value.
        let subject: String
        if let url, let host = url.host, !host.isEmpty {
            subject = "\(host)\(url.modelRedirectPath)"
        } else {
            subject = "an unreadable Location"
        }
        lock.lock()
        pendingRefusal = ModelStoreError.invalid(
            "the download refused a redirect (\(reason)): HTTP \(statusCode) to \(subject)")
        lock.unlock()
        return nil
    }

    func urlSession(_ session: URLSession, downloadTask: URLSessionDownloadTask,
                    didFinishDownloadingTo location: URL) {
        lock.lock()
        let refusal = pendingRefusal
        pendingRefusal = nil
        // Whatever happens to these bytes, this transfer now owns the name until the
        // session is torn down.
        unreleasedTempFile = location
        lock.unlock()
        if let response = downloadTask.response as? HTTPURLResponse,
           response.statusCode != 200 {
            // A refused redirect leaves the 3xx as the final response. Say it was
            // our policy that refused, and why, instead of blaming the host.
            finish(.failure(refusal ?? ModelStoreError.invalid(
                "the model source answered HTTP \(response.statusCode)")))
            return
        }
        do {
            try FileManager.default.moveItem(at: location, to: destination)
            lock.lock()
            tempFileMoved = true
            lock.unlock()
            finish(.success(()))
        } catch {
            finish(.failure(error))
        }
    }

    func urlSession(_ session: URLSession, task: URLSessionTask,
                    didCompleteWithError error: Error?) {
        lock.lock()
        let refusal = pendingRefusal
        pendingRefusal = nil
        lock.unlock()
        if let error {
            // A cancelled delegate error is still a cancellation; the refusal only
            // explains a failure the session itself reported.
            if (error as? URLError)?.code == .cancelled || error is CancellationError {
                finish(.failure(CancellationError()))
            } else if let refusal {
                finish(.failure(refusal))
            } else {
                // URL errors can quote the complete request URL, including signed
                // query credentials. Keep the typed transport failure, not the
                // exception's arbitrary user-visible text.
                finish(.failure(ModelStoreError.invalid(
                    "the download failed while contacting the recorded source")))
            }
        } else if let refusal {
            finish(.failure(refusal))
        } else if let response = task.response as? HTTPURLResponse,
                  response.statusCode != 200 {
            // A bodyless non-200 (notably 404) may complete without invoking
            // didFinishDownloadingTo. Nil transport error is not proof of a file.
            finish(.failure(ModelStoreError.invalid(
                "the model source answered HTTP \(response.statusCode)")))
        } else {
            finish(.failure(ModelStoreError.invalid(
                "the download completed without a usable file")))
        }
    }

    private func finish(_ result: Result<Void, Error>) {
        lock.lock()
        guard !finished else { lock.unlock(); return }
        finished = true
        let continuation = self.continuation
        self.continuation = nil
        let session = self.session
        // Only a name this transfer moved away needs clearing: URLSession still owns
        // the scratch file when the body was never placed, and deleting it behind the
        // task's back is not this code's business.
        let tempFile = tempFileMoved ? unreleasedTempFile : nil
        unreleasedTempFile = nil
        tempFileMoved = false
        lock.unlock()
        if let tempFile {
            try? FileManager.default.removeItem(at: tempFile)
        }
        session?.finishTasksAndInvalidate()
        switch result {
        case .success: continuation?.resume()
        case .failure(let error): continuation?.resume(throwing: error)
        }
    }
}
