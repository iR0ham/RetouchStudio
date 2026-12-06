import Foundation

/// App-facing model state. All filesystem and download work goes through
/// `ModelStore`; this object only publishes snapshots to the view and owns the
/// one cancellable install task.
@MainActor
final class ModelManager: ObservableObject {
    enum Verdict: Equatable {
        case ok
        case failed(String)
    }

    struct InstallState: Equatable {
        let modelID: String
        let name: String
        let version: String
        let receivedBytes: Int64
        let totalBytes: Int64?
        /// Identifies the operation that published this snapshot. Progress from
        /// a cancelled operation must not mutate a later install or adoption.
        fileprivate let generation: UInt64

        var indeterminate: Bool { totalBytes == nil || (totalBytes ?? 0) <= 0 }
        var percent: Int {
            guard let totalBytes, totalBytes > 0 else { return 0 }
            return max(0, min(100, Int((Double(receivedBytes) / Double(totalBytes) * 100).rounded())))
        }
    }

    @Published private(set) var records: [ModelRecord] = []
    @Published private(set) var loading = false
    @Published private(set) var storeError: String?
    @Published private(set) var install: InstallState?
    @Published private(set) var verifyingKey: String?
    @Published private(set) var verdicts: [String: Verdict] = [:]
    @Published private(set) var diskUsage: Int64 = 0
    @Published private(set) var availableDisk: Int64?
    @Published private(set) var legacyBytes: [String: Int64] = [:]
    @Published var notice: String?
    /// The helper's `capability.list`, re-read with every snapshot so the
    /// chips cannot outlive the install they describe.
    @Published private(set) var capabilities: AICapabilityReport?
    /// Why there is no report (the helper is not running); nil while there is
    /// one or before the first answer.
    @Published private(set) var capabilityNote: String?

    private var store: ModelStore?
    private var installTask: Task<Void, Never>?
    private var installGeneration: UInt64 = 0
    private var lastProgressBytes: Int64 = 0
    /// Fetches the helper's report off the main thread. Production uses the
    /// real client; a test hands in a report derived from its own store.
    private let capabilityLoader: @Sendable () throws -> AICapabilityReport
    /// Progress callbacks cross from URLSession to the main actor. Keeping the
    /// scheduling boundary injectable lets the regression hold a real callback
    /// across cancellation and retry without relying on a timing window.
    private let progressScheduler: @Sendable (@escaping @MainActor () -> Void) -> Void

    init(store: ModelStore? = nil,
         capabilityLoader: @escaping @Sendable () throws -> AICapabilityReport
            = { try AICapabilityClient.fetch() },
         progressScheduler: @escaping @Sendable (@escaping @MainActor () -> Void) -> Void
            = { update in Task { @MainActor in update() } }) {
        self.store = store
        self.capabilityLoader = capabilityLoader
        self.progressScheduler = progressScheduler
    }

    /// The catalog the manager is showing, when its store has been built. The
    /// consent sheet reads the redirect allow-list from here so the user approves
    /// the destinations and not only the recorded source.
    var catalog: ModelCatalog? { store?.catalog }

    var isDownloading: Bool { install != nil }

    func key(_ model: String, _ version: String) -> String { "\(model)@\(version)" }

    // MARK: - Snapshot

    func refresh() async {
        loading = true
        storeError = nil
        do {
            let store = try ensureStore()
            let snapshot = await Task.detached(priority: .userInitiated) { [store] in
                let records = store.records()
                var legacy: [String: Int64] = [:]
                for record in records {
                    if let bytes = store.legacyBytes(record.entry) { legacy[record.id] = bytes }
                }
                return (records, store.diskUsage(), store.availableBytes(), legacy)
            }.value
            records = snapshot.0
            diskUsage = snapshot.1
            availableDisk = snapshot.2
            legacyBytes = snapshot.3
        } catch {
            records = []
            legacyBytes = [:]
            storeError = error.localizedDescription
        }
        loading = false
        await refreshCapabilities()
    }

    /// Re-asks the helper. Every mutation in this object ends in `refresh()`,
    /// so adopting, installing, activating or removing a version all land here
    /// and the rows, the chips and the export pre-flight (`EditorModel`) read
    /// the same answer instead of drifting apart until the sheet is reopened.
    private func refreshCapabilities() async {
        let loader = capabilityLoader
        let report = await Task.detached(priority: .utility) {
            try? loader()
        }.value
        capabilities = report
        capabilityNote = report == nil ? L10n.current.capabilityHelperStopped : nil
    }

    /// Runs at app launch, before any model is loaded. It has no UI, so every
    /// decision is logged; a locked or unidentifiable tree is never removed.
    static func cleanupAtStartup() {
        DispatchQueue.global(qos: .utility).async {
            do {
                let store = try ModelStore.production()
                _ = store.cleanup()
            } catch {
                NSLog("[RetouchStudio] model cleanup skipped: %@", "\(error)")
            }
        }
    }

    // MARK: - Install

    func install(_ entry: ModelCatalogEntry) {
        guard installTask == nil else { return }
        let store: ModelStore
        do {
            store = try ensureStore()
        } catch {
            notice = UpdateRedaction.redact(in: error.localizedDescription)
            return
        }
        installGeneration &+= 1
        let generation = installGeneration
        lastProgressBytes = 0
        install = InstallState(modelID: entry.id, name: entry.name, version: entry.version,
                               receivedBytes: 0,
                               totalBytes: entry.sizeBytes.map { Int64($0) },
                               generation: generation)
        notice = nil
        let scheduleProgress = progressScheduler
        installTask = Task { [weak self] in
            do {
                _ = try await store.install(entry) { update in
                    scheduleProgress { [weak self] in
                        self?.apply(update, generation: generation)
                    }
                }
                self?.notice = L10n.current.modelsDownloaded(entry.name)
            } catch {
                self?.notice = Self.message(for: error)
            }
            self?.install = nil
            self?.installTask = nil
            await self?.refresh()
        }
    }

    func cancelInstall() {
        installTask?.cancel()
    }

    private func apply(_ update: ModelTransferProgress, generation: UInt64) {
        guard var current = install, current.generation == generation else { return }
        // URLSession reports small chunks; republish at most once per megabyte
        // so the main thread is not woken thousands of times.
        guard update.receivedBytes - lastProgressBytes >= 1 << 20
                || update.receivedBytes >= (current.totalBytes ?? Int64.max) - 1 << 20 else {
            return
        }
        lastProgressBytes = update.receivedBytes
        current = InstallState(modelID: current.modelID, name: current.name,
                               version: current.version,
                               receivedBytes: update.receivedBytes,
                               totalBytes: update.totalBytes ?? current.totalBytes,
                               generation: generation)
        install = current
    }

    // MARK: - Verification and version control

    func verify(_ record: ModelRecord, version: String) async {
        let key = key(record.id, version)
        verifyingKey = key
        verdicts[key] = nil
        do {
            let store = try ensureStore()
            let report = try await Task.detached(priority: .userInitiated) { [store] in
                try store.verify(record.entry, version: version, full: true)
            }.value
            verdicts[key] = report.ok
                ? .ok
                : .failed(report.problems.first.map { "\($0.file): \($0.reason)" } ?? "unknown")
        } catch {
            verdicts[key] = .failed(Self.message(for: error))
        }
        verifyingKey = nil
    }

    func activate(_ record: ModelRecord, version: String) async {
        do {
            let store = try ensureStore()
            try await Task.detached(priority: .userInitiated) { [store] in
                try store.activate(record.entry, version: version)
            }.value
            notice = L10n.current.modelsActivated(record.entry.name, version)
        } catch {
            notice = Self.message(for: error)
        }
        await refresh()
    }

    func remove(_ record: ModelRecord, version: String) async {
        do {
            let store = try ensureStore()
            try await Task.detached(priority: .userInitiated) { [store] in
                try store.delete(record.entry, version: version)
            }.value
            ModelActivity.shared.forget(record.id)
            verdicts[key(record.id, version)] = nil
            notice = L10n.current.modelsRemoved(record.entry.name)
        } catch {
            notice = Self.message(for: error)
        }
        await refresh()
    }

    func removeAll(_ record: ModelRecord) async {
        do {
            let store = try ensureStore()
            try await Task.detached(priority: .userInitiated) { [store] in
                try store.deleteAll(record.entry)
            }.value
            ModelActivity.shared.forget(record.id)
            notice = L10n.current.modelsRemoved(record.entry.name)
        } catch {
            notice = Self.message(for: error)
        }
        await refresh()
    }

    /// Adopts a flat install. Returns the task that does the work so a caller
    /// (the view's alert, or a test) can await the adoption; the last step is
    /// always `refresh()`, which re-reads the capability report the chips and
    /// the export pre-flight use.
    @discardableResult
    func migrateLegacy(_ record: ModelRecord) -> Task<Void, Never>? {
        guard installTask == nil else { return nil }
        let store: ModelStore
        do {
            store = try ensureStore()
        } catch {
            notice = UpdateRedaction.redact(in: error.localizedDescription)
            return nil
        }
        installGeneration &+= 1
        let generation = installGeneration
        lastProgressBytes = 0
        install = InstallState(modelID: record.id, name: record.entry.name,
                               version: record.entry.version, receivedBytes: 0,
                               totalBytes: record.entry.sizeBytes.map { Int64($0) },
                               generation: generation)
        notice = nil
        let scheduleProgress = progressScheduler
        let task = Task { [weak self] in
            do {
                _ = try await store.migrateLegacy(record.entry) { update in
                    scheduleProgress { [weak self] in self?.apply(update, generation: generation) }
                }
                self?.notice = L10n.current.modelsMigrated(record.entry.name)
            } catch {
                self?.notice = Self.message(for: error)
            }
            self?.install = nil
            self?.installTask = nil
            await self?.refresh()
        }
        installTask = task
        return task
    }

    // MARK: - Helpers

    private func ensureStore() throws -> ModelStore {
        if let store { return store }
        let created = try ModelStore.production()
        store = created
        return created
    }

    /// The one sentence builder for a failure this tier did not author.
    ///
    /// `ModelStoreError.detail` carries volume paths and, because a catalog entry can be
    /// redirected, text from a remote service; a foreign error's description can carry a
    /// signed URL too. All of it lands on the Model Manager card, so all of it goes through
    /// `UpdateRedaction` — the funnel the update tier already uses, which keeps
    /// scheme + host + path and drops userinfo, query and fragment. Its `://` precondition is
    /// not widened here (an owner decision recorded in Tests/UpdateNetworkTests.swift), so a
    /// detail with no URL in it comes back byte-identical.
    static func message(for error: Error) -> String {
        if error is CancellationError { return L10n.current.modelsDownloadCancelled }
        guard let error = error as? ModelStoreError else {
            return UpdateRedaction.redact(in: error.localizedDescription)
        }
        let detail = UpdateRedaction.redact(in: error.detail)
        switch error.code {
        case "E_CANCELLED": return L10n.current.modelsDownloadCancelled
        case "E_MODEL_LEASED": return L10n.current.modelsInUseRetry
        case "E_MODEL_UNVERIFIED": return L10n.current.modelsUnverified(detail)
        case "E_MODEL_MISSING": return L10n.current.modelsMissingFile(detail)
        default: return detail
        }
    }
}
