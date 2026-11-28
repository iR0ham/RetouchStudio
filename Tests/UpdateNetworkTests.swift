import CryptoKit
import Darwin
import Foundation
import StudioCore

signal(SIGPIPE, SIG_IGN)
setvbuf(stdout, nil, _IOLBF, 0)

// SEC-HYGIENE Swift tier: the network half of the update path. Before this
// suite nothing in `Tests` executed `BoundedDownload.willPerformHTTPRedirection`,
// the `tooLarge` progress cap, `UpdateDownloader.download`'s own admission
// guard, the feed-list filtering, or the staging `removeItem` paths — the
// policy functions were asserted, the transfer was not.
//
// Method, deliberately identical to `Tests/ModelStoreTests.swift`: a real
// loopback HTTP server emits real 302 responses and a real `URLSession` runs
// the real delegate. Only the transport is local; the policy under test is the
// shipped code. The plain-HTTP loopback seam exists for the same reason as
// `ModelStore.allowLocalHTTP`: the scheme gate makes a real-TLS fixture
// impossible without inventing certificates, which is out of bounds here.
//
// Scope honesty: this suite exercises the downloader directly. The shipping
// app never reaches it, because no feed is configured (`Info.plist` guard in
// section [7]) and `release.yml` mints no manifest; end-to-end install from a
// real feed remains NOT VERIFIED and nothing here changes that line in
// `Docs/UPDATE_SYSTEM.md`.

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

// F-C (SEC-HYGIENE, dated 2026-11-28): a silently skipped check site is
// invisible from outside this file. Every `if case … { check(true, …) }
// else { check(false, …) }` site here runs exactly one check whichever way the
// match goes, so deleting the whole site lowers only the number on the PASS
// line — the suite still exits 0 and `./Tests/run.sh` stays green. Measured
// 2026-11-28 as control K16: on the pre-invariant tree, deleting the whole
// `if case .follow = listed` site printed "UPDATE NETWORK TESTS: PASS (76
// checks)" with exit 0. The same deletion on this tree is mutation M16, which
// exits 1. The ci.yml verdict literal already catches a wrong total
// in CI; this constant makes the suite itself fail loudly on any machine.
//
// Intentionally adding or removing a check site? Change this number AND the
// 'UPDATE NETWORK TESTS: PASS (N checks)' literal in .github/workflows/ci.yml
// in the same commit, then re-run the suite and prove the pin against its own
// log. The number below is the count BEFORE the invariant check itself runs,
// so the printed total is this value + 1.
let checksBeforeInvariant = 82

// F-D (SEC-HYGIENE round 3, dated 2026-11-28): the wait below used to be
// unbounded, so "the detached task never signals" was not a test failure — it
// was a wall-clock event. Measured by the acceptance round at `3181d93` as
// control K-B (factory bypass in `UpdateVerification.swift`): 35 check lines,
// no verdict line at all, and the run only ended when the harness SIGTERMed it
// (`RUN_RC=143`), with the sample dominated by `_dispatch_semaphore_wait_slow`
// (2355 frames). A hang and a slow machine were indistinguishable from outside.
//
// The deadline is not a tuning knob, and it is deliberately NOT equal to the
// production timeout. Every `runBlocking` call in this file drives
// `UpdateDownloader.download`, whose request is built in `UpdateVerification.swift`
// as `URLRequest(url: url, timeoutInterval: 60)` (measured at `:454` at
// `dc13655`). While the deadline was also 60 s the two bounds expired at the same
// instant, and this file did not decide which bound won. A request the session
// times out returns through `didCompleteWithError`, which forwards the raw
// `URLSession` error (`UpdateVerification.swift:534-535`), so `runBlocking` yields
// `.failure` and the surrounding `case .failure(let e): check(false, …, "\(e)")`
// reports a policy-shaped red attributed to the behaviour under test; a guard trip
// prints "hang guard, not a policy result" and exits, attributing the same stall
// to the harness. Round 4 (NIT-5) removes the race by putting the guard strictly
// above production, so URLSession resolves a request-bound stall first and a trip
// here can only mean the continuation was never resumed at all — the failure this
// guard exists for. The cost is wall clock on a run that is already red: at the
// 60 s deadline
// the trip path measured `RUN_SECONDS=61` and `62`
// (/private/tmp/rs-225-logs/97-mutant-guarded.log, 97-mutant-guarded-final.log),
// so 90 s buys the decoupling for at most ~30 s of a failing run.
//
// 90 s stays comfortably outside every legitimate run. The throttled route is
// the `server.serveData("/big.zip", …, delayMicroseconds: 100)` registration
// (measured at `:717` at `dc13655`), which serves 4096 bytes with `usleep(100)`
// per byte — about 0.41 s of intended stall plus loopback overhead. The whole
// suite was timed eight times on this host. The five round-3 green runs in
// /private/tmp/rs-225-logs/96-*.log report `RUN_SECONDS=1` four times and
// `RUN_SECONDS=5` once (the 5 s run is the one at `920b64c`); the three round-4
// runs report `RUN_SECONDS=2` before this edit
// (/private/tmp/rs-227-logs/r4-11-suite-baseline2.log) and `RUN_SECONDS=1` after
// it (r4-11-suite-c3-edit.log, r4-11-suite-c3-final.log). The comment this
// replaces claimed "~1 s on this checkout"; that is the best case, not every
// case, and the range above is the honest bound. 90 s is eighteen times the
// slowest measurement, so nothing a correct run does can approach the deadline
// and a trip always means a real hang.
//
// Line citations are written as content first, number second, and stamped with
// the revision they were measured at (round-4 NIT-4): `delayMicroseconds:` occurs
// at five code sites in this file, so the number alone was never an identifier.
let runBlockingDeadline: TimeInterval = 90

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
    if semaphore.wait(timeout: .now() + runBlockingDeadline) == .timedOut {
        // Deliberately not an assertion call: firing one would move the pinned
        // total `checksBeforeInvariant` protects, and those sites are reserved
        // for real assertions. The hang is reported as its own failure verdict
        // and `exit(1)`, which is what `Tests/run.sh` propagates and what leaves
        // no PASS literal for `ci.yml:230` to find.
        print("  ✗ runBlocking: the detached update work never signalled within "
              + "\(Int(runBlockingDeadline))s — hang guard, not a policy result")
        print("\n" + String(repeating: "-", count: 60))
        print("UPDATE NETWORK TESTS: FAIL (hang guard after \(checks) checks)")
        server.stop()
        try? FileManager.default.removeItem(at: workRoot)
        exit(1)
    }
    return box.result!
}

/// Test-only delegate for section [8]: it exists so the real
/// `UpdateDownloader.makeDownloadSession` factory can be called with a genuine
/// delegate object. It records nothing and is never attached to a task.
final class SessionProbeDelegate: NSObject, URLSessionDelegate {}

final class ResultBox<T>: @unchecked Sendable {
    var result: Result<T, Error>?
}

/// True when `text` carries a directional control other than the FSI…PDI pair
/// the presentation itself is allowed to add. The wrapper is checked separately
/// for exact balance; everything else — the RLO/EOL block, the LRI/RLI pair, the
/// marks, the formatters — must be gone from remote data entirely. Adapted from
/// the `hasBareLatin` scanner in `Tests/AIFailureTaxonomyTests.swift`.
func hasForeignControl(_ text: String) -> Bool {
    for scalar in text.unicodeScalars {
        switch scalar.value {
        case 0x202A...0x202E, 0x2067, 0x2068, 0x200E, 0x200F, 0x206A...0x206F:
            return true
        default: continue
        }
    }
    return false
}

func unisolatedLatinCount(_ text: String) -> Int {
    var isolated = false
    var bare = 0
    for scalar in text.unicodeScalars {
        if scalar == "\u{2066}" { isolated = true; continue }
        if scalar == "\u{2069}" { isolated = false; continue }
        if isolated { continue }
        if scalar.isASCII,
           CharacterSet.letters.contains(scalar) || CharacterSet.decimalDigits.contains(scalar) {
            bare += 1
        }
    }
    return bare
}

func countOccurrences(_ text: String, _ target: String) -> Int {
    text.components(separatedBy: target).count - 1
}

// MARK: - Loopback fixture server
//
// Adapted from `Tests/ModelStoreTests.swift` (`FixtureServer`, :556-740), which
// already proves a plain BSD-socket listener is enough to drive URLSession's
// real redirect machinery. Routes may serve exact bytes, not only strings,
// because the size-cap and digest cases need precise payloads.

final class UpdateFixtureServer: @unchecked Sendable {
    private struct Route {
        var body: Data
        var status: Int
        var delayMicroseconds: useconds_t
        var dropAfter: Int?
        /// Sent verbatim as `Location`; empty string still emits the header.
        var location: String?
    }

    let port: UInt16
    private let listenFD: Int32
    private let lock = NSLock()
    private var routes: [String: Route] = [:]
    private var requestCount = 0
    private var requestedPaths: [String] = []
    private var running = true
    private let acceptQueue = DispatchQueue(label: "retouch.update-http.accept")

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
    var localhostBase: String { "http://localhost:\(port)" }

    func serveData(_ path: String, _ body: Data, status: Int = 200,
                   delayMicroseconds: useconds_t = 0, dropAfter: Int? = nil,
                   location: String? = nil) {
        lock.lock()
        routes[path] = Route(body: body, status: status,
                             delayMicroseconds: delayMicroseconds,
                             dropAfter: dropAfter, location: location)
        lock.unlock()
    }

    func redirect(_ path: String, to location: String, status: Int = 302) {
        serveData(path, Data(), status: status, location: location)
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
            let header = "HTTP/1.1 404 Error\r\nContent-Length: 7\r\nConnection: close\r\n\r\n"
            writeAll(client, Data(header.utf8))
            writeAll(client, Data("missing".utf8))
            return
        }
        var header = "HTTP/1.1 \(route.status) \(route.status == 200 ? "OK" : "Moved")\r\n"
        header += "Content-Length: \(route.body.count)\r\n"
        if let location = route.location {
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

func makeArtifact(url: String, size: Int, sha: String) -> UpdateArtifact {
    UpdateArtifact(platform: "macos", architecture: "arm64", format: "zip",
                   url: url, size: size, sha256: sha, signature: "unused-in-downloader")
}

let workRoot = URL(fileURLWithPath: NSTemporaryDirectory(), isDirectory: true)
    .appendingPathComponent("rs-update-network-\(UUID().uuidString)", isDirectory: true)
try? FileManager.default.createDirectory(at: workRoot, withIntermediateDirectories: true)

func destURL(_ name: String) -> URL { workRoot.appendingPathComponent(name) }

func sha256(of data: Data) -> String {
    let probe = destURL("digest-probe.bin")
    try! data.write(to: probe)
    defer { try? FileManager.default.removeItem(at: probe) }
    return (try? AIRuntime.sha256(of: probe)) ?? ""
}

let server = try! UpdateFixtureServer()
server.start()

// MARK: - [1] The policy table, clause by clause, without a network

print("\n[1] UpdateRedirectPolicy: status, budget, Location, shape, host")
do {
    let base = URL(string: "https://release.example/a.zip")!
    let good = UpdateRedirectPolicy.decision(statusCode: 302, location: "/b.zip",
                                             responseURL: base, initialHost: "release.example",
                                             hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    if case .follow(let target) = good {
        check(target.absoluteString == "https://release.example/b.zip",
              "a same-host relative redirect is followed", target.absoluteString)
    } else {
        check(false, "a same-host relative redirect is followed", "\(good)")
    }

    let notRedirect = UpdateRedirectPolicy.decision(statusCode: 200, location: "/b.zip",
                                                    responseURL: base, initialHost: "release.example",
                                                    hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(notRedirect == .refuse(.redirectOffPolicy("HTTP 200 is not a redirect this client follows")),
          "a non-redirect status is refused, not followed", "\(notRedirect)")

    let lastAllowed = UpdateRedirectPolicy.decision(statusCode: 302, location: "/b.zip",
                                                    responseURL: base, initialHost: "release.example",
                                                    hopsUsed: 2, extraHosts: [], allowLocalHTTP: false)
    if case .follow = lastAllowed { check(true, "the third hop is inside the budget") }
    else { check(false, "the third hop is inside the budget", "\(lastAllowed)") }
    let overBudget = UpdateRedirectPolicy.decision(statusCode: 302, location: "/b.zip",
                                                   responseURL: base, initialHost: "release.example",
                                                   hopsUsed: 3, extraHosts: [], allowLocalHTTP: false)
    check(overBudget == .refuse(.tooManyRedirects(3)),
          "the fourth hop exceeds the budget", "\(overBudget)")
    check(UpdateRedirectPolicy.maxRedirectHops == 3,
          "the budget matches the ModelStore precedent value",
          "\(UpdateRedirectPolicy.maxRedirectHops)")

    let noLocation = UpdateRedirectPolicy.decision(statusCode: 302, location: nil,
                                                   responseURL: base, initialHost: "release.example",
                                                   hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(noLocation == .refuse(.redirectOffPolicy("a redirect with no Location")),
          "a 302 without a Location is refused", "\(noLocation)")
    let blankLocation = UpdateRedirectPolicy.decision(statusCode: 302, location: "   ",
                                                      responseURL: base, initialHost: "release.example",
                                                      hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(blankLocation == .refuse(.redirectOffPolicy("a redirect with no Location")),
          "a whitespace-only Location is no Location either", "\(blankLocation)")
    let noResponseURL = UpdateRedirectPolicy.decision(statusCode: 302, location: "/b.zip",
                                                      responseURL: nil, initialHost: "release.example",
                                                      hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(noResponseURL == .refuse(.redirectOffPolicy("a Location that does not resolve")),
          "without a responding URL nothing is resolvable", "\(noResponseURL)")

    let traversal = UpdateRedirectPolicy.decision(statusCode: 302, location: "/../secret",
                                                  responseURL: base, initialHost: "release.example",
                                                  hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(traversal == .refuse(.redirectOffPolicy("a Location with an unsafe path")),
          "a dot-segment Location is refused before resolution", "\(traversal)")
    let encodedTraversal = UpdateRedirectPolicy.decision(statusCode: 302, location: "/%2e%2e/b.zip",
                                                         responseURL: base, initialHost: "release.example",
                                                         hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(encodedTraversal == .refuse(.redirectOffPolicy("a Location with an unsafe path")),
          "double-encoding does not launder a traversal Location", "\(encodedTraversal)")

    let ftpHop = UpdateRedirectPolicy.decision(statusCode: 302, location: "ftp://release.example/b",
                                               responseURL: base, initialHost: "release.example",
                                               hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(ftpHop == .refuse(.redirectedToInsecureURL("ftp://release.example/b")),
          "a downgrade hop keeps redirectedToInsecureURL", "\(ftpHop)")
    let httpHop = UpdateRedirectPolicy.decision(statusCode: 302, location: "http://release.example/b",
                                                responseURL: base, initialHost: "release.example",
                                                hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(httpHop == .refuse(.redirectedToInsecureURL("http://release.example/b")),
          "plain HTTP is refused even when the host is on-policy", "\(httpHop)")
    let fileHop = UpdateRedirectPolicy.decision(statusCode: 302, location: "file:///etc/passwd",
                                                responseURL: base, initialHost: "release.example",
                                                hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    if case .refuse(.redirectedToInsecureURL) = fileHop {
        check(true, "a file: Location is a scheme refusal")
    } else {
        check(false, "a file: Location is a scheme refusal", "\(fileHop)")
    }

    let crossHost = UpdateRedirectPolicy.decision(statusCode: 302, location: "https://cdn.evil/x.zip",
                                                  responseURL: base, initialHost: "release.example",
                                                  hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    check(crossHost == .refuse(.redirectOffPolicy("cdn.evil/x.zip is not the signed release host")),
          "an unlisted cross-host hop is refused, host+path only", "\(crossHost)")
    if case .refuse(let err) = crossHost {
        check(!err.localizedDescription.contains("?"),
              "the refusal carries no query character", err.localizedDescription)
    }
    let listed = UpdateRedirectPolicy.decision(statusCode: 302, location: "https://cdn.release/x.zip?sig=t",
                                               responseURL: base, initialHost: "release.example",
                                               hopsUsed: 0, extraHosts: ["cdn.release"],
                                               allowLocalHTTP: false)
    if case .follow = listed { check(true, "a configured release host admits its hop") }
    else { check(false, "a configured release host admits its hop", "\(listed)") }
    let listedCase = UpdateRedirectPolicy.decision(statusCode: 302, location: "https://CDN.RELEASE/x.zip",
                                                   responseURL: base, initialHost: "release.example",
                                                   hopsUsed: 0, extraHosts: ["cdn.release"],
                                                   allowLocalHTTP: false)
    if case .follow = listedCase { check(true, "host binding is case-insensitive") }
    else { check(false, "host binding is case-insensitive", "\(listedCase)") }
    let anchoredCase = UpdateRedirectPolicy.decision(statusCode: 302, location: "https://RELEASE.EXAMPLE/b",
                                                     responseURL: base, initialHost: "release.example",
                                                     hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    if case .follow = anchoredCase { check(true, "the signed artifact host is on-policy in any case") }
    else { check(false, "the signed artifact host is on-policy in any case", "\(anchoredCase)") }
    let nilAnchor = UpdateRedirectPolicy.decision(statusCode: 302, location: "/b.zip",
                                                  responseURL: base, initialHost: nil,
                                                  hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    if case .refuse(.redirectOffPolicy) = nilAnchor {
        check(true, "an unreadable initial host admits nothing (fail-closed)")
    } else {
        check(false, "an unreadable initial host admits nothing (fail-closed)", "\(nilAnchor)")
    }

    let badPort = UpdateRedirectPolicy.decision(statusCode: 302, location: "https://release.example:8443/b",
                                                responseURL: base, initialHost: "release.example",
                                                hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    if case .refuse(.redirectOffPolicy) = badPort {
        check(true, "an off-default port is refused by the shape rule")
    } else {
        check(false, "an off-default port is refused by the shape rule", "\(badPort)")
    }
    let userinfo = UpdateRedirectPolicy.decision(statusCode: 302, location: "https://u:p@release.example/b",
                                                 responseURL: base, initialHost: "release.example",
                                                 hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    if case .refuse(.redirectOffPolicy) = userinfo {
        check(true, "credentials inside a Location are refused")
    } else {
        check(false, "credentials inside a Location are refused", "\(userinfo)")
    }
    let loopbackDowngrade = UpdateRedirectPolicy.decision(statusCode: 302,
                                                          location: "http://127.0.0.1:9/b.zip",
                                                          responseURL: URL(string: "http://127.0.0.1:8080/a.zip")!,
                                                          initialHost: "127.0.0.1", hopsUsed: 0,
                                                          extraHosts: [], allowLocalHTTP: true)
    if case .follow = loopbackDowngrade {
        check(true, "the loopback test seam keeps its own host on-policy")
    } else {
        check(false, "the loopback test seam keeps its own host on-policy", "\(loopbackDowngrade)")
    }
    let loopbackOffHost = UpdateRedirectPolicy.decision(statusCode: 302,
                                                        location: "http://localhost:9/b.zip",
                                                        responseURL: URL(string: "http://127.0.0.1:8080/a.zip")!,
                                                        initialHost: "127.0.0.1", hopsUsed: 0,
                                                        extraHosts: [], allowLocalHTTP: true)
    check(loopbackOffHost == .refuse(.redirectOffPolicy("localhost/b.zip is not the signed release host")),
          "the loopback seam does not widen host binding", "\(loopbackOffHost)")
}

// MARK: - [2] Configured hosts and feed URLs (pure functions)

print("\n[2] plist-shaped inputs: redirect hosts and feed URLs")
do {
    let hosts = UpdateRedirectPolicy.configuredHosts(from: [
        "RSUpdateRedirectHosts": ["cdn.example", " CDN.Example ", "bad/host", "bad:port", "u@evil", ""],
        "RSUpdateRedirectHost": "single.example",
    ])
    // " CDN.Example " is the same host as "cdn.example" with padding: it
    // normalizes and stays (the list is a set test, not a dedup test), while
    // every malformed entry is dropped rather than guessed.
    check(hosts == ["cdn.example", "cdn.example", "single.example"],
          "malformed host entries admit nothing, bare hosts normalize", "\(hosts)")
    check(UpdateRedirectPolicy.configuredHosts(from: [:]).isEmpty,
          "an absent key admits nothing (fail-closed default)")
    check(UpdateRedirectPolicy.configuredHosts(from: ["RSUpdateRedirectHosts": "not-an-array",
                                                      "RSUpdateRedirectHost": 7]).isEmpty,
          "wrong plist types are ignored, not guessed")
    check(UpdateRedirectPolicy.normalizeHost("Example.COM\n") == "example.com",
          "a configured host trims and lowercases",
          "\(UpdateRedirectPolicy.normalizeHost("Example.COM\n") ?? "nil")")
    check(UpdateRedirectPolicy.normalizeHost("a b") == nil,
          "a value with a space is not a host")

    let feeds = UpdateRedirectPolicy.feedURLs(from: [
        "RSUpdateFeedURLs": ["https://feed.example/a.json", "http://feed.example/b.json",
                             "file:///etc/hosts", "HTTPS://upper.example/c.json"],
        "RSUpdateFeedURL": "https://single.example/d.json",
    ])
    let absolute = feeds.map { $0.absoluteString }
    check(absolute == ["https://feed.example/a.json", "HTTPS://upper.example/c.json",
                       "https://single.example/d.json"],
          "the feed list keeps https entries only, in order, both keys", "\(absolute)")
    check(UpdateRedirectPolicy.feedURLs(from: [:]).isEmpty,
          "no feed keys means no feed URLs (the empty-feed guard's input)")
    let httpOnly = UpdateRedirectPolicy.feedURLs(from: ["RSUpdateFeedURLs": ["http://a.example/x"]])
    check(httpOnly.isEmpty, "an HTTP-only mirror list reads as unconfigured")
}

// MARK: - [3] Initial-URL admission at the downloader

print("\n[3] UpdateDownloader admission: the URL the transfer may start from")
do {
    let plain = makeArtifact(url: "http://update.example/a.zip", size: 4, sha: String(repeating: "0", count: 64))
    switch runBlocking({ try await UpdateDownloader.download(plain, to: destURL("plain")) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .insecureURL("http://update.example/a.zip"),
              "a plain HTTP artifact URL never starts a transfer", "\(e)")
    case .failure(let e): check(false, "a plain HTTP artifact URL never starts a transfer", "\(e)")
    case .success: check(false, "a plain HTTP artifact URL never starts a transfer", "unexpected success")
    }

    let userPass = makeArtifact(url: "https://u:p@update.example/a.zip", size: 4, sha: String(repeating: "0", count: 64))
    switch runBlocking({ try await UpdateDownloader.download(userPass, to: destURL("creds")) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .insecureURL("https://u:p@update.example/a.zip"),
              "credentials in the artifact URL are refused before any socket", "\(e)")
    case .failure(let e): check(false, "credentials in the artifact URL are refused before any socket", "\(e)")
    case .success: check(false, "credentials in the artifact URL are refused before any socket",
                         "unexpected success")
    }

    let remoteLoop = makeArtifact(url: "http://example.com/a.zip", size: 4, sha: String(repeating: "0", count: 64))
    switch runBlocking({ try await UpdateDownloader.download(remoteLoop, to: destURL("remote"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .insecureURL("http://example.com/a.zip"),
              "the loopback seam never admits a non-loopback host", "\(e)")
    case .failure(let e): check(false, "the loopback seam never admits a non-loopback host", "\(e)")
    case .success: check(false, "the loopback seam never admits a non-loopback host", "unexpected success")
    }

    check(!FileManager.default.fileExists(atPath: destURL("plain").path)
            && !FileManager.default.fileExists(atPath: destURL("creds").path)
            && !FileManager.default.fileExists(atPath: destURL("remote").path),
          "no rejected download left a destination behind")
}

// MARK: - [4] Live redirects through the real delegate

print("\n[4] redirect behaviour against a real server")
do {
    let payload = Data("artifact-bytes-for-redirect-tests\n".utf8)
    let payloadSHA = sha256(of: payload)
    server.serveData("/final.zip", payload)
    server.redirect("/same.zip", to: "/final.zip")
    server.redirect("/steal.zip", to: "\(server.localhostBase)/out.zip")
    // Same payload as the primary route: the off-policy refusal must be the
    // only reason it is never fetched, and the allow-list acceptance then
    // delivers these very bytes after verifying them.
    server.serveData("/out.zip", payload)
    server.redirect("/sig.zip", to: "\(server.localhostBase)/signed-loc.zip?token=SIGNEDSECRET")
    server.serveData("/signed-loc.zip", payload)
    server.redirect("/h0.zip", to: "/h1.zip")
    server.redirect("/h1.zip", to: "/h2.zip")
    server.redirect("/h2.zip", to: "/h3.zip")
    server.redirect("/h3.zip", to: "/h4.zip")
    server.serveData("/h4.zip", payload)
    server.redirect("/x.zip", to: "/y.zip")
    server.redirect("/y.zip", to: "/x.zip")
    server.redirect("/down.zip", to: "http://example.invalid/x.zip")
    server.redirect("/trav.zip", to: "/%2e%2e/b.zip")
    server.serveData("/no-loc.zip", Data("not-an-error-page".utf8), status: 302)

    // On-policy: same-host relative redirect, then real bytes.
    let same = makeArtifact(url: "\(server.base)/same.zip", size: payload.count, sha: payloadSHA)
    let sameDest = destURL("same.zip")
    switch runBlocking({ try await UpdateDownloader.download(same, to: sameDest,
                                                             allowLocalHTTP: true) }) {
    case .success:
        check((try? Data(contentsOf: sameDest)) == payload,
              "a same-host redirect chain delivers the verified bytes")
    case .failure(let e):
        check(false, "a same-host redirect chain delivers the verified bytes", "\(e)")
    }

    // Off-policy host: refused, never requested from the other host.
    let steal = makeArtifact(url: "\(server.base)/steal.zip", size: payload.count, sha: payloadSHA)
    switch runBlocking({ try await UpdateDownloader.download(steal, to: destURL("steal.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        if case .redirectOffPolicy(let subject) = e {
            check(subject.contains("localhost") && subject.contains("out.zip"),
                  "a cross-host hop is refused off-policy", subject)
        } else {
            check(false, "a cross-host hop is refused off-policy", "\(e)")
        }
        check(!server.paths().contains("/out.zip"),
              "the refused hop was never requested from the other host",
              server.paths().joined(separator: ","))
    case .failure(let e): check(false, "a cross-host hop is refused off-policy", "\(e)")
    case .success: check(false, "a cross-host hop is refused off-policy", "unexpected success")
    }
    check(!FileManager.default.fileExists(atPath: destURL("steal.zip").path),
          "the refused download promoted nothing")

    // Same topology, now on-policy via the configured list: the pair proves
    // the binding is the rule that moved, not an accident of the seam.
    let admitted = runBlocking {
        try await UpdateDownloader.download(steal, to: destURL("admitted.zip"),
                                            allowLocalHTTP: true,
                                            redirectHosts: ["localhost"])
    }
    if case .success = admitted {
        check((try? Data(contentsOf: destURL("admitted.zip"))) == payload,
              "the identical hop succeeds once localhost is a configured release host")
    } else {
        check(false, "the identical hop succeeds once localhost is a configured release host",
              "\(admitted)")
    }

    // A signed-query Location is redacted in the refusal.
    let sig = makeArtifact(url: "\(server.base)/sig.zip", size: payload.count, sha: payloadSHA)
    switch runBlocking({ try await UpdateDownloader.download(sig, to: destURL("sig.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        let text = e.localizedDescription
        check(text.contains("signed-loc.zip") && !text.contains("SIGNEDSECRET"),
              "a refused Location discloses host+path and never its query", text)
    case .failure(let e): check(false, "a refused Location discloses host+path and never its query", "\(e)")
    case .success: check(false, "a refused Location discloses host+path and never its query",
                         "unexpected success")
    }

    // Hop budget over four chained redirects; the fifth is never requested.
    let chain = makeArtifact(url: "\(server.base)/h0.zip", size: payload.count, sha: payloadSHA)
    switch runBlocking({ try await UpdateDownloader.download(chain, to: destURL("chain.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .tooManyRedirects(3), "a four-hop chain hits the explicit budget", "\(e)")
    case .failure(let e): check(false, "a four-hop chain hits the explicit budget", "\(e)")
    case .success: check(false, "a four-hop chain hits the explicit budget", "unexpected success")
    }
    check(!server.paths().contains("/h4.zip"),
          "the hop past the budget is never requested", server.paths().joined(separator: ","))

    // A redirect cycle terminates at the same budget instead of spinning.
    let cycle = makeArtifact(url: "\(server.base)/x.zip", size: payload.count, sha: payloadSHA)
    switch runBlocking({ try await UpdateDownloader.download(cycle, to: destURL("cycle.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .tooManyRedirects(3), "a redirect cycle dies on the budget, not on luck", "\(e)")
    case .failure(let e): check(false, "a redirect cycle dies on the budget, not on luck", "\(e)")
    case .success: check(false, "a redirect cycle dies on the budget, not on luck", "unexpected success")
    }

    // Scheme downgrade keeps its dedicated error and its full text.
    let down = makeArtifact(url: "\(server.base)/down.zip", size: payload.count, sha: payloadSHA)
    switch runBlocking({ try await UpdateDownloader.download(down, to: destURL("down.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .redirectedToInsecureURL("http://example.invalid/x.zip"),
              "a downgrade hop reaches redirectedToInsecureURL", "\(e)")
    case .failure(let e): check(false, "a downgrade hop reaches redirectedToInsecureURL", "\(e)")
    case .success: check(false, "a downgrade hop reaches redirectedToInsecureURL", "unexpected success")
    }

    // An unsafe-path Location is refused before the hop.
    let trav = makeArtifact(url: "\(server.base)/trav.zip", size: payload.count, sha: payloadSHA)
    switch runBlocking({ try await UpdateDownloader.download(trav, to: destURL("trav.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        if case .redirectOffPolicy(let subject) = e {
            check(subject.contains("unsafe path"), "a traversal Location is refused live", subject)
        } else {
            check(false, "a traversal Location is refused live", "\(e)")
        }
    case .failure(let e): check(false, "a traversal Location is refused live", "\(e)")
    case .success: check(false, "a traversal Location is refused live", "unexpected success")
    }

    // A redirect status with no Location must not masquerade as content. The
    // declared size is deliberately larger than the body, so the bad status —
    // not the byte cap — is the refusal that arrives.
    let orphan = Data("not-an-error-page".utf8)
    let noLoc = makeArtifact(url: "\(server.base)/no-loc.zip", size: orphan.count + 86,
                             sha: String(repeating: "0", count: 64))
    switch runBlocking({ try await UpdateDownloader.download(noLoc, to: destURL("noloc.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .badResponse(302), "a Location-less 302 is an HTTP failure, not a payload", "\(e)")
    case .failure(let e): check(false, "a Location-less 302 is an HTTP failure, not a payload", "\(e)")
    case .success: check(false, "a Location-less 302 is an HTTP failure, not a payload",
                         "unexpected success")
    }
    check(!FileManager.default.fileExists(atPath: destURL("noloc.zip").path),
          "the 302 body was never promoted to the destination")
}

// MARK: - [5] Size cap, status, integrity, and promotion

print("\n[5] the byte budget: tooLarge, HTTP failures, mismatched digest, promotion order")
do {
    let payload = Data("capped-payload\n".utf8)
    let payloadSHA = sha256(of: payload)
    server.serveData("/full.zip", payload)
    server.serveData("/big.zip", Data(repeating: 0x41, count: 4096), delayMicroseconds: 100)
    server.serveData("/gone.zip", Data("nope".utf8), status: 404)
    server.serveData("/wrong.zip", payload)  // digest deliberately mismatched
    server.serveData("/half.zip", Data(repeating: 0x42, count: 256), dropAfter: 8)

    // Oversized body: cancelled by the progress cap, nothing lands.
    let big = makeArtifact(url: "\(server.base)/big.zip", size: 16, sha: String(repeating: "0", count: 64))
    switch runBlocking({ try await UpdateDownloader.download(big, to: destURL("big.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .tooLarge(16), "the progress cap cancels past the signed byte count", "\(e)")
    case .failure(let e): check(false, "the progress cap cancels past the signed byte count", "\(e)")
    case .success: check(false, "the progress cap cancels past the signed byte count",
                         "unexpected success")
    }
    check(!FileManager.default.fileExists(atPath: destURL("big.zip").path),
          "an oversize refusal promoted nothing")

    // HTTP failure statuses promote nothing.
    let gone = makeArtifact(url: "\(server.base)/gone.zip", size: 4, sha: String(repeating: "0", count: 64))
    switch runBlocking({ try await UpdateDownloader.download(gone, to: destURL("gone.zip"),
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateDownloadError):
        check(e == .badResponse(404), "a 404 is surfaced as badResponse, not as content", "\(e)")
    case .failure(let e): check(false, "a 404 is surfaced as badResponse, not as content", "\(e)")
    case .success: check(false, "a 404 is surfaced as badResponse, not as content", "unexpected success")
    }

    // Mid-body transport failure surfaces as an error and nothing is promoted.
    let half = makeArtifact(url: "\(server.base)/half.zip", size: 256, sha: String(repeating: "0", count: 64))
    let halfResult = runBlocking {
        try await UpdateDownloader.download(half, to: destURL("half.zip"), allowLocalHTTP: true)
    }
    if case .success = halfResult {
        check(false, "a truncated transfer fails instead of verifying garbage", "unexpected success")
    } else {
        check(true, "a truncated transfer fails instead of verifying garbage")
    }
    check(!FileManager.default.fileExists(atPath: destURL("half.zip").path),
          "the truncated transfer promoted nothing")

    // Right size, wrong digest: the verify step is the promotion gate.
    let wrong = makeArtifact(url: "\(server.base)/wrong.zip", size: payload.count,
                             sha: String(repeating: "e", count: 64))
    let badDest = destURL("wrong.zip")
    switch runBlocking({ try await UpdateDownloader.download(wrong, to: badDest,
                                                             allowLocalHTTP: true) }) {
    case .failure(let e as UpdateVerificationError):
        if case .digestMismatch = e {
            check(true, "a matching-size wrong-digest artifact throws digestMismatch", "\(e)")
        } else {
            check(false, "a matching-size wrong-digest artifact throws digestMismatch", "\(e)")
        }
    case .failure(let e): check(false, "a matching-size wrong-digest artifact throws digestMismatch", "\(e)")
    case .success: check(false, "a matching-size wrong-digest artifact throws digestMismatch",
                         "unexpected success")
    }
    check(!FileManager.default.fileExists(atPath: badDest.path),
          "unverified bytes never reach the destination")
    check(FileManager.default.fileExists(atPath: badDest.appendingPathExtension("part").path),
          "the failed download keeps its staging residue under the .part name (pre-existing design)",
          "the next attempt must clear it, proven next")

    // The next download to the same destination consumes the stale .part and
    // succeeds, so both `try? FileManager.default.removeItem(at: staged)`
    // calls in `UpdateVerification.swift` execute here: the pre-flight clear at
    // the top of `UpdateDownloader.download(_:to:redirectHosts:)` and the
    // pre-move clear inside `BoundedDownload.urlSession(_:downloadTask:
    // didFinishDownloadingTo:)`. (Comment anchors rewritten 2026-11-28 with
    // symbol names instead of line numbers — the previous text cited ":340 and
    // :367", which stopped pointing at this path when the redirect policy
    // landed, and line numbers are exactly what rots.)
    //
    // Coverage honesty, measured the same day: the two clears are
    // belt-and-braces redundancy, not two independently required steps.
    // Deleting either one ALONE leaves this fixture green (mutations M13a and
    // M13c each still printed "PASS (83 checks)"), the other clear removes
    // the residue in time.
    // Deleting BOTH is what this section actually proves — the pre-move
    // `moveItem` then fails with NSCocoaError 516 / POSIX 17 "file exists" and
    // the download reports failure (mutation M13b was killed). So this section
    // pins the observable outcome (stale staging never blocks a good update,
    // and unverified bytes never reach the destination), not each individual
    // removeItem call.
    let stale = badDest.appendingPathExtension("part")
    let fixed = makeArtifact(url: "\(server.base)/full.zip", size: payload.count, sha: payloadSHA)
    switch runBlocking({ try await UpdateDownloader.download(fixed, to: badDest,
                                                             allowLocalHTTP: true) }) {
    case .success:
        check((try? Data(contentsOf: badDest)) == payload,
              "a clean download replaces the stale staging file and promotes exactly the signed bytes")
        check(!FileManager.default.fileExists(atPath: stale.path),
              "the staging name is consumed by the successful run")
    case .failure(let e):
        check(false, "a clean download replaces the stale staging file and promotes exactly the signed bytes",
              "\(e)")
        check(false, "the staging name is consumed by the successful run", "the download failed")
    }
}

// MARK: - [6] Presentation: untrusted URLs against the Persian sentence

print("\n[6] BidiSafe: the URL-bearing failure line stays one ordered run")
do {
    let evil = "https://upd.example/x\u{202E}p.zip?v=1"
    let clean = BidiSafe.sanitize(evil)
    check(!clean.contains("\u{202E}"), "sanitize removes the embedded RLO", clean)
    check(clean == "https://upd.example/xp.zip?v=1",
          "sanitize changes no visible character of the honest text", clean)
    for code: UInt32 in [0x202A, 0x202B, 0x202C, 0x202D, 0x202E, 0x2066, 0x2067,
                         0x2068, 0x2069, 0x200E, 0x200F, 0x206A, 0x206B, 0x206C,
                         0x206D, 0x206E, 0x206F] {
        let control = String(UnicodeScalar(code)!)
        if BidiSafe.sanitize("a\(control)b").contains(control) {
            check(false, "every explicit directional control is stripped",
                  String(format: "U+%04X survived", code))
        }
    }
    check(true, "all seventeen explicit directional controls are stripped")
    check(BidiSafe.sanitize("https://honest.example/a.zip") == "https://honest.example/a.zip",
          "an honest URL passes through byte-identical")

    let fa = PersianL10n.table.updateFailed
    let composed = String(format: fa, BidiSafe.untrusted(evil, language: .persian))
    check(!hasForeignControl(composed),
          "the composed Persian line carries no smuggled control", composed)
    check(countOccurrences(composed, "\u{2066}") == 1 && countOccurrences(composed, "\u{2069}") == 1
            && composed.range(of: "\u{2066}")!.lowerBound < composed.range(of: "\u{2069}")!.lowerBound,
          "the run is wrapped in exactly one balanced FSI…PDI pair", composed)
    check(composed.contains("\u{2066}https://upd.example/xp.zip?v=1\u{2069}"),
          "the sanitized URL sits whole between the isolates")
    check(unisolatedLatinCount(composed) == 0,
          "nothing Latin sits outside the isolation", "\(unisolatedLatinCount(composed)) bare characters")
    check(composed.hasPrefix(fa.split(separator: "%").first.map(String.init) ?? ""),
          "the Persian template stays in front, unmodified")

    // The early-close attempt: an attacker-supplied PDI must not be able to
    // end the isolation before the URL run is over.
    let sneaky = "https://e.example/a\u{2069}\u{202E}b.zip"
    let sneakyLine = String(format: fa, BidiSafe.untrusted(sneaky, language: .persian))
    check(countOccurrences(sneakyLine, "\u{2069}") == 1,
          "an embedded PDI cannot close the isolation early",
          "\(countOccurrences(sneakyLine, "\u{2069}")) PDIs in the line")
    check(!hasForeignControl(sneakyLine), "the sneaky line keeps no smuggled control either")

    // English keeps its paragraph direction; it gets no isolate but still no
    // smuggled control.
    let en = L10n.shared.updateFailed
    let enLine = String(format: en, BidiSafe.untrusted(evil, language: .english))
    check(!enLine.contains("\u{2066}") && !hasForeignControl(enLine),
          "English composes bare (no isolation) but never with a live control", enLine)

    // The same class at the other cited surface: a ModelStoreError.invalid
    // detail reaching the Model Manager verdict line.
    let modelDetail = ModelStoreError.invalid(
        "the download refused a redirect (host): evil\u{202E}.example/path").localizedDescription
    let verdict = BidiSafe.untrusted(modelDetail, language: .persian)
    check(!hasForeignControl(verdict) && countOccurrences(verdict, "\u{2066}") == 1
            && countOccurrences(verdict, "\u{2069}") == 1,
          "the verdict detail is presented sanitized and isolated")
    check(!verdict.contains("\u{202E}"), "no RLO survives into the verdict line")

    // The default-language path is what the view code actually calls; drive it
    // through the documented test override and restore afterwards.
    AppLanguage.languageOverride = .persian
    let viaDefault = BidiSafe.untrusted(evil)
    check(viaDefault.hasPrefix("\u{2066}") && viaDefault.hasSuffix("\u{2069}"),
          "under the Persian interface the default call isolates", viaDefault)
    AppLanguage.languageOverride = .english
    check(!BidiSafe.untrusted(evil).contains("\u{2066}"),
          "under the English interface the default call does not")
    AppLanguage.languageOverride = nil

    // The refusal errors themselves (the strings this flow actually shows) are
    // free of control characters they could not have asked for; only remote
    // data can carry them, which sanitize handles, but the fixed templates
    // must also round-trip unchanged.
    let fixed = UpdateDownloadError.tooManyRedirects(3).localizedDescription
    check(fixed.contains("3 redirects") && !hasForeignControl(fixed),
          "the budget message reads as written", fixed)
}

// MARK: - [7] The severity ceiling, pinned: the shipping build stays unreachable

print("\n[7] Info.plist: no feed is configured in the shipping build")
do {
    let root = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let plist = URL(fileURLWithPath: root).appendingPathComponent("Resources/Info.plist")
    if let data = try? Data(contentsOf: plist),
       let info = try? PropertyListSerialization.propertyList(from: data, format: nil) as? [String: Any] {
        let keys = info.keys.filter {
            $0.lowercased().contains("update") || $0.lowercased().contains("feed")
                || $0.lowercased().hasPrefix("RSUpdate")
        }
        check(keys.isEmpty, "Resources/Info.plist configures no update feed or redirect host",
              keys.joined(separator: ","))
        check(UpdateRedirectPolicy.feedURLs(from: info).isEmpty,
              "so feedURLs(from: the shipped plist) is empty and performCheck stops at its guard")
    } else {
        check(false, "the shipped Info.plist is readable for this guard",
              "RETOUCH_TESTS_ROOT missing or plist unreadable at \(plist.path)")
    }
}

// MARK: - [8] The session the update download actually runs under

print("\n[8] session construction: ephemeral isolation, asserted on the object")
do {
    // SEC-HYGIENE F-A, dated 2026-11-28. Before this section the update path's
    // session configuration was asserted nowhere: the `.ephemeral` literal was
    // readable in source but the suite never observed the object, so replacing
    // it with `.default` survived the whole run. Measured 2026-11-28 as control
    // K15: on the pre-section-[8] tree that flip printed "UPDATE NETWORK TESTS:
    // PASS (77 checks)" with exit 0; the same flip on this tree is mutation M15,
    // which exits 1 with five failures. These checks run against the session the
    // production factory actually returns, so they fail if that session ever
    // inherits process-wide redirect, cookie, or credential state.
    let a = UpdateDownloader.makeDownloadSession(delegate: SessionProbeDelegate())
    let b = UpdateDownloader.makeDownloadSession(delegate: SessionProbeDelegate())
    let cfg = a.configuration
    // Each check accepts both isolated readings on purpose: this Foundation
    // hands an ephemeral configuration private storages (measured:
    // `urlCache !== URLCache.shared`, non-nil), while the documented behavior
    // is `nil`. Either is isolated; `.default` matches the singletons and
    // fails all three.
    check(cfg.urlCache == nil || cfg.urlCache !== URLCache.shared,
          "the update session carries no process-wide URL cache")
    check(cfg.httpCookieStorage == nil || cfg.httpCookieStorage !== HTTPCookieStorage.shared,
          "the update session carries no process-wide cookie jar")
    check(cfg.urlCredentialStorage == nil
            || cfg.urlCredentialStorage !== URLCredentialStorage.shared,
          "the update session carries no process-wide credential store")
    check((cfg.urlCache == nil && b.configuration.urlCache == nil)
            || cfg.urlCache !== b.configuration.urlCache,
          "two update sessions share no cache object, so one attempt cannot answer the next")
    a.finishTasksAndInvalidate()
    b.finishTasksAndInvalidate()

    // And the factory is the only door: a change that reinstates an inline
    // `URLSession(configuration: …)` at the call site would otherwise keep
    // every check above green. The suite reads its own checkout here exactly
    // the way section [7] reads the shipped `Resources/Info.plist`.
    let root = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let src = URL(fileURLWithPath: root)
        .appendingPathComponent("Sources/RetouchStudio/Core/UpdateVerification.swift")
    if let data = try? Data(contentsOf: src),
       let text = String(data: data, encoding: .utf8) {
        let built = text.components(separatedBy: "URLSession(").count - 1
        let throughFactory = text.contains("configuration: .ephemeral, delegate: delegate")
            && text.contains("let session = makeDownloadSession(delegate: collector)")
        check(built == 1 && throughFactory,
              "UpdateVerification.swift constructs its download session only in the factory",
              "URLSession( count \(built), factory routed \(throughFactory)")
    } else {
        check(false, "UpdateVerification.swift is readable for the construction-site anchor",
              "RETOUCH_TESTS_ROOT missing or unreadable at \(src.path)")
    }
}

// F-C invariant, last so every section above has already reported its count.
// A skipped or duplicated check site now fails the suite on any machine instead
// of quietly changing the number on the PASS line.
check(checks == checksBeforeInvariant,
      "no check site was silently skipped (F-C)",
      "seen \(checks), expected \(checksBeforeInvariant) — update "
      + "checksBeforeInvariant and the ci.yml literal together, deliberately")

print("\n" + String(repeating: "-", count: 60))
server.stop()
try? FileManager.default.removeItem(at: workRoot)
if failures.isEmpty {
    print("UPDATE NETWORK TESTS: PASS (\(checks) checks)")
    exit(0)
} else {
    print("UPDATE NETWORK TESTS: FAIL (\(failures.count))")
    for failure in failures { print("   - \(failure)") }
    exit(1)
}
