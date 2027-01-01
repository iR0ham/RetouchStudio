import CryptoKit
import Darwin
import Foundation

signal(SIGPIPE, SIG_IGN)
setvbuf(stdout, nil, _IOLBF, 0)

// W5-2 model store suite. Downloads go to a loopback HTTP server; leases are
// held by real child processes (this same binary re-executed); crashes are real
// `_exit`/SIGKILL events, never a mocked flag.

/// Every fixture catalog lists `macos-arm64`, so parent and child must resolve
/// the same platform even when the suite is compiled for the other arch: a child
/// that inferred it from `#if arch` would refuse its own install before
/// downloading. Declared first because the child branch below runs before any
/// later top-level statement is initialized.
let fixturePlatform = "macos-arm64"

var failures: [String] = []

func check(_ condition: Bool, _ label: String, _ detail: String = "") {
    if condition {
        print("  ✓ \(label)\(detail.isEmpty ? "" : " — \(detail)")")
    } else {
        print("  ✗ \(label)\(detail.isEmpty ? "" : " — \(detail)")")
        failures.append(label)
    }
}

func runBlocking<T>(_ body: @escaping () async throws -> T) -> Result<T, Error> {
    let semaphore = DispatchSemaphore(value: 0)
    let box = ResultBox<T>()
    // Detached on purpose: top-level code is MainActor-isolated, and blocking
    // that actor would deadlock the very work being awaited.
    Task.detached(priority: .userInitiated) {
        do { box.result = .success(try await body()) }
        catch { box.result = .failure(error) }
        semaphore.signal()
    }
    semaphore.wait()
    return box.result!
}

final class ResultBox<T>: @unchecked Sendable {
    var result: Result<T, Error>?
}

final class LockedResultBox<T>: @unchecked Sendable {
    private let lock = NSLock()
    private var stored: Result<T, Error>?

    func set(_ result: Result<T, Error>) {
        lock.lock()
        stored = result
        lock.unlock()
    }

    func get() -> Result<T, Error>? {
        lock.lock()
        defer { lock.unlock() }
        return stored
    }
}

final class LockedCounter: @unchecked Sendable {
    private let lock = NSLock()
    private var stored = 0

    func increment() {
        lock.lock()
        stored += 1
        lock.unlock()
    }

    var value: Int {
        lock.lock()
        defer { lock.unlock() }
        return stored
    }
}

/// Holds real main-actor progress callbacks so a test can release an old one
/// after a retry has started. No store or transfer behaviour is mocked.
final class HeldProgressScheduler: @unchecked Sendable {
    private let lock = NSLock()
    private var pending: [@MainActor () -> Void] = []

    func schedule(_ callback: @escaping @MainActor () -> Void) {
        lock.lock()
        pending.append(callback)
        lock.unlock()
    }

    var count: Int {
        lock.lock()
        defer { lock.unlock() }
        return pending.count
    }

    func take() -> (@MainActor () -> Void)? {
        lock.lock()
        defer { lock.unlock() }
        guard !pending.isEmpty else { return nil }
        return pending.removeFirst()
    }
}

func waitForCondition(_ condition: () -> Bool, timeout: TimeInterval = 5) async -> Bool {
    let deadline = Date().addingTimeInterval(timeout)
    while Date() < deadline {
        if condition() { return true }
        await Task.yield()
    }
    return condition()
}

func waitForSemaphore(_ semaphore: DispatchSemaphore,
                      timeout: TimeInterval = 5) async -> Bool {
    await withCheckedContinuation { continuation in
        DispatchQueue.global().async {
            continuation.resume(returning: semaphore.wait(timeout: .now() + timeout) == .success)
        }
    }
}

/// Runs a main-actor async body on this thread while pumping the main run
/// loop, so the actor can make progress between awaits.
///
/// `runBlocking` cannot be used for these: it parks the main thread on a
/// semaphore, and anything that returns to the main actor would deadlock.
func runOnMain<T>(_ body: @escaping @MainActor () async -> T) -> T {
    let box = ResultBox<T>()
    Task { @MainActor in
        box.result = .success(await body())
    }
    let deadline = Date().addingTimeInterval(300)
    while box.result == nil && Date() < deadline {
        RunLoop.main.run(until: Date().addingTimeInterval(0.02))
    }
    guard let result = box.result else {
        fatalError("runOnMain timed out")
    }
    return try! result.get()
}

func childExit(_ code: Int32) -> Never {
    fflush(stdout)
    exit(code)
}

// MARK: - Child modes

let arguments = CommandLine.arguments
if arguments.count > 1 {
    switch arguments[1] {
    case "--hold-lock":
        // --hold-lock <path> <sh|ex> <seconds>
        guard arguments.count >= 5 else { childExit(64) }
        do {
            let file = try LockFile.open(URL(fileURLWithPath: arguments[2]))
            try file.acquire(exclusive: arguments[3] == "ex", timeout: 10,
                             busyMessage: "held")
            print("locked")
            fflush(stdout)
            Thread.sleep(forTimeInterval: TimeInterval(arguments[4]) ?? 60)
            childExit(0)
        } catch {
            print("lock-error \(error)")
            childExit(65)
        }
    case "--install-once":
        // --install-once <catalog> <root> <model-id> <base>
        guard arguments.count >= 6 else { childExit(64) }
        do {
            let catalog = try loadFixtureCatalog(path: arguments[2], base: arguments[5])
            guard let entry = catalog.entry(id: arguments[4]) else { childExit(66) }
            let store = ModelStore(root: URL(fileURLWithPath: arguments[3]),
                                   catalog: catalog, platform: fixturePlatform,
                                   allowLocalHTTP: true)
            switch runBlocking({ _ = try await store.install(entry) }) {
            case .success: print("installed"); childExit(0)
            case .failure(let error):
                if let storeError = error as? ModelStoreError {
                    print("code=\(storeError.code)")
                    childExit(storeError.code == "E_MODEL_LEASED" ? 3 : 2)
                }
                print("error=\(error)")
                childExit(2)
            }
        } catch {
            print("error=\(error)")
            childExit(2)
        }
    case "--delete-once":
        // --delete-once <catalog> <root> <model-id> <version> <base>
        guard arguments.count >= 7 else { childExit(64) }
        do {
            let catalog = try loadFixtureCatalog(path: arguments[2], base: arguments[6])
            guard let entry = catalog.entry(id: arguments[4]) else { childExit(66) }
            let store = ModelStore(root: URL(fileURLWithPath: arguments[3]),
                                   catalog: catalog, platform: fixturePlatform,
                                   allowLocalHTTP: true)
            try store.delete(entry, version: arguments[5])
            print("deleted")
            childExit(0)
        } catch {
            print("error=\(error)")
            childExit(2)
        }
    default:
        break
    }
}

// MARK: - Fixtures and helpers

let testsRoot = URL(fileURLWithPath:
    ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? FileManager.default.currentDirectoryPath)
let fixtureDirectory = testsRoot.appendingPathComponent("Tests/Fixtures/model-store")
let scratchRoot = FileManager.default.temporaryDirectory
    .appendingPathComponent("retouch-modelstore-\(UUID().uuidString)")
try? FileManager.default.createDirectory(at: scratchRoot, withIntermediateDirectories: true)

struct StorePaths {
    let root: URL
    let store: ModelStore
    let catalog: ModelCatalog
}

func loadFixtureCatalog(path: String, base: String) throws -> ModelCatalog {
    let data = try Data(contentsOf: URL(fileURLWithPath: path))
    guard let text = String(data: data, encoding: .utf8) else {
        throw ModelCatalog.LoadError.unreadable("fixture is not UTF-8")
    }
    let expanded = text.replacingOccurrences(of: "{base}", with: base)
    return try ModelCatalog.load(data: Data(expanded.utf8), allowLocalHTTP: true)
}

func catalogData(containing ids: Set<String>, base: String,
                 without key: String? = nil) throws -> Data {
    let full = try Data(contentsOf: URL(fileURLWithPath: fixturePath("catalog-fixture.json")))
    var object = try JSONSerialization.jsonObject(with: full) as! [String: Any]
    let entries = object["entries"] as! [[String: Any]]
    object["entries"] = entries.filter { ids.contains($0["id"] as? String ?? "") }
    if let key { object.removeValue(forKey: key) }
    let filtered = try JSONSerialization.data(withJSONObject: object)
    let text = String(data: filtered, encoding: .utf8)!
    return Data(text.replacingOccurrences(of: "{base}", with: base).utf8)
}

/// The shipped catalog, decoded once. Its allow-list is the source of truth for
/// both hosts' fixtures, so a rule added on one side shows up on the other.
func shippedCatalog() -> ModelCatalog {
    if let cached = shippedCatalogCache { return cached }
    let loaded = try! ModelCatalog.load(
        url: testsRoot.appendingPathComponent("Resources/model-catalog.json"))
    shippedCatalogCache = loaded
    return loaded
}

var shippedCatalogCache: ModelCatalog?

/// The shared fixture's allow-list, taken from the shipped catalog plus a loopback
/// stand-in for each measured destination. Nothing here contacts a real host.
func redirectRules() -> [[String: Any]] {
    shippedCatalog().redirectAllowList.map {
        ["host": $0.host, "pathPrefix": $0.pathPrefix]
    } + [
        ["host": "127.0.0.1", "pathPrefix": "/allowed-dest/"],
        ["host": "localhost", "pathPrefix": "/allowed-relative/"],
    ]
}

/// Builds catalog bytes for `entryId` whose file lives at `{base}/good/payload.bin`,
/// with the allow-list set exactly as asked. `nil` rules drop the key entirely,
/// which is the default that must reproduce today's refuse-everything behaviour.
/// `path` retargets the single recorded file URL (`{base}` + path) so an install-level
/// case can aim a redirect at its own route instead of mutating `/good/payload.bin`
/// and making an earlier download in the same server fail; the entry source stays on
/// the recorded host either way.
func redirectCatalog(entryId: String, base: String, rules: [[String: Any]?]?,
                     path: String = "/good/payload.bin") throws -> Data {
    let full = try Data(contentsOf: URL(fileURLWithPath: fixturePath("catalog-fixture.json")))
    var object = try JSONSerialization.jsonObject(with: full) as! [String: Any]
    var entries = (object["entries"] as! [[String: Any]])
        .filter { ($0["id"] as? String) == entryId }
    // Rewrite the decoded value before serialization. JSONSerialization escapes
    // `/` as `\/`, so replacing the serialized URL text silently left the fixture
    // on `/good/payload.bin` and made the install-level case test the wrong route.
    for entryIndex in entries.indices {
        var files = entries[entryIndex]["files"] as! [[String: Any]]
        for fileIndex in files.indices {
            files[fileIndex]["sourceUrl"] = "{base}" + path
        }
        entries[entryIndex]["files"] = files
    }
    object["entries"] = entries
    if let rules {
        object["redirectAllowList"] = rules.compactMap { $0 }
    } else {
        object.removeValue(forKey: "redirectAllowList")
    }
    let text = String(data: try JSONSerialization.data(withJSONObject: object),
                      encoding: .utf8)!
    return Data(text.replacingOccurrences(of: "{base}", with: base).utf8)
}

/// A store over one redirect fixture entry, with the allow-list given explicitly
/// so no test has to rewrite the shared catalog to exercise a refusal.
func redirectStore(_ server: FixtureServer, rules: [ModelRedirectRule],
                   rootName: String = "redirect",
                   entryId: String = "fixture-good",
                   path: String = "/good/payload.bin",
                   sessionConfiguration: URLSessionConfiguration = .ephemeral) -> StorePaths {
    let catalog = try! ModelCatalog.load(
        data: redirectCatalog(entryId: entryId, base: server.base,
                              rules: rules.map { ["host": $0.host, "pathPrefix": $0.pathPrefix] },
                              path: path),
        allowLocalHTTP: true)
    let root = scratchRoot.appendingPathComponent(
        "\(rootName)-\(UUID().uuidString)", isDirectory: true)
    try! FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    return StorePaths(root: root,
                      store: ModelStore(root: root, catalog: catalog, platform: fixturePlatform,
                                        allowLocalHTTP: true,
                                        sessionConfiguration: sessionConfiguration),
                      catalog: catalog)
}

/// Drives one download through the same private path `install` uses, recording the
/// hop list the audit trail would carry. Returns the thrown error, if any.
func runRedirectDownload(_ paths: StorePaths, _ sourceURL: String, expectedBytes: Int,
                         destination: URL? = nil,
                         hops: @escaping (ModelRedirectHop) -> Void = { _ in })
    -> Result<Void, Error> {
    let destination = destination ?? paths.root.appendingPathComponent(
        "payload-\(UUID().uuidString).bin")
    let good = paths.catalog.entry(id: "fixture-good")!
    return runBlocking {
        try await paths.store.download(sourceURL, to: destination, entry: good,
                                       expectedBytes: expectedBytes,
                                       redirectAllowList: paths.catalog.redirectAllowList,
                                       onProgress: { _, _ in }, redirectHops: hops)
    }
}

func failureDetail(_ result: Result<Void, Error>) -> String {
    switch result {
    case .success: return ""
    case .failure(let error): return error.localizedDescription
    }
}


/// Drops keys from selected entries of the full fixture catalog. Used to prove a
/// field is optional on decode: an entry with the key absent must still load.
func catalogData(dropping keys: [String], from ids: Set<String>, base: String) throws -> Data {
    let full = try Data(contentsOf: URL(fileURLWithPath: fixturePath("catalog-fixture.json")))
    var object = try JSONSerialization.jsonObject(with: full) as! [String: Any]
    var entries = object["entries"] as! [[String: Any]]
    for index in entries.indices where ids.contains(entries[index]["id"] as? String ?? "") {
        for key in keys { entries[index].removeValue(forKey: key) }
    }
    object["entries"] = entries.filter { ids.contains($0["id"] as? String ?? "") }
    let filtered = try JSONSerialization.data(withJSONObject: object)
    return Data(String(data: filtered, encoding: .utf8)!
        .replacingOccurrences(of: "{base}", with: base).utf8)
}

func fixturePath(_ name: String) -> String {
    fixtureDirectory.appendingPathComponent(name).path
}

func workerPython() -> String? {
    [
        ProcessInfo.processInfo.environment["RETOUCH_WORKER_PYTHON"],
        testsRoot.appendingPathComponent("worker/.venv/bin/python3").path,
        "/usr/bin/python3",
    ].compactMap { $0 }.first { FileManager.default.isExecutableFile(atPath: $0) }
}

func makeStore(_ server: FixtureServer, _ name: String = "fixture-good",
               fixture: String = "catalog-valid.json",
               allowLocalHTTP: Bool = true) -> StorePaths {
    let catalog = try! loadFixtureCatalog(path: fixturePath(fixture), base: server.base)
    let root = scratchRoot.appendingPathComponent(UUID().uuidString, isDirectory: true)
    try! FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
    let store = ModelStore(root: root, catalog: catalog, platform: fixturePlatform,
                           allowLocalHTTP: allowLocalHTTP)
    return StorePaths(root: root, store: store, catalog: catalog)
}

func entry(_ paths: StorePaths, _ id: String) -> ModelCatalogEntry {
    paths.catalog.entry(id: id)!
}

// The worker's load path checks unsigned file sizes, so a fixture that stands
// in for a real model must have the recorded size. Sparse, so it costs no disk.
func writeSizedFixture(at url: URL, bytes: Int) {
    FileManager.default.createFile(atPath: url.path, contents: nil)
    let handle = try! FileHandle(forWritingTo: url)
    try! handle.truncate(atOffset: UInt64(bytes))
    try! handle.close()
}

func expectCode(_ result: Result<Void, Error>, _ code: String, _ label: String) {
    switch result {
    case .success:
        check(false, label, "expected \(code), got success")
    case .failure(let error):
        let actual = (error as? ModelStoreError)?.code ?? "\(error)"
        check(actual == code, label, actual)
    }
}

func versionDirectory(_ paths: StorePaths, _ id: String, _ version: String) -> URL {
    paths.store.layout.versionDirectory(model: id, version: version)
}

func stagingChildren(_ paths: StorePaths) -> [String] {
    (try? FileManager.default.contentsOfDirectory(
        atPath: paths.store.layout.staging.path)) ?? []
}

func quarantineChildren(_ paths: StorePaths) -> [String] {
    (try? FileManager.default.contentsOfDirectory(
        atPath: paths.store.layout.quarantine.path)) ?? []
}

func runChild(_ arguments: [String], environment: [String: String] = [:]) -> (status: Int32, output: String) {
    let process = Process()
    process.executableURL = URL(fileURLWithPath: CommandLine.arguments[0])
    process.arguments = arguments
    var env = ProcessInfo.processInfo.environment
    for (key, value) in environment { env[key] = value }
    process.environment = env
    let pipe = Pipe()
    process.standardOutput = pipe
    process.standardError = pipe
    try! process.run()
    let data = pipe.fileHandleForReading.readDataToEndOfFile()
    process.waitUntilExit()
    return (process.terminationStatus, String(data: data, encoding: .utf8) ?? "")
}

func launchHolder(_ lockPath: String, exclusive: Bool) -> (Process, Pipe) {
    let process = Process()
    process.executableURL = URL(fileURLWithPath: CommandLine.arguments[0])
    process.arguments = ["--hold-lock", lockPath, exclusive ? "ex" : "sh", "60"]
    let pipe = Pipe()
    process.standardOutput = pipe
    process.standardError = pipe
    try! process.run()
    return (process, pipe)
}

func waitForLine(_ pipe: Pipe, containing marker: String) -> Bool {
    var data = Data()
    while !data.contains(0x0A) {
        let chunk = pipe.fileHandleForReading.availableData
        if chunk.isEmpty { return false }
        data.append(chunk)
        if data.count > 4096 { break }
    }
    return String(data: data, encoding: .utf8)?.contains(marker) == true
}

func waitForLocked(_ pipe: Pipe) -> Bool {
    waitForLine(pipe, containing: "locked")
}

/// Reads one newline-terminated line, byte by byte, so a test can follow a
/// worker through several steps without losing the buffered remainder.
func readLine(_ pipe: Pipe) -> String? {
    var bytes: [UInt8] = []
    while true {
        let chunk = pipe.fileHandleForReading.readData(ofLength: 1)
        if chunk.isEmpty {
            return bytes.isEmpty ? nil : String(bytes: bytes, encoding: .utf8)
        }
        if chunk[0] == 0x0A {
            return String(bytes: bytes, encoding: .utf8)
        }
        bytes.append(contentsOf: chunk)
    }
}

func launchInstall(catalog: String, root: URL, id: String, base: String,
                   crash: String? = nil) -> Process {
    let process = Process()
    process.executableURL = URL(fileURLWithPath: CommandLine.arguments[0])
    process.arguments = ["--install-once", catalog, root.path, id, base]
    var env = ProcessInfo.processInfo.environment
    if let crash { env["RETOUCH_MODEL_TEST_CRASH"] = crash }
    process.environment = env
    process.standardOutput = FileHandle.nullDevice
    process.standardError = FileHandle.nullDevice
    try! process.run()
    return process
}

func waitForPath(_ url: URL, timeout: TimeInterval = 10) -> Bool {
    let deadline = Date().addingTimeInterval(timeout)
    while Date() < deadline {
        if FileManager.default.fileExists(atPath: url.path) { return true }
        usleep(20_000)
    }
    return FileManager.default.fileExists(atPath: url.path)
}

func age(_ url: URL, by seconds: TimeInterval) {
    try? FileManager.default.setAttributes(
        [.modificationDate: Date().addingTimeInterval(-seconds)], ofItemAtPath: url.path)
}

func writeManifest(in directory: URL, model: String, version: String) {
    try? FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
    let manifest = ModelManifest(
        schema: ModelManifest.schemaName, modelId: model, version: version,
        catalogVersion: "fixture-1", manifestSha256: "0",
        files: [ModelManifestFile(path: "payload.bin", sizeBytes: 12, sha256: "0")],
        installedAt: Date().timeIntervalSince1970)
    let data = try! JSONEncoder().encode(manifest)
    try! data.write(to: directory.appendingPathComponent("manifest.json"))
}

/// Loopback HTTP server with per-path body, delay and mid-body disconnect.
/// A transport seam that deliberately returns a failure message containing the
/// complete signed request URL. Production must not copy that text to the user.
final class LeakyTransportProtocol: URLProtocol {
    private static let lock = NSLock()
    private static var message = ""

    static func setFailureMessage(_ value: String) {
        lock.lock(); defer { lock.unlock() }
        message = value
    }

    private static func failureMessage() -> String {
        lock.lock(); defer { lock.unlock() }
        return message
    }

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }

    override func startLoading() {
        client?.urlProtocol(self, didFailWithError: NSError(
            domain: NSURLErrorDomain, code: NSURLErrorCannotConnectToHost,
            userInfo: [NSLocalizedDescriptionKey: Self.failureMessage()]))
    }

    override func stopLoading() {}
}

final class FixtureServer: @unchecked Sendable {
    private struct Route {
        var body: Data
        var status: Int
        var delayMicroseconds: useconds_t
        var dropAfter: Int?
        /// Sent as `Location` so a route can answer 302/307. It is written
        /// verbatim, which is what lets a test serve the relative Location
        /// Hugging Face sends for its same-host cache redirect. An empty string
        /// still emits the header; additionalLocations can reproduce the actual
        /// repeated-header response Foundation rejects before redirect delegation.
        var location: String?
        var additionalLocations: [String]
    }

    let port: UInt16
    private let listenFD: Int32
    private let lock = NSLock()
    private var routes: [String: Route] = [:]
    private var requestCount = 0
    private var requestedPaths: [String] = []
    private var running = true
    private let acceptQueue = DispatchQueue(label: "retouch.fixture-http.accept")

    init() throws {
        let fd = socket(AF_INET, SOCK_STREAM, 0)
        guard fd >= 0 else { throw NSError(domain: "fixture", code: 1) }
        var reuse: Int32 = 1
        setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &reuse, socklen_t(MemoryLayout<Int32>.size))
        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = 0
        address.sin_addr = in_addr(s_addr: inet_addr("127.0.0.1"))
        let bindResult = withUnsafePointer(to: &address) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(fd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindResult == 0 else { Darwin.close(fd); throw NSError(domain: "fixture", code: 2) }
        var actual = sockaddr_in()
        var length = socklen_t(MemoryLayout<sockaddr_in>.size)
        _ = withUnsafeMutablePointer(to: &actual) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                getsockname(fd, $0, &length)
            }
        }
        port = UInt16(bigEndian: actual.sin_port)
        guard listen(fd, 32) == 0 else { Darwin.close(fd); throw NSError(domain: "fixture", code: 3) }
        listenFD = fd
    }

    var base: String { "http://127.0.0.1:\(port)" }

    func serve(_ path: String, _ body: String, status: Int = 200,
               delayMicroseconds: useconds_t = 0, dropAfter: Int? = nil,
               location: String? = nil, additionalLocations: [String] = []) {
        lock.lock()
        routes[path] = Route(body: Data(body.utf8), status: status,
                             delayMicroseconds: delayMicroseconds, dropAfter: dropAfter,
                             location: location, additionalLocations: additionalLocations)
        lock.unlock()
    }

    /// Serves a redirect. The body is empty and `Content-Length: 0` is written, so
    /// the client has nothing to read but the `Location`.
    func redirect(_ path: String, to location: String, status: Int = 302) {
        serve(path, "", status: status, location: location)
    }

    func start() {
        acceptQueue.async { [weak self] in
            while let self {
                self.lock.lock()
                let alive = self.running
                self.lock.unlock()
                if !alive { return }
                let client = Darwin.accept(self.listenFD, nil, nil)
                if client < 0 { return }
                DispatchQueue.global().async { self.handle(client) }
            }
        }
    }

    func stop() {
        lock.lock()
        running = false
        lock.unlock()
        Darwin.shutdown(listenFD, SHUT_RDWR)
        Darwin.close(listenFD)
    }

    func count() -> Int {
        lock.lock(); defer { lock.unlock() }
        return requestCount
    }

    func paths() -> [String] {
        lock.lock(); defer { lock.unlock() }
        return requestedPaths
    }

    private func handle(_ client: Int32) {
        defer { Darwin.close(client) }
        var buffer = [UInt8](repeating: 0, count: 4096)
        var request = Data()
        while request.count < 16384 {
            let read = buffer.withUnsafeMutableBytes {
                Darwin.read(client, $0.baseAddress, 4096)
            }
            if read <= 0 { break }
            request.append(buffer, count: read)
            if request.range(of: Data("\r\n\r\n".utf8)) != nil { break }
        }
        guard let head = String(data: request, encoding: .utf8),
              let first = head.split(separator: "\r\n").first else { return }
        let parts = first.split(separator: " ")
        guard parts.count >= 2 else { return }
        let path = String(parts[1]).split(separator: "?").first.map(String.init) ?? "/"
        lock.lock()
        requestCount += 1
        requestedPaths.append(path)
        let route = routes[path]
        lock.unlock()
        guard let route else {
            send(client, status: 404, body: Data("missing".utf8))
            return
        }
        var header = "HTTP/1.1 \(route.status) \(route.status == 200 ? "OK" : "Error")\r\n"
        header += "Content-Length: \(route.body.count)\r\n"
        if let location = route.location {
            header += "Location: \(location)\r\n"
        }
        for location in route.additionalLocations {
            header += "Location: \(location)\r\n"
        }
        header += "Connection: close\r\nContent-Type: application/octet-stream\r\n\r\n"
        writeAll(client, Data(header.utf8))
        if let drop = route.dropAfter {
            if drop > 0 { writeAll(client, route.body.prefix(drop)) }
            return
        }
        for byte in route.body {
            if route.delayMicroseconds > 0 { usleep(route.delayMicroseconds) }
            writeAll(client, Data([byte]))
        }
    }

    private func send(_ client: Int32, status: Int, body: Data) {
        var header = "HTTP/1.1 \(status) Error\r\nContent-Length: \(body.count)\r\n"
        header += "Connection: close\r\n\r\n"
        writeAll(client, Data(header.utf8))
        writeAll(client, body)
    }

    private func writeAll(_ client: Int32, _ data: Data) {
        guard !data.isEmpty else { return }
        data.withUnsafeBytes { raw in
            var offset = 0
            while offset < raw.count {
                let written = Darwin.write(client, raw.baseAddress!.advanced(by: offset),
                                           raw.count - offset)
                if written <= 0 { return }
                offset += written
            }
        }
    }
}

func makeServer() -> FixtureServer {
    let server = try! FixtureServer()
    server.serve("/good/payload.bin", "fixture-one\n")
    server.serve("/v2/payload.bin", "fixture-two\n")
    server.start()
    return server
}

// MARK: - [1] Catalog integrity

print("\n[1] catalog: mandatory metadata, DR-5, source and path rules")
do {
    let server = makeServer()
    defer { server.stop() }
    let catalog = try! loadFixtureCatalog(path: fixturePath("catalog-valid.json"),
                                          base: server.base)
    check(catalog.entries.count == 4, "installable fixture catalog decodes",
          "\(catalog.entries.count) entries")
    let good = catalog.entry(id: "fixture-good")!
    check(good.isVerifiable && good.verificationProblem == nil, "complete entry is verifiable")
    let unverifiable = catalog.entry(id: "fixture-unverifiable")!
    check(!unverifiable.isVerifiable && unverifiable.verificationProblem != nil,
          "null size/hash is unverifiable (DR-5)")
    check(unverifiable.sizeBytes == nil && unverifiable.sha256 == nil,
          "unverifiable entry keeps nulls instead of invented values")

    let raw = try! Data(contentsOf: URL(fileURLWithPath: fixturePath("catalog-fixture.json")))
    let rawObject = try! JSONSerialization.jsonObject(with: raw) as! [String: Any]
    check((rawObject["entries"] as! [[String: Any]]).count == 11,
          "full fixture catalog lists the rejected cases")

    var fullRejected = false
    do {
        _ = try ModelCatalog.load(data: catalogData(containing: [
            "fixture-good", "fixture-http", "fixture-offhost", "fixture-traversal",
            "fixture-file-port", "fixture-file-scheme", "fixture-file-userinfo",
            "fixture-file-fragment",
        ], base: server.base), allowLocalHTTP: true)
    } catch {
        fullRejected = true
    }
    check(fullRejected, "a catalog with an insecure entry is rejected as a whole")

    for entryID in ["fixture-http", "fixture-offhost", "fixture-traversal",
                    "fixture-file-port", "fixture-file-scheme",
                    "fixture-file-userinfo", "fixture-file-fragment"] {
        var rejected = false
        do {
            _ = try ModelCatalog.load(data: catalogData(containing: [entryID],
                                                        base: server.base),
                                      allowLocalHTTP: true)
        } catch {
            rejected = true
        }
        check(rejected, "\(entryID) is rejected at catalog load")
    }

    // The port rule is production-specific: the same rejected file is refused
    // with and without the test opt-in, and loopback HTTP is test-only.
    var productionPortRejected = false
    do {
        _ = try ModelCatalog.load(data: catalogData(containing: ["fixture-file-port"],
                                                    base: server.base),
                                  allowLocalHTTP: false)
    } catch {
        productionPortRejected = true
    }
    check(productionPortRejected, "a non-default file port is refused in production")

    var productionHTTPRejected = false
    do {
        _ = try ModelCatalog.load(data: catalogData(containing: ["fixture-good"],
                                                    base: server.base),
                                  allowLocalHTTP: false)
    } catch {
        productionHTTPRejected = true
    }
    check(productionHTTPRejected, "production refuses the loopback HTTP test source")
    check((try? ModelCatalog.load(data: catalogData(containing: ["fixture-good"],
                                                    base: server.base),
                                  allowLocalHTTP: true)) != nil,
          "the explicit test opt-in accepts loopback HTTP")
    let productionHTTPS = try! catalogData(containing: ["fixture-good"],
                                           base: "https://example.com")
    check((try? ModelCatalog.load(data: productionHTTPS, allowLocalHTTP: false)) != nil,
          "a default-port HTTPS source loads in production")

    let production = try! ModelCatalog.load(
        url: testsRoot.appendingPathComponent("Resources/model-catalog.json"))
    check(production.entries.count >= 4, "shipped catalog loads",
          "\(production.entries.count) entries")
    let sam = production.entry(id: "sam2.1-hiera-tiny")
    // `Docs/W5_MODEL_MANAGER.md` §2 defines the manifest digest as SHA-256 over
    // each file's `path + "\n" + sizeBytes + "\n" + sha256 + "\n"`, sorted by
    // path. Prose alone let SAM 2.1's entry digest be recorded as a fact rather
    // than guessed at, so the rule is asserted here for every shipped entry.
    let manifestDigest: (ModelCatalogEntry) -> String? = { entry in
        guard entry.files.allSatisfy({ $0.sizeBytes != nil && $0.sha256 != nil })
        else { return nil }
        let body = entry.files
            .sorted { $0.path < $1.path }
            .map { "\($0.path)\n\($0.sizeBytes!)\n\($0.sha256!)\n" }
            .joined()
        return SHA256.hash(data: Data(body.utf8))
            .map { String(format: "%02x", $0) }.joined()
    }
    check(production.entries.allSatisfy { $0.sha256 != nil },
          "every shipped entry carries a manifest digest")
    check(production.entries.allSatisfy { manifestDigest($0) == $0.sha256 },
          "each manifest digest is the documented derivation over its files")
    // SAM 2.1 is still not downloadable, and DR-5's flag is the only field the
    // catalog has to say so; the reason is the missing `sam2` package, which
    // `requirements.lock` and the `models` extra both omit.
    let samReason = sam?.unverifiableReason ?? ""
    check(sam?.isVerifiable == false && samReason.contains("sam2 runtime package"),
          "shipped SAM 2.1 is listed, verifiable on disk, refused for its runtime",
          samReason)
    check(sam?.files.first { $0.path == "sam2.1_hiera_tiny.pt" }?.sizeBytes == 156_008_466
            && sam?.files.first { $0.path == "sam2.1_hiera_tiny.pt" }?.sha256
                == "7402e0d864fa82708a20fbd15bc84245c2f26dff0eb43a4b5b93452deb34be69",
          "SAM 2.1's checkpoint size and digest are recorded as measured")
    let swin = production.entry(id: "swin2sr-x4")
    check(swin?.supports(platform: "windows-x64") == false,
          "Swin2SR is not advertised on Windows")
    let migan = production.entry(id: "migan")
    check(migan?.supports(platform: "windows-x64") == false,
          "MI-GAN is not advertised on Windows")
    // The worker routes object removal to flux2-klein-4b-q4
    // (capabilities.py:64) and the Windows worker refuses every submitted job,
    // so MI-GAN's only honest capability is the spot heal it actually performs.
    check(migan?.capabilities == ["inpaint.spot"],
          "MI-GAN is advertised for spot healing only",
          (migan?.capabilities ?? []).joined(separator: ", "))
    check(production.entries.allSatisfy { $0.licenseEvidenceUrl.lowercased().hasPrefix("https://") },
          "every shipped entry has an HTTPS licence evidence URL")

    // The manager row shows one label per distinct task an entry serves. FLUX
    // declares two generative ids plus object inpainting, so translating every
    // id on its own repeated the row and promised "Object removal" from a
    // generative model. MI-GAN now declares spot healing alone, and its row
    // must still name that one task.
    let flux = production.entry(id: "flux2-klein-4b-q4")?.capabilities ?? []
    let fluxLabel = L10n.shared.modelsCapabilityLabel(flux)
    check(fluxLabel == "Generative editing · Healing",
          "the FLUX row names each task once, in catalog order", fluxLabel)
    let fluxFa = PersianL10n.table.modelsCapabilityLabel(flux)
    check(fluxFa == "ویرایش زایشی · ترمیم", "the Persian FLUX row says the same", fluxFa)
    let miganLabel = L10n.shared.modelsCapabilityLabel(migan?.capabilities ?? [])
    check(miganLabel == "Healing", "MI-GAN's row names Healing", miganLabel)
    let untranslated = production.entries.filter { entry in
        entry.capabilities.contains { L10n.capabilityTaskKey(for: $0) == $0 }
    }
    check(untranslated.isEmpty, "every capability the catalog ships has a task name",
          untranslated.map(\.id).joined(separator: ", "))
    check(L10n.shared.modelsCapabilityLabel(["mask.subject"]) == "mask.subject",
          "an unmapped id is shown as written, not guessed at")
}

// MARK: - [2] No network outside an approved download

print("\n[2] catalog, snapshot, verify and cleanup never touch the network")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    _ = paths.store.records()
    _ = paths.store.diskUsage()
    _ = paths.store.availableBytes()
    _ = paths.store.cleanup(now: Date().addingTimeInterval(48 * 3600))
    var missingTyped = false
    do {
        _ = try paths.store.verify(entry(paths, "fixture-good"), version: "1.0.0", full: true)
    } catch {
        missingTyped = (error as? ModelStoreError)?.code == "E_MODEL_MISSING"
    }
    check(missingTyped, "verify reports a missing version as E_MODEL_MISSING")
    check(server.count() == 0, "zero HTTP requests for snapshot/verify/cleanup",
          "\(server.count())")
}

// MARK: - [3] Install, atomic layout, idempotence

print("\n[3] staged install, manifest, atomic pointer, idempotent retry")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let good = entry(paths, "fixture-good")
    var progressCount = 0
    let install = runBlocking {
        _ = try await paths.store.install(good) { _ in progressCount += 1 }
    }
    switch install {
    case .success:
        check(true, "install succeeds")
    case .failure(let error):
        check(false, "install succeeds", "\(error)")
    }
    let active = try? paths.store.activePointer("fixture-good")
    check(active?.version == "1.0.0", "active pointer names the installed version")
    check(active?.schema == ModelActivePointer.schemaName, "active pointer schema is exact")
    let manifest = try? JSONDecoder().decode(
        ModelManifest.self,
        from: Data(contentsOf: paths.store.layout.manifestURL(model: "fixture-good",
                                                              version: "1.0.0")))
    check(manifest?.modelId == "fixture-good" && manifest?.files.count == 1,
          "manifest records the model and file list")
    check(stagingChildren(paths).isEmpty, "staging is empty after success")
    check(server.paths() == ["/good/payload.bin"], "exactly the catalog file was fetched",
          "\(server.paths())")
    check(progressCount > 0, "progress was reported", "\(progressCount) updates")

    let report = try! paths.store.verify(good, version: "1.0.0", full: true)
    check(report.ok && report.checked == 1, "full verify passes")
    let record = paths.store.records().first { $0.id == "fixture-good" }!
    check(record.activeVersion == "1.0.0" && record.versions.count == 1,
          "snapshot shows one active version")

    let before = server.count()
    let again = runBlocking { _ = try await paths.store.install(good) }
    if case .failure(let error) = again { check(false, "idempotent reinstall", "\(error)") }
    check(server.count() == before, "reinstall of a verified version downloads nothing",
          "\(server.count() - before) requests")
    check(paths.store.installedVersions(of: good).count == 1, "reinstall does not duplicate a version")

    let manifestURL = paths.store.layout.manifestURL(model: "fixture-good", version: "1.0.0")
    try! Data("{}".utf8).write(to: manifestURL)
    let corrupt = try! paths.store.verify(good, version: "1.0.0", full: true)
    check(!corrupt.ok, "a corrupt manifest fails verification")
}

// MARK: - [4] Refused metadata and mismatched bytes

print("\n[4] SHA mismatch, size mismatch, unverifiable metadata")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    expectCode(runBlocking { _ = try await paths.store.install(entry(paths, "fixture-sha")) },
               "E_MODEL_UNVERIFIED", "SHA mismatch is refused")
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-sha", "1.0.0").path), "no version from a SHA mismatch")
    expectCode(runBlocking { _ = try await paths.store.install(entry(paths, "fixture-size")) },
               "E_MODEL_UNVERIFIED", "size mismatch is refused")
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-size", "1.0.0").path), "no version from a size mismatch")
    let before = server.count()
    expectCode(runBlocking { _ = try await paths.store.install(entry(paths, "fixture-unverifiable")) },
               "E_MODEL_UNVERIFIED", "unverifiable entry is refused before any byte")
    check(server.count() == before, "unverifiable entry made no request")
    check(stagingChildren(paths).isEmpty, "failed downloads left no staging tree")
    check((try? paths.store.activePointer("fixture-sha")) == nil, "no active pointer after failures")
}

// MARK: - [5] Interruption and safe retry

print("\n[5] network interruption leaves nothing active; a retry works")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    server.serve("/good/payload.bin", "fixture-one\n", dropAfter: 4)
    expectCode(runBlocking { _ = try await paths.store.install(entry(paths, "fixture-good")) },
               "E_INVALID_INPUT", "a dropped connection is a typed failure")
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-good", "1.0.0").path), "no version after interruption")
    check(stagingChildren(paths).isEmpty, "staging is cleaned after interruption")
    server.serve("/good/payload.bin", "fixture-one\n")
    switch runBlocking { _ = try await paths.store.install(entry(paths, "fixture-good")) } {
    case .success: check(true, "retry after the network returns succeeds")
    case .failure(let error): check(false, "retry after the network returns succeeds", "\(error)")
    }
}

// MARK: - [6] Cancellation

print("\n[6] cancelled download leaves nothing installed")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    server.serve("/good/payload.bin", "fixture-one\n", delayMicroseconds: 60_000)
    let good = entry(paths, "fixture-good")
    let started = ResultBox<Bool>()
    started.result = .success(false)
    let task = Task.detached {
        try await paths.store.install(good) { _ in started.result = .success(true) }
    }
    let deadline = Date().addingTimeInterval(5)
    while Date() < deadline, (try? started.result?.get()) != true { usleep(20_000) }
    task.cancel()
    let result = runBlocking { try await task.value }
    expectCode(result.map { _ in () }, "E_CANCELLED", "cancellation is reported as E_CANCELLED")
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-good", "1.0.0").path), "cancellation installed no version")
    check(stagingChildren(paths).isEmpty, "cancellation cleaned staging")
    check((try? paths.store.activePointer("fixture-good")) == nil, "cancellation wrote no pointer")
}

print("\n[6b] cancellation before transfer startup resumes without a request")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let good = entry(paths, "fixture-good")
    let destination = paths.root.appendingPathComponent("prestart-cancelled.bin")
    let completed = LockedResultBox<Void>()
    _ = Task.detached {
        // Cancellation must win before ModelDownloadTransfer installs its
        // checked continuation; install() has earlier checks and cannot exercise
        // this boundary.
        withUnsafeCurrentTask { $0?.cancel() }
        do {
            try await paths.store.downloadForTesting(
                good.files[0].sourceUrl, to: destination, entry: good,
                expectedBytes: good.files[0].sizeBytes ?? 0)
            completed.set(.success(()))
        } catch {
            completed.set(.failure(error))
        }
    }

    let deadline = Date().addingTimeInterval(3)
    var result: Result<Void, Error>?
    while Date() < deadline {
        if let observed = completed.get() {
            result = observed
            break
        }
        usleep(20_000)
    }
    check(result != nil, "a pre-cancelled transfer resumes instead of hanging",
          result == nil ? "no completion within 3 seconds" : "")
    if let result {
        switch result {
        case .success:
            check(false, "pre-start cancellation is reported as cancellation", "unexpected success")
        case .failure(let error):
            check(error is CancellationError,
                  "pre-start cancellation is reported as cancellation", "\(error)")
        }
    }
    check(!FileManager.default.fileExists(atPath: destination.path),
          "pre-start cancellation wrote no destination")
    check(server.count() == 0, "pre-start cancellation made no request",
          "\(server.count()) requests")
}

print("\n[6c] cancellation after continuation installation cannot start a request")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let good = entry(paths, "fixture-good")
    let destination = paths.root.appendingPathComponent("startup-cancelled.bin")
    let continuationInstalled = DispatchSemaphore(value: 0)
    let continueStartup = DispatchSemaphore(value: 0)
    let resumeAttempted = DispatchSemaphore(value: 0)
    let allowResume = DispatchSemaphore(value: 0)
    let completed = LockedResultBox<Void>()
    let transferTask = Task.detached {
        do {
            try await paths.store.downloadForTesting(
                good.files[0].sourceUrl, to: destination, entry: good,
                expectedBytes: good.files[0].sizeBytes ?? 0,
                afterContinuationInstall: {
                    continuationInstalled.signal()
                    continueStartup.wait()
                },
                beforeTaskResume: {
                    resumeAttempted.signal()
                    allowResume.wait()
                })
            completed.set(.success(()))
        } catch {
            completed.set(.failure(error))
        }
    }

    check(continuationInstalled.wait(timeout: .now() + 3) == .success,
          "the transfer reached the post-continuation startup window")
    transferTask.cancel()
    continueStartup.signal()
    let reachedResume = resumeAttempted.wait(timeout: .now() + 1) == .success
    check(!reachedResume, "cancellation prevents the transfer from reaching task.resume")
    allowResume.signal()

    let deadline = Date().addingTimeInterval(3)
    var result: Result<Void, Error>?
    while Date() < deadline {
        if let observed = completed.get() {
            result = observed
            break
        }
        usleep(20_000)
    }
    check(result != nil, "startup cancellation resumes instead of hanging",
          result == nil ? "no completion within 3 seconds" : "")
    if let result {
        switch result {
        case .success:
            check(false, "startup cancellation is reported as cancellation", "unexpected success")
        case .failure(let error):
            check(error is CancellationError,
                  "startup cancellation is reported as cancellation", "\(error)")
        }
    }
    check(!FileManager.default.fileExists(atPath: destination.path),
          "startup cancellation wrote no destination")
    check(server.count() == 0, "startup cancellation made no request",
          "\(server.count()) requests")
}

print("\n[6d] a cancelled transfer's held didWriteData cannot report into a retry")
runOnMain {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let good = entry(paths, "fixture-good")
    let firstDestination = paths.root.appendingPathComponent("held-cancelled.bin")
    let retryDestination = paths.root.appendingPathComponent("held-retry.bin")
    let oldCallbackEntered = DispatchSemaphore(value: 0)
    let releaseOldCallback = DispatchSemaphore(value: 0)
    let oldCallbackReturned = DispatchSemaphore(value: 0)
    let oldProgress = LockedCounter()
    let retryProgress = LockedCounter()

    let cancelled = Task.detached {
        try await paths.store.downloadForTesting(
            good.files[0].sourceUrl, to: firstDestination, entry: good,
            expectedBytes: good.files[0].sizeBytes ?? 0,
            onProgress: { _, _ in oldProgress.increment() },
            progressGate: {
                oldCallbackEntered.signal()
                releaseOldCallback.wait()
            },
            afterProgress: { oldCallbackReturned.signal() })
    }
    check(await waitForSemaphore(oldCallbackEntered),
          "the first transfer reached its held didWriteData callback")
    cancelled.cancel()
    do {
        try await cancelled.value
        check(false, "the held transfer still reports cancellation", "unexpected success")
    } catch {
        check(error is CancellationError,
              "the held transfer still reports cancellation", "\(error)")
    }

    // The retry is a real second URLSession transfer and finishes before the old
    // delegate callback is released. Any report from the first transfer is stale.
    let retry = Task.detached {
        try await paths.store.downloadForTesting(
            good.files[0].sourceUrl, to: retryDestination, entry: good,
            expectedBytes: good.files[0].sizeBytes ?? 0,
            onProgress: { _, _ in retryProgress.increment() })
    }
    do {
        try await retry.value
        check(true, "the retry completes while the old callback is still held")
    } catch {
        check(false, "the retry completes while the old callback is still held", "\(error)")
    }
    check(retryProgress.value > 0, "the retry produced its own progress",
          "\(retryProgress.value) callbacks")
    releaseOldCallback.signal()
    check(await waitForSemaphore(oldCallbackReturned),
          "the cancelled delegate callback returns after the retry")
    check(oldProgress.value == 0,
          "the cancelled transfer emits no stale progress after retry",
          "\(oldProgress.value) stale callbacks")
    check(!FileManager.default.fileExists(atPath: firstDestination.path),
          "the cancelled held transfer wrote no destination")
    check((try? Data(contentsOf: retryDestination)) == Data("fixture-one\n".utf8),
          "the retry destination contains only its own payload")
}

print("\n[6e] a held manager callback cannot overwrite a newer retry's progress")
do {
    let server = makeServer()
    defer { server.stop() }
    server.serve("/good/payload.bin", "fixture-one\n", delayMicroseconds: 120_000)
    let paths = makeStore(server)
    let scheduler = HeldProgressScheduler()
    let unavailable: @Sendable () throws -> AICapabilityReport = {
        throw NSError(domain: "model-store-fixture", code: 1)
    }
    runOnMain {
        let manager = ModelManager(store: paths.store, capabilityLoader: unavailable,
                                   progressScheduler: { scheduler.schedule($0) })
        await manager.refresh()
        manager.install(entry(paths, "fixture-good"))
        guard await waitForCondition({ scheduler.count >= 1 }) else {
            check(false, "the first install queues a real progress callback")
            return
        }
        check(manager.install != nil, "the first install is active when its callback is held")

        manager.cancelInstall()
        guard await waitForCondition({ !manager.isDownloading && !manager.loading }) else {
            check(false, "the cancelled install settles before retry")
            return
        }
        manager.install(entry(paths, "fixture-good"))
        guard await waitForCondition({ scheduler.count >= 2 }) else {
            check(false, "the retry queues its own progress callback")
            return
        }
        check(manager.install?.receivedBytes == 0,
              "the retry starts at zero before either held callback runs",
              "\(manager.install?.receivedBytes ?? -1)")
        guard let stale = scheduler.take(), let current = scheduler.take() else {
            check(false, "both held callbacks are available")
            return
        }

        stale()
        check(manager.install?.receivedBytes == 0,
              "the cancelled install's held callback leaves retry progress at zero",
              "\(manager.install?.receivedBytes ?? -1)")
        current()
        check((manager.install?.receivedBytes ?? 0) > 0,
              "the retry's own callback still advances progress",
              "\(manager.install?.receivedBytes ?? -1)")
        manager.cancelInstall()
        _ = await waitForCondition({ !manager.isDownloading && !manager.loading })
    }
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-good", "1.0.0").path),
        "the held-callback retry installed no version after cancellation")
    check(stagingChildren(paths).isEmpty,
          "the held-callback retry cleaned its staging tree")
}

// MARK: - [7] Disk space

print("\n[7] insufficient disk space is refused before any request")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let huge = 9_000_000_000_000_000_000
    let entry = ModelCatalogEntry(
        id: "fixture-huge", name: "huge", capabilities: ["upscale.4x"], version: "1.0.0",
        format: "fixture",
        files: [ModelCatalogFile(path: "payload.bin", sizeBytes: huge,
                                 sha256: String(repeating: "a", count: 64),
                                 sourceUrl: server.base + "/good/payload.bin")],
        sizeBytes: huge, sha256: String(repeating: "b", count: 64),
        sourceUrl: server.base + "/good", codeLicense: "MIT", weightsLicense: "MIT",
        licenseEvidenceUrl: server.base + "/good", platforms: ["macos-arm64"],
        requiredProvider: "cpu", minimumContractVersion: "1",
        preprocess: ModelPreprocess(id: "fixture", version: "1"), deterministic: true,
        notes: "", unverifiableReason: nil)
    let before = server.count()
    expectCode(runBlocking { _ = try await paths.store.install(entry) },
               "E_INVALID_INPUT", "disk check refuses an impossible size")
    check(server.count() == before, "disk refusal made no request")
}

// MARK: - [8] Local HTTP only with explicit opt-in; symlink escape

print("\n[8] production refuses loopback HTTP; a symlinked staging root is refused")
do {
    let server = makeServer()
    defer { server.stop() }
    let production = makeStore(server, allowLocalHTTP: false)
    expectCode(runBlocking {
        _ = try await production.store.install(entry(production, "fixture-good"))
    }, "E_INVALID_INPUT", "store without local-HTTP opt-in refuses the test source")

    let paths = makeStore(server)
    try? FileManager.default.removeItem(at: paths.store.layout.staging)
    let outside = scratchRoot.appendingPathComponent("outside-\(UUID().uuidString)")
    try! FileManager.default.createDirectory(at: outside, withIntermediateDirectories: true)
    try! FileManager.default.createSymbolicLink(at: paths.store.layout.staging,
                                                withDestinationURL: outside)
    expectCode(runBlocking { _ = try await paths.store.install(entry(paths, "fixture-good")) },
               "E_INVALID_INPUT", "symlinked .staging is refused")
    let outsideContents = (try? FileManager.default.contentsOfDirectory(atPath: outside.path)) ?? []
    check(outsideContents.isEmpty, "nothing was written through the symlink")
}

// MARK: - [9] Real OS leases from child processes

print("\n[9] leases: shared reader, exclusive delete/install, death releases")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let good = entry(paths, "fixture-good")
    _ = runBlocking { _ = try await paths.store.install(good) }
    let lockURL = paths.store.layout.lockURL(model: "fixture-good", version: "1.0.0")

    let (reader, readerPipe) = launchHolder(lockURL.path, exclusive: false)
    check(waitForLocked(readerPipe), "child process holds a real shared flock")
    expectCode(runBlocking { _ = try await paths.store.delete(good, version: "1.0.0") },
               "E_MODEL_LEASED", "delete refuses while a job holds a shared lease")
    expectCode(runBlocking { _ = try await paths.store.install(good) },
               "E_MODEL_LEASED", "install refuses while a reader holds the version")
    let report = try? paths.store.verify(good, version: "1.0.0", full: true)
    check(report?.ok == true, "verify still works under a shared lease")
    reader.terminate()
    reader.waitUntilExit()
    check(reader.isRunning == false, "lease holder exited")
    usleep(100_000)
    switch runBlocking { _ = try await paths.store.delete(good, version: "1.0.0") } {
    case .success: check(true, "death released the OS lease; delete proceeds")
    case .failure(let error): check(false, "death released the OS lease; delete proceeds", "\(error)")
    }

    _ = runBlocking { _ = try await paths.store.install(good) }
    let (writer, writerPipe) = launchHolder(lockURL.path, exclusive: true)
    check(waitForLocked(writerPipe), "child process holds a real exclusive flock")
    expectCode(runBlocking { _ = try paths.store.verify(good, version: "1.0.0", full: true) },
               "E_MODEL_LEASED", "verify needs a shared lease and is refused")
    writer.terminate()
    writer.waitUntilExit()
}

// MARK: - [10] Delete safety

print("\n[10] delete: active pointer removal, quarantine, missing version")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let good = entry(paths, "fixture-good")

    // Delete while a download is in progress: the install holds the version
    // lease, so delete must refuse instead of removing a half-written tree.
    server.serve("/good/payload.bin", "fixture-one\n", delayMicroseconds: 100_000)
    let catalogPath = fixturePath("catalog-valid.json")
    let downloading = launchInstall(catalog: catalogPath, root: paths.root,
                                    id: "fixture-good", base: server.base)
    let deadline = Date().addingTimeInterval(10)
    while Date() < deadline, stagingChildren(paths).isEmpty { usleep(20_000) }
    expectCode(runBlocking { _ = try await paths.store.delete(good, version: "1.0.0") },
               "E_MODEL_LEASED", "delete refuses while a download holds the version")
    kill(downloading.processIdentifier, SIGKILL)
    downloading.waitUntilExit()
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-good", "1.0.0").path), "killed download installed nothing")
    server.serve("/good/payload.bin", "fixture-one\n")

    _ = runBlocking { _ = try await paths.store.install(good) }
    switch runBlocking { _ = try await paths.store.delete(good, version: "1.0.0") } {
    case .success: check(true, "delete of an installed version succeeds")
    case .failure(let error): check(false, "delete of an installed version succeeds", "\(error)")
    }
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-good", "1.0.0").path), "version directory is gone")
    check((try? paths.store.activePointer("fixture-good")) == nil, "active pointer is gone")
    check(quarantineChildren(paths).isEmpty, "quarantine was emptied")
    expectCode(runBlocking { _ = try await paths.store.delete(good, version: "1.0.0") },
               "E_MODEL_MISSING", "deleting a missing version is typed")
}

// MARK: - [11] Update, rollback, and a running job

print("\n[11] update installs beside the old version; rollback switches the pointer")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let v1 = entry(paths, "fixture-good")
    let catalog2 = try! loadFixtureCatalog(path: fixturePath("catalog-fixture-v2.json"),
                                           base: server.base)
    let v2 = catalog2.entry(id: "fixture-good")!
    _ = runBlocking { _ = try await paths.store.install(v1) }
    check((try? paths.store.activePointer("fixture-good"))?.version == "1.0.0",
          "first install is active")

    let v1Lock = paths.store.layout.lockURL(model: "fixture-good", version: "1.0.0")
    let (oldJob, oldJobPipe) = launchHolder(v1Lock.path, exclusive: false)
    check(waitForLocked(oldJobPipe), "a job holds the version it is using")
    _ = runBlocking { _ = try await paths.store.install(v2) }
    check(paths.store.installedVersions(of: v1).count == 2, "update kept both versions")
    check((try? paths.store.activePointer("fixture-good"))?.version == "2.0.0",
          "update switched the pointer while the old version was in use")
    check(FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-good", "1.0.0").path),
        "the running job's files were not moved")
    expectCode(runBlocking { _ = try await paths.store.delete(v1, version: "1.0.0") },
               "E_MODEL_LEASED", "delete of a version in use is refused")
    oldJob.terminate()
    oldJob.waitUntilExit()
    usleep(100_000)

    let v2Lock = paths.store.layout.lockURL(model: "fixture-good", version: "2.0.0")
    let (newJob, newJobPipe) = launchHolder(v2Lock.path, exclusive: false)
    check(waitForLocked(newJobPipe), "a job holds the new version")
    let downloads = server.count()
    _ = runBlocking { _ = try await paths.store.activate(v1, version: "1.0.0") }
    check((try? paths.store.activePointer("fixture-good"))?.version == "1.0.0",
          "rollback works while a job holds another version")
    check(server.count() == downloads, "rollback downloaded nothing")
    check(FileManager.default.fileExists(atPath:
        versionDirectory(paths, "fixture-good", "2.0.0").path),
        "rollback left the running job's version intact")
    newJob.terminate()
    newJob.waitUntilExit()
    usleep(100_000)

    // A corrupt target is never activated.
    _ = runBlocking { _ = try await paths.store.activate(v2, version: "2.0.0") }
    try? Data("corrupt".utf8).write(
        to: versionDirectory(paths, "fixture-good", "1.0.0").appendingPathComponent("payload.bin"))
    expectCode(runBlocking { _ = try await paths.store.activate(v1, version: "1.0.0") },
               "E_MODEL_UNVERIFIED", "rollback refuses a corrupt target")
    check((try? paths.store.activePointer("fixture-good"))?.version == "2.0.0",
          "failed rollback left the pointer on the good version")
}

// MARK: - [12] Two processes, two installs

print("\n[12] two processes installing the same version: one wins, one is leased")
do {
    let server = makeServer()
    defer { server.stop() }
    server.serve("/good/payload.bin", "fixture-one\n", delayMicroseconds: 100_000)
    let paths = makeStore(server)
    let catalogPath = fixturePath("catalog-valid.json")
    let first = launchInstall(catalog: catalogPath, root: paths.root,
                              id: "fixture-good", base: server.base)
    usleep(200_000)
    let second = launchInstall(catalog: catalogPath, root: paths.root,
                               id: "fixture-good", base: server.base)
    first.waitUntilExit()
    second.waitUntilExit()
    let statuses = [first.terminationStatus, second.terminationStatus].sorted()
    check(statuses == [0, 3], "one process installed and the other was refused as leased",
          "\(statuses)")
    let report = try? paths.store.verify(entry(paths, "fixture-good"), version: "1.0.0", full: true)
    check(report?.ok == true, "the winning install is complete and verified")
    check(paths.store.installedVersions(of: entry(paths, "fixture-good")).count == 1,
          "exactly one version directory exists")
    check(stagingChildren(paths).isEmpty, "no staging debris from the losing process")
}

// MARK: - [13] Crash boundaries

print("\n[13] crash injection at verification, rename, pointer removal and download")
do {
    let server = makeServer()
    defer { server.stop() }
    let catalogPath = fixturePath("catalog-valid.json")

    // Crash after verification, before the atomic rename.
    let a = makeStore(server)
    let crashA = launchInstall(catalog: catalogPath, root: a.root,
                               id: "fixture-good", base: server.base, crash: "after-verify")
    crashA.waitUntilExit()
    check(crashA.terminationStatus == 86, "child died after verification",
          "status \(crashA.terminationStatus)")
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(a, "fixture-good", "1.0.0").path), "no version before the rename")
    check(stagingChildren(a).count == 1, "the verified staging tree survived the crash")
    switch runBlocking { _ = try await a.store.install(entry(a, "fixture-good")) } {
    case .success: check(true, "restart after the crash installs and activates")
    case .failure(let error): check(false, "restart after the crash installs and activates", "\(error)")
    }
    check((try? a.store.activePointer("fixture-good"))?.version == "1.0.0",
          "restart repaired the missing pointer")
    for child in stagingChildren(a) {
        age(a.store.layout.staging.appendingPathComponent(child), by: 90000)
    }
    _ = a.store.cleanup(now: Date().addingTimeInterval(2 * 3600))
    check(stagingChildren(a).isEmpty, "aged crash staging is reclaimed")
    check(FileManager.default.fileExists(atPath:
        versionDirectory(a, "fixture-good", "1.0.0").path), "cleanup left the installed version")

    // Crash after rename, before the pointer.
    let b = makeStore(server)
    let crashB = launchInstall(catalog: catalogPath, root: b.root,
                               id: "fixture-good", base: server.base, crash: "after-rename")
    crashB.waitUntilExit()
    check(crashB.terminationStatus == 86, "child died after the rename",
          "status \(crashB.terminationStatus)")
    check(FileManager.default.fileExists(atPath:
        versionDirectory(b, "fixture-good", "1.0.0").path), "version directory survived")
    check((try? b.store.activePointer("fixture-good")) == nil, "pointer was not written")
    let recordB = b.store.records().first { $0.id == "fixture-good" }!
    check(recordB.versions.count == 1 && recordB.activeVersion == nil,
          "snapshot shows the inactive version")
    let downloadsB = server.count()
    switch runBlocking { _ = try await b.store.install(entry(b, "fixture-good")) } {
    case .success: check(true, "restart verifies and activates the orphaned version")
    case .failure(let error): check(false, "restart verifies and activates the orphaned version", "\(error)")
    }
    check(server.count() == downloadsB, "restart used the verified files, not the network",
          "\(server.count() - downloadsB) requests")

    // Crash after pointer removal, before quarantine.
    let c = makeStore(server)
    _ = runBlocking { _ = try await c.store.install(entry(c, "fixture-good")) }
    let crashC = runChild(["--delete-once", catalogPath, c.root.path, "fixture-good",
                           "1.0.0", server.base],
                          environment: ["RETOUCH_MODEL_TEST_CRASH": "after-pointer-removal"])
    check(crashC.status == 86, "delete child died after removing the pointer", crashC.output)
    check((try? c.store.activePointer("fixture-good")) == nil, "pointer is gone")
    check(FileManager.default.fileExists(atPath:
        versionDirectory(c, "fixture-good", "1.0.0").path), "files survived the delete crash")
    switch runBlocking { _ = try await c.store.delete(entry(c, "fixture-good"), version: "1.0.0") } {
    case .success: check(true, "a repeated delete completes the interrupted one")
    case .failure(let error): check(false, "a repeated delete completes the interrupted one", "\(error)")
    }

    // Kill during download: partial staging, no manifest.
    let d = makeStore(server)
    server.serve("/good/payload.bin", "fixture-one\n", delayMicroseconds: 200_000)
    let slow = launchInstall(catalog: catalogPath, root: d.root,
                             id: "fixture-good", base: server.base)
    let stagingDeadline = Date().addingTimeInterval(10)
    while Date() < stagingDeadline, stagingChildren(d).isEmpty { usleep(20_000) }
    usleep(300_000)
    kill(slow.processIdentifier, SIGKILL)
    slow.waitUntilExit()
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(d, "fixture-good", "1.0.0").path), "killed download installed nothing")
    let debris = stagingChildren(d)
    check(!debris.isEmpty, "killed download left staging", "\(debris.count)")
    for child in debris {
        age(d.store.layout.staging.appendingPathComponent(child), by: 90000)
    }
    _ = d.store.cleanup(now: Date().addingTimeInterval(2 * 3600))
    check(stagingChildren(d).isEmpty, "cleanup removed identity-less stale staging")
    server.serve("/good/payload.bin", "fixture-one\n")
    switch runBlocking { _ = try await d.store.install(entry(d, "fixture-good")) } {
    case .success: check(true, "a fresh install succeeds after the killed one")
    case .failure(let error): check(false, "a fresh install succeeds after the killed one", "\(error)")
    }
}

// MARK: - [14] Cleanup rules

print("\n[14] cleanup: grace period, live lock, unidentifiable trees")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let staging = paths.store.layout.staging
    let young = staging.appendingPathComponent("young-\(UUID().uuidString)")
    writeManifest(in: young, model: "fixture-good", version: "0.7.0")
    let stale = staging.appendingPathComponent("stale-\(UUID().uuidString)")
    writeManifest(in: stale, model: "fixture-good", version: "0.9.0")
    age(stale, by: 90000)
    let unreadable = staging.appendingPathComponent("no-manifest-\(UUID().uuidString)")
    try! FileManager.default.createDirectory(at: unreadable, withIntermediateDirectories: true)
    age(unreadable, by: 90000)
    let locked = staging.appendingPathComponent("locked-\(UUID().uuidString)")
    writeManifest(in: locked, model: "fixture-good", version: "9.9.0")
    age(locked, by: 90000)
    let staleLock = staging.appendingPathComponent("stale-lock-\(UUID().uuidString)")
    writeManifest(in: staleLock, model: "fixture-good", version: "0.6.0")
    age(staleLock, by: 90000)
    let staleLockFile = try! LockFile.open(
        paths.store.layout.lockURL(model: "fixture-good", version: "0.6.0"))
    staleLockFile.close()
    writeManifest(in: paths.store.layout.quarantine.appendingPathComponent("quarantine-1"),
                  model: "fixture-good", version: "0.8.0")
    age(paths.store.layout.quarantine.appendingPathComponent("quarantine-1"), by: 90000)
    let unknownQuarantine = paths.store.layout.quarantine
        .appendingPathComponent("unknown-\(UUID().uuidString)")
    try! FileManager.default.createDirectory(at: unknownQuarantine, withIntermediateDirectories: true)
    age(unknownQuarantine, by: 90000)

    let lockURL = paths.store.layout.lockURL(model: "fixture-good", version: "9.9.0")
    let (holder, holderPipe) = launchHolder(lockURL.path, exclusive: true)
    check(waitForLocked(holderPipe), "cleanup test holds a real lease")
    let future = Date().addingTimeInterval(2 * 3600)
    let decisions = paths.store.cleanup(now: future)
    check(FileManager.default.fileExists(atPath: young.path), "young staging is kept")
    check(!FileManager.default.fileExists(atPath: stale.path), "stale identified staging is removed")
    check(!FileManager.default.fileExists(atPath: unreadable.path),
          "stale identity-less staging is removed when no install holds the gate")
    check(FileManager.default.fileExists(atPath: locked.path), "stale staging under a live lease is kept")
    check(!FileManager.default.fileExists(atPath: staleLock.path),
          "stale staging whose lock file is no longer held is removed")
    check(!FileManager.default.fileExists(atPath:
        paths.store.layout.quarantine.appendingPathComponent("quarantine-1").path),
        "older identified quarantine is removed")
    check(FileManager.default.fileExists(atPath: unknownQuarantine.path),
          "quarantine without identity is kept")
    check(decisions.contains { $0.action == "keep" && $0.reason.contains("live lease") },
          "a live-lease decision is recorded")
    holder.terminate()
    holder.waitUntilExit()
}

// MARK: - [15] Pointer atomicity and dangling pointers

print("\n[15] pointer replacement is atomic; dangling pointers are not active")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let v1 = entry(paths, "fixture-good")
    let v2 = try! loadFixtureCatalog(path: fixturePath("catalog-fixture-v2.json"),
                                     base: server.base).entry(id: "fixture-good")!
    _ = runBlocking { _ = try await paths.store.install(v1) }
    _ = runBlocking { _ = try await paths.store.install(v2) }
    DispatchQueue.concurrentPerform(iterations: 40) { index in
        _ = runBlocking {
            if index % 2 == 0 { try paths.store.activate(v1, version: "1.0.0") }
            else { try paths.store.activate(v2, version: "2.0.0") }
        }
    }
    let pointerData = try! Data(contentsOf: paths.store.layout.activeURL("fixture-good"))
    let pointer = try? JSONDecoder().decode(ModelActivePointer.self, from: pointerData)
    check(pointer != nil && ["1.0.0", "2.0.0"].contains(pointer!.version),
          "concurrent pointer writes leave one valid pointer", pointer?.version ?? "invalid")
    let leftovers = (try? FileManager.default.contentsOfDirectory(
        atPath: paths.store.layout.modelDirectory("fixture-good").path))?
        .filter { $0.contains(".active.json.") && $0.hasSuffix(".tmp") } ?? []
    check(leftovers.isEmpty, "atomic pointer writes leave no temporary files", "\(leftovers)")

    let pointerURL = paths.store.layout.activeURL("fixture-good")
    let dangling = ModelActivePointer(schema: ModelActivePointer.schemaName,
                                      modelId: "fixture-good", version: "9.9.9",
                                      manifestSha256: "0", activatedAt: 0)
    try! JSONEncoder().encode(dangling).write(to: pointerURL)
    let record = paths.store.records().first { $0.id == "fixture-good" }!
    check(record.activeVersion == nil, "a dangling pointer is not reported as active")
    switch runBlocking { _ = try await paths.store.install(v1) } {
    case .success: check(true, "installing an existing version repairs the pointer")
    case .failure(let error): check(false, "installing an existing version repairs the pointer", "\(error)")
    }
}

// MARK: - [16] Legacy flat migration

print("\n[16] verified flat installs are adopted without network")
do {
    let server = makeServer()
    defer { server.stop() }
    let paths = makeStore(server)
    let good = entry(paths, "fixture-good")
    let flat = paths.store.layout.modelDirectory("fixture-good")
    try! FileManager.default.createDirectory(at: flat, withIntermediateDirectories: true)
    try! Data("fixture-one\n".utf8).write(to: flat.appendingPathComponent("payload.bin"))
    check(paths.store.legacyBytes(good) == 12, "legacy bytes are detected")
    check(server.count() == 0, "detection made no request")
    switch runBlocking { _ = try await paths.store.migrateLegacy(good) } {
    case .success: check(true, "legacy files are adopted")
    case .failure(let error): check(false, "legacy files are adopted", "\(error)")
    }
    check(server.count() == 0, "adoption used hashes, not the network")
    check(!FileManager.default.fileExists(atPath: flat.appendingPathComponent("payload.bin").path),
          "flat file was moved")
    check((try? paths.store.activePointer("fixture-good"))?.version == "1.0.0",
          "adopted version is active")
    check((try! paths.store.verify(good, version: "1.0.0", full: true)).ok,
          "adopted version verifies")

    let badRoot = makeStore(server)
    let badFlat = badRoot.store.layout.modelDirectory("fixture-good")
    try! FileManager.default.createDirectory(at: badFlat, withIntermediateDirectories: true)
    try! Data("different\n".utf8).write(to: badFlat.appendingPathComponent("payload.bin"))
    expectCode(runBlocking { _ = try await badRoot.store.migrateLegacy(entry(badRoot, "fixture-good")) },
               "E_MODEL_UNVERIFIED", "a mismatching flat file is not adopted")
    check(FileManager.default.fileExists(atPath: badFlat.appendingPathComponent("payload.bin").path),
          "the mismatching file stayed where it was")
}

// MARK: - [17] Worker resolution and shared leases (Python)

print("\n[17] worker resolves active.json and honours the same OS lease")
do {
    let server = makeServer()
    defer { server.stop() }
    let python = [
        ProcessInfo.processInfo.environment["RETOUCH_WORKER_PYTHON"],
        testsRoot.appendingPathComponent("worker/.venv/bin/python3").path,
        "/usr/bin/python3",
    ].compactMap { $0 }.first { FileManager.default.isExecutableFile(atPath: $0) }
    if let python {
        let paths = makeStore(server)
        let good = entry(paths, "fixture-good")
        _ = runBlocking { _ = try await paths.store.install(good) }

        // migan is in the real worker catalog; give it a version-scoped file.
        let miganRoot = scratchRoot.appendingPathComponent(UUID().uuidString)
        let versionDir = miganRoot.appendingPathComponent("migan/9.9.9")
        try! FileManager.default.createDirectory(at: versionDir, withIntermediateDirectories: true)
        writeSizedFixture(at: versionDir.appendingPathComponent("migan_pipeline_v2.onnx"),
                          bytes: 28_079_181)
        let pointer = ModelActivePointer(schema: ModelActivePointer.schemaName,
                                         modelId: "migan", version: "9.9.9",
                                         manifestSha256: "0", activatedAt: 0)
        try! JSONEncoder().encode(pointer).write(
            to: miganRoot.appendingPathComponent("migan/active.json"))

        let script = """
        import sys
        sys.path.insert(0, sys.argv[1])
        from retouch_ai_worker.catalog import Catalog
        catalog = Catalog(__import__("pathlib").Path(sys.argv[2]))
        print(catalog.require("migan"))
        """
        let workerPath = testsRoot.appendingPathComponent("worker").path
        func workerRequire(_ root: URL) -> (Int32, String) {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: python)
            process.arguments = ["-c", script, workerPath, root.path]
            let pipe = Pipe()
            process.standardOutput = pipe
            process.standardError = pipe
            try! process.run()
            let data = pipe.fileHandleForReading.readDataToEndOfFile()
            process.waitUntilExit()
            return (process.terminationStatus, String(data: data, encoding: .utf8) ?? "")
        }
        let versioned = workerRequire(miganRoot)
        check(versioned.0 == 0 && versioned.1.contains("migan/9.9.9"),
              "worker loads the active version directory", versioned.1.trimmingCharacters(in: .whitespacesAndNewlines))

        let legacyRoot = scratchRoot.appendingPathComponent(UUID().uuidString)
        let legacyDir = legacyRoot.appendingPathComponent("migan")
        try! FileManager.default.createDirectory(at: legacyDir, withIntermediateDirectories: true)
        writeSizedFixture(at: legacyDir.appendingPathComponent("migan_pipeline_v2.onnx"),
                         bytes: 28_079_181)
        let legacy = workerRequire(legacyRoot)
        check(legacy.0 == 0, "worker still reads a legacy flat install", legacy.1)

        let lockURL = miganRoot.appendingPathComponent(".locks/migan-9.9.9")
        let (holder, holderPipe) = launchHolder(lockURL.path, exclusive: true)
        check(waitForLocked(holderPipe), "an install holds the exclusive worker lease")
        let leased = workerRequire(miganRoot)
        check(leased.0 != 0 && leased.1.contains("leased"),
              "worker refuses a model while an install holds it", leased.1)
        holder.terminate()
        holder.waitUntilExit()
        usleep(100_000)
        let after = workerRequire(miganRoot)
        check(after.0 == 0, "worker loads after the install releases the lease", after.1)
    } else {
        check(false, "python3 is available for the worker conformance test")
    }
}

// MARK: - [18] Legacy flat lease across worker and adoption

print("\n[18] legacy flat installs share one lease with adoption")
if let python = workerPython() {
    let zeroSha = "6accd17d25cf8d01b9f12d06a0c9d40e1f7ef75bf42d49b31690c91f3355a046"
    let manifestSha = String(repeating: "0", count: 64)
    let json = """
    {"schema":"retouchstudio.model-catalog/1","catalogVersion":"fixture-legacy",
     "entries":[{"id":"migan","name":"migan legacy fixture",
     "capabilities":["inpaint"],"version":"1.0.0","format":"fixture",
     "files":[{"path":"migan_pipeline_v2.onnx","sizeBytes":28079181,"sha256":"\(zeroSha)",
     "sourceUrl":"https://example.com/migan_pipeline_v2.onnx"}],
     "sizeBytes":28079181,"sha256":"\(manifestSha)","sourceUrl":"https://example.com/migan",
     "codeLicense":"MIT","weightsLicense":"MIT",
     "licenseEvidenceUrl":"https://example.com/migan",
     "platforms":["macos-arm64"],"requiredProvider":"cpu",
     "minimumContractVersion":"1","preprocess":{"id":"fixture","version":"1"},
     "deterministic":true,"notes":"fixture"}]}
    """
    let legacyCatalog = try! ModelCatalog.load(data: Data(json.utf8))
    let workerPath = testsRoot.appendingPathComponent("worker").path

    func makeLegacyStore() -> (store: ModelStore, root: URL) {
        let root = scratchRoot.appendingPathComponent(UUID().uuidString)
        let flat = root.appendingPathComponent("migan")
        try! FileManager.default.createDirectory(at: flat, withIntermediateDirectories: true)
        writeSizedFixture(at: flat.appendingPathComponent("migan_pipeline_v2.onnx"),
                          bytes: 28_079_181)
        return (ModelStore(root: root, catalog: legacyCatalog, platform: fixturePlatform), root)
    }

    func launchWorker(_ root: URL, sleepAfterLoad: Bool) -> (Process, Pipe) {
        let script = sleepAfterLoad ? """
        import sys, time
        sys.path.insert(0, sys.argv[1])
        from pathlib import Path
        from retouch_ai_worker.catalog import Catalog
        print(Catalog(Path(sys.argv[2])).require("migan"), flush=True)
        time.sleep(60)
        """ : """
        import sys
        sys.path.insert(0, sys.argv[1])
        from pathlib import Path
        from retouch_ai_worker.catalog import Catalog
        print(Catalog(Path(sys.argv[2])).require("migan"), flush=True)
        """
        let process = Process()
        process.executableURL = URL(fileURLWithPath: python)
        process.arguments = ["-c", script, workerPath, root.path]
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe
        try! process.run()
        return (process, pipe)
    }

    func workerRequire(_ root: URL) -> (Int32, String) {
        let (process, pipe) = launchWorker(root, sleepAfterLoad: false)
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        return (process.terminationStatus, String(data: data, encoding: .utf8) ?? "")
    }

    // Resolves the layout first and prints it, so the test can prove the
    // worker saw the flat path and still ended up on the active version.
    func launchRaceWorker(_ root: URL) -> (Process, Pipe) {
        let script = """
        import sys, json
        sys.path.insert(0, sys.argv[1])
        from pathlib import Path
        from retouch_ai_worker.catalog import Catalog, resolve_model_root
        from retouch_ai_worker.protocol import WorkerError
        root = Path(sys.argv[2])
        print("resolved:" + str(resolve_model_root(root, "migan")), flush=True)
        print("waiting", flush=True)
        try:
            print("loaded:" + str(Catalog(root).require("migan")), flush=True)
        except WorkerError as error:
            print("error:" + json.dumps({"code": error.code, "data": error.data}),
                  flush=True)
            raise SystemExit(3)
        """
        let process = Process()
        process.executableURL = URL(fileURLWithPath: python)
        process.arguments = ["-c", script, workerPath, root.path]
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe
        try! process.run()
        return (process, pipe)
    }

    // Runs require and prints its typed error instead of a traceback, so the
    // test asserts the JSON-RPC code the host would actually receive.
    func workerErrorCode(_ root: URL) -> (Int32, String) {
        let script = """
        import sys, json
        sys.path.insert(0, sys.argv[1])
        from pathlib import Path
        from retouch_ai_worker.catalog import Catalog
        from retouch_ai_worker.protocol import WorkerError
        try:
            Catalog(Path(sys.argv[2])).require("migan")
        except WorkerError as error:
            print("error:" + json.dumps({"code": error.code, "data": error.data}),
                  flush=True)
            raise SystemExit(3)
        """
        let process = Process()
        process.executableURL = URL(fileURLWithPath: python)
        process.arguments = ["-c", script, workerPath, root.path]
        let pipe = Pipe()
        process.standardOutput = pipe
        process.standardError = pipe
        try! process.run()
        let data = pipe.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        return (process.terminationStatus, String(data: data, encoding: .utf8) ?? "")
    }

    // A running worker holds the shared flat lease; adoption must refuse.
    let (store, root) = makeLegacyStore()
    let legacyEntry = legacyCatalog.entry(id: "migan")!
    let (worker, workerPipe) = launchWorker(root, sleepAfterLoad: true)
    check(waitForLine(workerPipe, containing: "migan"),
          "the worker loads a legacy flat model")
    expectCode(runBlocking { _ = try await store.migrateLegacy(legacyEntry) },
               "E_MODEL_LEASED",
               "adoption refuses while the worker holds the flat lease")
    let flatFile = root.appendingPathComponent("migan/migan_pipeline_v2.onnx")
    check(FileManager.default.fileExists(atPath: flatFile.path),
          "a refused adoption leaves the flat file intact")
    check(!FileManager.default.fileExists(
            atPath: root.appendingPathComponent("migan/1.0.0").path),
          "a refused adoption publishes no version")

    // Killing the worker releases the kernel lease; adoption then succeeds.
    worker.terminate()
    worker.waitUntilExit()
    usleep(150_000)
    switch runBlocking { _ = try await store.migrateLegacy(legacyEntry) } {
    case .success: check(true, "adoption succeeds after the worker dies")
    case .failure(let error):
        check(false, "adoption succeeds after the worker dies", "\(error)")
    }
    check((try? store.activePointer("migan"))?.version == "1.0.0",
          "the adopted flat install became active")
    check(!FileManager.default.fileExists(atPath: flatFile.path),
          "the adopted file left the flat layout")
    check(FileManager.default.fileExists(
            atPath: root.appendingPathComponent("migan/1.0.0/migan_pipeline_v2.onnx").path),
          "the adopted file is in the version directory")

    // Adoption holds the exclusive flat lease while hashing. A worker that
    // already resolved the flat layout waits on the lease; when adoption
    // finishes, the worker must follow the new pointer, not its stale path.
    let (raceStore, raceRoot) = makeLegacyStore()
    let raceEntry = legacyCatalog.entry(id: "migan")!
    let hashing = DispatchSemaphore(value: 0)
    let allowMove = DispatchSemaphore(value: 0)
    let adoptionDone = DispatchSemaphore(value: 0)
    var raceResult: Result<ModelVersionState, Error>?
    DispatchQueue.global().async {
        raceResult = runBlocking {
            try await raceStore.migrateLegacy(raceEntry) { progress in
                if progress.fileIndex == 1 {
                    hashing.signal()
                    _ = allowMove.wait(timeout: .now() + 10)
                }
            }
        }
        adoptionDone.signal()
    }
    check(hashing.wait(timeout: .now() + 10) == .success,
          "adoption holds the exclusive flat lease before moving files")
    let (raceWorker, racePipe) = launchRaceWorker(raceRoot)
    let resolvedLine = readLine(racePipe) ?? ""
    let waitingLine = readLine(racePipe) ?? ""
    check(resolvedLine.hasSuffix("/migan"),
          "the worker resolved the flat layout before adoption moved it", resolvedLine)
    check(waitingLine == "waiting", "the worker is waiting for the flat lease",
          waitingLine)
    allowMove.signal()
    check(adoptionDone.wait(timeout: .now() + 10) == .success,
          "adoption finished while the worker waited")
    let raceTail = String(data: racePipe.fileHandleForReading.readDataToEndOfFile(),
                          encoding: .utf8) ?? ""
    raceWorker.waitUntilExit()
    switch raceResult {
    case .success: check(true, "the race adoption completed")
    case .failure(let error): check(false, "the race adoption completed", "\(error)")
    case nil: check(false, "the race adoption completed", "no result")
    }
    check(raceWorker.terminationStatus == 0 && raceTail.contains("/migan/1.0.0"),
          "the worker used the active version, not its stale flat path", raceTail)
    check(!raceTail.contains("error:"),
          "the worker did not report a missing model", raceTail)
    check((try? raceStore.activePointer("migan"))?.version == "1.0.0",
          "the race adoption became active")

    // Adoption holds the exclusive flat lease; the worker must refuse with a
    // typed retryable error rather than "model missing".
    let (secondStore, secondRoot) = makeLegacyStore()
    let secondEntry = legacyCatalog.entry(id: "migan")!
    let exclusive = try! ModelLease.acquireLegacy(store: secondStore, model: "migan",
                                                  exclusive: true)
    let refused = workerErrorCode(secondRoot)
    var refusedCode: Int?
    var refusedReason: String?
    if let line = refused.1.split(separator: "\n").first(where: { $0.hasPrefix("error:") }),
       let data = String(line.dropFirst("error:".count)).data(using: .utf8),
       let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any] {
        refusedCode = object["code"] as? Int
        refusedReason = (object["data"] as? [String: Any])?["reason"] as? String
    }
    check(refused.0 == 3 && refusedCode == -32012 && refusedReason == "leased",
          "the worker reports retryable busy, not a missing model", refused.1)
    check(FileManager.default.fileExists(
            atPath: secondRoot.appendingPathComponent("migan/migan_pipeline_v2.onnx").path),
          "the refused worker left the flat file intact")
    exclusive.release()
    let allowed = workerRequire(secondRoot)
    check(allowed.0 == 0, "the worker loads after adoption releases the flat lease",
          allowed.1)
    switch runBlocking { _ = try await secondStore.migrateLegacy(secondEntry) } {
    case .success: check(true, "adoption succeeds after the worker exits")
    case .failure(let error):
        check(false, "adoption succeeds after the worker exits", "\(error)")
    }
} else {
    check(false, "python3 is available for the legacy lease test")
}

// MARK: - [19] adoption refreshes the capability report

// The manager used to refresh only the model list, so after the Adopt chip the
// capability row kept saying the model waits for adoption until the sheet was
// reopened — and the export pre-flight, which asks fresh, disagreed with it.
// The report lives on the manager now and every mutation ends in `refresh()`.
print("\n[19] adopting a flat install refreshes what the app says it can run")
do {
    let zeroSha = "6accd17d25cf8d01b9f12d06a0c9d40e1f7ef75bf42d49b31690c91f3355a046"
    let manifestSha = String(repeating: "0", count: 64)
    let json = """
    {"schema":"retouchstudio.model-catalog/1","catalogVersion":"fixture-adopt",
     "entries":[{"id":"migan","name":"migan adopt fixture",
     "capabilities":["inpaint"],"version":"1.0.0","format":"fixture",
     "files":[{"path":"migan_pipeline_v2.onnx","sizeBytes":28079181,"sha256":"\(zeroSha)",
     "sourceUrl":"https://example.com/migan_pipeline_v2.onnx"}],
     "sizeBytes":28079181,"sha256":"\(manifestSha)","sourceUrl":"https://example.com/migan",
     "codeLicense":"MIT","weightsLicense":"MIT",
     "licenseEvidenceUrl":"https://example.com/migan",
     "platforms":["macos-arm64"],"requiredProvider":"cpu",
     "minimumContractVersion":"1","preprocess":{"id":"fixture","version":"1"},
     "deterministic":true,"notes":"fixture"}]}
    """
    let catalog = try! ModelCatalog.load(data: Data(json.utf8))
    let root = scratchRoot.appendingPathComponent(UUID().uuidString)
    let flat = root.appendingPathComponent("migan")
    try! FileManager.default.createDirectory(at: flat, withIntermediateDirectories: true)
    writeSizedFixture(at: flat.appendingPathComponent("migan_pipeline_v2.onnx"),
                      bytes: 28_079_181)
    let store = ModelStore(root: root, catalog: catalog, platform: fixturePlatform)

    // The question `capabilities.report` asks the store, answered here without
    // starting a worker: a flat install is `requires_model`, an adopted
    // version is `supported` once a run is recorded.
    let report: @Sendable () -> AICapabilityReport = {
        let adopted = store.records().first { $0.id == "migan" }?.activeVersion != nil
        let records: [[String: Any]] = AICapabilityReport.vocabularyIds.map { id in
            if id == "inpaint.spot" {
                return adopted
                    ? ["capabilityId": id, "state": "supported",
                       "evidence": "fixture run on this Mac"]
                    : ["capabilityId": id, "state": "requires_model",
                       "reason": "migan is installed without a version; adopt it in the model manager"]
            }
            return ["capabilityId": id, "state": "unsupported", "reason": "fixture"]
        }
        return AICapabilityReport(payload: ["vocabulary": AICapabilityReport.vocabulary,
                                            "platform": fixturePlatform,
                                            "provider": "macos-python",
                                            "capabilities": records])!
    }

    runOnMain {
        let manager = ModelManager(store: store, capabilityLoader: report)
        await manager.refresh()
        check(manager.capabilities?.find("inpaint.spot")?.state == .requiresModel,
              "before adoption the capability waits for the model")
        check(manager.capabilities?.find("inpaint.spot")?.reason?.contains("adopt") == true,
              "the chip prints the reason the adoption answers")

        guard let record = manager.records.first(where: { $0.id == "migan" }) else {
            check(false, "the fixture record is listed")
            return
        }
        let adoption = manager.migrateLegacy(record)
        check(adoption != nil, "the adoption hands back its task")
        await adoption?.value
        check(manager.capabilities?.find("inpaint.spot")?.state == .supported,
              "adoption re-reads the capability report without reopening the sheet")
        check(manager.capabilities?.find("inpaint.spot")?.evidence == "fixture run on this Mac",
              "the refreshed chip carries the helper's evidence")
        check(manager.records.first { $0.id == "migan" }?.activeVersion == "1.0.0",
              "the model list and the capability list agree after adoption")
        check(manager.install == nil, "the adoption bar is gone")
    }
}

// MARK: - [19] Permitted-use record (G-CAT)

// The owner's 2026-11-22 mandate replaced the single "commercially usable"
// boolean with a record that states, separately for a model's code, its weight
// files and its training data: the use class, the three permission axes, who
// made the statement, the evidence URL and read date, and one of four
// statuses. This section freezes the shipped records, proves the record cannot
// admit a model the evidence does not admit, and holds the two surfaces — the
// app's resource and the worker's table — to one position in both directions.
print("\n[19] permitted-use records decode, validate and pin the evidence")
do {
    let shippedURL = testsRoot.appendingPathComponent("Resources/model-catalog.json")
    let shippedRaw = try! Data(contentsOf: shippedURL)
    let shipped = try! ModelCatalog.load(url: shippedURL)
    let requiredUse = "public-non-commercial-use-and-distribution"
    let shippedIDs = Set(shipped.entries.map(\.id))

    func object(_ data: Data) -> [String: Any] {
        try! JSONSerialization.jsonObject(with: data) as! [String: Any]
    }
    func entryObjects(_ data: Data) -> [[String: Any]] {
        object(data)["entries"] as! [[String: Any]]
    }
    let shippedObject = object(shippedRaw)
    let shippedEntries = entryObjects(shippedRaw)

    // (a) An old-format catalog — every permitted-use record stripped — must
    // still decode, because ModelCatalog.load uses a strict JSONDecoder and a
    // build that meets a catalog written before this schema must not lose its
    // models. The store then shows "no recorded position" instead of guessing.
    var legacyEntries = shippedEntries
    for index in legacyEntries.indices {
        legacyEntries[index].removeValue(forKey: "permitted_use")
    }
    var legacyObject = shippedObject
    legacyObject["entries"] = legacyEntries
    let legacyData = try! JSONSerialization.data(withJSONObject: legacyObject)
    let legacyText = String(data: legacyData, encoding: .utf8)!
    check(!legacyText.contains("permitted_use") && !legacyText.contains("weightsEvidence")
            && !legacyText.contains("commercialOk"),
          "the old-format fixture really carries none of the licence keys")
    var legacy: ModelCatalog?
    do {
        legacy = try ModelCatalog.load(data: legacyData)
    } catch {
        check(false, "an old-format catalog without the record loads", "\(error)")
    }
    check(legacy?.entries.count == shipped.entries.count,
          "the old-format catalog decodes with the same entry count",
          "\(legacy?.entries.count ?? -1) vs \(shipped.entries.count)")

    // (b) No behaviour change: the two DR-5 accessors and the platform decision
    // are pure functions of fields this record does not touch, so they must be
    // identical with and without it present.
    if let legacy {
        let sameDecisions = zip(legacy.entries, shipped.entries).allSatisfy {
            $0.isVerifiable == $1.isVerifiable
                && $0.verificationProblem == $1.verificationProblem
                && $0.unverifiableReason == $1.unverifiableReason
                && $0.supports(platform: "macos-arm64") == $1.supports(platform: "macos-arm64")
                && $0.supports(platform: "windows-x64") == $1.supports(platform: "windows-x64")
        }
        check(sameDecisions,
              "the record changes no verifiability, refusal or platform decision")
        let onlyDifference = zip(legacy.entries, shipped.entries).allSatisfy {
            var older = $0
            older.permittedUse = $1.permittedUse
            return older == $1
        }
        check(onlyDifference,
              "the decoded entries differ from the old-format ones in no field but the record")
        check(legacy.entries.allSatisfy { $0.permittedUse == nil },
              "an old-format entry decodes its record to nil rather than to a guess")
    }

    func terms(_ entry: ModelCatalogEntry,
               _ artefact: String) -> ModelCatalogEntry.ModelArtefactTerms? {
        guard let use = entry.permittedUse else { return nil }
        switch artefact {
        case "code": return use.code
        case "weights": return use.weights
        case "trainingData": return use.trainingData
        default: return nil
        }
    }

    // Every pin carries its own read date; the literal below is the dossier's
    // §19 date, which most rows share. One row is newer than the rest and says
    // so in its own pin: a record that does not state when it was read cannot be
    // re-checked later, and swin2sr's weights grant was decided on 2026-11-22
    // evidence by the release manager under the owner's standing execution
    // authority, not by the owner and not on 2026-11-21.

    // (c) The shipped values, pinned one artefact at a time. The dossier these
    // came from is `Docs/MODEL_LICENCES.md`; the assertions exist so that
    // editing a URL, a date, a statement source or a verdict in
    // Resources/model-catalog.json fails here, not at load time in the field.
    struct ArtefactPin {
        let model: String
        let artefact: String
        let verdict: String
        let statedBy: String
        let evidenceURL: String
        let grantsAll: Bool
        let readOn: String
        // The conditions an `approved-with-conditions` verdict depends on.
        var conditionCount: Int = 0

        init(model: String, artefact: String, verdict: String, statedBy: String,
             evidenceURL: String, grantsAll: Bool,
             readOn: String = "2026-11-21", conditionCount: Int = 0) {
            self.model = model
            self.artefact = artefact
            self.verdict = verdict
            self.statedBy = statedBy
            self.evidenceURL = evidenceURL
            self.grantsAll = grantsAll
            self.readOn = readOn
            self.conditionCount = conditionCount
        }
    }
    let pins: [ArtefactPin] = [
        ArtefactPin(model: "flux2-klein-4b-q4", artefact: "code",
                    verdict: "unknown", statedBy: "not-established",
                    evidenceURL: "https://huggingface.co/mflux-community/flux2-klein-4b-mflux-q4",
                    grantsAll: false),
        ArtefactPin(model: "flux2-klein-4b-q4", artefact: "weights",
                    verdict: "unknown", statedBy: "not-established",
                    evidenceURL: "https://huggingface.co/mflux-community/flux2-klein-4b-mflux-q4",
                    // S-FLUX re-read this artefact and its upstream on 2026-11-23, and
                    // `readOn` means "when the statement behind this verdict was read"
                    // (§1: a URL without a date cannot rot-detect). The date moves with
                    // the read that established the verdict, exactly as §10 moved
                    // swin2sr-x4 from 2026-11-21 to 2026-11-22.
                    grantsAll: false, readOn: "2026-11-23"),
        ArtefactPin(model: "flux2-klein-4b-q4", artefact: "trainingData",
                    verdict: "unknown", statedBy: "not-established",
                    evidenceURL: "https://huggingface.co/mflux-community/flux2-klein-4b-mflux-q4",
                    grantsAll: false),
        ArtefactPin(model: "sam2.1-hiera-tiny", artefact: "code",
                    verdict: "approved", statedBy: "rights-holder",
                    evidenceURL: "https://github.com/facebookresearch/sam2",
                    grantsAll: true),
        ArtefactPin(model: "sam2.1-hiera-tiny", artefact: "weights",
                    verdict: "approved", statedBy: "rights-holder",
                    evidenceURL: "https://huggingface.co/facebook/sam2.1-hiera-tiny",
                    grantsAll: true),
        ArtefactPin(model: "sam2.1-hiera-tiny", artefact: "trainingData",
                    verdict: "unknown", statedBy: "not-established",
                    evidenceURL: "https://huggingface.co/facebook/sam2.1-hiera-tiny",
                    grantsAll: false),
        ArtefactPin(model: "swin2sr-x4", artefact: "code",
                    verdict: "approved", statedBy: "rights-holder",
                    evidenceURL: "https://raw.githubusercontent.com/mv-lab/swin2sr/main/LICENSE",
                    grantsAll: true),
        ArtefactPin(model: "swin2sr-x4", artefact: "weights",
                    verdict: "approved-with-conditions", statedBy: "rights-holder",
                    evidenceURL: "https://huggingface.co/caidas/"
                        + "swin2SR-realworld-sr-x4-64-bsrgan-psnr",
                    grantsAll: true,
                    readOn: "2026-11-22",
                    conditionCount: 4),
        ArtefactPin(model: "swin2sr-x4", artefact: "trainingData",
                    verdict: "unknown", statedBy: "not-established",
                    evidenceURL: "https://huggingface.co/caidas/"
                        + "swin2SR-realworld-sr-x4-64-bsrgan-psnr",
                    grantsAll: false),
        ArtefactPin(model: "migan", artefact: "code",
                    verdict: "approved", statedBy: "rights-holder",
                    evidenceURL: "https://raw.githubusercontent.com/Picsart-AI-Research/MI-GAN/main/LICENSE",
                    grantsAll: true),
        ArtefactPin(model: "migan", artefact: "weights",
                    verdict: "approved", statedBy: "rights-holder",
                    evidenceURL: "https://raw.githubusercontent.com/Picsart-AI-Research/MI-GAN/main/"
                        + "LICENSE-WEIGHTS",
                    grantsAll: true),
        ArtefactPin(model: "migan", artefact: "trainingData",
                    verdict: "unknown", statedBy: "not-established",
                    evidenceURL: "https://huggingface.co/andraniksargsyan/migan",
                    grantsAll: false),
    ]
    let expectedAdmitted: [String: Bool] = [
        // S-FLUX, 2026-11-23: FLUX's weights permission is not established, so its
        // own record refuses it. The flag below is the derived admission, not a
        // product decision — `isAdmitted` needs an approving verdict on the weights.
        "flux2-klein-4b-q4": false,
        "sam2.1-hiera-tiny": true,
        "swin2sr-x4": true,
        "migan": true,
    ]
    check(Set(pins.map(\.model)) == shippedIDs,
          "every shipped entry is covered by the evidence pin table", "\(pins.map(\.model))")
    check(Set(expectedAdmitted.keys) == shippedIDs,
          "every shipped entry states whether its record admits it")
    for pin in pins {
        guard let entry = shipped.entry(id: pin.model),
              let got = terms(entry, pin.artefact) else {
            check(false, "\(pin.model) carries a recorded \(pin.artefact) position")
            continue
        }
        let label = "\(pin.model)/\(pin.artefact)"
        check(got.verdict == pin.verdict, "\(label) verdict is pinned", got.verdict)
        check(got.statedBy == pin.statedBy, "\(label) statement source is pinned", got.statedBy)
        check(got.evidenceUrl == pin.evidenceURL, "\(label) evidence URL is pinned",
              got.evidenceUrl)
        check(got.readOn == pin.readOn, "\(label) was read on its pinned date", got.readOn)
        check(got.use == requiredUse, "\(label) names the required use class", got.use)
        let axes = [got.canAcquire, got.canRedistribute, got.canUse]
        check(pin.grantsAll ? axes.allSatisfy({ $0 == true }) : axes.allSatisfy({ $0 == nil }),
              "\(label) records its three axes as the evidence has them",
              "\(axes.map { $0.map(String.init(describing:)) ?? "nil" })")
        check(got.permitted == (pin.grantsAll ? Bool?(true) : nil),
              "\(label) derives the same tri-state permission", "\(String(describing: got.permitted))")
        check(got.isAdmitted == pin.grantsAll,
              "\(label) is admitted exactly when the evidence admits it")
        check(got.verdict == "approved" ? got.conditions.isEmpty : true,
              "\(label) carries no condition without a conditional approval")
        // A conditional approval is only worth its conditions, so their number
        // and their met flags are pinned rather than left to the note text.
        check(got.conditions.count == pin.conditionCount,
              "\(label) carries exactly the pinned conditions",
              "\(got.conditions.count)")
        check(got.conditions.allSatisfy(\.met),
              "\(label) claims no condition that has not been met")
        check(pin.verdict == "approved-with-conditions" ? pin.conditionCount > 0 : true,
              "\(label) does not approve with conditions while listing none")
        if got.verdict == "unknown" {
            check(!(got.note ?? "").trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
                  "\(label) says what the evidence could not establish")
        }
    }
    // The rule the whole schema exists for, in both directions: an inference is
    // never a grant, and a rights-holder statement is. swin2sr's weights row is
    // the second case — the 2026-11-22 re-adjudication found the grant stated
    // by the verified organisation that authored the checkpoint, so the record
    // carries the permission with four met conditions instead of withholding it.
    // The earlier draft of this branch recorded the same fact as `inferred` /
    // `unknown`, which reported `upscale.4x` blocked; see Docs/MODEL_LICENCES.md §8.
    let swinWeights = shipped.entry(id: "swin2sr-x4")?.permittedUse?.weights
    check(swinWeights?.statedBy == "rights-holder"
            && swinWeights?.verdict == "approved-with-conditions"
            && shipped.entry(id: "swin2sr-x4")?.permittedUse?.isAdmitted == true,
          "a rights-holder weights grant is admitted, with its conditions recorded",
          "\(swinWeights?.statedBy ?? "nil")/\(swinWeights?.verdict ?? "nil")")
    check(shipped.entry(id: "swin2sr-x4")?.permittedUse?.trainingData.verdict == "unknown"
            && (shipped.entry(id: "swin2sr-x4")?.permittedUse?.trainingData.note ?? "")
                .contains("DIV2K"),
          "the training-data axis stays unknown and names the dataset provenance")
    // No shipped record may state a permission from inferred evidence; that is
    // the invariant the previous swin2sr row honoured by stating nothing.
    check(shipped.entries.allSatisfy { entry in
        ["code", "weights", "trainingData"].allSatisfy { name in
            guard let terms = terms(entry, name) else { return false }
            return terms.statedBy != "inferred"
                || [terms.canAcquire, terms.canRedistribute, terms.canUse].allSatisfy { $0 == nil }
        }
    }, "no shipped record grants an axis from inferred evidence")
    check(shipped.entries.allSatisfy {
        $0.permittedUse?.weights.notice != nil && !($0.permittedUse?.weights.notice ?? "").isEmpty
    }, "every weights record keeps the attribution its licence would require")
    check((shipped.entry(id: "migan")?.permittedUse?.weights.notice ?? "").hasPrefix("MIT.")
            && (shipped.entry(id: "swin2sr-x4")?.permittedUse?.weights.notice ?? "")
                .hasPrefix("Apache-2.0."),
          "the recorded notices name the same licences the dossier read")
    for (id, admitted) in expectedAdmitted {
        check(shipped.entry(id: id)?.permittedUse?.isAdmitted == admitted,
              "\(id) is \(admitted ? "admitted" : "refused") by its own record")
    }

    // (d) Malformed records are rejected by validate(), not silently loaded.
    // Each case rewrites one artefact of one shipped entry; the claimed flag is
    // recomputed from the rewritten record so that the mismatch rule, which has
    // its own case below, cannot mask the rule under test.
    func recordAdmitted(_ record: [String: Any]) -> Bool {
        func artefact(_ terms: [String: Any]) -> Bool {
            guard let verdict = terms["verdict"] as? String,
                  verdict == "approved" || verdict == "approved-with-conditions" else {
                return false
            }
            let axes = ["canAcquire", "canRedistribute", "canUse"].map { terms[$0] as? Bool }
            guard axes.allSatisfy({ $0 == true }) else { return false }
            let conditions = terms["conditions"] as? [[String: Any]] ?? []
            return conditions.allSatisfy { ($0["met"] as? Bool) == true }
        }
        let excluded = ["code", "weights", "trainingData"].contains {
            (record[$0] as? [String: Any])?["verdict"] as? String == "excluded"
        }
        return artefact(record["weights"] as? [String: Any] ?? [:]) && !excluded
    }
    // The probe has to start from a record that *grants* everything, because most
    // cases below rewrite one field of an approving record and then assert that
    // the rule under test is the first one to fire. The case that proves the
    // hazard is this file's own history: the probe used to be
    // `flux2-klein-4b-q4`, and when S-FLUX moved that artefact to
    // `unknown` / `not-established` on 2026-11-23 (Docs/MODEL_LICENCES.md §12),
    // nine of these checks silently became assertions about the not-established
    // rule and about records that no longer granted anything. So the probe is now
    // selected from the shipped data and pinned, rather than assumed by name.
    let probeID = shippedEntries.first { entry in
        guard let weights = (entry["permitted_use"] as? [String: Any])?["weights"] as? [String: Any]
        else { return false }
        return weights["verdict"] as? String == "approved"
            && weights["statedBy"] as? String == "rights-holder"
            && ["canAcquire", "canRedistribute", "canUse"].allSatisfy { weights[$0] as? Bool == true }
            && ((weights["conditions"] as? [[String: Any]]) ?? []).isEmpty
    }?["id"] as? String ?? ""
    check(!probeID.isEmpty,
          "a granting shipped record exists to probe the validator rules against")
    func catalogue(_ modelID: String, _ artefact: String, syncAdmitted: Bool = true,
                   _ mutate: (inout [String: Any]) -> Void) -> Data {
        var root = shippedObject
        var entries = shippedEntries
        for index in entries.indices where entries[index]["id"] as? String == modelID {
            var record = entries[index]["permitted_use"] as! [String: Any]
            var row = record[artefact] as! [String: Any]
            mutate(&row)
            record[artefact] = row
            if syncAdmitted { record["admitted"] = recordAdmitted(record) }
            entries[index]["permitted_use"] = record
        }
        root["entries"] = entries
        return try! JSONSerialization.data(withJSONObject: root)
    }
    func refusal(_ data: Data) -> String {
        do {
            _ = try ModelCatalog.load(data: data)
            return ""
        } catch {
            return "\(error)"
        }
    }
    func refuses(_ data: Data, _ fragment: String, _ what: String) {
        let reason = refusal(data)
        check(!reason.isEmpty && reason.contains(fragment), what,
              reason.isEmpty ? "the catalog loaded" : reason)
    }
    func loads(_ data: Data) -> ModelCatalog? {
        (try? ModelCatalog.load(data: data))
    }

    refuses(catalogue(probeID, "weights") {
        $0["statedBy"] = "inferred"
        $0["canUse"] = true
    }, "inferred evidence", "an inferred statement can never grant a permission axis")
    refuses(catalogue(probeID, "weights") {
        $0["verdict"] = "approved-with-conditions"
        $0["conditions"] = []
    }, "lists none", "an approval with conditions must list at least one")
    refuses(catalogue(probeID, "weights") {
        $0["verdict"] = "approved-with-conditions"
        $0["conditions"] = [["text": "carry the notice", "met": false]]
    }, "condition is unmet", "an approval with conditions must have met every one")
    refuses(catalogue(probeID, "weights") {
        $0["verdict"] = "unknown"
    }, "without an approving verdict",
          "a record that grants every axis needs an approving verdict")
    refuses(catalogue(probeID, "weights") {
        $0["canUse"] = NSNull()
    }, "without every permission granted",
          "an approval needs every axis granted rather than blank")
    refuses(catalogue(probeID, "weights") {
        $0["statedBy"] = "not-established"
    }, "marks the statement not established",
          "a record marked not established cannot carry a decision")
    refuses(catalogue(probeID, "weights") {
        $0["evidenceUrl"] = ""
    }, "has no evidence URL", "a record without its evidence URL is invalid")
    refuses(catalogue(probeID, "weights") {
        $0["readOn"] = ""
    }, "has no evidence read date", "a record without a read date is invalid")
    refuses(catalogue(probeID, "weights") {
        $0["readOn"] = "2026-11-31"
    }, "impossible licence read date", "a day the month does not have is refused")
    refuses(catalogue(probeID, "weights") {
        $0["readOn"] = "yesterday"
    }, "not an ISO-8601 calendar date", "a free-text read date is refused")
    refuses(catalogue(probeID, "weights") {
        $0["readOn"] = 20_261_121
    }, "unreadable", "a non-string read date fails the strict decode")
    refuses(catalogue(probeID, "weights") {
        $0["evidenceUrl"] = "http://example.com/licence"
    }, "non-HTTPS", "a plain-HTTP evidence URL is refused")
    refuses(catalogue(probeID, "weights") {
        $0["evidenceUrl"] = "https://user:pw@example.com/licence"
    }, "non-HTTPS", "credentials in an evidence URL are refused")
    refuses(catalogue(probeID, "weights") {
        $0["use"] = "commercial-use"
    }, "not the required", "a grant for another use class is refused")
    refuses(catalogue(probeID, "weights") {
        $0["verdict"] = "excluded"
        $0["canUse"] = true
    }, "excluded but records a granted permission",
          "an exclusion cannot sit beside a granted axis")
    refuses(catalogue(probeID, "weights") {
        $0["verdict"] = "probably-fine"
    }, "unknown licence verdict", "a verdict outside the closed set is refused")

    // An unknown verdict word survives the strict decode and is rejected by
    // validate(), so the rejection names the word instead of the whole file
    // failing to decode, and the word round-trips out unchanged.
    do {
        let data = catalogue(probeID, "weights") { $0["verdict"] = "probably-fine" }
        let parsed = try JSONDecoder().decode(ModelCatalog.self, from: data)
        let row = parsed.entries.first { $0.id == probeID }?.permittedUse?.weights
        let encoded = String(data: try! JSONEncoder().encode(row!), encoding: .utf8)!
        check(row?.verdict == "probably-fine",
              "an unknown verdict word survives decoding")
        check(encoded.contains("\"verdict\":\"probably-fine\""),
              "the unknown verdict round-trips through encode instead of vanishing", encoded)
        refuses(data, "probably-fine", "validate() names the rejected verdict word")
    } catch {
        check(false, "an unknown verdict word does not fail the strict decode", "\(error)")
    }

    // (e) The review finding: `verdict: excluded` beside a permissive boolean
    // used to load and be treated as usable. Now the boolean is not read at all,
    // and exclusion can only ever admit nothing.
    do {
        let excluded = catalogue(probeID, "weights") {
            $0["verdict"] = "excluded"
            $0["canAcquire"] = false
            $0["canRedistribute"] = false
            $0["canUse"] = false
        }
        let withFlag = catalogue(probeID, "weights") {
            $0["verdict"] = "excluded"
            $0["canAcquire"] = false
            $0["canRedistribute"] = false
            $0["canUse"] = false
            $0["commercialOk"] = true
        }
        var plain: ModelCatalog?
        var flagged: ModelCatalog?
        do {
            plain = try ModelCatalog.load(data: excluded)
            flagged = try ModelCatalog.load(data: withFlag)
        } catch {
            check(false, "an excluded record loads as a refusal, not an error", "\(error)")
        }
        check(plain?.entry(id: probeID)?.permittedUse?.isAdmitted == false,
              "an excluded artefact admits nothing")
        check(plain?.entry(id: probeID) == flagged?.entry(id: probeID),
              "a retired commercialOk flag cannot change an excluded record")

        // The claimed flag must agree with the record, in both directions. Every
        // shipped record derived `true` when this case was written, so the
        // disagreement has to be built by withdrawing a permission rather than by
        // editing the flag (since S-FLUX, `flux2-klein-4b-q4` derives `false` on
        // its own, which is a refusal rather than a mismatch). swin2sr's
        // code artefact is excluded with none of its axes granted, which is a
        // legal record by itself and makes the entry derive `false` while the
        // file still claims `true`. Flipping a claim is the one thing the
        // mandate's "do not invent permissions" forbids outright.
        refuses(catalogue(probeID, "weights", syncAdmitted: false) {
            $0["verdict"] = "unknown"
            $0["canAcquire"] = NSNull()
            $0["canRedistribute"] = NSNull()
            $0["canUse"] = NSNull()
        }, "records admitted:", "a claimed admitted flag that disagrees is refused")
        var flipped = shippedObject
        var flippedEntries = shippedEntries
        for index in flippedEntries.indices
        where flippedEntries[index]["id"] as? String == "swin2sr-x4" {
            var record = flippedEntries[index]["permitted_use"] as! [String: Any]
            var code = record["code"] as! [String: Any]
            code["verdict"] = "excluded"
            // An exclusion may not carry a granted axis, so the axes leave with
            // the verdict. This fixture is about the flag, not about the axes.
            code["canAcquire"] = NSNull()
            code["canRedistribute"] = NSNull()
            code["canUse"] = NSNull()
            record["code"] = code
            // The claim stays `true` while the record behind it no longer admits
            // the model, which is exactly the invention the loader must refuse.
            record["admitted"] = true
            flippedEntries[index]["permitted_use"] = record
        }
        flipped["entries"] = flippedEntries
        refuses(try! JSONSerialization.data(withJSONObject: flipped),
                "records admitted: true",
                "an admitted claim cannot outlive the permission it was derived from")
    }

    // (f) Both directions of the wire comparison. The resource is produced from
    // the worker's table by `Docs/licence-evidence-apply.py` (and CI re-runs it,
    // so the resource cannot drift); encoding the decoded record must reproduce
    // that exact object — same keys, same values, no field dropped and none
    // invented — which is what "mirrored field for field" has to mean.
    for entry in shipped.entries {
        guard let record = entry.permittedUse,
              let index = shippedEntries.firstIndex(where: { $0["id"] as? String == entry.id }),
              let original = shippedEntries[index]["permitted_use"] as? [String: Any] else {
            check(false, "\(entry.id) carries a permitted-use record")
            continue
        }
        let encoded = try! JSONEncoder().encode(record)
        let round = try! JSONSerialization.jsonObject(with: encoded) as! [String: Any]
        check(Set(round.keys) == Set(original.keys),
              "\(entry.id) encodes exactly the recorded wire keys",
              "\(round.keys.sorted()) vs \(original.keys.sorted())")
        check(Set(round.keys) == ["code", "weights", "trainingData", "admitted"],
              "\(entry.id) writes the four permitted-use keys", "\(round.keys.sorted())")
        check((round as NSDictionary).isEqual(to: original),
              "\(entry.id) re-encodes to the same record, field for field")
        check((round["admitted"] as? Bool) == record.isAdmitted,
              "\(entry.id) writes the admission the record itself derives")
        for artefact in ["code", "weights", "trainingData"] {
            let left = round[artefact] as? [String: Any] ?? [:]
            let right = original[artefact] as? [String: Any] ?? [:]
            check(Set(left.keys) == Set(right.keys) && Set(left.keys).count == 11,
                  "\(entry.id)/\(artefact) writes all eleven artefact fields",
                  "\(left.keys.sorted())")
            check((left as NSDictionary).isEqual(to: right),
                  "\(entry.id)/\(artefact) agrees with the resource value by value")
        }
    }

    // The resource is only a mirror because the generator is run in CI; without
    // that step this comparison would be the app checking itself against itself.
    let workflowURL = testsRoot.appendingPathComponent(".github/workflows/ci.yml")
    let workflow = (try? String(contentsOf: workflowURL, encoding: .utf8)) ?? ""
    check(workflow.contains("Docs/licence-evidence-apply.py --check"),
          "CI refuses a catalogue that no longer matches the worker table")

    // Cross-surface agreement with the worker's own table, in both directions:
    // the worker lists exactly the app's models, and each entry names the same
    // SPDX and the same weights evidence, with the same statement source.
    do {
        let workerURL = testsRoot.appendingPathComponent("worker/retouch_ai_worker/catalog.py")
        if let worker = try? String(contentsOf: workerURL, encoding: .utf8) {
            let blocks = worker.components(separatedBy: "\n    ModelEntry(").dropFirst()
            let workerIDs = Set(blocks.compactMap { block -> String? in
                guard let start = block.range(of: "id=\"") else { return nil }
                let rest = block[start.upperBound...]
                guard let end = rest.firstIndex(of: "\"") else { return nil }
                return String(rest[..<end])
            })
            check(workerIDs == shippedIDs,
                  "the worker table lists exactly the app's models, not a superset or subset",
                  "\(workerIDs.symmetricDifference(shippedIDs).sorted())")
            check(workerIDs.count == blocks.count,
                  "every worker ModelEntry names an id", "\(blocks.count) blocks")
            check(!worker.contains("commercial_ok"),
                  "the retired commercial flag is gone from the worker table")
            for row in shipped.entries {
                guard let block = blocks.first(where: { $0.contains("id=\"\(row.id)\"") }),
                      let record = row.permittedUse else {
                    check(false, "\(row.id) has one block on both surfaces")
                    continue
                }
                check(Set(workerIDs).contains(row.id),
                      "\(row.id) exists in the worker table")
                // One requirement, on the field the badge actually prints. An `||`
                // over `codeLicense` and `weightsLicense` passed whenever either
                // matched, so a table that disagreed with both visible strings
                // except one would still have been called agreement.
                check(block.contains("license_id=\"\(row.weightsLicense)\""),
                      "\(row.id) states the same SPDX on both surfaces", row.weightsLicense)
                // Python joins adjacent string literals at compile time, and the
                // long URLs are written that way. Undo the line breaks and the
                // quote pair they leave behind, so the comparison is against the
                // URL Python actually records rather than its source spelling.
                // Comment lines are dropped first: the join has no separator, so a
                // comment left in place would merge its prose into the artefact
                // slices below and let a licence word merely *mentioned* in a
                // comment satisfy a check about the record underneath it.
                let joined = block.split(separator: "\n")
                    .map { $0.trimmingCharacters(in: .whitespaces) }
                    .filter { !$0.isEmpty && !$0.hasPrefix("#") }
                    .joined()
                    .replacingOccurrences(of: "\"\"", with: "")
                check(joined.contains(record.weights.evidenceUrl),
                      "\(row.id) records the same weights evidence URL in the worker",
                      record.weights.evidenceUrl)
                // The two surfaces must agree artefact by artefact. Checking one
                // helper name per entry was not enough once a single row could be
                // an explicit grant while its sibling rows stayed unknown, so each
                // artefact's own block is now compared with its own verdict.
                func artefactBlock(_ artefact: String) -> Substring? {
                    guard let start = joined.range(of: "\(artefact)=") else { return nil }
                    let rest = joined[start.upperBound...]
                    // The next artefact's own keyword closes the slice; `source=`
                    // closes the last one. `joined` carries no newlines, so the
                    // markers have to be keywords rather than indented lines — and
                    // an unbounded slice fails instead of silently running to the
                    // end of the entry, because a slice that includes its siblings
                    // lets one artefact's spelling answer another's check.
                    let marker: String
                    switch artefact {
                    case "code": marker = "weights="
                    case "weights": marker = "training_data="
                    default: marker = "source="
                    }
                    guard let end = rest.range(of: marker) else { return nil }
                    return rest[..<end.lowerBound]
                }
                for (artefact, terms) in [("code", record.code),
                                          ("weights", record.weights),
                                          ("trainingData", record.trainingData)] {
                    let slice = artefactBlock(artefact == "trainingData" ? "training_data" : artefact)
                    guard let slice else {
                        check(false, "\(row.id)/\(artefact) has its own bounded slice in the worker")
                        continue
                    }
                    // One spelling per (verdict, source) pair, written the way the
                    // joined source actually reads: the join leaves no spaces
                    // between the keyword arguments. A pair the table has never
                    // used maps to no spelling at all, so adding one has to be
                    // taught here deliberately rather than passing by accident.
                    // `approved-with-conditions` is the worker's enum constant, not
                    // the hyphenated wire word, which is why the expectation is
                    // spelled that way instead of searching for `terms.verdict`.
                    let spellings: [String]
                    switch (terms.verdict, terms.statedBy) {
                    case ("approved", "rights-holder"):
                        spellings = ["_approved("]
                    case ("approved-with-conditions", "rights-holder"):
                        spellings = ["_terms(verdict=APPROVED_WITH_CONDITIONS,",
                                     "stated_by=STATED_BY_RIGHTS_HOLDER"]
                    case ("unknown", "not-established"):
                        spellings = ["_not_established("]
                    case ("unknown", "inferred"):
                        spellings = ["stated_by=STATED_BY_INFERRED"]
                    default:
                        spellings = []
                    }
                    check(!spellings.isEmpty
                            && slice.hasPrefix(spellings[0])
                            && spellings.dropFirst().allSatisfy { slice.contains($0) },
                          "\(row.id)/\(artefact) states the same verdict and statement "
                          + "source in the worker",
                          "\(terms.verdict)/\(terms.statedBy) as \(slice.prefix(70))")
                }
            }
        } else {
            check(false, "the worker catalog is readable for the cross-surface check")
        }
    }

    // (f2) The flat licence strings the consent sheet and the Model Manager
    // actually print. `Docs/licence-evidence-apply.py` regenerates the
    // `permitted_use` record, and its `--check` gate cannot see these older
    // fields, so without a pin here the sentence a user reads could be edited
    // while every record-level check stayed green. Pinned to the values the
    // dossier records for each entry; the worker-side SPDX agreement is asserted
    // in the cross-surface check above, which covers the same string from the
    // other side.
    let badgePins: [(id: String, code: String, weights: String, evidenceURL: String)] = [
        ("flux2-klein-4b-q4", "Apache-2.0", "Apache-2.0",
         "https://huggingface.co/mflux-community/flux2-klein-4b-mflux-q4"),
        ("sam2.1-hiera-tiny", "Apache-2.0", "Apache-2.0",
         "https://huggingface.co/facebook/sam2.1-hiera-tiny"),
        ("swin2sr-x4", "Apache-2.0", "Apache-2.0",
         "https://huggingface.co/caidas/swin2SR-realworld-sr-x4-64-bsrgan-psnr"),
        ("migan", "MIT", "MIT", "https://huggingface.co/andraniksargsyan/migan"),
    ]
    for pin in badgePins {
        guard let row = shipped.entry(id: pin.id) else {
            check(false, "\(pin.id) is still in the shipped catalog for its badge pin")
            continue
        }
        check(row.codeLicense == pin.code && row.weightsLicense == pin.weights,
              "\(pin.id) prints the licence strings the dossier records",
              "\(row.codeLicense) / \(row.weightsLicense)")
        check(row.licenseEvidenceUrl == pin.evidenceURL,
              "\(pin.id) names the evidence URL it prints", row.licenseEvidenceUrl)
    }

    // (g) The untouched accessors, frozen independently of the old-format
    // comparison above: the four current entries must reach exactly the
    // decisions they reached before this record existed.
    let frozen: [(String, Bool, String?)] = [
        ("flux2-klein-4b-q4", true, nil),
        ("sam2.1-hiera-tiny", false, "Downloading is refused: the sam2 runtime package is not installed in the bundled worker, so these weights would have nothing to run on. The checkpoint's size and SHA-256 are recorded, so an install that is already on disk can be verified and adopted into a version."),
        ("swin2sr-x4", true, nil),
        ("migan", true, nil),
    ]
    for (id, verifiable, problem) in frozen {
        guard let row = shipped.entry(id: id) else {
            check(false, "\(id) is still in the shipped catalog")
            continue
        }
        check(row.isVerifiable == verifiable, "\(id) verifiability is unchanged",
              "\(row.isVerifiable)")
        check(row.verificationProblem == problem, "\(id) refusal reason is unchanged",
              row.verificationProblem ?? "nil")
    }
    // A store built from the shipped catalog must expose the same licence
    // strings and the whole record, because the consent sheet reads them here.
    let frozenRoot = scratchRoot.appendingPathComponent(UUID().uuidString)
    try! FileManager.default.createDirectory(at: frozenRoot, withIntermediateDirectories: true)
    let frozenStore = ModelStore(root: frozenRoot, catalog: shipped, platform: "macos-arm64",
                                 allowLocalHTTP: false)
    let frozenRecords = frozenStore.records()
    check(frozenRecords.map(\.id).sorted() == shipped.entries.map(\.id).sorted(),
          "the shipped catalog still lists all four models")
    check(frozenRecords.allSatisfy {
        $0.entry.permittedUse != nil && !$0.entry.codeLicense.isEmpty
    }, "a store built from the shipped catalog carries licence strings and the record")
}

// MARK: - [20] Redirect policy (R1)

print("\n[20] redirects follow the catalog's host-and-path-class allow-list only")

/// The signed-query token every refusal test looks for. A message that carried it
/// would hand out a credential, which is why the text is built from a re-parsed
/// URL and not from the raw header.
let signedQueryMarker = "sig=xet-signed-token-must-not-appear"

func rule(_ host: String, _ prefix: String) -> ModelRedirectRule {
    try! JSONDecoder().decode(ModelRedirectRule.self,
                              from: Data("{\"host\":\"\(host)\",\"pathPrefix\":\"\(prefix)\"}"
                                  .utf8))
}

do {
    // The load gate: an absent key is an empty list, and an invalid entry makes
    // the whole catalog fail rather than silently dropping the rule.
    let server = makeServer()
    defer { server.stop() }
    let withRules = try! catalogData(containing: ["fixture-good"], base: server.base)
    let loadedRules = (try? ModelCatalog.load(data: withRules, allowLocalHTTP: true))?
        .redirectAllowList ?? []
    check(loadedRules.count == 2, "the shared fixture carries both measured rules",
          "\(loadedRules.count)")
    let without = try! catalogData(containing: ["fixture-good"], base: server.base,
                                   without: "redirectAllowList")
    let defaulted = try! ModelCatalog.load(data: without, allowLocalHTTP: true)
    check(defaulted.redirectAllowList.isEmpty,
          "an absent redirectAllowList decodes to no rules — the safe default")
    let badHost = try! JSONSerialization.jsonObject(with: withRules) as! [String: Any]
    for (label, mutation) in [
        ("a wildcard host", ["host": "*.hf.co", "pathPrefix": "/xet-bridge-us/"]),
        ("a host with a scheme", ["host": "https://us.aws.cdn.hf.co",
                                  "pathPrefix": "/xet-bridge-us/"]),
        ("a host with a port", ["host": "us.aws.cdn.hf.co:443",
                                "pathPrefix": "/xet-bridge-us/"]),
        ("an uppercase host", ["host": "HuggingFace.CO", "pathPrefix": "/api/resolve-cache/"]),
        ("a path-less prefix", ["host": "huggingface.co", "pathPrefix": "api/resolve-cache/"]),
        ("a query in the prefix", ["host": "huggingface.co",
                                   "pathPrefix": "/api/resolve-cache/?token=1"]),
        ("a fragment in the prefix", ["host": "huggingface.co",
                                      "pathPrefix": "/api/resolve-cache/#x"]),
        ("a traversal in the prefix", ["host": "huggingface.co",
                                       "pathPrefix": "/api/../private/"]),
        ("a backslash in the prefix", ["host": "huggingface.co",
                                       "pathPrefix": "/api\\resolve-cache/"]),
        ("a whitespace in the prefix", ["host": "huggingface.co",
                                        "pathPrefix": "/api/resolve cache/"]),
        ("an empty prefix", ["host": "huggingface.co", "pathPrefix": ""]),
        ("an empty host", ["host": "", "pathPrefix": "/api/resolve-cache/"]),
    ] {
        var mutated = badHost
        mutated["redirectAllowList"] = [mutation]
        let data = try! JSONSerialization.data(withJSONObject: mutated)
        var rejected = false
        var sawUnsafe = false
        do { _ = try ModelCatalog.load(data: data, allowLocalHTTP: true) }
        catch {
            rejected = true
            sawUnsafe = "\(error)".contains("unsafe")
        }
        check(rejected && sawUnsafe, "the catalog refuses \(label)",
              rejected ? (sawUnsafe ? "unsafe" : "wrong error class") : "accepted")
    }
    // The shipped catalog must state exactly the two measured destinations.
    let shipped = shippedCatalog()
    check(shipped.redirectAllowList.map(\.host) == ["huggingface.co", "us.aws.cdn.hf.co"]
            && shipped.redirectAllowList.map(\.pathPrefix)
                == ["/api/resolve-cache/", "/xet-bridge-us/"],
          "the shipped catalog lists the two measured host/path-class pairs",
          shipped.redirectAllowList.map { "\($0.host)\($0.pathPrefix)" }.joined(separator: " "))
    check(!shipped.redirectAllowList.contains { $0.host == "cdn-lfs.hf.co" },
          "no unmeasured host was added on assumption")
}

do {
    // Rule 4+5, and rule 7: the matcher itself.
    let rules = [rule("huggingface.co", "/api/resolve-cache/"),
                 rule("us.aws.cdn.hf.co", "/xet-bridge-us/")]
    let catalog = ModelCatalog(schema: ModelCatalog.schemaName, catalogVersion: "t",
                               entries: [], redirectAllowList: rules)
    func matches(_ url: String) -> Bool {
        guard let parsed = URL(string: url) else { return false }
        return catalog.redirectRule(matching: parsed) != nil
    }
    check(matches("https://US.AWS.CDN.HF.CO/xet-bridge-us/repo/a"),
          "the host comparison is case-insensitive")
    check(!matches("https://evil-us.aws.cdn.hf.co/xet-bridge-us/a"),
          "a suffix of an allowed host is not the allowed host")
    check(!matches("https://hf.co/xet-bridge-us/a"),
          "a prefix of an allowed host is not the allowed host")
    // "No suffix matching" must mean a real subdomain is refused, not a host that
    // merely starts with different letters. `evil-us.aws.cdn.hf.co` ends in the
    // allowed host's characters but is not a subdomain of it, so it proves only
    // that the comparison is a full string; this proves the stronger property.
    check(!matches("https://xet-bridge-us.aws.cdn.hf.co.attacker.example/a"),
          "a label-suffixed lookalike host is refused")
    check(!matches("https://cdn.hf.co/xet-bridge-us/a"),
          "a shorter host that shares the tail is refused")
    check(!matches("https://us.aws.cdn.hf.co/other/a"),
          "an allowed host with an unlisted path class is refused")
    check(!matches("https://us.aws.cdn.hf.co/xet-bridge-us"),
          "the prefix must actually cover the path")
    check(!matches("https://us.aws.cdn.hf.co/xet-bridge-us%2fapi/resolve-cache/x"),
          "an encoded slash cannot smuggle another class into an admitted one")
    for unsafePath in [
        "/xet-bridge-us/../private/x",
        "/xet-bridge-us/%2e%2e/x",
        "/xet-bridge-us/.%2e/x",
        "/xet-bridge-us/%2e./x",
        "/xet-bridge-us/%252e%252e/x",
        "/xet-bridge-us/a%2f..%2fprivate/x",
        "/xet-bridge-us/a%5c..%5cprivate/x",
        "/xet-bridge-us/%2fprivate/x"
    ] {
        check(!matches("https://us.aws.cdn.hf.co\(unsafePath)"),
              "a redirect path with traversal or an encoded separator is refused: \(unsafePath)")
    }
    check(matches("https://us.aws.cdn.hf.co/xet-bridge-us/repo/a"),
          "an ordinary path inside the admitted class still matches")
    check(matches("https://us.aws.cdn.hf.co/xet-bridge-us/repo/100%25/file"),
          "a stable encoded percent sign remains an ordinary path")
    let encodedHop = ModelRedirectHop(
        statusCode: 302,
        url: URL(string: "https://us.aws.cdn.hf.co/xet-bridge-us%2fapi/resolve-cache/x?token=secret")!)
    check(encodedHop.path == "/xet-bridge-us%2fapi/resolve-cache/x"
            && encodedHop.display == "us.aws.cdn.hf.co/xet-bridge-us%2fapi/resolve-cache/x",
          "the redacted hop display preserves wire encoding and drops the query",
          encodedHop.display)
    check(catalog.redirectRule(matching: URL(string: "https://a.example/x")!) == nil,
          "an unknown host matches no rule")
    check(ModelCatalog(schema: ModelCatalog.schemaName, catalogVersion: "t", entries: [],
                       redirectAllowList: [])
            .redirectRule(matching: URL(string: "https://us.aws.cdn.hf.co/xet-bridge-us/a")!) == nil,
          "an empty allow-list admits nothing")
    // Rule 3: the destination keeps the shape rules the request URL had.
    check(ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "https://us.aws.cdn.hf.co/xet-bridge-us/a")!, allowLocalHTTP: false),
          "an HTTPS default-port target has an allowed shape")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "http://us.aws.cdn.hf.co/xet-bridge-us/a")!, allowLocalHTTP: false),
          "plain HTTP is refused outside the test opt-in")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "https://us.aws.cdn.hf.co:8443/xet-bridge-us/a")!, allowLocalHTTP: false),
          "a non-default port is refused")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "https://paid:secret@us.aws.cdn.hf.co/xet-bridge-us/a")!,
        allowLocalHTTP: false), "userinfo is refused")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "https://@us.aws.cdn.hf.co/xet-bridge-us/a")!,
        allowLocalHTTP: false), "an empty userinfo authority is refused")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "https://us.aws.cdn.hf.co/xet-bridge-us/a#")!,
        allowLocalHTTP: false), "even an empty fragment is refused")
    check(ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "https://us.aws.cdn.hf.co/xet-bridge-us/repo/@scope/file?token=a@b")!,
        allowLocalHTTP: false), "an at sign in the path or query is not userinfo")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "file:///etc/passwd")!, allowLocalHTTP: false),
          "a file: Location is refused")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "ftp://us.aws.cdn.hf.co/xet-bridge-us/a")!, allowLocalHTTP: false),
          "an ftp: Location is refused")
    check(ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "http://127.0.0.1:8080/allowed-dest/payload.bin")!, allowLocalHTTP: true),
          "the loopback-HTTP test allowance is unchanged, nothing more")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "https://127.0.0.1:8443/allowed-dest/payload.bin")!, allowLocalHTTP: true),
          "the loopback test opt-in does not widen HTTPS ports")
    check(!ModelCatalogEntry.isAllowedRedirectTarget(
        URL(string: "http://example.com:8080/x")!, allowLocalHTTP: true),
          "the test opt-in never widens beyond loopback")
    // Rule 7 stays: the recorded source gate is untouched by this change.
    check(ModelCatalogEntry.isRecordedFileSource("https://huggingface.co/a/b",
                                                 entrySource: "https://huggingface.co/a",
                                                 allowLocalHTTP: false),
          "the recorded-source gate still accepts the recorded host")
    check(!ModelCatalogEntry.isRecordedFileSource("https://us.aws.cdn.hf.co/xet-bridge-us/a",
                                                  entrySource: "https://huggingface.co/a",
                                                  allowLocalHTTP: false),
          "an allow-listed redirect host never becomes a recorded source")
    check(!ModelCatalogEntry.isRecordedFileSource("https://@huggingface.co/a/b",
                                                  entrySource: "https://huggingface.co/a",
                                                  allowLocalHTTP: false),
          "a malformed empty userinfo cannot become a recorded source")
}

do {
    // Allowed 302 to another host, and the hop budget, and the redaction.
    let server = makeServer()
    defer { server.stop() }
    server.serve("/allowed-dest/payload.bin", "fixture-one\n")
    server.serve("/unlisted/payload.bin", "fixture-one\n")
    server.serve("/chain2/payload.bin", "", status: 302,
                 location: "\(server.base)/unlisted/payload.bin")
    server.serve("/chain1/payload.bin", "", status: 302,
                 location: "\(server.base)/chain2/payload.bin")
    server.serve("/cycle-a/payload.bin", "", status: 302,
                 location: "\(server.base)/cycle-b/payload.bin")
    server.serve("/cycle-b/payload.bin", "", status: 302,
                 location: "\(server.base)/cycle-a/payload.bin")
    let paths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")])

    // The origin is recorded even when the first answer is a plain 200, so the
    // audit trail always names where the bytes came from.
    var directHops: [ModelRedirectHop] = []
    let ok = runRedirectDownload(paths, "\(server.base)/good/payload.bin",
                                 expectedBytes: 12) { directHops.append($0) }
    switch ok {
    case .success: check(true, "a direct 200 still records its origin hop")
    case .failure(let error): check(false, "a direct 200 still records its origin hop",
                                    "\(error)")
    }
    check(directHops.count == 1 && directHops[0].statusCode == 0
            && directHops[0].path == "/good/payload.bin",
          "the origin hop carries no redirect status",
          directHops.map(\.display).joined(separator: " "))

    var hops: [ModelRedirectHop] = []
    server.redirect("/redirect-signed/payload.bin",
                    to: "/allowed-dest/payload.bin?\(signedQueryMarker)", status: 302)
    hops = []
    let allowed = runRedirectDownload(paths, "\(server.base)/redirect-signed/payload.bin",
                                      expectedBytes: 12) { hops.append($0) }
    switch allowed {
    case .success: check(true, "an allowed 302 to another host installs")
    case .failure(let error): check(false, "an allowed 302 to another host installs",
                                    "\(error)")
    }
    check(hops.map(\.path) == ["/redirect-signed/payload.bin", "/allowed-dest/payload.bin"],
          "the hop list records origin then destination",
          hops.map(\.display).joined(separator: " -> "))
    check(!hops.contains(where: { $0.display.contains(signedQueryMarker) }),
          "no hop carries the signed query", hops.map(\.display).joined(separator: " "))
    check(server.paths().last == "/allowed-dest/payload.bin",
          "the client followed the redirect to the second route")

    // The full install path, through the same rule, ending in `installed`.
    let installPaths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")])
    server.redirect("/good/payload.bin", to: "/allowed-dest/payload.bin?\(signedQueryMarker)",
                    status: 302)
    let installed = runBlocking {
        _ = try await installPaths.store.install(installPaths.catalog.entry(id: "fixture-good")!)
    }
    switch installed {
    case .success: check(true, "install reaches installed through a redirect")
    case .failure(let error): check(false, "install reaches installed through a redirect",
                                    "\(error)")
    }
    check(installPaths.catalog.redirectAllowList.map(\.host) == ["127.0.0.1"],
          "the install fixture's only rule is the loopback destination")

    // Rule 6: each hop is re-checked, so a chain cannot launder a destination. The
    // first hop is admitted (`/chain2/`), the second is not (`/unlisted/`).
    let chainPaths = redirectStore(server, rules: [rule("127.0.0.1", "/chain2/"),
                                                   rule("127.0.0.1", "/allowed-dest/")])
    let laundered = runRedirectDownload(chainPaths, "\(server.base)/chain1/payload.bin",
                                        expectedBytes: 12)
    check(failureDetail(laundered).contains("refused a redirect"),
          "a second hop to an unlisted path is refused", failureDetail(laundered))
    check(server.paths().last == "/chain2/payload.bin"
            && !server.paths().contains("/unlisted/payload.bin"),
          "the admitted first hop was requested but the refused destination was not",
          server.paths().joined(separator: " "))

    // Hop budget: three redirects are allowed, a fourth is refused.
    let budget = redirectStore(server, rules: [rule("127.0.0.1", "/hop"),
                                               rule("127.0.0.1", "/allowed-dest/")])
    server.serve("/hop1/payload.bin", "", status: 302, location: "\(server.base)/hop2/payload.bin")
    server.serve("/hop2/payload.bin", "", status: 302, location: "\(server.base)/hop3/payload.bin")
    server.serve("/hop3/payload.bin", "", status: 302, location: "\(server.base)/hop4/payload.bin")
    server.serve("/hop4/payload.bin", "", status: 302,
                 location: "\(server.base)/allowed-dest/payload.bin")
    let overBudget = runRedirectDownload(budget, "\(server.base)/hop1/payload.bin",
                                         expectedBytes: 12)
    let overText = failureDetail(overBudget)
    check(overText.contains("refused a redirect") && overText.contains("budget"),
          "a chain longer than three redirects is refused", overText)
    check(!overText.contains(signedQueryMarker), "and the refusal leaks nothing")
    server.serve("/hop4/payload.bin", "fixture-one\n")
    let atBudget = runRedirectDownload(budget, "\(server.base)/hop1/payload.bin",
                                       expectedBytes: 12)
    switch atBudget {
    case .success: check(true, "exactly three redirects are followed")
    case .failure(let error): check(false, "exactly three redirects are followed", "\(error)")
    }
}

do {
    // Rule 2: Hugging Face's same-host relative 307 changes path class. This is
    // the case a host-only allow-list would still fail.
    let server = makeServer()
    defer { server.stop() }
    server.serve("/allowed-relative/payload.bin", "fixture-one\n")
    server.redirect("/config.json",
                    to: "/allowed-relative/payload.bin?\(signedQueryMarker)&etag=W/\"abc\"",
                    status: 307)
    let paths = redirectStore(server, rules: [rule("localhost", "/allowed-relative/"),
                                              rule("127.0.0.1", "/allowed-relative/")])
    var hops: [ModelRedirectHop] = []
    let followed = runRedirectDownload(paths, "\(server.base)/config.json", expectedBytes: 12) {
        hops.append($0)
    }
    switch followed {
    case .success: check(true, "a relative 307 that changes path class is followed")
    case .failure(let error): check(false, "a relative 307 that changes path class is followed",
                                    "\(error)")
    }
    check(hops.last?.path == "/allowed-relative/payload.bin"
            && hops.last?.host == "127.0.0.1",
          "the relative Location resolved against the request URL",
          hops.last?.display ?? "none")
    check(!hops.contains(where: { $0.display.contains("etag") ||
                                   $0.display.contains(signedQueryMarker) }),
          "and neither the etag nor the signed query survives into the trail")

    server.redirect("/at-query.json",
                    to: "/allowed-relative/payload.bin?token=a@b", status: 302)
    var atHops: [ModelRedirectHop] = []
    let atResult = runRedirectDownload(
        paths, "\(server.base)/at-query.json", expectedBytes: 12) { atHops.append($0) }
    switch atResult {
    case .success:
        check(atHops.last?.path == "/allowed-relative/payload.bin",
              "an admitted destination may carry an at sign in its query",
              atHops.last?.display ?? "none")
    case .failure(let error):
        check(false, "an admitted destination may carry an at sign in its query", "\(error)")
    }

    // Dot segments are refused before URL resolution can erase them. A relative
    // Location is still supported (the simple `/allowed-relative/...` case above),
    // but `..` cannot be used to walk out of the wire path the catalog admitted.
    server.serve("/redirected/allowed-relative/payload.bin", "fixture-one\n")
    server.redirect("/nested/start.json",
                    to: "../redirected/allowed-relative/payload.bin", status: 307)
    let parentPaths = redirectStore(
        server, rules: [rule("127.0.0.1", "/redirected/allowed-relative/")])
    var parentHops: [ModelRedirectHop] = []
    let parentBefore = server.count()
    let parentDetail = failureDetail(runRedirectDownload(
        parentPaths, "\(server.base)/nested/start.json", expectedBytes: 12) {
        parentHops.append($0)
    })
    check(parentDetail.contains("refused a redirect"),
          "a parent-relative dot segment is refused before normalization", parentDetail)
    check(server.count() == parentBefore + 1 && server.paths().last == "/nested/start.json",
          "the normalized parent destination is never requested",
          server.paths().joined(separator: " "))
    check(parentHops.count == 1, "a refused relative hop never reaches the audit trail",
          parentHops.map(\.display).joined(separator: " "))

    // A Location pointing at a different host must not be resolved as relative.
    server.redirect("/absolute-offsite", to: "http://elsewhere.example/x", status: 302)
    let offsite = runRedirectDownload(paths, "\(server.base)/absolute-offsite",
                                      expectedBytes: 12)
    let offsiteText = failureDetail(offsite)
    check(offsiteText.contains("refused a redirect") && offsiteText.contains("elsewhere.example"),
          "an absolute Location to an unlisted host is refused by host", offsiteText)
    check(!offsiteText.contains("127.0.0.1/x"),
          "the Location was not treated as a path on the origin", offsiteText)
}

do {
    // Refusals: unlisted host, listed host with an unlisted path, a non-HTTPS
    // scheme, and the absent-key default that reproduces today's behaviour.
    let server = makeServer()
    defer { server.stop() }
    server.serve("/unlisted/payload.bin", "fixture-one\n")
    server.serve("/allowed-dest/payload.bin", "fixture-one\n")

    let unlistedHost = redirectStore(server, rules: [])
    server.redirect("/r/unlisted-host", to: "\(server.base)/unlisted/payload.bin", status: 302)
    let hostText = failureDetail(runRedirectDownload(unlistedHost, "\(server.base)/r/unlisted-host",
                                                     expectedBytes: 12))
    check(hostText.contains("refused a redirect") && hostText.contains("/unlisted/"),
          "a redirect to a host not listed is refused", hostText)

    server.redirect("/r/wrong-path", to: "\(server.base)/unlisted/payload.bin", status: 302)
    let pathOnly = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")])
    let pathText = failureDetail(runRedirectDownload(pathOnly, "\(server.base)/r/wrong-path",
                                                     expectedBytes: 12))
    check(pathText.contains("host and path") && pathText.contains("/unlisted/payload.bin"),
          "a listed host with an unlisted path class is refused", pathText)
    check(!pathText.contains("\(server.base)/r/wrong-path"),
          "the refusal names the destination, not the origin")

    // A prefix match is not enough when a client or server may normalize the
    // path. Literal, encoded, mixed and double-encoded traversal — plus encoded
    // separators — must be refused before the destination is ever requested.
    let unsafeDestinations = [
        "/allowed-dest/a/../payload.bin",
        "/allowed-dest/../unlisted/payload.bin",
        "/allowed-dest/%2e%2e/unlisted/payload.bin",
        "/allowed-dest/.%2e/unlisted/payload.bin",
        "/allowed-dest/%2e./unlisted/payload.bin",
        "/allowed-dest/%252e%252e/unlisted/payload.bin",
        "/allowed-dest/a%2f..%2funlisted/payload.bin",
        "/allowed-dest/a%5c..%5cunlisted/payload.bin"
    ]
    for (index, destination) in unsafeDestinations.enumerated() {
        let origin = "/r/unsafe-path-\(index)"
        server.redirect(origin, to: "\(server.base)\(destination)?\(signedQueryMarker)",
                        status: 302)
        let before = server.count()
        let detail = failureDetail(runRedirectDownload(
            pathOnly, "\(server.base)\(origin)", expectedBytes: 12))
        check(detail.contains("refused a redirect"),
              "an unsafe redirect path is refused: \(destination)", detail)
        check(server.count() == before + 1 && server.paths().last == origin,
              "the unsafe destination is never requested: \(destination)",
              server.paths().joined(separator: " "))
        check(!detail.contains(signedQueryMarker),
              "the unsafe-path refusal carries no signed query: \(destination)", detail)
    }

    // A non-HTTPS scheme, and a userinfo-bearing Location, are refused by shape.
    server.redirect("/r/insecure", to: "ftp://127.0.0.1/allowed-dest/payload.bin?\(signedQueryMarker)",
                    status: 302)
    let insecure = failureDetail(runRedirectDownload(
        redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")]),
        "\(server.base)/r/insecure", expectedBytes: 12))
    check(insecure.contains("refused a redirect") && insecure.contains("/allowed-dest/payload.bin"),
          "a non-HTTPS Location is refused", insecure)
    server.redirect("/r/userinfo",
                    to: "http://user:pass@127.0.0.1/allowed-dest/payload.bin", status: 302)
    let userinfo = failureDetail(runRedirectDownload(
        redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")]),
        "\(server.base)/r/userinfo", expectedBytes: 12))
    check(userinfo.contains("refused a redirect"), "a Location with credentials is refused",
          userinfo)
    check(!userinfo.contains("user:pass"), "and its credentials are not quoted", userinfo)

    // Even an unreadable/empty-host authority must not be echoed back as a
    // best-effort redaction: the raw Location can still carry credentials. Assert
    // the typed policy refusal, no output, and no destination request too; merely
    // checking that two strings are absent would also pass on success.
    server.redirect("/r/empty-host-userinfo", to: "http://redirect-user:redirect-secret@",
                    status: 302)
    let emptyHostPaths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")])
    let emptyHostDestination = emptyHostPaths.root.appendingPathComponent("empty-host.bin")
    var emptyHostHops: [ModelRedirectHop] = []
    let emptyHostBefore = server.count()
    let emptyHostResult = runRedirectDownload(
        emptyHostPaths, "\(server.base)/r/empty-host-userinfo", expectedBytes: 12,
        destination: emptyHostDestination) { emptyHostHops.append($0) }
    expectCode(emptyHostResult, "E_INVALID_INPUT",
               "an unreadable Location is a typed policy refusal")
    let emptyHost = failureDetail(emptyHostResult)
    check(emptyHost.contains("refused a redirect")
            && !emptyHost.contains("redirect-user") && !emptyHost.contains("redirect-secret"),
          "an unreadable Location refusal never echoes credentials", emptyHost)
    check(!FileManager.default.fileExists(atPath: emptyHostDestination.path),
          "the unreadable Location wrote no destination file", emptyHostDestination.path)
    check(server.count() == emptyHostBefore + 1
            && server.paths().last == "/r/empty-host-userinfo",
          "the unreadable Location caused no destination request",
          server.paths().joined(separator: " "))
    check(emptyHostHops.count == 1 && emptyHostHops[0].statusCode == 0
            && emptyHostHops[0].path == "/r/empty-host-userinfo",
          "the unreadable Location audit contains only the origin",
          emptyHostHops.map(\.display).joined(separator: " "))

    // A readable URI with empty userinfo is still credentials on the wire. Raw
    // authority validation must reject it before Foundation can canonicalize it.
    server.redirect("/r/empty-valid-userinfo",
                    to: "http://@127.0.0.1/allowed-dest/payload.bin", status: 302)
    let emptyValidPaths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")])
    let emptyValidDestination = emptyValidPaths.root.appendingPathComponent("empty-valid.bin")
    var emptyValidHops: [ModelRedirectHop] = []
    let emptyValidBefore = server.count()
    let emptyValidResult = runRedirectDownload(
        emptyValidPaths, "\(server.base)/r/empty-valid-userinfo", expectedBytes: 12,
        destination: emptyValidDestination) { emptyValidHops.append($0) }
    expectCode(emptyValidResult, "E_INVALID_INPUT",
               "a valid-host empty userinfo is a typed policy refusal")
    let emptyValid = failureDetail(emptyValidResult)
    check(emptyValid.contains("refused a redirect"),
          "a valid-host empty userinfo is refused before canonicalization", emptyValid)
    check(!FileManager.default.fileExists(atPath: emptyValidDestination.path),
          "the empty-userinfo refusal wrote nothing", emptyValidDestination.path)
    check(server.count() == emptyValidBefore + 1
            && server.paths().last == "/r/empty-valid-userinfo"
            && !server.paths().contains("/allowed-dest/payload.bin"),
          "the empty-userinfo destination was never requested",
          server.paths().joined(separator: " "))
    check(emptyValidHops.count == 1 && emptyValidHops[0].statusCode == 0,
          "the empty-userinfo audit contains only the origin",
          emptyValidHops.map(\.display).joined(separator: " "))

    // The absent-key default: identical to the historical unconditional refusal.
    let defaults = makeStore(server)
    server.redirect("/good/payload.bin", to: "\(server.base)/allowed-dest/payload.bin",
                    status: 302)
    check(defaults.catalog.redirectAllowList.isEmpty,
          "the default fixture catalog has no rules once the key is dropped",
          "\(defaults.catalog.redirectAllowList.count)")
    let legacy = runBlocking {
        _ = try await defaults.store.install(defaults.catalog.entry(id: "fixture-good")!)
    }
    let legacyText = failureDetail(legacy)
    switch legacy {
    case .success: check(false, "with the key absent a redirect is still refused")
    case .failure: check(legacyText.contains("refused a redirect"),
                         "with the key absent a redirect is still refused", legacyText)
    }
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(defaults, "fixture-good", "1.0.0").path),
          "the refused redirect installed nothing")
    check(stagingChildren(defaults).isEmpty, "the refused redirect left no staging tree")

    // Every refusal message: host and path present, query never.
    server.redirect("/leaky", to: "/allowed-dest/payload.bin?\(signedQueryMarker)", status: 302)
    let leaky = failureDetail(runRedirectDownload(
        redirectStore(server, rules: []), "\(server.base)/leaky", expectedBytes: 12))
    check(leaky.contains("127.0.0.1") && leaky.contains("/allowed-dest/payload.bin"),
          "the refusal names the destination host and path", leaky)
    check(!leaky.contains(signedQueryMarker) && !leaky.contains("?"),
          "and never the query string", leaky)
}

do {
    // The redirect-status vocabulary is exact. Exercise 301/303/308 over the real
    // URLSession transport too, because a unit-level enum list alone would not
    // prove Foundation delegates these responses to the policy.
    let server = makeServer()
    defer { server.stop() }
    let paths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")])
    for status in [301, 303, 308] {
        let origin = "/status-\(status)/payload.bin"
        let target = "/allowed-dest/status-\(status)/payload.bin"
        server.serve(target, "fixture-one\n")
        server.redirect(origin, to: "\(target)?\(signedQueryMarker)", status: status)
        var hops: [ModelRedirectHop] = []
        let result = runRedirectDownload(paths, "\(server.base)\(origin)", expectedBytes: 12) {
            hops.append($0)
        }
        switch result {
        case .success:
            check(hops.count == 2 && hops.last?.statusCode == status
                    && hops.last?.path == target,
                  "HTTP \(status) is admitted over the real transport",
                  hops.map(\.display).joined(separator: " -> "))
        case .failure(let error):
            check(false, "HTTP \(status) is admitted over the real transport", "\(error)")
        }
    }

    // 300 and 304 are not redirect statuses in this policy. Their bodies must not
    // be mistaken for model bytes, even when the declared length would match.
    for status in [300, 304] {
        let origin = "/not-redirect-\(status)/payload.bin"
        server.serve(origin, "fixture-one\n", status: status)
        let destination = paths.root.appendingPathComponent("status-\(status).bin")
        var hops: [ModelRedirectHop] = []
        let before = server.count()
        let result = runRedirectDownload(paths, "\(server.base)\(origin)", expectedBytes: 12,
                                         destination: destination) { hops.append($0) }
        expectCode(result, "E_INVALID_INPUT",
                   "HTTP \(status) is refused as a non-200 answer")
        check(failureDetail(result).contains("HTTP \(status)"),
              "the HTTP \(status) refusal names the status", failureDetail(result))
        check(!FileManager.default.fileExists(atPath: destination.path),
              "HTTP \(status) wrote no destination file", destination.path)
        check(server.count() == before + 1 && hops.count == 1 && hops[0].statusCode == 0,
              "HTTP \(status) caused no redirect follow or admitted hop",
              server.paths().joined(separator: " "))
    }

    // Missing and explicitly empty Location values fail closed. Foundation does
    // not invoke the redirect delegate for either one; it returns the 302 as the
    // final non-200 response. The empty case proves the header's presence alone is
    // not treated as a usable destination.
    for (label, location) in [("missing", Optional<String>.none), ("empty", Optional(""))] {
        let origin = "/\(label)-location/payload.bin"
        if let location {
            server.serve(origin, "", status: 302, location: location)
        } else {
            server.serve(origin, "", status: 302)
        }
        let destination = paths.root.appendingPathComponent("\(label)-location.bin")
        var hops: [ModelRedirectHop] = []
        let before = server.count()
        let result = runRedirectDownload(paths, "\(server.base)\(origin)", expectedBytes: 12,
                                         destination: destination) { hops.append($0) }
        expectCode(result, "E_INVALID_INPUT",
                   "a \(label) Location is a typed refusal")
        check(failureDetail(result).contains("HTTP 302"),
              "a \(label) Location is refused as a final non-200 response",
              failureDetail(result))
        check(!FileManager.default.fileExists(atPath: destination.path),
              "the \(label)-Location response wrote no destination", destination.path)
        check(server.count() == before + 1 && hops.count == 1 && hops[0].statusCode == 0,
              "the \(label)-Location refusal audited only the origin",
              server.paths().joined(separator: " "))
    }

    // A trailing empty fragment remains a fragment in Foundation. It is not an
    // ordinary destination and must be rejected before any request is sent.
    server.redirect("/empty-fragment/payload.bin",
                    to: "/allowed-dest/payload.bin#", status: 302)
    let fragmentDestination = paths.root.appendingPathComponent("empty-fragment.bin")
    var fragmentHops: [ModelRedirectHop] = []
    let fragmentBefore = server.count()
    let fragmentResult = runRedirectDownload(
        paths, "\(server.base)/empty-fragment/payload.bin", expectedBytes: 12,
        destination: fragmentDestination) { fragmentHops.append($0) }
    expectCode(fragmentResult, "E_INVALID_INPUT",
               "an empty redirect fragment is a typed policy refusal")
    check(failureDetail(fragmentResult).contains("refused a redirect"),
          "a trailing empty fragment is refused", failureDetail(fragmentResult))
    check(!FileManager.default.fileExists(atPath: fragmentDestination.path),
          "the empty-fragment refusal wrote nothing", fragmentDestination.path)
    check(server.count() == fragmentBefore + 1 && fragmentHops.count == 1
            && fragmentHops[0].statusCode == 0,
          "the empty-fragment destination was never requested or audited",
          server.paths().joined(separator: " "))

    // A stable percent escape is not traversal. Prove it end to end, including
    // the exact wire path sent to the server and recorded in the redacted hop.
    let percentTarget = "/allowed-dest/100%25/payload.bin"
    server.serve(percentTarget, "fixture-one\n")
    server.redirect("/stable-percent/payload.bin",
                    to: "\(percentTarget)?\(signedQueryMarker)", status: 302)
    var percentHops: [ModelRedirectHop] = []
    let percentResult = runRedirectDownload(paths, "\(server.base)/stable-percent/payload.bin",
                                            expectedBytes: 12) { percentHops.append($0) }
    switch percentResult {
    case .success:
        check(server.paths().last == percentTarget && percentHops.last?.path == percentTarget,
              "a stable %25 reaches the wire and the redacted audit unchanged",
              "\(server.paths().last ?? "none") / \(percentHops.last?.display ?? "none")")
    case .failure(let error):
        check(false, "a stable %25 reaches the wire and the redacted audit unchanged", "\(error)")
    }

    // Foundation rejects actual duplicate Location headers while parsing the
    // response (NSURLErrorDomain -1017), before the redirect delegate runs. This
    // is a measured transport limitation, not a fabricated delegate-policy case;
    // the required security outcome is still typed refusal and zero destination IO.
    server.serve("/duplicate-location/payload.bin", "", status: 302,
                 location: "/allowed-dest/one.bin?\(signedQueryMarker)",
                 additionalLocations: ["/allowed-dest/two.bin?\(signedQueryMarker)"])
    let duplicateDestination = paths.root.appendingPathComponent("duplicate-location.bin")
    var duplicateHops: [ModelRedirectHop] = []
    let duplicateBefore = server.count()
    let duplicateResult = runRedirectDownload(
        paths, "\(server.base)/duplicate-location/payload.bin", expectedBytes: 12,
        destination: duplicateDestination) { duplicateHops.append($0) }
    expectCode(duplicateResult, "E_INVALID_INPUT",
               "Foundation's duplicate-Location parse failure is typed")
    check(!failureDetail(duplicateResult).contains(signedQueryMarker),
          "the duplicate-Location transport failure echoes no signed query",
          failureDetail(duplicateResult))
    check(!FileManager.default.fileExists(atPath: duplicateDestination.path),
          "the duplicate-Location response wrote nothing", duplicateDestination.path)
    // URLSession may retry the same unparsable response; pin the security
    // property, not a transport-specific retry count.
    check(server.count() > duplicateBefore && duplicateHops.count == 1
            && duplicateHops[0].statusCode == 0
            && server.paths().dropFirst(duplicateBefore)
                .allSatisfy { $0 == "/duplicate-location/payload.bin" }
            && !server.paths().contains("/allowed-dest/one.bin")
            && !server.paths().contains("/allowed-dest/two.bin"),
          "the duplicate-Location response made no destination request",
          server.paths().joined(separator: " "))
}

do {
    // Transport exceptions are outside the redirect policy but can still carry a
    // complete signed URL. The download error is user-visible, so it must not copy
    // arbitrary exception text into the typed refusal.
    let server = makeServer()
    defer { server.stop() }
    let configuration = URLSessionConfiguration.ephemeral
    configuration.protocolClasses = [LeakyTransportProtocol.self]
    let paths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")],
                              sessionConfiguration: configuration)
    let signedURL = "\(server.base)/good/payload.bin?\(signedQueryMarker)"
    LeakyTransportProtocol.setFailureMessage("transport exploded at \(signedURL)")
    let destination = paths.root.appendingPathComponent("transport-error.bin")
    let result = runRedirectDownload(paths, signedURL, expectedBytes: 12,
                                     destination: destination)
    expectCode(result, "E_INVALID_INPUT",
               "a transport exception becomes a typed download failure")
    let detail = failureDetail(result)
    check(!detail.contains(signedQueryMarker) && !detail.contains(signedURL) && !detail.contains("?"),
          "a transport failure never echoes the complete signed source URL", detail)
    check(!FileManager.default.fileExists(atPath: destination.path),
          "the transport failure wrote no destination file", destination.path)
    LeakyTransportProtocol.setFailureMessage("")
}

do {
    // Rule 8: integrity is unchanged and still final. A redirect that delivers
    // other bytes, or fewer bytes, fails exactly as a direct one does. Each case
    // gets its own recorded route — the entries share `{base}/good/payload.bin` in
    // the fixture, and rewriting that one route would silently change what an
    // earlier install in this server downloads.
    let server = makeServer()
    defer { server.stop() }
    server.serve("/allowed-dest/sha.bin", "different!\n")   // 11 bytes, wrong hash
    server.serve("/allowed-dest/size.bin", "short\n")       // wrong size
    server.serve("/allowed-dest/missing.bin", "nope", status: 404)
    server.redirect("/sha/payload.bin", to: "/allowed-dest/sha.bin", status: 302)
    let shaPaths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")],
                                 entryId: "fixture-sha", path: "/sha/payload.bin")
    expectCode(runBlocking {
        _ = try await shaPaths.store.install(shaPaths.catalog.entry(id: "fixture-sha")!)
    }, "E_MODEL_UNVERIFIED", "a redirect to mismatched bytes fails the pinned SHA-256")
    server.redirect("/size/payload.bin", to: "/allowed-dest/size.bin", status: 302)
    let sizePaths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")],
                                  entryId: "fixture-size", path: "/size/payload.bin")
    expectCode(runBlocking {
        _ = try await sizePaths.store.install(sizePaths.catalog.entry(id: "fixture-size")!)
    }, "E_MODEL_UNVERIFIED", "a redirect to a different length fails the declared size")
    check(stagingChildren(sizePaths).isEmpty, "an integrity failure leaves no staging tree")
    server.serve("/allowed-dest/empty.bin", "", status: 200)
    server.redirect("/empty/payload.bin", to: "/allowed-dest/empty.bin", status: 302)
    let emptyPaths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")],
                                   entryId: "fixture-size", path: "/empty/payload.bin")
    expectCode(runBlocking {
        _ = try await emptyPaths.store.install(emptyPaths.catalog.entry(id: "fixture-size")!)
    }, "E_MODEL_UNVERIFIED", "an empty final 200 fails the declared size")
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(emptyPaths, "fixture-size", "1.0.0").path),
        "an empty final 200 installed no version")
    check(stagingChildren(emptyPaths).isEmpty, "an empty final 200 left no staging tree")
    // A redirect that lands on a non-200 answer is still a failure, not a body.
    server.redirect("/missing/payload.bin", to: "/allowed-dest/missing.bin", status: 302)
    let statusPaths = redirectStore(server, rules: [rule("127.0.0.1", "/allowed-dest/")],
                                    path: "/missing/payload.bin")
    check(statusPaths.catalog.entry(id: "fixture-good")!.files.first!.sourceUrl
            == "\(server.base)/missing/payload.bin",
          "the install fixture records the redirecting source URL",
          statusPaths.catalog.entry(id: "fixture-good")!.files.first!.sourceUrl)
    let directStatus = failureDetail(runRedirectDownload(
        statusPaths, "\(server.base)/missing/payload.bin", expectedBytes: 12))
    check(directStatus.contains("HTTP 404"), "the transfer itself refuses a final non-200",
          directStatus)
    let statusResult = runBlocking {
        _ = try await statusPaths.store.install(statusPaths.catalog.entry(id: "fixture-good")!)
    }
    switch statusResult {
    case .success:
        check(false, "a redirect ending in a non-200 is refused",
              "unexpected success; requests: \(server.paths().joined(separator: " "))")
    case .failure(let error):
        check(error.localizedDescription.contains("HTTP 404"),
              "a redirect ending in a non-200 is refused", "\(error)")
    }
    check(!FileManager.default.fileExists(atPath:
        versionDirectory(statusPaths, "fixture-good", "1.0.0").path),
        "the non-200 redirect installed no version")
    check(stagingChildren(statusPaths).isEmpty,
        "the non-200 redirect left no staging tree")
}

do {
    // The consent sheet must name the destinations before the download is approved.
    let en = L10n.shared
    let fa = PersianL10n.table
    let hosts = ["huggingface.co/api/resolve-cache/", "us.aws.cdn.hf.co/xet-bridge-us/"]
    let english = en.modelsConsentBody(files: 3, size: "96700000", codeLicense: "Apache-2.0",
                                       weightsLicense: "Apache-2.0", host: "huggingface.co",
                                       sha: "abc123", redirectHosts: hosts)
    check(english.contains("huggingface.co/api/resolve-cache/")
            && english.contains("us.aws.cdn.hf.co/xet-bridge-us/"),
          "the English consent names both redirect destinations", english)
    check(!english.contains("?"), "and the English consent shows no query", english)
    let persian = fa.modelsConsentBody(files: 3, size: "96700000", codeLicense: "Apache-2.0",
                                       weightsLicense: "Apache-2.0", host: "huggingface.co",
                                       sha: "abc123", redirectHosts: hosts)
    check(hosts.allSatisfy { persian.contains("\u{2066}\($0)\u{2069}") },
          "the Persian consent isolates each technical token as one bidi run", persian)
    let countAndSize = persian.components(separatedBy: "، از").first ?? ""
    check(countAndSize.contains("۳") && countAndSize.contains("۹۶۷۰۰۰۰۰")
            && !countAndSize.unicodeScalars.contains { $0.value >= 48 && $0.value <= 57 },
          "the Persian count and size use Persian digits", countAndSize)
    check(persian.contains("SHA-256 (مانیفست): abc123…"),
          "the technical SHA label and token remain exact", persian)
    check(persian.contains("تغییر مسیر"), "the Persian sentence speaks of a redirect", persian)
    let noneEn = en.modelsConsentBody(files: 1, size: "12", codeLicense: "MIT",
                                      weightsLicense: "MIT", host: "example.com", sha: "a",
                                      redirectHosts: [])
    let noneFa = fa.modelsConsentBody(files: 1, size: "12", codeLicense: "MIT",
                                      weightsLicense: "MIT", host: "example.com", sha: "a",
                                      redirectHosts: [])
    check(noneEn.contains("No other host may supply these bytes")
            && noneFa.contains("هیچ میزبان دیگری"),
          "with no rules both sheets say a redirect is refused")
    // The old call site keeps working and says the same thing as an empty list.
    check(en.modelsConsentBody(files: 1, size: "12", codeLicense: "MIT", weightsLicense: "MIT",
                               host: "example.com", sha: "a")
            .contains("No other host may supply these bytes"),
          "the arity kept for existing callers discloses the same default")
}

// ── [21] TASK R18-F4 / MF-7: the weights tier discloses foreign text through the funnel ─
//
// `ModelManager.message(for:)` answers a failed download, activation, or delete with a
// string that goes straight onto the Model Manager card. Two of its branches returned
// text this tier does not own verbatim — `error.localizedDescription` for any error that
// is not a `ModelStoreError`, and `error.detail` for an unrecognised code — and two call
// sites assigned `error.localizedDescription` to `notice` without even reaching the
// function. Meanwhile the app-update tier had, in the same round, routed every such
// interpolation through `UpdateRedaction`: the same class of string on the weights side
// was still being echoed. These rows pin the connection.
//
// What the funnel promises is narrower than "nothing personal survives", and the rows say
// exactly that: credential-bearing parts (user, password, query, fragment) never reach the
// label, the scheme-plus-host-plus-path shape does, and a value with nothing to strip is
// returned byte-identical. The funnel's `://` precondition is deliberately NOT widened —
// that is an owner decision recorded in Tests/UpdateNetworkTests.swift, and S-4 stays open.
print("\n[21] an error this tier does not own is disclosed, not echoed")

func modelManagerText(_ path: String) -> String {
    let root = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    return (try? String(contentsOf: URL(fileURLWithPath: root)
        .appendingPathComponent(path))) ?? ""
}

struct BareFetchError: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

do {
    let credentialURL = "https://download:SECRETTOKEN@cdn.example.com/x/y/model.safetensors"
    let signed = "https://cdn.example.com/x/y/model.safetensors?token=SECRETTOKEN&sig=ABCDEFG"
    let local = "file:///Volumes/Retouch/models/private-part.safetensors?token=SECRETTOKEN"

    // 1. An error the tier does not own: the raw description used to be returned as the
    //    label. The authority and the query are the parts that must not survive.
    let bare = runOnMain {
        ModelManager.message(for: BareFetchError(
            message: "The operation couldn't be completed. (\(credentialURL))"))
    }
    check(!bare.contains("SECRETTOKEN") && !bare.contains("download:")
            && bare.contains("cdn.example.com/x/y/model.safetensors"),
          "a foreign error's URL reaches the card without its credentials", bare)

    // 2. The same, through the `default:` branch of a `ModelStoreError` whose code this
    //    tier has never heard of — the second raw return.
    let unknown = runOnMain {
        ModelManager.message(for: ModelStoreError(code: "E_SOMETHING_NEW", detail: signed))
    }
    check(!unknown.contains("SECRETTOKEN") && !unknown.contains("?")
            && unknown.contains("cdn.example.com/x/y/model.safetensors"),
          "an unrecognised code no longer echoes its detail verbatim", unknown)

    // 3. A hostless `file:` value keeps the path half — the funnel says so out loud — but
    //    loses the query. The path is what an operator can act on, so it must survive whole.
    let localMessage = runOnMain {
        ModelManager.message(for: ModelStoreError(code: "E_MODEL_UNVERIFIED", detail: local))
    }
    check(!localMessage.contains("SECRETTOKEN") && !localMessage.contains("?token")
            && localMessage.contains("file:///Volumes/Retouch/models/private-part.safetensors"),
          "a file: detail loses its query and keeps the only half an operator can act on",
          localMessage)

    // 4. Nothing over-redacts. A value with no scheme separator is the common real case —
    //    a relative weight path, an OS message with no URL — and it must read exactly as
    //    it did before the funnel was wired in.
    let benign = "weights/migan.safetensors is unreadable"
    let kept = runOnMain {
        ModelManager.message(for: ModelStoreError(code: "E_NEW", detail: benign))
    }
    check(kept == benign, "an honest detail with no URL is returned byte-identical", kept)
    let missing = runOnMain {
        ModelManager.message(for: ModelStoreError.missing("model.safetensors"))
    }
    check(missing.contains("model.safetensors"),
          "and the missing-file sentence still names the file it is about", missing)

    // 5. The cancellation verdicts stay the localized sentences, not raw text.
    let cancelled = runOnMain { ModelManager.message(for: CancellationError()) }
    let cancelledStore = runOnMain { ModelManager.message(for: ModelStoreError.cancelled()) }
    check(cancelled == L10n.current.modelsDownloadCancelled
            && cancelledStore == L10n.current.modelsDownloadCancelled,
          "both cancellation shapes still answer with the localized sentence")

    // 6. Redaction is stable under a second pass, because the notice label can be re-shown
    //    from a stored verdict.
    let twice = runOnMain {
        ModelManager.message(for: ModelStoreError(code: "E_NEW", detail: unknown))
    }
    check(twice == unknown, "the already-redacted verdict survives a second pass unchanged",
          twice)

    // 7. Shape anchors for the sites a headless row cannot drive. `ensureStore()` is
    //    private and only fails on a real volume, so the two direct `notice =`
    //    assignments are pinned structurally.
    let manager = modelManagerText("Sources/RetouchStudio/Models/ModelManager.swift")
    let rawAssignments = manager.components(separatedBy: "\n")
        .filter { $0.contains("notice = error.localizedDescription") }.count
    check(rawAssignments == 0,
          "no notice is ever assigned a raw error description again",
          "rawAssignments=\(rawAssignments)")
    let funnelUses = manager.components(separatedBy: "\n")
        .filter { $0.contains("UpdateRedaction.redact(in:") }.count
    check(funnelUses >= 2,
          "the weights tier routes its untrusted text through the same funnel the update tier uses",
          "funnelUses=\(funnelUses)")
    let view = modelManagerText("Sources/RetouchStudio/Views/ModelManagerView.swift")
    check(view.contains("Text(BidiSafe.untrusted(notice))"),
          "the notice row is presented as one isolated run, like its sibling rows", "")
}

// MARK: - [22] Legacy flat sub-path installs on the macOS model store (BUG-537-2)

print("\n[22] a manifest-less catalog parent directory is not an installed version")
do {
    let fileManager = FileManager.default
    func digest(_ text: String) -> String {
        SHA256.hash(data: Data(text.utf8)).map { String(format: "%02x", $0) }.joined()
    }
    // Two catalog files under two different first-segment parents: the shape a
    // pre-versioning flat install of a nested model (swin2sr ONNX `onnx/model.onnx`,
    // flux2's `text_encoder/…`, `vae/…`) leaves inside `models/<id>/`.
    let onnxBytes = "nested-onnx\n"
    let vaeBytes = "vae-weights\n"
    let onnxSha = digest(onnxBytes)
    let vaeSha = digest(vaeBytes)
    let entrySha = String(repeating: "a", count: 64)
    let json = """
    {"schema":"retouchstudio.model-catalog/1","catalogVersion":"fixture-nested",
     "entries":[{"id":"fixture-nested","name":"nested fixture",
     "capabilities":["upscale.4x"],"version":"1.0.0","format":"fixture",
     "files":[{"path":"onnx/model.onnx","sizeBytes":12,"sha256":"\(onnxSha)",
     "sourceUrl":"https://example.com/onnx/model.onnx"},
     {"path":"vae/decoder.bin","sizeBytes":12,"sha256":"\(vaeSha)",
     "sourceUrl":"https://example.com/vae/decoder.bin"}],
     "sizeBytes":24,"sha256":"\(entrySha)","sourceUrl":"https://example.com/fixture-nested",
     "codeLicense":"MIT","weightsLicense":"MIT",
     "licenseEvidenceUrl":"https://example.com/fixture-nested",
     "platforms":["macos-arm64"],"requiredProvider":"cpu",
     "minimumContractVersion":"1","preprocess":{"id":"fixture","version":"1"},
     "deterministic":true,"notes":"fixture"}]}
    """
    let catalog = try! ModelCatalog.load(data: Data(json.utf8))
    let nested = catalog.entry(id: "fixture-nested")!
    let onnxRel = "onnx/model.onnx"
    let vaeRel = "vae/decoder.bin"

    func freshRoot() -> URL {
        let root = scratchRoot.appendingPathComponent("nested-\(UUID().uuidString)")
        try! fileManager.createDirectory(at: root, withIntermediateDirectories: true)
        return root
    }
    func makeNestedStore(_ root: URL) -> ModelStore {
        ModelStore(root: root, catalog: catalog, platform: fixturePlatform)
    }
    func write(_ text: String, to url: URL) {
        try! fileManager.createDirectory(at: url.deletingLastPathComponent(),
                                         withIntermediateDirectories: true)
        try! Data(text.utf8).write(to: url)
    }
    func writeVersion(_ store: ModelStore, _ version: String) -> URL {
        let directory = store.layout.versionDirectory(model: nested.id, version: version)
        write(onnxBytes, to: directory.appendingPathComponent(onnxRel))
        write(vaeBytes, to: directory.appendingPathComponent(vaeRel))
        let manifest = ModelManifest(
            schema: ModelManifest.schemaName, modelId: nested.id, version: version,
            catalogVersion: catalog.catalogVersion, manifestSha256: entrySha,
            files: [ModelManifestFile(path: onnxRel, sizeBytes: 12, sha256: onnxSha),
                    ModelManifestFile(path: vaeRel, sizeBytes: 12, sha256: vaeSha)],
            installedAt: Date().timeIntervalSince1970)
        try! JSONEncoder().encode(manifest)
            .write(to: directory.appendingPathComponent("manifest.json"))
        return directory
    }

    // (1) A valid installed version keeps counting and is never mistaken for a parent.
    let validStore = makeNestedStore(freshRoot())
    _ = writeVersion(validStore, "1.0.0")
    let valid = validStore.installedVersions(of: nested)
    check(valid.count == 1 && valid[0].version == "1.0.0" && valid[0].manifestOK,
          "a manifest-backed version directory is still one valid installed version",
          "\(valid.map { "\($0.version):\($0.manifestOK)" })")
    check(validStore.legacyBytes(nested) == nil,
          "a store with an installed version reports no flat legacy install")
    check((try? validStore.verify(nested, version: "1.0.0", full: true))?.ok == true,
          "the installed version verifies against the catalog")
    check(validStore.diskUsage() == valid[0].installedBytes && valid[0].installedBytes > 24,
          "disk usage counts the version directory exactly once",
          "diskUsage=\(validStore.diskUsage()) installedBytes=\(valid[0].installedBytes)")
    let namedStore = makeNestedStore(freshRoot())
    _ = writeVersion(namedStore, "onnx")
    let named = namedStore.installedVersions(of: nested)
    check(named.count == 1 && named[0].version == "onnx" && named[0].manifestOK,
          "a manifest-backed directory is a version even when named like a catalog parent",
          "\(named.map(\.version))")

    // (2) A genuine flat sub-path install: onnx/model.onnx + vae/decoder.bin with
    //     no manifest and no version directory.
    let flatStore = makeNestedStore(freshRoot())
    let flatDir = flatStore.layout.modelDirectory(nested.id)
    write(onnxBytes, to: flatDir.appendingPathComponent(onnxRel))
    write(vaeBytes, to: flatDir.appendingPathComponent(vaeRel))
    check(flatStore.installedVersions(of: nested).isEmpty,
          "the onnx/ and vae/ parents of a flat install are not versions",
          "\(flatStore.installedVersions(of: nested).map(\.version))")
    check(flatStore.legacyBytes(nested) == 24, "the flat sub-path install is detected",
          "\(String(describing: flatStore.legacyBytes(nested)))")
    check(flatStore.records().first { $0.id == nested.id }?.versions.isEmpty == true,
          "records() reports no installed version for the flat tree")
    switch runBlocking { _ = try await flatStore.migrateLegacy(nested) } {
    case .success: check(true, "the flat sub-path install is adopted")
    case .failure(let error): check(false, "the flat sub-path install is adopted", "\(error)")
    }
    let adoptedDir = flatStore.layout.versionDirectory(model: nested.id, version: "1.0.0")
    check(fileManager.fileExists(atPath: adoptedDir.appendingPathComponent("manifest.json").path)
            && fileManager.fileExists(atPath: adoptedDir.appendingPathComponent(onnxRel).path)
            && fileManager.fileExists(atPath: adoptedDir.appendingPathComponent(vaeRel).path),
          "adoption moved both files under the version directory with a manifest")
    check(!fileManager.fileExists(atPath: flatDir.appendingPathComponent("onnx").path)
            && !fileManager.fileExists(atPath: flatDir.appendingPathComponent("vae").path),
          "adoption pruned the empty flat parent directories")
    check((try? flatStore.activePointer(nested.id))?.version == "1.0.0",
          "the adopted version became the active pointer")
    check((try? flatStore.verify(nested, version: "1.0.0", full: true))?.ok == true,
          "the adopted version verifies against the catalog digests")
    let afterAdoption = flatStore.installedVersions(of: nested)
    check(afterAdoption.count == 1 && afterAdoption[0].manifestOK
            && flatStore.legacyBytes(nested) == nil,
          "after adoption there is one version and no flat legacy install",
          "\(afterAdoption.map { "\($0.version):\($0.manifestOK)" })")

    // (3) A parent directory with no manifest of its own and no flat file is not a
    //     version either; an unrelated manifest-less directory keeps its old,
    //     conservative behaviour (it still lists and still blocks adoption).
    let emptyStore = makeNestedStore(freshRoot())
    let emptyModelDir = emptyStore.layout.modelDirectory(nested.id)
    try! fileManager.createDirectory(at: emptyModelDir.appendingPathComponent("onnx",
                                                                             isDirectory: true),
                                     withIntermediateDirectories: true)
    check(emptyStore.installedVersions(of: nested).isEmpty,
          "an empty, manifest-less onnx/ parent is not reported as a version",
          "\(emptyStore.installedVersions(of: nested).map(\.version))")
    check(emptyStore.legacyBytes(nested) == nil,
          "an incomplete flat tree is not offered for adoption")
    expectCode(runBlocking { _ = try await emptyStore.migrateLegacy(nested) },
               "E_MODEL_MISSING", "an incomplete flat tree cannot be adopted")
    let junkStore = makeNestedStore(freshRoot())
    let junkDir = junkStore.layout.modelDirectory(nested.id)
    write("not-a-version\n", to: junkDir.appendingPathComponent("junk/notes.txt"))
    let junk = junkStore.installedVersions(of: nested)
    check(junk.count == 1 && junk[0].version == "junk" && !junk[0].manifestOK,
          "an unrelated manifest-less directory still counts, conservatively",
          "\(junk.map { "\($0.version):\($0.manifestOK)" })")
    check(junkStore.legacyBytes(nested) == nil,
          "an unrelated manifest-less directory still blocks flat adoption")

    // (4) A version-named directory whose manifest.json is missing keeps listing
    //     (manifestOK false) and blocks flat adoption, exactly as before.
    let noManifestStore = makeNestedStore(freshRoot())
    let noManifestDir = noManifestStore.layout.versionDirectory(model: nested.id, version: "2.0.0")
    write(onnxBytes, to: noManifestDir.appendingPathComponent(onnxRel))
    let noManifest = noManifestStore.installedVersions(of: nested)
    check(noManifest.count == 1 && noManifest[0].version == "2.0.0"
            && !noManifest[0].manifestOK && noManifest[0].installedAt == nil,
          "a version directory with no manifest.json is listed but not manifest-valid",
          "\(noManifest.map { "\($0.version):\($0.manifestOK)" })")
    check(noManifestStore.legacyBytes(nested) == nil,
          "a manifest-less version directory still blocks flat adoption")

    // (5) An unreadable manifest, or one naming another model/version, is not a
    //     valid manifest: the directory still counts with manifestOK false, and an
    //     unreadable manifest in a catalog parent still leaves that parent out.
    let invalidStore = makeNestedStore(freshRoot())
    let invalidDir = invalidStore.layout.versionDirectory(model: nested.id, version: "3.0.0")
    try! fileManager.createDirectory(at: invalidDir, withIntermediateDirectories: true)
    try! Data("{ not json".utf8).write(to: invalidDir.appendingPathComponent("manifest.json"))
    let invalid = invalidStore.installedVersions(of: nested)
    check(invalid.count == 1 && invalid[0].version == "3.0.0" && !invalid[0].manifestOK,
          "an unreadable manifest.json leaves the directory listed but not valid",
          "\(invalid.map { "\($0.version):\($0.manifestOK)" })")
    let wrongIdentity = invalidStore.layout.versionDirectory(model: nested.id, version: "4.0.0")
    write(onnxBytes, to: wrongIdentity.appendingPathComponent(onnxRel))
    try! JSONEncoder().encode(ModelManifest(
        schema: ModelManifest.schemaName, modelId: "someone-else", version: "4.0.0",
        catalogVersion: catalog.catalogVersion, manifestSha256: entrySha,
        files: [], installedAt: Date().timeIntervalSince1970))
        .write(to: wrongIdentity.appendingPathComponent("manifest.json"))
    let identity = invalidStore.installedVersions(of: nested)
    check(identity.contains { $0.version == "4.0.0" && !$0.manifestOK },
          "a manifest naming another model is listed but not valid",
          "\(identity.map { "\($0.version):\($0.manifestOK)" })")
    let badParentStore = makeNestedStore(freshRoot())
    let badParent = badParentStore.layout.modelDirectory(nested.id)
        .appendingPathComponent("onnx", isDirectory: true)
    write(onnxBytes, to: badParent.appendingPathComponent("model.onnx"))
    try! Data("{ not json".utf8).write(to: badParent.appendingPathComponent("manifest.json"))
    check(badParentStore.installedVersions(of: nested).isEmpty,
          "an unreadable manifest in a catalog-parent directory is not a version",
          "\(badParentStore.installedVersions(of: nested).map(\.version))")
    check(badParentStore.legacyBytes(nested) == nil,
          "an unreadable manifest in the parent does not fabricate a flat install")

    // (6) An invalid digest refuses adoption, keeps the original bytes and writes
    //     no version; the store's digest validation for installed versions is intact.
    let tamperedText = "tampered-xx\n"
    let badShaStore = makeNestedStore(freshRoot())
    let badShaDir = badShaStore.layout.modelDirectory(nested.id)
    write(tamperedText, to: badShaDir.appendingPathComponent(onnxRel))
    write(vaeBytes, to: badShaDir.appendingPathComponent(vaeRel))
    check(badShaStore.installedVersions(of: nested).isEmpty
            && badShaStore.legacyBytes(nested) == 24,
          "same-size flat files are detected before hashing",
          "\(String(describing: badShaStore.legacyBytes(nested)))")
    expectCode(runBlocking { _ = try await badShaStore.migrateLegacy(nested) },
               "E_MODEL_UNVERIFIED", "a flat file whose SHA-256 disagrees is not adopted")
    check(fileManager.contents(atPath: badShaDir.appendingPathComponent(onnxRel).path)
            == Data(tamperedText.utf8),
          "the refused flat file keeps its original bytes")
    check((try? badShaStore.activePointer(nested.id)) == nil
            && !fileManager.fileExists(atPath: badShaStore.layout.versionDirectory(
                model: nested.id, version: "1.0.0").path),
          "a refused adoption writes no version directory and no active pointer")
    let digestStore = makeNestedStore(freshRoot())
    let digestDir = writeVersion(digestStore, "1.0.0")
    let manifestURL = digestDir.appendingPathComponent("manifest.json")
    let original = try! JSONDecoder().decode(ModelManifest.self,
                                             from: try! Data(contentsOf: manifestURL))
    let wrongDigest = ModelManifest(
        schema: original.schema, modelId: original.modelId, version: original.version,
        catalogVersion: original.catalogVersion, manifestSha256: String(repeating: "b", count: 64),
        files: original.files, installedAt: original.installedAt)
    try! JSONEncoder().encode(wrongDigest).write(to: manifestURL)
    let catalogDigestReport = try? digestStore.verify(nested, version: "1.0.0", full: true)
    check(catalogDigestReport?.ok == false
            && catalogDigestReport?.problems.contains { $0.reason == "catalog digest mismatch" } == true,
          "manifest digest validation still rejects a catalog digest mismatch",
          "\(String(describing: catalogDigestReport?.problems))")
    try! JSONEncoder().encode(original).write(to: manifestURL)
    write(tamperedText, to: digestDir.appendingPathComponent(onnxRel))
    let fileDigestReport = try? digestStore.verify(nested, version: "1.0.0", full: true)
    check(fileDigestReport?.ok == false
            && fileDigestReport?.problems.contains { $0.reason == "checksum" } == true,
          "a version whose file bytes drifted fails full verification",
          "\(String(describing: fileDigestReport?.problems))")

    // (7) Multiple versions coexist; a flat parent left beside them is still not a
    //     version and its residue is not offered for adoption.
    let multiStore = makeNestedStore(freshRoot())
    _ = writeVersion(multiStore, "1.0.0")
    _ = writeVersion(multiStore, "2.0.0")
    _ = writeVersion(multiStore, "10.0.0")
    let multi = multiStore.installedVersions(of: nested)
    check(multi.map(\.version) == ["10.0.0", "2.0.0", "1.0.0"],
          "multiple versions are listed once each in numeric-descending order",
          "\(multi.map(\.version))")
    check(multi.allSatisfy { $0.manifestOK && !$0.active },
          "every manifest-backed version is valid and none is active without a pointer")
    check(multiStore.legacyBytes(nested) == nil,
          "no legacy flat install is reported beside versions")
    let mixedStore = makeNestedStore(freshRoot())
    _ = writeVersion(mixedStore, "1.0.0")
    let mixedFlat = mixedStore.layout.modelDirectory(nested.id)
    write(onnxBytes, to: mixedFlat.appendingPathComponent(onnxRel))
    write(vaeBytes, to: mixedFlat.appendingPathComponent(vaeRel))
    let mixed = mixedStore.installedVersions(of: nested)
    check(mixed.map(\.version) == ["1.0.0"],
          "a flat parent left beside an installed version is still not a version",
          "\(mixed.map(\.version))")
    check(mixedStore.legacyBytes(nested) == nil,
          "a store with an installed version does not offer the flat residue for adoption")

    // (8) Active pointer consistency: only an installed, verified version is active;
    //     a dangling or unreadable pointer activates nothing and hides no version.
    let pointerStore = makeNestedStore(freshRoot())
    _ = writeVersion(pointerStore, "1.0.0")
    _ = writeVersion(pointerStore, "2.0.0")
    try! pointerStore.activate(nested, version: "2.0.0")
    let pointed = pointerStore.installedVersions(of: nested)
    check(pointed.first { $0.version == "2.0.0" }?.active == true
            && pointed.first { $0.version == "1.0.0" }?.active == false,
          "only the pointed version is active",
          "\(pointed.map { "\($0.version):\($0.active)" })")
    check(pointerStore.records().first { $0.id == nested.id }?.activeVersion == "2.0.0",
          "records() reports the pointed version as active")
    check(!pointed.contains { $0.version == "active.json" },
          "active.json is never listed as a version")
    let pointerURL = pointerStore.layout.activeURL(nested.id)
    let dangling = ModelActivePointer(schema: ModelActivePointer.schemaName,
                                      modelId: nested.id, version: "9.9.9",
                                      manifestSha256: entrySha, activatedAt: 0)
    try! JSONEncoder().encode(dangling).write(to: pointerURL)
    check(pointerStore.installedVersions(of: nested).allSatisfy { !$0.active }
            && pointerStore.records().first { $0.id == nested.id }?.activeVersion == nil,
          "a dangling pointer activates nothing")
    try! Data("{ not json".utf8).write(to: pointerURL)
    let corrupt = pointerStore.installedVersions(of: nested)
    check((try? pointerStore.activePointer(nested.id)) == nil,
          "an unreadable active.json is not accepted as a pointer")
    check(corrupt.map(\.version) == ["2.0.0", "1.0.0"]
            && corrupt.allSatisfy { !$0.active } && corrupt.allSatisfy { $0.manifestOK },
          "an unreadable pointer neither activates nor hides an installed version",
          "\(corrupt.map { "\($0.version):\($0.active):\($0.manifestOK)" })")
    check(pointerStore.legacyBytes(nested) == nil,
          "an unreadable pointer does not turn installed versions into a legacy install")
}

print("\n\(failures.isEmpty ? "✓ all model-store checks passed" : "✗ \(failures.count) checks failed")")
if !failures.isEmpty {
    for failure in failures { print("  ✗ \(failure)") }
    print("MODEL STORE TESTS: FAIL (\(failures.count))")
    exit(1)
}
print("MODEL STORE TESTS: PASS")
exit(0)
