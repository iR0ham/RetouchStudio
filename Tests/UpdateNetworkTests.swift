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
// Round 13 (sec-hygiene-r13-net, 2026-11-29) added the tier-truth sections
// [9]..[16] plus the `checkGate` helper, which contributes two checks per gate
// (a live-input witness and the refusal) so a gate cannot be turned into an
// unconditional pass without moving this number. Measured on the round-13 tree:
// the 82 sites below became 175, and the printed total is 176. Control K-HOLLOW (see the round 13 log) shows
// what the pin does and does not catch: replacing one whole `checkGate` call
// with a single `check(true, …)` exits 1, while swapping a `check` body for
// `check(true, …)` in place leaves the count untouched and is NOT caught — the
// per-site mutation log is what decides those cases.
//
// Round 13-N re-measured that boundary over all 32 mutation ids in
// /private/tmp/rs-254-logs/mutation-results.tsv. Every PRODUCTION mutation was
// caught; the only two `check(true, …)` hollowings that survived the invariant
// were K-HOLLOW-INLINE and K-INVARIANT, both of which edit this file, and the
// composite X-REORDER-HOLLOWED showed the blind spot was load-bearing: a real
// descriptor field-order change printed PASS with exit 0 once its only detecting
// site was hollowed. That is why the expected-bytes contract is asserted twice
// below, in section [13], and why this number moved 175 -> 176 (printed total
// 176 -> 177). A count invariant still cannot see a hollowed check, and this file
// does not claim otherwise; what it now guarantees is that hiding the
// field-order claim takes two coordinated edits instead of one.
//
// Round 14 (sec-hygiene-r13-net, TASK #256, 2026-11-30) added section [17], the
// signed-URL redaction gates the owner ordered on 2026-11-30: 93 checks over seven
// output sites — 9 feed probes x4, 4 redirect-downgrade hops x4, 3 downloader-
// admission probes x5, 2 cross-site agreement checks, 3 raw-payload error cases x3,
// the phase-string path x5, an off-policy host-binding refusal x4, and 6 checks on
// the `diagnosticText` funnel both catch sites share. Each routed site is asserted
// twice, on the value it handed the error and on the sentence a label would show,
// because the enum's own `errorDescription` bounds a second time: with only the
// render asserted, hollowing a throw site stays green (measured 2026-11-30, see
// /private/tmp/rs-256-evidence/mut/). The [3] credential site also moved from one
// pinned error string to two behaviour claims — a refusal that quotes no
// credentials, and a refusal that keeps the host and path — so its branch shape can
// no longer move the total. 176 + 93 + 1 = 270, printed total 177 -> 271. The ci.yml
// literal on this branch still reads 83 and is deliberately untouched here — Phase 4
// converges that literal once, and lowering this number to match it would delete
// evidence.
//
// Round 14-N (sec-hygiene-r13-net, TASK #256a, 2026-11-30) added section [18]: the
// cancellation gates the owner approved on 2026-11-30. 97 checks over seven driven
// installs (control, prepare, download gate, mid-transfer, after validation, during
// extraction, the commit boundary) plus the `stops` table, the `isCancellation`
// table, a `discardStaging` residue trap, the download layer's up-front stop, the
// two presentation lines, the `busy(for:)` table and the controller/flag pair. Each
// stopped-install case asserts the same five claims off the disk and the server, not
// off a phase string: no `.backup-` sibling or workspace survived, no journal survived,
// launch recovery reads "none", the installed bundle is byte-for-byte the fixture
// release that was there before the attempt, and the phase is `.cancelled` rather than
// `failed(…)`. The network scenarios are witnessed server-side (request count, bytes
// written, aborted socket) so a stubbed transport cannot pass them. Only the
// during-extraction case reads a clock, and it is bounded on both sides for that
// reason.
//
// 270 + 97 = 367. The value below is the executed number, not the arithmetic: this
// tree measured `seen 367, expected 270` in its own run (log
// /private/tmp/rs-256a-evidence/01-suite-worktree.log, line 610), so the printed total
// moves 271 -> 368. The ci.yml literal still reads 83; it was already stale at
// `136948af` (which prints 271) and is out of scope for this task — see the note above
// about Phase 4 converging it once.
//
// 367 + 24 = 391 (TASK #269, round 14, dated 2026-11-30). Section [19] adds twenty-four
// sites: five that reach `discardStaging`'s post-removal re-check (gate B, previously a
// witness-free guard) through a `FileManager` whose removal succeeds yet leaves the tree,
// six that drive both `swapFailed` rename branches, four that lock the byte cap ahead of
// the cancellation consultation in `didWriteData`, and nine that commit the
// re-startability claims an acceptance probe once made and no check held. The executed
// number is 391 (log /tmp/r14-269/logs/with19b.log), so the printed total moves
// 368 -> 392. The ci.yml literal is still 83 and stays there: converging it is task #264's
// scope, deliberately untouched here.
//
// 391 + 21 = 391…412 (TASK R17-E1, dated 2026-12-01). Section [20] adds twenty-one sites: four
// drive the bounded child-reap seam (three scripted children plus one real /bin/sh that has
// already installed its TERM trap, killed by the escalation and not by the first signal), four
// pin what the seam's `.survived` answer is *acted on* by — the refusal sentence, the reused
// error case, and the two outcomes that must raise nothing, four anchor the wait shape and the
// funnel-routed constructors in their own files, eight put a signed URL into the payload both
// `swapFailed` branches emit and check the tree they leave, and one records the funnel's `"://"`
// precondition as an open boundary rather than widening it.
// The arithmetic above is not the evidence: the run that added the last four gates reported the
// gap itself -- `seen 412, expected 408` (log
// /private/tmp/rs-r17e1/logs/r17-e1-unit-20d.log, line 461), which is the invariant below doing
// its job on my own edit -- and the re-pinned run then printed `PASS (413 checks)`. So the printed
// total moves 392 -> 413 and the ci.yml literal is re-pinned to 413 in this same commit, unlike
// the two notes above, each of which left 83 for task #264 to converge.
//
// Intentionally adding or removing a check site? Change this number AND the
// 'UPDATE NETWORK TESTS: PASS (N checks)' literal in .github/workflows/ci.yml
// in the same commit, then re-run the suite and prove the pin against its own
// log. The number below is the count BEFORE the invariant check itself runs,
// so the printed total is this value + 1.
//
// 412 + 2 = 414 (TASK R18-C, handoff H7, dated 2026-12-01, count corrected by H3 below). Two reap
// gates witness the deadline constants that were prose-only before this commit — gate 9 asserts
// 900 s / 60 s / 0.02 s as values, gate 10 asserts each is wired to exactly one call site — and one
// site of the pair lives in the source-anchor block, where `verificationLines` is already in scope.
// No Sources/** file changed: the bounds themselves are asserted as today's measured behaviour, not
// retuned. What the original note got wrong is the arithmetic: it declared three new sites, and only
// two exist.
//
// 414 + 6 = 420 (TASK R18-C, handoff H3, same round). The redaction shape table adds three controls
// and two boundary rows, and the source-anchor block adds the scheme-gate precondition they rest on.
// The printed total is therefore 421 and the ci.yml literal is re-pinned to 421 in this same commit.
// Deliberately excluded: the `@`-in-path shape, which is measured but not asserted because both of
// its possible outcomes are owner decisions — see the table's preamble.
//
// The correction this second note exists for: 415, and the printed 416 it implied, were never
// executed. `./Tests/run.sh` at the base head stopped at unit 8 (`RUNTIME V2 TESTS: FAIL (4)` —
// "set RETOUCH_WORKER_PYTHON or create worker/.venv"), so UPDATE NETWORK, unit 13, never ran after
// the H7 gates were added, and the number was carried forward as an inference. Executing the suite
// here — `/private/tmp/rs-114fix/venv/bin/python3` as the worker interpreter, five of the six H3
// sites present — printed `seen 419, expected 420` and a ✓ for each of those five. So the tree at
// `720dbf6` held 419 − 5 = 414 sites against a pin of 415, and H7's claim overcounted by one. The
// F-C invariant, which is the mechanism built to catch precisely this, did catch it; what it could
// not catch was that nobody had run the suite. 420 is measured on this tree, 421 is what the PASS
// line prints, and the ci.yml needle moves 416 → 421 because 416 was the inherited unexecuted
// figure. Recorded here rather than corrected silently: an unmeasured pin is exactly how a green
// suite and a red CI step end up one check apart.
//
// 421 + 1 = 422 (TASK R18-C, handoff L3, dated 2026-12-01). One further row joins the redaction shape table:
// a scheme-less token that carries userinfo, sitting beside a scheme-bearing token in the same sentence. It is
// a boundary row, not a control -- it records that the funnel gates per token on `://`, so widening that gate
// to any `//` authority is an owner decision on the same footing as L1 and L2. The `@`-in-path shape stays
// measured-and-unasserted for the reason written into the table's preamble: `UpdateVerification.swift:622`
// refuses any rebuilt location holding `@`, so the credential cannot leak but the actionable path is lost too,
// and both possible outcomes are owner decisions. Nothing in Sources/** changed for this row.
// Executed, not inferred: the invariant printed `seen 421, expected 421` and the unit printed
// `UPDATE NETWORK TESTS: PASS (422 checks)` (logs/r18-c-runsh-full.log:4715 and :4718), so the ci.yml literal
// moves 421 -> 422 in this same commit.
//
// 421 + 4 = 425 (TASK R18-F, MF-1, dated 2026-12-01). Four sites for the swap outcome no block
// reached before: the staged→current promotion fails AND the rollback that follows it fails too.
// `FailingRenameManager` could only fail one numbered rename, so the nested case was unreachable
// and the shipped code's unconditional `removeItem(at: journalURL)` after a failed restore went
// unwitnessed. Measured on the unmodified source first (r18-f-logs/mf1-red.log:475 printed
// `seen 425, expected 421`, and all four new lines were ✗ with `journal=false` and
// `recovery=none installed=<no readable bundle>`); the source fix in the same commit makes them ✓.
// No funnel site moved: the new refusal reuses `restoreFailed`, already thrown by `recover`, so the
// routed-site anchor below still counts three.
//
// 425 + 5 = 430 (TASK R18-F, MF-4, dated 2026-12-01). Five sites for the journal's own
// versioning and flush discipline: the encoded record carries `version`, a legacy keyless journal
// on a real tree still recovers, a journal from a future writer is refused *and kept*, the flush
// sits between the write and the first rename, and `UpdateJournal` declares the field instead of
// relying on a key that happens to be in the JSON. Four of the five printed ✗ against the
// unmodified source (r18-f-logs/red-mf148-base.log, the same run that carries the MF-1 and MF-8
// pre-fix rows) before the version field and `makeDurable` existed; the fifth is the legacy
// keyless-journal control, which passes before and after on purpose, because its only job is to
// fail the day a missing version key stops meaning version 1.
//
// 430 + 5 = 435 (TASK R18-F, MF-8, dated 2026-12-01). Five sites for the two `unpack` refusals
// that interpolate plist values: credentials gone from the payload and the panel text, the host
// still named, the version branch's query gone, an ordinary mismatch byte-identical to the pre-fix
// sentence, and the construction-site count. These are payload checks, not `unpack` behaviour
// checks: no new refusal, no new failure class, no reworded existing one — which is exactly what
// site (c) is there to prove.
let checksBeforeInvariant = 435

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
        // no PASS literal for `ci.yml:294` to find.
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
        var headers: [String: String]
    }

    let port: UInt16
    private let listenFD: Int32
    private let lock = NSLock()
    private var routes: [String: Route] = [:]
    private var requestCount = 0
    private var requestedPaths: [String] = []
    /// Bytes the socket actually accepted per path, and whether a write to that
    /// path failed. A client that stops mid-transfer shows up here as a short
    /// count; a client that reads everything and only then refuses does not.
    private var writtenBytes: [String: Int] = [:]
    private var abortedPaths: Set<String> = []
    /// Paths whose request carried a `Range:` header, plus the running total. Added for
    /// section [19]: the re-startability claim is only worth anything if a retry is a
    /// fresh full GET rather than a resume from a stale offset, and the only way to know
    /// that is to look at the request line the server actually received. Recording it
    /// changes nothing about what the fixture answers — the tier never sends the header,
    /// and no response here honours one.
    private var rangePaths: Set<String> = []
    private var rangeCount = 0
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
                   location: String? = nil, headers: [String: String] = [:]) {
        lock.lock()
        routes[path] = Route(body: body, status: status,
                             delayMicroseconds: delayMicroseconds,
                             dropAfter: dropAfter, location: location, headers: headers)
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

    func bytesWritten(to path: String) -> Int {
        lock.lock(); defer { lock.unlock() }
        return writtenBytes[path] ?? -1
    }

    func sawAbort(_ path: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        return abortedPaths.contains(path)
    }

    /// True when any request for `path` arrived with a `Range:` header.
    func sawRangeHeader(_ path: String) -> Bool {
        lock.lock(); defer { lock.unlock() }
        return rangePaths.contains(path)
    }

    /// How many requests in this run carried a `Range:` header at all.
    var rangeRequests: Int {
        lock.lock(); defer { lock.unlock() }
        return rangeCount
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
        // Header names are case-insensitive on the wire, so the scan lowercases the
        // field name only. Nothing else about the request is interpreted.
        let ranged = head.split(separator: "\r\n").dropFirst()
            .contains { $0.lowercased().hasPrefix("range:") }
        lock.lock()
        requestCount += 1
        requestedPaths.append(path)
        if ranged { rangePaths.insert(path); rangeCount += 1 }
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
        for (name, value) in route.headers { header += "\(name): \(value)\r\n" }
        header += "Connection: close\r\nContent-Type: application/octet-stream\r\n\r\n"
        writeAll(client, Data(header.utf8))
        if let drop = route.dropAfter {
            let sent = writeAll(client, route.body.prefix(drop))
            noteWrite(path: path, written: sent, complete: false)
            return
        }
        // The throttled fixture is deliberately one write per byte: the byte-budget
        // checks need many `didWriteData` callbacks. An unthrottled body goes out in
        // one call so a multi-megabyte route costs one syscall instead of millions,
        // and so the write that fails after a client cancels is the observable that
        // the client stopped early.
        if route.delayMicroseconds > 0 {
            var sent = 0
            for byte in route.body {
                if writeAll(client, Data([byte])) != 1 {
                    noteWrite(path: path, written: sent, complete: false)
                    return
                }
                sent += 1
                usleep(route.delayMicroseconds)
            }
            noteWrite(path: path, written: sent, complete: true)
        } else {
            let sent = writeAll(client, route.body)
            noteWrite(path: path, written: sent, complete: sent == route.body.count)
        }
    }

    private func noteWrite(path: String, written: Int, complete: Bool) {
        lock.lock()
        writtenBytes[path, default: 0] += written
        if !complete { abortedPaths.insert(path) }
        lock.unlock()
    }

    /// Returns the number of bytes the socket accepted. A client that cancels
    /// mid-transfer makes the next write fail, so the short count is the signal
    /// that the refusal happened during the body, not after it.
    @discardableResult
    private func writeAll(_ client: Int32, _ data: Data) -> Int {
        guard !data.isEmpty else { return 0 }
        var written = 0
        data.withUnsafeBytes { raw in
            let base = raw.baseAddress!
            while written < raw.count {
                let step = Darwin.write(client, base.advanced(by: written), raw.count - written)
                if step <= 0 { return }
                written += step
            }
        }
        return written
    }
}

func makeArtifact(url: String, size: Int, sha: String) -> UpdateArtifact {
    UpdateArtifact(platform: "macos", architecture: "arm64", format: "zip",
                   url: url, size: size, sha256: sha, signature: "unused-in-downloader")
}

// MARK: - Gate helpers for sections [9]-[15]
//
// Round 13's complaint about this tier was that it proved code *ran*, not that
// code *decided*. Two rules follow from that, and both are mechanical:
//
// 1. Every new assertion here is driven through a shipped production function —
//    `UpdateController.checkOutcome`, `UpdateController.installAdmission`,
//    `UpdateController.fetch`, `UpdateDownloader.download`,
//    `UpdateRedirectPolicy.decision`, `UpdateStatusLine.text`,
//    `UpdateInstaller.recover`, `UpdatePolicy.descriptor` — never through a copy
//    of the production logic written inside the test. Deleting or neutering a
//    gate therefore changes a value these helpers return, and the check goes
//    red. Nothing here greps a name out of a source file and calls that a
//    decision.
// 2. A gate is asserted as a pair (`checkGate`): the witness half proves the
//    input reached the gate on an otherwise-acceptable path, and the refusal
//    half proves the gate refused it. Without the witness half, an input that
//    never got that far would keep the refusal half vacuously true. Emitting a
//    fixed two checks per gate also means a hollowed `check(true, …)` standing in
//    for a whole pair moves the executed count the F-C invariant protects, so the
//    substitution is caught rather than counted as coverage.

/// One security gate, decided twice.
func checkGate(accepted witness: Bool, _ witnessLabel: String,
               refused: Bool, _ refusalLabel: String,
               detail: String = "") {
    check(witness, witnessLabel, detail)
    check(refused, refusalLabel, detail)
}

let hostArch = onMain { UpdateController.architecture }
let notSignedMessage = "The update manifest is not signed by the release key."

/// Enter the MainActor-bound part of the update flow from top-level code. The
/// statements of this file run on the main thread, so the assumption holds; the
/// work is synchronous, so nothing is queued behind a suspension that the blocked
/// main actor could never service (which is why `runBlocking` and this are
/// different tools: `runBlocking` is for the detached async network work, this is
/// for `UpdateController`'s own synchronous state machine).
func onMain<T>(_ body: @MainActor () -> T) -> T {
    MainActor.assumeIsolated(body)
}

/// Drain the main actor until `settled` says it is done, or the deadline passes.
/// `check()` and `performInstall(_:)` hand their work to `Task`s on the main actor,
/// so waiting for them with a semaphore would deadlock the actor that has to run
/// them — the shape of bug `runBlocking` exists to avoid, inverted. Pumping the
/// runloop is what the app does while the same work is in flight. Returns false on
/// timeout, which callers report as a failed check rather than as a verdict.
@MainActor func pump(until timeout: TimeInterval = 10, _ settled: () -> Bool) -> Bool {
    let deadline = Date().addingTimeInterval(timeout)
    while Date() < deadline {
        if settled() { return true }
        RunLoop.current.run(until: Date().addingTimeInterval(0.02))
    }
    return settled()
}

/// Drive the shipped check pipeline. It cannot throw — every failure becomes a
/// phase — so `nil` means the production function changed shape and the caller
/// reports it as its own refusal rather than calling `check` from here (which
/// would move the pinned count depending on which branch ran).
func outcomeOf(feeds: [URL], version: String = "1.0.0", build: Int = 0,
               platform: String = UpdatePolicy.macOS, arch: String = hostArch,
               system: String = "14.0", hosts: [String]? = [],
               allowLocal: Bool = false) -> UpdateController.Phase? {
    switch runBlocking({
        await UpdateController.checkOutcome(feeds: feeds, currentVersion: version,
                                           currentBuild: build, platform: platform,
                                           architecture: arch, systemVersion: system,
                                           redirectHosts: hosts, allowLocalHTTP: allowLocal)
    }) {
    case .success(let phase): return phase
    case .failure: return nil
    }
}

func describe(_ phase: UpdateController.Phase?) -> String {
    guard let phase else { return "the check pipeline threw instead of deciding" }
    switch phase {
    case .idle: return "idle"
    case .checking: return "checking"
    case .upToDate(let v): return "upToDate(\(v))"
    case .incompatible(let r): return "incompatible(\(r))"
    case .available(let plan): return "available(\(plan.release.version), sig \(plan.artifact.signature.prefix(8))…)"
    case .failed(let m): return "failed(\(m))"
    case .downloading(let v): return "downloading(\(v))"
    case .readyToRelaunch(let v): return "readyToRelaunch(\(v))"
    case .cancelled: return "cancelled"
    }
}

/// The plan the shipped policy builds for an artifact, with the exact descriptor
/// bytes an Ed25519 signature has to cover. `UpdatePlan` has no public initializer
/// on purpose, so the only way to get one — the way production gets one — is to
/// let `UpdatePolicy.evaluate` decide, which also makes this the witness that an
/// input below really did reach the signature gate.
func planFor(_ artifact: UpdateArtifact, arch: String? = nil) -> UpdatePlan? {
    let decision = UpdatePolicy.evaluate(
        manifest: UpdateManifest(releases: [UpdateRelease(version: "9.9.9", build: 999,
                                                          artifacts: [artifact])]),
        currentVersion: "1.0.0", currentBuild: 0, platform: UpdatePolicy.macOS,
        architecture: arch ?? hostArch, systemVersion: "14.0")
    if case .available(let plan) = decision { return plan }
    return nil
}

/// A throwaway Ed25519 key. The release private key is not in this repository by
/// design (Docs/UPDATE_SYSTEM.md), so no test can produce a signature the shipped
/// anchor accepts; the checks below assert the refusal that follows from that, and
/// use this key to prove the inputs are otherwise well-formed.
let gateKey = Curve25519.Signing.PrivateKey()
let gatePublicKey = gateKey.publicKey.rawRepresentation.base64EncodedString()

func sign(_ text: String) -> String {
    (try? gateKey.signature(for: Data(text.utf8)))?.base64EncodedString() ?? ""
}

func gateRelease(version: String = "9.9.9", build: Int = 999) -> UpdateRelease {
    UpdateRelease(version: version, build: build, artifacts: [])
}

func gateArtifact(url: String = "https://release.example/RetouchStudio-9.9.9.zip",
                  size: Int = 12,
                  sha: String = String(repeating: "a", count: 64),
                  signature: String = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=",
                  arch: String? = nil,
                  platform: String = UpdatePolicy.macOS) -> UpdateArtifact {
    UpdateArtifact(platform: platform, architecture: arch ?? hostArch,
                   format: UpdatePolicy.zip, url: url, size: size, sha256: sha,
                   signature: signature)
}

func feedURL(_ path: String) -> URL { URL(string: "\(server.base)\(path)")! }

/// A JSON string literal. No escaping is needed for the values used below except
/// the deliberate newline-injection case, which passes `"a\\nb"` in already.
func jstr(_ text: String) -> String { "\"\(text)\"" }

/// An `UpdateArtifact` rendered as a JSON object, with fields added, replaced or
/// omitted so the parser-level cases in section [13] can hand the decoder shapes
/// an encoder would never produce (duplicate keys, unknown keys, wrong types).
func jsonFields(_ artifact: UpdateArtifact, replace: [String: String] = [:],
                extra: [String] = [], omit: Set<String> = []) -> String {
    var pairs: [String: String] = [
        "platform": jstr(artifact.platform),
        "architecture": jstr(artifact.architecture),
        "format": jstr(artifact.format),
        "url": jstr(artifact.url),
        "size": String(artifact.size),
        "sha256": jstr(artifact.sha256),
        "signature": jstr(artifact.signature),
    ]
    for key in omit { pairs[key] = nil }
    for (key, value) in replace { pairs[key] = value }
    let ordered = ["platform", "architecture", "format", "url", "size", "sha256", "signature"]
        .compactMap { key in pairs[key].map { "\"\(key)\":\($0)" } }
    return "{" + (ordered + extra).joined(separator: ",") + "}"
}

/// A whole manifest document carrying the given artifact objects as raw JSON.
func manifestDocument(_ artifacts: [String], schema: String = "1",
                      channel: String = "\"stable\"",
                      release: String = "\"version\":\"9.9.9\",\"build\":999",
                      topExtra: [String] = []) -> Data {
    let prefix = topExtra.isEmpty ? "" : topExtra.joined(separator: ",") + ","
    let body = "{\"schema\":\(schema),\"channel\":\(channel),\"releases\":[{"
        + release + ",\"artifacts\":[" + artifacts.joined(separator: ",") + "]}]}"
    return Data((prefix + body).utf8)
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
    let credsText: String
    switch runBlocking({ try await UpdateDownloader.download(userPass, to: destURL("creds")) }) {
    case .failure(let e as UpdateDownloadError): credsText = e.localizedDescription
    case .failure(let e): credsText = "unexpected error type \(e)"
    case .success: credsText = "unexpected success"
    }
    // This site's expectation read `e == .insecureURL("https://u:p@update.example/a.zip")`
    // until 2026-11-30: it pinned the refusal quoting back the credentials it had
    // just refused. The owner decision on TASK #256 retired that shape, so the claim
    // is now that the credentials are gone from the text while the host and path an
    // operator needs are still in it. The refusal itself is unchanged: same case,
    // same reason, no socket. Two checks on every branch, so which branch ran cannot
    // move the count the F-C invariant protects.
    check(credsText == "The update URL is not HTTPS: https://update.example/a.zip",
          "credentials in the artifact URL are refused, and are not quoted back", credsText)
    check(!credsText.contains("u:p") && !credsText.contains("@"),
          "and the refusal carries no userinfo in any form", credsText)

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

// MARK: - [9] The offer path: what makes an update acceptable is the release key

print("\n[9] checkOutcome: an accepted plan is still refused without the release key")
do {
    let release = gateRelease()
    let honest = gateArtifact()
    let descriptor = UpdatePolicy.descriptor(release: release, artifact: honest)

    // The witness that these refusals come from the signature gate and not from
    // an earlier one: the same artifact, same URL, same hash, reaches
    // `UpdatePolicy`'s `.available` with the descriptor the gate reads.
    func reachesTheGate(_ artifact: UpdateArtifact, _ expected: String) -> Bool {
        let decision = UpdatePolicy.evaluate(
            manifest: UpdateManifest(releases: [UpdateRelease(version: release.version,
                                                              build: release.build,
                                                              artifacts: [artifact])]),
            currentVersion: "1.0.0", currentBuild: 0, platform: UpdatePolicy.macOS,
            architecture: hostArch, systemVersion: "14.0")
        if case .available(let plan) = decision { return plan.descriptor == expected }
        return false
    }

    // (a) A genuine Ed25519 signature over exactly the descriptor bytes, made by a
    //     key that is not the release key. This is the substituted-anchor case:
    //     widening the call site's trusted key, or accepting a key the manifest
    //     declares, turns this refusal into an offer.
    let foreign = gateArtifact(signature: sign(descriptor))
    server.serveData("/feed-foreign.json", manifestDocument([jsonFields(foreign)]))
    let foreignRefused = outcomeOf(feeds: [feedURL("/feed-foreign.json")], allowLocal: true)
    checkGate(accepted: reachesTheGate(foreign, descriptor),
              "the foreign-key plan reaches the signature gate",
              refused: foreignRefused == .failed(notSignedMessage),
              "checkOutcome refuses it, because the anchor is UpdateSignature.releasePublicKey",
              detail: describe(foreignRefused))

    // (b) An unreadable signature.
    let garbage = gateArtifact(signature: "not base64 at all")
    server.serveData("/feed-garbage.json", manifestDocument([jsonFields(garbage)]))
    let garbageRefused = outcomeOf(feeds: [feedURL("/feed-garbage.json")], allowLocal: true)
    checkGate(accepted: reachesTheGate(garbage, descriptor),
              "a malformed signature field still reaches the gate, so nothing is skipped earlier",
              refused: garbageRefused == .failed(notSignedMessage),
              "and the gate refuses it", detail: describe(garbageRefused))

    // (c) A signature that is real, but over a different artifact's bytes: the
    //     descriptor for the honest URL transplanted onto a hostile one. The plan
    //     the policy builds is the hostile one, so only the signed bytes matter.
    let stolen = gateArtifact(url: "https://evil.example/RetouchStudio-9.9.9.zip")
    let transplanted = gateArtifact(url: "https://evil.example/RetouchStudio-9.9.9.zip",
                                    signature: sign(descriptor))
    server.serveData("/feed-transplant.json", manifestDocument([jsonFields(transplanted)]))
    let transplantRefused = outcomeOf(feeds: [feedURL("/feed-transplant.json")], allowLocal: true)
    checkGate(accepted: reachesTheGate(transplanted, UpdatePolicy.descriptor(release: release,
                                                                           artifact: stolen)),
              "the transplanted plan reaches the gate with its own descriptor",
              refused: transplantRefused == .failed(notSignedMessage),
              "a signature over another artifact's descriptor buys nothing",
              detail: describe(transplantRefused))

    // (d) A missing signature never becomes a plan at all — the policy's own
    //     `!signature.isEmpty` clause is what stops it, so the absence is refused
    //     one gate earlier rather than reaching `verify` with an empty string.
    let absent = gateArtifact(signature: "")
    server.serveData("/feed-absent.json", manifestDocument([jsonFields(absent)]))
    let absentOutcome = outcomeOf(feeds: [feedURL("/feed-absent.json")], allowLocal: true)
    check(!{ if case .available = absentOutcome { return true }; return false }(),
          "an unsigned artifact is never offered, absent signature included",
          describe(absentOutcome))

    // (e) The gate runs for every feed that gets this far, not just the first: a
    //     dead mirror is skipped and the live mirror is still signature-checked.
    let bothRefused = outcomeOf(feeds: [feedURL("/missing-feed.json"),
                                        feedURL("/feed-foreign.json")], allowLocal: true)
    check(bothRefused == .failed(notSignedMessage),
          "a 404 mirror falls through to the next feed, whose signature is still verified",
          describe(bothRefused))
    check(server.paths().contains("/feed-foreign.json"),
          "and the fall-through really did dial the second feed")

    // (f) An empty feed list stops before any socket, with the localized message.
    let before = server.count()
    let noFeeds = outcomeOf(feeds: [])
    check(noFeeds == .failed(L10n.current.updateFeedMissing) && server.count() == before,
          "no configured feed means no request and the updateFeedMissing refusal",
          "\(describe(noFeeds)) / +\(server.count() - before) requests")

    // (g) The trust anchor itself, on the object the call site reads: the shipped
    //     key is a 32-byte Ed25519 public key, and it verifies no foreign
    //     signature over the very descriptor the gate passes to it.
    let anchorIsReleaseKey = UpdateSignature.verify(descriptor: descriptor,
                                                    signatureBase64: sign(descriptor))
    check(Data(base64Encoded: UpdateSignature.releasePublicKey)?.count == 32
            && !anchorIsReleaseKey,
          "the default anchor is the 32-byte release key and it rejects the foreign signature",
          "verify(default anchor) = \(anchorIsReleaseKey)")
}

// MARK: - [10] The consume path: no byte is staged before the gates pass

print("\n[10] installAdmission and the downloader's signed-size/digest check")
do {
    let release = gateRelease()
    let descriptor = UpdatePolicy.descriptor(release: release, artifact: gateArtifact())
    let foreign = gateArtifact(signature: sign(descriptor))

    func admit(_ plan: UpdatePlan, parent: URL) -> String {
        do {
            try UpdateController.installAdmission(plan, stagingParent: parent)
            return "admitted"
        } catch {
            return error.localizedDescription
        }
    }

    let parent = workRoot.appendingPathComponent("staging-\(UUID().uuidString)", isDirectory: true)
    try! FileManager.default.createDirectory(at: parent, withIntermediateDirectories: true)
    // `nil` here would mean the fixture stopped reaching the gate at all, which is
    // reported as a failed check rather than as an early `return` from the suite.
    let admission = planFor(foreign).map { admit($0, parent: parent) } ?? "no plan reached the gate"
    checkGate(accepted: UpdateSignature.verify(descriptor: descriptor,
                                               signatureBase64: foreign.signature,
                                               publicKeyBase64: gatePublicKey),
              "the install input carries a signature a real Ed25519 key made",
              refused: admission == "The update archive could not be unpacked: the artifact signature no longer verifies",
              "installAdmission refuses to stage it under the release key",
              detail: admission)
    check((try? FileManager.default.contentsOfDirectory(atPath: parent.path))?.isEmpty == true,
          "and a refused plan leaves no staging directory behind",
          ((try? FileManager.default.contentsOfDirectory(atPath: parent.path)) ?? []).joined(separator: ","))

    let readOnly = workRoot.appendingPathComponent("locked-\(UUID().uuidString)", isDirectory: true)
    try! FileManager.default.createDirectory(at: readOnly, withIntermediateDirectories: true)
    try! FileManager.default.setAttributes([.posixPermissions: 0o555], ofItemAtPath: readOnly.path)
    let locked = planFor(foreign).map { admit($0, parent: readOnly) } ?? "no plan reached the gate"
    check(locked == "\(readOnly.path) is not writable; move the application somewhere writable or install it manually.",
          "an unwritable parent is refused before the signature is even read", locked)
    try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: readOnly.path)

    // The payload gate that the downloader actually runs: size first, then digest.
    let signedBytes = Data("gate-bytes-16xy!".utf8)   // exactly 16 bytes
    let signedSHA = sha256(of: signedBytes)
    server.serveData("/gate-payload.zip", signedBytes)
    let wrongSize = makeArtifact(url: "\(server.base)/gate-payload.zip", size: 99, sha: signedSHA)
    let sizeOutcome = runBlocking {
        try await UpdateDownloader.download(wrongSize, to: destURL("gate-wrongsize.zip"),
                                            allowLocalHTTP: true)
    }
    var sizeError = ""
    if case .failure(let e as UpdateVerificationError) = sizeOutcome { sizeError = e.localizedDescription }
    else if case .failure(let e) = sizeOutcome { sizeError = "wrong error: \(e)" }
    else { sizeError = "unexpected success" }
    check(sizeError == "The downloaded update is 16 bytes; the signed manifest says 99."
            && !FileManager.default.fileExists(atPath: destURL("gate-wrongsize.zip").path),
          "a payload that is not the signed size is never promoted", sizeError)

    // Positive control for the same call site: the honest size and digest does get
    // promoted, so the refusal above cannot be earned by a broken fixture.
    let goodSize = makeArtifact(url: "\(server.base)/gate-payload.zip",
                                size: signedBytes.count, sha: signedSHA)
    let goodOutcome = runBlocking {
        try await UpdateDownloader.download(goodSize, to: destURL("gate-good.zip"),
                                            allowLocalHTTP: true)
    }
    check(caseSuccess(goodOutcome) && (try? Data(contentsOf: destURL("gate-good.zip"))) == signedBytes,
          "the signed size and digest together are what the file check accepts",
          caseSuccess(goodOutcome) ? "promoted" : "refused")

    let wrongDigest = makeArtifact(url: "\(server.base)/gate-payload.zip", size: signedBytes.count,
                                   sha: String(repeating: "b", count: 64))
    let digestOutcome = runBlocking {
        try await UpdateDownloader.download(wrongDigest, to: destURL("gate-wrongdigest.zip"),
                                            allowLocalHTTP: true)
    }
    var digestError = ""
    if case .failure(let e as UpdateVerificationError) = digestOutcome { digestError = e.localizedDescription }
    else if case .failure(let e) = digestOutcome { digestError = "wrong error: \(e)" }
    else { digestError = "unexpected success" }
    check(digestError.hasPrefix("The downloaded update hashes to ")
            && !FileManager.default.fileExists(atPath: destURL("gate-wrongdigest.zip").path),
          "the right size with the wrong hash is refused and not promoted", digestError)
}

/// `runBlocking` hands back `Result<T, Error>`; the download suites need to know
/// whether it succeeded without switching on it four times.
func caseSuccess<T>(_ result: Result<T, Error>) -> Bool {
    if case .success = result { return true }
    return false
}

// MARK: - [11] The redirect whitelist: its members, and that they are enforced

print("\n[11] UpdateRedirectPolicy.redirectStatuses: the follow set, pinned and exercised")
do {
    let documented: [Int] = [301, 302, 303, 307, 308]
    check(UpdateRedirectPolicy.redirectStatuses == documented,
          "redirectStatuses is exactly the five documented statuses",
          "\(UpdateRedirectPolicy.redirectStatuses)")

    let base = URL(string: "https://release.example/a.zip")!
    for status in documented {
        let hop = UpdateRedirectPolicy.decision(statusCode: status, location: "/b.zip",
                                                responseURL: base, initialHost: "release.example",
                                                hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
        if case .follow(let target) = hop {
            check(target.absoluteString == "https://release.example/b.zip",
                  "HTTP \(status) is on the list, so its own-host hop is admitted", "\(hop)")
        } else {
            check(false, "HTTP \(status) is on the list, so its own-host hop is admitted", "\(hop)")
        }
    }
    // The complement. Every one of these carries a Location in the wild (300 offers
    // alternatives, 304 has a cached body, 305 names a proxy, 306/309 are reserved
    // and historically were redirects), and URLSession would happily follow some of
    // them on its own. Adding any of them to `redirectStatuses` flips its row.
    for status in [300, 304, 305, 306, 309] {
        let hop = UpdateRedirectPolicy.decision(statusCode: status, location: "/b.zip",
                                                responseURL: base, initialHost: "release.example",
                                                hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
        check(hop == .refuse(.redirectOffPolicy("HTTP \(status) is not a redirect this client follows")),
              "HTTP \(status) is off the list, so its Location is refused rather than followed",
              "\(hop)")
    }

    // Live, on the payload path: an off-list status that arrives with a Location
    // must never reach the target, which is the observable that the whitelist is
    // what the transfer consults and not a table kept for documentation.
    let body = Data("status-whitelist-payload\n".utf8)
    let bodySHA = sha256(of: body)
    server.serveData("/status-target.zip", body)
    for status in [300, 305] {
        let from = "/status-\(status).zip"
        server.redirect(from, to: "\(server.base)/status-target.zip", status: status)
        let outcome = runBlocking {
            try await UpdateDownloader.download(
                makeArtifact(url: "\(server.base)\(from)", size: body.count, sha: bodySHA),
                to: destURL("status-\(status).zip"), allowLocalHTTP: true)
        }
        check(!caseSuccess(outcome) && !server.paths().contains("/status-target.zip")
                && !FileManager.default.fileExists(atPath: destURL("status-\(status).zip").path),
              "a live HTTP \(status) carrying a Location is refused and its target never fetched")
    }

    // And one that is on the list, live, on the same server: the refusal above is
    // only meaningful if an admitted status does get followed and delivered.
    server.serveData("/status-301-target.zip", body)
    server.redirect("/status-301.zip", to: "\(server.base)/status-301-target.zip", status: 301)
    let followed = runBlocking {
        try await UpdateDownloader.download(
            makeArtifact(url: "\(server.base)/status-301.zip", size: body.count, sha: bodySHA),
            to: destURL("status-301.zip"), allowLocalHTTP: true)
    }
    check(caseSuccess(followed) && (try? Data(contentsOf: destURL("status-301.zip"))) == body,
          "an on-list HTTP 301 is followed and its bytes delivered",
          caseSuccess(followed) ? "delivered" : "refused")
}

// MARK: - [12] The feed fetch: what the check path actually enforces

print("\n[12] feed fetch: scheme gate, status gate, size cap, origin-fresh reads")
do {
    let before = server.count()
    // 192.0.2.1 is TEST-NET-1 (RFC 5737): never routed. If the scheme gate were ever
    // deleted, this test dials a reserved address and fails locally instead of
    // letting the suite make a real outbound request.
    let plain = outcomeOf(feeds: [URL(string: "http://192.0.2.1/feed.json")!], allowLocal: true)
    check(plain == .failed("The update URL is not HTTPS: http://192.0.2.1/feed.json")
            && server.count() == before,
          "a plain HTTP feed is refused by the scheme gate even with the loopback seam on",
          describe(plain))
    let fileFeed = outcomeOf(feeds: [URL(string: "file:///etc/hosts")!])
    check(fileFeed == .failed("The update URL is not HTTPS: file:///etc/hosts"),
          "a file: feed is refused the same way, so no local path can be a mirror",
          describe(fileFeed))

    let notFound = outcomeOf(feeds: [feedURL("/never-configured.json")], allowLocal: true)
    check(notFound == .failed("The update feed returned HTTP 404."),
          "a non-200 answer is reported by status, not handed to the decoder",
          describe(notFound))

    let huge = Data(repeating: 0x20, count: 4_000_000)
    server.serveData("/feed-huge.json", huge)
    let hugeOutcome = outcomeOf(feeds: [feedURL("/feed-huge.json")], allowLocal: true)
    check(hugeOutcome == .failed(UpdateController.manifestTooLargeMessage),
          "a 4 MB feed is refused by the documented 1 MB cap", describe(hugeOutcome))

    // An answer must come from the origin on every check. The route advertises ten
    // minutes of freshness precisely so that a dropped `.reloadIgnoringLocalCacheData`
    // — or a shared cache inherited from another process — is observable here.
    let honestArtifact = gateArtifact(signature: sign(
        UpdatePolicy.descriptor(release: gateRelease(), artifact: gateArtifact())))
    let freshDoc = manifestDocument([jsonFields(honestArtifact)])
    server.serveData("/feed-cache.json", freshDoc,
                     headers: ["Cache-Control": "max-age=600"])
    _ = outcomeOf(feeds: [feedURL("/feed-cache.json")], allowLocal: true)
    let afterFirst = server.count()
    _ = outcomeOf(feeds: [feedURL("/feed-cache.json")], allowLocal: true)
    check(server.count() == afterFirst + 1,
          "the second check re-reads the feed instead of taking the cached answer",
          "\(server.count() - afterFirst) request(s) for the second check")

    // And the cap and the status gate are ordered before the decode, not after it:
    // a 200 whose body is not JSON at all becomes a failure, never an offer.
    server.serveData("/feed-notjson.json", Data("<html>upgrade now!</html>".utf8))
    let junk = outcomeOf(feeds: [feedURL("/feed-notjson.json")], allowLocal: true)
    check(junk.map { if case .available = $0 { return false }; return true } ?? false,
          "a body that is not a manifest is never offered as an update", describe(junk))
}

// MARK: - [13] The manifest document: parsing shape and the signing domain

print("\n[13] manifest JSON: duplicate keys, unknown keys, types, schema, domain literal")
do {
    let release = gateRelease()
    let honest = gateArtifact()
    let descriptor = UpdatePolicy.descriptor(release: release, artifact: honest)
    let expected = """
    retouchstudio-update-v1
    version=9.9.9
    build=999
    platform=macos
    architecture=\(hostArch)
    format=zip
    size=12
    sha256=\(String(repeating: "a", count: 64))
    url=https://release.example/RetouchStudio-9.9.9.zip
    """
    check(descriptor == expected,
          "the signed bytes are the domain literal followed by the eight release fields, in order",
          descriptor.replacingOccurrences(of: "\n", with: "\\n"))

    // Round 13-N (sec-hygiene-r13-net, 2026-11-29): a second site for the same
    // contract, written a different way. The mutation campaign measured the hole it
    // closes. Hollowing the check above in place (`check(true, …)`, control
    // K-HOLLOW-INLINE) does not move `checks`, so it is invisible to the F-C
    // invariant; combined with a production field-order change (composite
    // X-REORDER-HOLLOWED: platform and architecture swapped in
    // `UpdatePolicy.descriptor`) the suite printed PASS (176 checks) with exit 0.
    // Nothing else in this file sees an order change: every other site signs or
    // compares whatever the production function produced, so they follow it instead
    // of pinning it. This site reads the line names back off the shipped bytes, so
    // retiring the field-order claim now takes two coordinated edits in this file
    // rather than one. That is defence in depth, not immunity — an author willing to
    // hollow both sites is still unobservable to a count, and this file says so.
    let signedOrder = descriptor.components(separatedBy: "\n")
        .map { String($0.prefix(while: { $0 != "=" })) }
    check(signedOrder == ["retouchstudio-update-v1", "version", "build", "platform",
                          "architecture", "format", "size", "sha256", "url"],
          "and the field order holds line by line, not only as one joined string",
          signedOrder.joined(separator: ","))

    // The domain literal is what separates an update signature from every other
    // signature this key might ever make. Dropping the line, or swapping it for the
    // model catalog's domain, must not leave a signature that still verifies.
    let domainless = String(descriptor.dropFirst("retouchstudio-update-v1\n".count))
    let otherDomain = descriptor.replacingOccurrences(
        of: "retouchstudio-update-v1", with: "retouchstudio-model-v1")
    let overDescriptor = sign(descriptor)
    checkGate(accepted: UpdateSignature.verify(descriptor: descriptor, signatureBase64: overDescriptor,
                                               publicKeyBase64: gatePublicKey),
              "the signature made over the shipped descriptor verifies under its own key",
              refused: !UpdateSignature.verify(descriptor: domainless, signatureBase64: overDescriptor,
                                               publicKeyBase64: gatePublicKey)
                    && !UpdateSignature.verify(descriptor: otherDomain, signatureBase64: overDescriptor,
                                               publicKeyBase64: gatePublicKey),
              "and it buys nothing once the domain literal is dropped or swapped for another")

    // No signed field may be left out of the bytes: each change below moves the
    // descriptor, so a signature made for the honest artifact cannot be replayed
    // against a tampered one. `size` and `url` and `sha256` are the fields a hostile
    // feed would most like to change after the release key signed them.
    let mutations: [(String, UpdateRelease, UpdateArtifact)] = [
        ("version", gateRelease(version: "9.9.10"), honest),
        ("build", gateRelease(build: 1000), honest),
        ("platform", release, gateArtifact(url: honest.url, platform: UpdatePolicy.windows)),
        ("architecture", release, gateArtifact(arch: "x86_64")),
        ("format", release, UpdateArtifact(platform: UpdatePolicy.macOS, architecture: hostArch,
                                           format: "dmg", url: honest.url, size: honest.size,
                                           sha256: honest.sha256, signature: honest.signature)),
        ("size", release, gateArtifact(size: 13)),
        ("sha256", release, gateArtifact(sha: String(repeating: "b", count: 64))),
        ("url", release, gateArtifact(url: "https://release.example/other.zip")),
    ]
    for (label, variantRelease, variantArtifact) in mutations {
        let other = UpdatePolicy.descriptor(release: variantRelease, artifact: variantArtifact)
        check(other != descriptor,
              "changing the signed \(label) changes the bytes the signature covers",
              other == descriptor ? "identical" : "differs")
    }
    let macosField = UpdatePolicy.descriptor(release: release, artifact: gateArtifact())
    check(macosField.contains("platform=macos"),
          "the platform field is carried by the artifact, so it is signed too", macosField)

    // Duplicate keys. Foundation's decoder takes the last occurrence; what matters
    // for the update path is that the descriptor is built from the value the parser
    // kept, so the signed URL and the downloaded URL cannot diverge.
    let evilURL = "https://evil.example/RetouchStudio-9.9.9.zip"
    /// The url a raw document leaves behind after the parser has had its way with
    /// it, together with the descriptor built from the parsed artifact. Reported
    /// rather than assumed, because what a duplicate key resolves to is a property
    /// of Foundation's decoder and not of this codebase.
    func parsed(_ document: Data) -> (url: String, descriptor: String)? {
        guard let manifest = try? JSONDecoder().decode(UpdateManifest.self, from: document),
              let release = manifest.releases.first, let artifact = release.artifacts.first
        else { return nil }
        return (artifact.url, UpdatePolicy.descriptor(release: release, artifact: artifact))
    }
    let honestFirst = parsed(manifestDocument([jsonFields(honest, extra: ["\"url\":\(jstr(evilURL))"])]))
    let evilFirst = parsed(manifestDocument([jsonFields(honest, replace: ["url": jstr(evilURL)],
                                                      extra: ["\"url\":\(jstr(honest.url))"])]))
    check(honestFirst?.url == honest.url && evilFirst?.url == evilURL,
          "a duplicated url key resolves to its first occurrence, so a later redeclaration cannot override it",
          "honest-first kept \(honestFirst?.url ?? "nil"), evil-first kept \(evilFirst?.url ?? "nil")")
    // The security property is not which duplicate wins. It is that nothing
    // diverges: whichever value the parser kept is the one the signed bytes name,
    // so the document cannot show the signer one url and the client another.
    check(honestFirst.map { $0.descriptor.hasSuffix("url=\(honest.url)")
                              && !$0.descriptor.contains(evilURL) } ?? false
            && evilFirst.map { $0.descriptor.hasSuffix("url=\(evilURL)")
                                 && !$0.descriptor.contains("url=\(honest.url)") } ?? false,
          "and whichever occurrence survived is exactly what the descriptor signs",
          "\(honestFirst?.descriptor.replacingOccurrences(of: "\n", with: "\\n") ?? "nil")")
    // So a feed that shows one URL to whoever signed and another to the client
    // cannot be signed for both: the pipeline refuses either half of the split.
    let splitDoc = manifestDocument([jsonFields(gateArtifact(signature: sign(descriptor)),
                                               extra: ["\"url\":\(jstr(evilURL))"])])
    server.serveData("/feed-dupsig.json", splitDoc)
    let splitOutcome = outcomeOf(feeds: [feedURL("/feed-dupsig.json")], allowLocal: true)
    check(splitOutcome == .failed(notSignedMessage),
          "a signature over the honest url does not cover a duplicate-key swap",
          describe(splitOutcome))
    let evilSigned = sign(UpdatePolicy.descriptor(release: release,
                                                  artifact: gateArtifact(url: evilURL)))
    let reverseDoc = manifestDocument([jsonFields(gateArtifact(signature: evilSigned),
                                                 extra: ["\"url\":\(jstr(evilURL))"])])
    server.serveData("/feed-dupsig-rev.json", reverseDoc)
    let reverseOutcome = outcomeOf(feeds: [feedURL("/feed-dupsig-rev.json")], allowLocal: true)
    check(reverseOutcome == .failed(notSignedMessage),
          "and a signature over the swapped-in url does not cover the one that survived",
          describe(reverseOutcome))

    // Unknown keys are ignored, and ignoring is not the same as signing: an extra
    // field must not become part of the descriptor, because then a feed could add a
    // field the signer never saw and keep the signature valid for it.
    let smuggled = jsonFields(honest, extra: ["\"postInstallScript\":\(jstr("rm -rf /"))"])
    let decodedUnknown = try? JSONDecoder().decode(UpdateManifest.self, from: manifestDocument([smuggled]))
    let unknownArtifact = decodedUnknown?.releases.first?.artifacts.first
    check(unknownArtifact?.url == honest.url && unknownArtifact?.size == honest.size
            && decodedUnknown?.releases.count == 1,
          "an unknown manifest key is ignored rather than guessed at",
          "\(unknownArtifact?.url ?? "nil")")
    check(unknownArtifact.map {
              UpdatePolicy.descriptor(release: decodedUnknown!.releases[0], artifact: $0) == descriptor
          } ?? false,
          "and it leaves the signed bytes untouched, so it cannot smuggle a field in",
          "\(unknownArtifact.map { _ in "descriptor unchanged" } ?? "no artifact")")

    // Wrong types and broken shape: the decode throws, and a thrown decode is a
    // failure line, never an offer and never a crash.
    let wrongTypes: [(String, Data)] = [
        ("size", manifestDocument(["\"platform\":\"macos\",\"architecture\":\(jstr(hostArch)),\"format\":\"zip\",\"url\":\(jstr(honest.url)),\"size\":\"12\",\"sha256\":\(jstr(honest.sha256)),\"signature\":\(jstr(honest.signature))"])),
        ("releases", Data("{\"schema\":1,\"channel\":\"stable\",\"releases\":\"all\"}".utf8)),
        ("schema", Data("{\"schema\":\"1\",\"channel\":\"stable\",\"releases\":[]}".utf8)),
        ("build", manifestDocument([jsonFields(honest)], release: "\"version\":\"9.9.9\",\"build\":\"999\"")),
    ]
    for (label, doc) in wrongTypes {
        let path = "/feed-bad\(label).json"
        server.serveData(path, doc)
        let outcome = outcomeOf(feeds: [feedURL(path)], allowLocal: true)
        check(outcome.map { if case .available = $0 { return false }; return true } ?? false,
              "a manifest with a wrong-typed \(label) is refused, not partially trusted",
              describe(outcome))
    }

    // Schema shape: absent and unknown values are decided by the documented rules.
    server.serveData("/feed-noschema.json",
                     Data("{\"channel\":\"stable\",\"releases\":[]}".utf8))
    let noSchema = outcomeOf(feeds: [feedURL("/feed-noschema.json")], allowLocal: true)
    check(noSchema.map { if case .available = $0 { return false }; return true } ?? false,
          "a document with no schema is not a manifest", describe(noSchema))
    server.serveData("/feed-schema2.json", manifestDocument([jsonFields(honest)], schema: "2"))
    let schema2 = outcomeOf(feeds: [feedURL("/feed-schema2.json")], allowLocal: true)
    check(schema2 == .incompatible("unsupported manifest schema 2"),
          "an unknown schema is refused with its reason, never guessed at", describe(schema2))
    server.serveData("/feed-empty.json",
                     Data("{\"schema\":1,\"channel\":\"stable\",\"releases\":[]}".utf8))
    let emptyReleases = outcomeOf(feeds: [feedURL("/feed-empty.json")], allowLocal: true)
    check(emptyReleases == .upToDate("1.0.0"),
          "a manifest that names no release reads as up to date", describe(emptyReleases))
    server.serveData("/feed-noartifacts.json", manifestDocument([]))
    let noArtifacts = outcomeOf(feeds: [feedURL("/feed-noartifacts.json")], allowLocal: true)
    check(noArtifacts == .incompatible("release 9.9.9 has no macos \(hostArch) artifact"),
          "a release that names no artifact for this host is incompatible, never a silent success",
          describe(noArtifacts))

    // A newline inside a signed field is the descriptor-injection case, and the
    // honest result is that the policy's shape rules do NOT catch it: `isHTTPS`
    // accepts the escaped newline, a plan is built, and the line-joined descriptor
    // ends up carrying two `url=` lines. Recorded as a follow-up. What still stops
    // the injection is that the signature covers those exact bytes.
    let injected = gateArtifact(url: "https://release.example/a.zip\nurl=https://evil.example/b.zip")
    // The same value as it must appear in the document: JSON escapes the newline,
    // the decoder puts it back, and the descriptor joins on it.
    let injectedWire = injected.url.replacingOccurrences(of: "\n", with: "\\n")
    server.serveData("/feed-newline.json",
                     manifestDocument([jsonFields(injected, replace: ["url": "\"\(injectedWire)\""])]))
    let injectedDescriptor = planFor(injected)?.descriptor ?? ""
    let injectedLines = injectedDescriptor.components(separatedBy: "\n").filter { $0.hasPrefix("url=") }
    check(injectedLines.count == 2,
          "witness: a newline in the url field does split the descriptor into two url lines",
          "\(injectedLines.count) url line(s): \(injectedLines.joined(separator: " | "))")
    checkGate(accepted: UpdateSignature.verify(descriptor: descriptor, signatureBase64: overDescriptor,
                                               publicKeyBase64: gatePublicKey),
              "the signature over the honest descriptor verifies under its own key",
              refused: injectedDescriptor != descriptor
                    && !UpdateSignature.verify(descriptor: injectedDescriptor,
                                               signatureBase64: overDescriptor,
                                               publicKeyBase64: gatePublicKey)
                    && outcomeOf(feeds: [feedURL("/feed-newline.json")], allowLocal: true)
                        == .failed(notSignedMessage),
              "and the split-line document is refused on the live path, never offered",
              detail: injectedLines.joined(separator: " | "))
}

// MARK: - [14] The presentation call site in InfoViews

print("\n[14] UpdateStatusLine: the shipped line isolates untrusted text before the format")
do {
    let evil = "https://upd.example/x\u{202E}p.zip?v=1"
    let fa = PersianL10n.table.updateFailed
    let incompatible = PersianL10n.table.updateIncompatible

    // Witness first: the function really does substitute its argument into the
    // template, so every isolation claim below is about the value it inserted and
    // not about a function that ignores its input.
    check(UpdateStatusLine.text(for: .failed("plain text"), strings: PersianL10n.table)
            == String(format: fa, "plain text"),
          "the status line composes the localized template with its argument",
          UpdateStatusLine.text(for: .failed("plain text"), strings: PersianL10n.table) ?? "nil")

    AppLanguage.languageOverride = .persian
    let failedLine = UpdateStatusLine.text(for: .failed(evil), strings: PersianL10n.table) ?? ""
    checkGate(accepted: failedLine.contains("https://upd.example/xp.zip?v=1"),
              "the failure line still shows the whole honest URL",
              refused: !failedLine.contains("\u{202E}") && !hasForeignControl(failedLine),
              "and the attacker's RLO never reaches the label", detail: failedLine)
    check(countOccurrences(failedLine, "\u{2066}") == 1
            && countOccurrences(failedLine, "\u{2069}") == 1
            && failedLine.range(of: "\u{2066}")!.lowerBound < failedLine.range(of: "\u{2069}")!.lowerBound,
          "the call site wraps the run in exactly one balanced FSI…PDI pair", failedLine)
    check(unisolatedLatinCount(failedLine) == 0,
          "no Latin character of the URL sits outside the isolation",
          "\(unisolatedLatinCount(failedLine)) bare characters")
    check(failedLine.hasPrefix(fa.split(separator: "%").first.map(String.init) ?? ""),
          "the Persian sentence keeps its own order", failedLine)

    // The same gate on the other untrusted slot in the same function.
    let reason = "channel \u{202E}stable, system 14.5"
    let reasonLine = UpdateStatusLine.text(for: .incompatible(reason), strings: PersianL10n.table) ?? ""
    check(!hasForeignControl(reasonLine) && countOccurrences(reasonLine, "\u{2066}") == 1
            && countOccurrences(reasonLine, "\u{2069}") == 1,
          "the incompatible-reason line is isolated the same way", reasonLine)

    // An attacker-supplied PDI must not be able to end the isolation early.
    let sneaky = "https://e.example/a\u{2069}\u{202E}b.zip"
    let sneakyLine = UpdateStatusLine.text(for: .failed(sneaky), strings: PersianL10n.table) ?? ""
    check(countOccurrences(sneakyLine, "\u{2069}") == 1 && !hasForeignControl(sneakyLine),
          "an embedded PDI cannot close the isolation the call site opened", sneakyLine)
    AppLanguage.languageOverride = .english
    let englishLine = UpdateStatusLine.text(for: .failed(evil), strings: L10n.shared) ?? ""
    check(!englishLine.contains("\u{2066}") && !hasForeignControl(englishLine),
          "under English the same call site composes bare but never with a live control",
          englishLine)
    AppLanguage.languageOverride = nil

    // The trusted slots are unchanged: no isolate is added where the text is ours.
    check(UpdateStatusLine.text(for: .idle, strings: PersianL10n.table) == nil
            && UpdateStatusLine.text(for: .checking, strings: PersianL10n.table)
                == PersianL10n.table.updateChecking,
          "idle shows nothing and checking shows the template verbatim")
    check(UpdateStatusLine.text(for: .downloading("9.9.9"), strings: PersianL10n.table)
            == String(format: PersianL10n.table.updateDownloading, "9.9.9")
            && UpdateStatusLine.text(for: .readyToRelaunch("9.9.9"), strings: PersianL10n.table)
                == String(format: PersianL10n.table.updateReady, "9.9.9"),
          "the version slots keep their own composition", incompatible)
}

// MARK: - [15] The launch-time recovery: a failure is kept, not swallowed

print("\n[15] recovery: a throwing UpdateInstaller.recover is surfaced by check()")
do {
    let none = workRoot.appendingPathComponent("journal-none.json")
    let noneResult = UpdateController.recoverInterruptedSwap(journalURL: none)
    check(noneResult == .success(.none),
          "no journal still reads as nothing-was-interrupted", "\(noneResult)")
    check(onMain { UpdateController(journalURL: none).recoveryFailure } == nil,
          "and a clean launch records no failure, so the ordinary path is untouched")

    let corrupt = workRoot.appendingPathComponent("journal-corrupt.json")
    try! Data("{ not json".utf8).write(to: corrupt)
    let corruptResult = UpdateController.recoverInterruptedSwap(journalURL: corrupt)
    checkGate(accepted: (try? UpdateInstaller.recover(journalURL: corrupt)) == nil,
              "the shipped recovery really does throw on an unreadable journal",
              refused: corruptResult == .failure(.unreadableJournal(corrupt.path)),
              "and recoverInterruptedSwap returns it instead of dropping it",
              detail: "\(corruptResult)")

    // The whole launch→check sequence, on the shipped object: construction runs the
    // recovery, `check()` consults what it recorded, and the refusal is the phase.
    let scarredPhase = onMain { () -> (hadFailure: Bool, phase: UpdateController.Phase,
                                       requests: Int) in
        let controller = UpdateController(journalURL: corrupt)
        let kept = controller.recoveryFailure == .unreadableJournal(corrupt.path)
        let before = server.count()
        controller.check()
        return (kept, controller.phase, server.count() - before)
    }
    check(scarredPhase.hadFailure,
          "the controller keeps the failure it was constructed with",
          "\(scarredPhase.phase)")
    check(scarredPhase.phase == .failed(UpdateInstallError.unreadableJournal(corrupt.path).localizedDescription)
            && scarredPhase.requests == 0,
          "so check() refuses with that reason and dials no feed before it decides",
          "\(describe(scarredPhase.phase)) / \(scarredPhase.requests) request(s)")
    check((UpdateStatusLine.text(for: scarredPhase.phase, strings: PersianL10n.table) ?? "")
            .contains("journal"),
          "and the refusal is presentable: the journal path reaches the label",
          UpdateStatusLine.text(for: scarredPhase.phase, strings: PersianL10n.table) ?? "nil")

    let lost = workRoot.appendingPathComponent("journal-lost.json")
    try! JSONEncoder().encode(UpdateJournal(current: workRoot.appendingPathComponent("gone.app").path,
                                            staged: workRoot.appendingPathComponent("gone2.app").path,
                                            backup: workRoot.appendingPathComponent("gone3.app").path))
        .write(to: lost)
    let lostResult = UpdateController.recoverInterruptedSwap(journalURL: lost)
    let lostFailure = onMain { UpdateController(journalURL: lost).recoveryFailure }
    check(lostResult == .failure(.unrecoverableJournal(lost.path))
            && lostFailure == .unrecoverableJournal(lost.path),
          "a journal naming no bundle at all is unrecoverable, and said so",
          "\(lostResult)")

    // The two recoverable shapes, so the checks above are not just "any throw":
    // completion of an interrupted swap and rollback of a lost new bundle.
    let doneDir = workRoot.appendingPathComponent("recovered", isDirectory: true)
    try! FileManager.default.createDirectory(at: doneDir, withIntermediateDirectories: true)
    let current = doneDir.appendingPathComponent("RetouchStudio.app")
    let backup = doneDir.appendingPathComponent("RetouchStudio.app.backup")
    try! FileManager.default.createDirectory(at: current, withIntermediateDirectories: true)
    try! FileManager.default.createDirectory(at: backup, withIntermediateDirectories: true)
    let doneJournal = doneDir.appendingPathComponent("journal.json")
    try! JSONEncoder().encode(UpdateJournal(current: current.path,
                                           staged: doneDir.appendingPathComponent("staged.app").path,
                                           backup: backup.path)).write(to: doneJournal)
    let doneResult = UpdateController.recoverInterruptedSwap(journalURL: doneJournal)
    check(doneResult == .success(.completed) && !FileManager.default.fileExists(atPath: backup.path)
            && !FileManager.default.fileExists(atPath: doneJournal.path),
          "a leftover backup is finished and cleared, with no failure recorded", "\(doneResult)")

    let backDir = workRoot.appendingPathComponent("rolledback", isDirectory: true)
    try! FileManager.default.createDirectory(at: backDir, withIntermediateDirectories: true)
    let oldBundle = backDir.appendingPathComponent("RetouchStudio.app.backup")
    try! FileManager.default.createDirectory(at: oldBundle, withIntermediateDirectories: true)
    let backJournal = backDir.appendingPathComponent("journal.json")
    try! JSONEncoder().encode(UpdateJournal(current: backDir.appendingPathComponent("RetouchStudio.app").path,
                                           staged: backDir.appendingPathComponent("staged.app").path,
                                           backup: oldBundle.path)).write(to: backJournal)
    let backResult = UpdateController.recoverInterruptedSwap(journalURL: backJournal)
    check(backResult == .success(.rolledBack)
            && FileManager.default.fileExists(atPath: backDir.appendingPathComponent("RetouchStudio.app").path),
          "a swap that died before the second rename is undone", "\(backResult)")
}

// MARK: - [16] The shipped call sites, not just the functions they name

print("\n[16] call sites: check() and performInstall are the code the app runs")
do {
    let bundleParent = Bundle.main.bundleURL.deletingLastPathComponent()
    func stagingSiblings() -> [String] {
        ((try? FileManager.default.contentsOfDirectory(atPath: bundleParent.path)) ?? [])
            .filter { $0.hasPrefix(".retouch-update-") }
    }
    let requestsBefore = server.count()

    // The offer button's own path. `check()` is what AboutView calls; it spawns
    // `performCheck`, which is what calls `checkOutcome` with the compiled-in feed
    // list. This bundle configures no feed, so the honest terminal phase is the
    // documented empty-feed refusal — reachable only by running the wiring. A
    // `performCheck` that stopped calling `checkOutcome` leaves the phase at
    // `.checking`: a different answer, not a quieter one.
    let drivenPhase = onMain { () -> UpdateController.Phase in
        let controller = UpdateController(journalURL: workRoot
            .appendingPathComponent("call-site-journal.json"))
        controller.check()
        return pump(until: 10, { controller.phase != .idle && controller.phase != .checking })
            ? controller.phase : .failed("pump timed out")
    }
    check(drivenPhase == .failed(L10n.current.updateFeedMissing),
          "the About panel's own check reaches checkOutcome and lands on the feed refusal",
          describe(drivenPhase))

    // The install path's call site, on the shipped object, with a plan the policy
    // accepts and the release key does not. `performInstall` is the function
    // `installAvailableUpdate()` spawns, and admission is its first statement.
    // Delete that one line and this same input moves on to create a staging
    // directory and dial `https://127.0.0.1:1` — refused at connect, never sent out
    // of the machine — so the phase it ends on names a socket instead of a key.
    let hostile = planFor(gateArtifact(
        url: "https://127.0.0.1:1/RetouchStudio-9.9.9.zip",
        signature: sign("a descriptor nobody signed")))
    check(hostile != nil,
          "witness: that install input is a plan the policy itself will accept",
          hostile.map { "plan for \( $0.release.version)" } ?? "policy refused it, so the check below decides nothing")
    let installPhase = hostile.map { plan in
        onMain { () -> UpdateController.Phase in
            let controller = UpdateController(journalURL: workRoot
                .appendingPathComponent("install-journal.json"))
            Task { await controller.performInstall(plan) }
            return pump(until: 20, { controller.phase != .idle })
                ? controller.phase : .failed("pump timed out")
        }
    } ?? .failed("no plan")
    let admissionMessage = UpdateInstallError
        .unpackFailed("the artifact signature no longer verifies").localizedDescription
    check(installPhase == .failed(admissionMessage),
          "performInstall refuses an unbacked plan at its admission call site, in its own words",
          describe(installPhase))
    let installText = describe(installPhase)
    check(stagingSiblings().isEmpty && !installText.contains("127.0.0.1")
            && !installText.lowercased().contains("download"),
          "and it refuses before staging or fetching anything: the words are the key's, not a socket's",
          "\(stagingSiblings().joined(separator: ",")) / \(installText)")

    check(server.count() == requestsBefore,
          "neither call site asked the fixture server for anything",
          "\(server.count() - requestsBefore) request(s)")
}

// MARK: - [17] Signed-URL redaction (owner decision 2026-11-30, TASK #256)

// The owner refused the "keep the full signed URL" exception that
// `UpdateRedirectPolicy.decision`'s downgrade clause documented for itself
// (Docs/UPDATE_SYSTEM.md, addendum 2026-11-28: "bounding that text … is
// disclosed remaining work"). Nothing user-visible, logged, or returned as an
// error description may carry a complete signed URL: no query, no token, no
// credentials. Scheme, host and the wire path stay, because they are the only
// parts that tell an operator which mirror misbehaved.
//
// Every case below is driven through a shipped refusal site — `fetch`,
// `UpdateDownloader.download`'s admission guard, `UpdateRedirectPolicy.decision`
// — and asserted on `localizedDescription`, which is the exact string the About
// panel renders. No check here names the redaction helper: a site that stops
// routing through it goes red on behaviour, not on a grep.

print("\n[17] signed-URL redaction: no query, token or credential in any refusal")

/// Three checks per redaction gate. The witness half proves the input reached the
/// refusal being audited rather than an earlier clause (otherwise the "no secret"
/// half would be vacuously true); the second half is the leak claim itself — no
/// secret, and no `?` at all, since a query is what carries the signature; the
/// third half is the usefulness claim — the host and wire path the operator needs
/// are still in the sentence.
func checkRedaction(_ label: String, reached witness: Bool, text: String,
                    secrets: [String], keeps: [String]) {
    check(witness, "\(label): the audited refusal is the clause that fired")
    check(!secrets.contains { text.contains($0) } && !text.contains("?"),
          "\(label): no query, token or credential survives", text)
    check(keeps.allSatisfy { text.contains($0) },
          "\(label): scheme, host and wire path are kept", text)
}

/// The value a refusal template put after its own fixed lead-in. Comparing these
/// across sites is what shows one helper owns the redaction rather than three
/// hand-written formats that happen to agree today.
func redactedTail(_ prefix: String, in text: String) -> String {
    guard let range = text.range(of: prefix) else { return text }
    var tail = String(text[range.upperBound...])
    // `redirectedToInsecureURL`'s sentence ends in a full stop the other two
    // templates do not carry. The comparison is about the subject, so the
    // terminator is trimmed rather than one template rewritten for the test's
    // sake. (A path ending in a literal "." would be trimmed too; no release
    // artifact name does, and the assertion is an equality over three sites, not
    // a claim about one string.)
    if tail.hasSuffix(".") { tail.removeLast() }
    return tail
}

/// The localized description a refusing production call produced. The text a user
/// would read is the value under test here, so the throw is captured rather than
/// propagated; a call that stopped refusing reports itself as such.
func refusalText(of body: @escaping () async throws -> Void) -> String {
    refusal(of: body).text
}

/// Which refusal a call produced, as both values. The `text` half is what a label
/// would show; the `payload` half is the string the throw site handed the error.
///
/// The payload is asserted separately because a rendered-text claim alone cannot
/// falsify a throw site: `UpdateDownloadError.errorDescription` bounds the subject a
/// second time, so deleting the redaction at `fetch`, at the downgrade clause, at the
/// downloader's admission guard or inside `UpdateRedirectPolicy.boundedSubject` leaves
/// every sentence clean. Measured 2026-11-30 — mutations M1 and M2 in
/// `/private/tmp/rs-256-evidence/mut/` each printed `PASS (238 checks)`. That is the
/// double gate working, and it is also why the routing of each site needs its own
/// observable: the value, not just the render.
func refusal(of body: @escaping () async throws -> Void) -> (payload: String?, text: String) {
    func subject(of error: UpdateDownloadError) -> String? {
        switch error {
        case .insecureURL(let subject), .redirectedToInsecureURL(let subject),
             .redirectOffPolicy(let subject):
            return subject
        default:
            return nil
        }
    }
    switch runBlocking({ () -> (payload: String?, text: String) in
        do {
            try await body()
            return (nil, "the call returned instead of refusing")
        } catch let error as UpdateDownloadError {
            return (subject(of: error), error.localizedDescription)
        } catch {
            return (nil, "an error of another type reached the caller: \(error.localizedDescription)")
        }
    }) {
    case .success(let pair): return pair
    case .failure(let harness): return (nil, "an error escaped the harness: \(harness)")
    }
}

/// One gate's refusal value, compared with the exact subject it is allowed to name.
/// Equality rather than "does not contain" is the point: it fails when a site stops
/// redacting, when it drops the host and path too, and when two sites invent two
/// formats. `offPolicy` is the one case whose payload is a whole clause rather than a
/// bare subject, so the expected string carries that clause.
func checkPayload(_ label: String, _ payload: String?, expected: String) {
    check(payload == expected, "\(label): the refusal value names only that subject",
          payload ?? "no refusal value was readable")
}

do {
    // Site 1: the feed fetch. Its gate is scheme-only, so every hostile shape
    // below reaches the throw with its full string — which is exactly why the
    // throw site is where a signed URL used to escape.
    let feedProbes: [(url: String, secrets: [String], keeps: String, subject: String)] = [
        // userinfo plus a token-shaped query
        ("http://alice:pw@192.0.2.1/feed.json?X-Amz-Security-Token=FEEDSECRET1",
         ["FEEDSECRET1", "alice:pw", "pw@", "@"],
         "http://192.0.2.1/feed.json", "http://192.0.2.1/feed.json"),
        // a percent-encoded variant of the same leak
        ("http://192.0.2.1/feed.json?sig=pw%40192.0.2.1%2Ftoken%3DFEEDSECRET2",
         ["FEEDSECRET2", "%40", "%2F"],
         "http://192.0.2.1/feed.json", "http://192.0.2.1/feed.json"),
        // a query whose value is itself a path with its own query
        ("http://192.0.2.1/feed.json?next=/signed/feed?q=FEEDSECRET3",
         ["FEEDSECRET3", "/signed/feed"],
         "http://192.0.2.1/feed.json", "http://192.0.2.1/feed.json"),
        // the word a keyword-based redactor would hunt for, in the query, twice
        ("http://192.0.2.1/feed.json?token=FEEDSECRET4&sig=FEEDSECRET4",
         ["FEEDSECRET4", "token="],
         "http://192.0.2.1/feed.json", "http://192.0.2.1/feed.json"),
        // and the same word in the path, where it is not a secret and must stay
        ("http://192.0.2.1/token/feed.json?sig=FEEDSECRET6",
         ["FEEDSECRET6"],
         "http://192.0.2.1/token/feed.json", "http://192.0.2.1/token/feed.json"),
        // a hostless scheme: still refused, still readable, query gone, and spelled
        // the way the query-free form of the same URL has always been spelled.
        ("file:///etc/hosts?token=FEEDSECRET7", ["FEEDSECRET7", "token="],
         "etc/hosts", "file:///etc/hosts"),
        // credentials with no query at all: the query test cannot be the only thing
        // that catches a leak, so this shape is probed on its own.
        ("http://alice:pw@192.0.2.1/feed.json", ["alice:pw", "pw@", "alice@", "@"],
         "http://192.0.2.1/feed.json", "http://192.0.2.1/feed.json"),
        // an empty userinfo — the shape `authorityCarriesAt` exists for, and the one
        // `ModelCatalogEntry.isAllowedRedirectTarget` guards the same way.
        ("http://@192.0.2.1/feed.json", ["@"],
         "http://192.0.2.1/feed.json", "http://192.0.2.1/feed.json"),
        // the separator the redactor itself keys on, sitting inside the query value:
        // the nested host has to die with the query instead of surviving as a second
        // location the sentence vouches for.
        ("http://192.0.2.1/feed.json?callback=https://evil.example/x?k=NESTSECRET",
         ["NESTSECRET", "evil.example", "callback="],
         "http://192.0.2.1/feed.json", "http://192.0.2.1/feed.json"),
    ]
    for (index, probe) in feedProbes.enumerated() {
        let refusal = refusal(of: {
            _ = try await UpdateController.fetch(URL(string: probe.url)!, allowLocalHTTP: true)
        })
        checkRedaction("feed probe \(index)",
                       reached: refusal.text.hasPrefix("The update URL is not HTTPS: "),
                       text: refusal.text,
                       secrets: probe.secrets,
                       keeps: [probe.keeps])
        // `subject(_:)` rebuilds from the parsed URL, so the value a probe is expected
        // to produce is its scheme + host + path with the userinfo and query gone. The
        // file: case has no host, which is why its expected value is spelled per probe.
        checkPayload("feed probe \(index)", refusal.payload, expected: probe.subject)
    }

    // Site 2: the redirect policy's scheme-downgrade clause — the one refusal that
    // documented a full URL on purpose.
    let base = URL(string: "https://release.example/original.zip")!
    let hops: [(String, String)] = [
        ("http://release.example/a.zip?X-Amz-Signature=DOWNSECRET1", "DOWNSECRET1"),
        ("http://release.example/a.zip?sig=pw%40release.example%2Ftoken%3DDOWNSECRET2", "DOWNSECRET2"),
        ("http://release.example/a.zip?next=/signed/path?q=DOWNSECRET3", "DOWNSECRET3"),
        ("http://release.example/a.zip#fragment=DOWNSECRET4", "DOWNSECRET4"),
    ]
    for (index, hop) in hops.enumerated() {
        let outcome = UpdateRedirectPolicy.decision(statusCode: 302, location: hop.0,
                                                    responseURL: base,
                                                    initialHost: "release.example",
                                                    hopsUsed: 0, extraHosts: [],
                                                    allowLocalHTTP: false)
        let text: String
        let payload: String?
        let reached: Bool
        if case .refuse(let error) = outcome, case .redirectedToInsecureURL(let subject) = error {
            text = error.localizedDescription
            payload = subject
            reached = true
        } else {
            text = "\(outcome)"
            payload = nil
            reached = false
        }
        checkRedaction("downgrade hop \(index)",
                       reached: reached,
                       text: text,
                       secrets: [hop.1],
                       keeps: ["release.example/a.zip"])
        checkPayload("downgrade hop \(index)", payload,
                     expected: "http://release.example/a.zip")
    }

    // Site 3: the downloader's own admission guard, which is handed the raw
    // manifest string rather than a parsed URL.
    let artifacts: [(String, String, String)] = [
        ("https://alice:pw@update.example/a.zip?X-Amz-Security-Token=DLSECRET1",
         "DLSECRET1", "https://update.example/a.zip"),
        ("http://update.example/a.zip?sig=DLSECRET2",
         "DLSECRET2", "http://update.example/a.zip"),
        ("http://update.example/token/a.zip?token=%2Fother%2Fpath%3FDLSECRET3",
         "DLSECRET3", "http://update.example/token/a.zip"),
    ]
    for (index, probe) in artifacts.enumerated() {
        let requestsBefore = server.count()
        let refusal = refusal(of: {
            try await UpdateDownloader.download(
                makeArtifact(url: probe.0, size: 4, sha: String(repeating: "0", count: 64)),
                to: destURL("redact-\(index).zip"), allowLocalHTTP: true)
        })
        checkRedaction("artifact admission \(index)",
                       reached: refusal.text.hasPrefix("The update URL is not HTTPS: "),
                       text: refusal.text,
                       secrets: [probe.1, "alice:pw", "pw@"],
                       keeps: [probe.2])
        checkPayload("artifact admission \(index)", refusal.payload, expected: probe.2)
        check(server.count() == requestsBefore,
              "artifact admission \(index) refused before opening a socket",
              "\(server.count() - requestsBefore) request(s)")
    }

    // One helper, three sites: the same hostile string has to render the same
    // subject wherever it is refused, or the redaction is three ad-hoc formats.
    let shared = "http://192.0.2.1/shared/feed.zip?X-Amz-Signature=SHAREDSECRET"
    let fetchTail = redactedTail("The update URL is not HTTPS: ", in: refusalText {
        _ = try await UpdateController.fetch(URL(string: shared)!, allowLocalHTTP: true)
    })
    let downloadTail = redactedTail("The update URL is not HTTPS: ", in: refusalText {
        try await UpdateDownloader.download(
            makeArtifact(url: shared, size: 4, sha: String(repeating: "0", count: 64)),
            to: destURL("redact-shared.zip"), allowLocalHTTP: true)
    })
    let hopTail: String = {
        if case .refuse(let error) = UpdateRedirectPolicy.decision(
            statusCode: 302, location: shared, responseURL: base, initialHost: "192.0.2.1",
            hopsUsed: 0, extraHosts: [], allowLocalHTTP: false) {
            return redactedTail("The update download was redirected to ",
                                in: error.localizedDescription)
        }
        return "no refusal"
    }()
    check(fetchTail == downloadTail && downloadTail == hopTail,
          "the three sites render one subject, not three formats",
          "fetch=\(fetchTail) download=\(downloadTail) hop=\(hopTail)")
    check(fetchTail == "http://192.0.2.1/shared/feed.zip"
            && !fetchTail.contains("SHAREDSECRET"),
          "and that subject is scheme, host and wire path only", fetchTail)

    // Site 4: the enum's own `errorDescription`. Every site above already redacts at
    // the throw, so a case handed a raw payload cannot come from today's code — it is
    // what a future site, or a value an older build persisted, would produce. That is
    // precisely the window the wrapper inside `errorDescription` closes, and it is the
    // only way to falsify that wrapper on its own: hollow it and these three go red
    // while the throw-site checks above stay green. The double gate is deliberate and
    // is written down in Docs/UPDATE_SYSTEM.md.
    let rawPayload = "https://release.example/a.zip?X-Amz-Signature=ENUMSECRET"
    let enumSites: [(name: String, lead: String, text: String)] = [
        ("insecureURL", "The update URL is not HTTPS: ",
         UpdateDownloadError.insecureURL(rawPayload).localizedDescription),
        ("redirectedToInsecureURL", "The update download was redirected to ",
         UpdateDownloadError.redirectedToInsecureURL(rawPayload).localizedDescription),
        ("redirectOffPolicy", "refused a redirect outside the release policy: ",
         UpdateDownloadError.redirectOffPolicy(rawPayload).localizedDescription),
    ]
    for site in enumSites {
        checkRedaction("error case \(site.name)",
                       reached: site.text.contains(site.lead),
                       text: site.text,
                       secrets: ["ENUMSECRET", "X-Amz-Signature"],
                       keeps: ["release.example/a.zip"])
    }

    // Site 5: the string that actually reaches the About panel. `checkOutcome`'s
    // catch assigns `lastError` and returns `.failed(lastError)`, and that value is
    // what `UpdateStatusLine` renders, so the claim has to be made on the phase — not
    // on the error the guard threw. 192.0.2.1 is TEST-NET-1 again: if the scheme gate
    // ever moved behind the assignment, this dials a reserved address instead of
    // quietly printing a clean label.
    let phaseFeed = "http://alice:pw@192.0.2.1/feed.json?X-Amz-Security-Token=PHASESECRET"
    let phaseRequests = server.count()
    let phaseText = describe(outcomeOf(feeds: [URL(string: phaseFeed)!], allowLocal: true))
    checkRedaction("check outcome phase",
                   reached: phaseText.hasPrefix("failed(The update URL is not HTTPS: "),
                   text: phaseText,
                   secrets: ["PHASESECRET", "alice:pw", "pw@"],
                   keeps: ["http://192.0.2.1/feed.json"])
    check(server.count() == phaseRequests,
          "and the refused feed never opened a socket",
          "\(server.count() - phaseRequests) request(s)")
    // One exact string for the whole chain — gate, throw site, funnel, phase — because
    // "contains the host" alone would also be satisfied by a label that carried the
    // credentials somewhere else in the sentence.
    check(phaseText == "failed(The update URL is not HTTPS: http://192.0.2.1/feed.json)",
          "check outcome phase renders exactly the bounded subject", phaseText)

    // Site 6: the host/path subject a policy refusal quotes. `boundedSubject` is the
    // fourth entry point into the same helper, and it feeds the `redirectOffPolicy`
    // sentence for every off-policy hop — a signed CDN redirect is exactly the URL a
    // mirror hands back, so its query is the secret here. This case is on-scheme (an
    // https hop to a foreign host) so it cannot be covered by the downgrade probes.
    let offPolicy = UpdateRedirectPolicy.decision(
        statusCode: 302,
        location: "https://cdn.evil/a.zip?X-Amz-Signature=HOSTSECRET",
        responseURL: base, initialHost: "release.example",
        hopsUsed: 0, extraHosts: [], allowLocalHTTP: false)
    let offPolicyText: String
    let offPolicyPayload: String?
    if case .refuse(let error) = offPolicy, case .redirectOffPolicy(let subject) = error {
        offPolicyText = error.localizedDescription
        offPolicyPayload = subject
    } else {
        offPolicyText = "\(offPolicy)"
        offPolicyPayload = nil
    }
    checkRedaction("off-policy host binding",
                   reached: offPolicyText.contains("is not the signed release host"),
                   text: offPolicyText,
                   secrets: ["HOSTSECRET", "X-Amz-Signature"],
                   keeps: ["cdn.evil/a.zip"])
    // `boundedSubject` is the fourth entry point into the helper and its payload has
    // always been a clause, not a bare subject: host + wire path + the reason.
    checkPayload("off-policy host binding", offPolicyPayload,
                 expected: "cdn.evil/a.zip is not the signed release host")

    // Site 7: `UpdateController.diagnosticText`, the funnel both catch sites use for
    // errors this tier did not construct. No other probe in this section can reach it:
    // every input above is an `UpdateDownloadError` that was already bounded at its
    // throw, so the funnel's own work is invisible unless the error arrives from
    // outside. That is exactly the case it exists for — a decoder or transport failure
    // that names the request URL in its own description — so the probe is a foreign
    // `NSError` carrying a signed URL, and the claims are the rewrite, the absence, and
    // the sentence that survived it.
    let foreign = NSError(domain: NSCocoaErrorDomain, code: 4_097, userInfo: [
        NSLocalizedDescriptionKey:
            "The feed at https://release.example/a.zip?X-Amz-Signature=FOREIGNSECRET could not be read.",
    ])
    let foreignText = UpdateController.diagnosticText(for: foreign)
    check(foreignText != foreign.localizedDescription,
          "site 7: the funnel changed the sentence it was handed", foreignText)
    check(!foreignText.contains("FOREIGNSECRET") && !foreignText.contains("?"),
          "site 7: no query, token or credential survives the funnel", foreignText)
    check(foreignText == "The feed at https://release.example/a.zip could not be read.",
          "site 7: the sentence and the host/path an operator needs are kept", foreignText)
    // Two URLs in one sentence, one of them already safe: the funnel works token by
    // token, so a second leak later in the line must die too, and a token with
    // nothing to strip must come back untouched — otherwise the redaction is a
    // scrubber that destroys the operator's own words.
    let twin = NSError(domain: NSCocoaErrorDomain, code: 4_097, userInfo: [
        NSLocalizedDescriptionKey:
            "https://a.example/one?sig=TWIN1 and https://b.example/two failed after retries.",
    ])
    let twinText = UpdateController.diagnosticText(for: twin)
    check(!twinText.contains("TWIN1") && twinText.contains("https://a.example/one")
            && twinText.contains("https://b.example/two"),
          "site 7: every URL token in the sentence is bounded, not just the first", twinText)
    // Idempotence, because `diagnosticText` is documented as safe to apply over a
    // payload a throw site already bounded. Feeding the output back in as a fresh
    // error description must be a no-op rather than a second rewrite.
    let echoed = NSError(domain: NSCocoaErrorDomain, code: 4_097,
                         userInfo: [NSLocalizedDescriptionKey: twinText])
    check(UpdateController.diagnosticText(for: echoed) == twinText,
          "site 7: an already-bounded sentence passes through byte-identical",
          UpdateController.diagnosticText(for: echoed))
    let plain = NSError(domain: NSCocoaErrorDomain, code: 4,
                        userInfo: [NSLocalizedDescriptionKey: "The file update.zip could not be written."])
    check(UpdateController.diagnosticText(for: plain) == plain.localizedDescription,
          "site 7: text naming no URL is not rewritten at all",
          UpdateController.diagnosticText(for: plain))
}

// MARK: - [18] Install cancellation: the owner's decision of 2026-11-30, on disk

print("\n[18] install cancellation: no residue, no journal, no false success, no half swap")

/// Records every stage the install sequence asks about, and answers from a schedule
/// keyed by (stage, how many times that stage has asked). Per-stage numbering is what
/// makes "stop in the middle of the transfer" expressible at all: the gate poll for
/// `.download` is call 1 and the progress polls inside the transfer are 2, 3, …, so
/// `stage == .download && n >= 2` means "only once bytes are actually moving". A plain
/// global counter cannot separate the two, and a wall-clock delay would make the case
/// flaky instead of falsifiable.
///
/// The probe answers the *request*; `UpdateController.stops(for:cancelled:)` decides.
/// That is why a schedule can claim `.commit` is interruptible and be overruled.
final class StageProbe: @unchecked Sendable {
    private let lock = NSLock()
    private var counts: [String: Int] = [:]
    private var askedList: [String] = []
    private let schedule: (UpdateInstallStage, Int) -> Bool

    init(_ schedule: @escaping (UpdateInstallStage, Int) -> Bool) { self.schedule = schedule }

    func ask(_ stage: UpdateInstallStage) -> Bool {
        lock.lock()
        let n = (counts[stage.rawValue] ?? 0) + 1
        counts[stage.rawValue] = n
        askedList.append(stage.rawValue)
        lock.unlock()
        return schedule(stage, n)
    }

    func calls(for stage: UpdateInstallStage) -> Int {
        lock.lock(); defer { lock.unlock() }
        return counts[stage.rawValue] ?? 0
    }

    /// Every ask in order, so a case can show *where* the sequence stopped looking.
    var order: [String] { lock.lock(); defer { lock.unlock() }; return askedList }

    var distinctStages: [String] {
        var seen = Set<String>()
        var out: [String] = []
        for stage in order where !seen.contains(stage) { seen.insert(stage); out.append(stage) }
        return out
    }
}

func sha256OfFile(_ url: URL) -> String {
    sha256(of: (try? Data(contentsOf: url)) ?? Data())
}

/// A bundle directory in the shape `UpdateInstaller` expects: `Contents/Info.plist`
/// with the identity and version it will compare, and an executable whose bytes are
/// what the fingerprint below hashes. Written by this tier, never by the app.
func writeBundle(at app: URL, version: String, executable: Data,
                 identifier: String = "app.retouchstudio.test",
                 fileCount: Int = 0, fileSize: Int = 4096) {
    let fm = FileManager.default
    try? fm.removeItem(at: app)
    try! fm.createDirectory(at: app.appendingPathComponent("Contents/MacOS"),
                            withIntermediateDirectories: true)
    let info: [String: Any] = ["CFBundleIdentifier": identifier,
                               "CFBundleName": "RetouchStudio",
                               "CFBundleExecutable": "RetouchStudio",
                               "CFBundleShortVersionString": version,
                               "CFBundleVersion": version]
    try! PropertyListSerialization.data(fromPropertyList: info, format: .xml, options: 0)
        .write(to: app.appendingPathComponent("Contents/Info.plist"))
    try! executable.write(to: app.appendingPathComponent("Contents/MacOS/RetouchStudio"))
    guard fileCount > 0 else { return }
    // Many small files, not one big one: `ditto` extraction time is dominated by the
    // per-file syscalls, and the mid-extraction case needs the child process to still
    // be running when the poll answers. Measured on this machine with the same
    // /usr/bin/ditto the tier calls: 3 000 × 4 KiB extracts in about 1.5 s, against
    // 0.03 s for one 24 MiB blob of the same size.
    let resources = app.appendingPathComponent("Contents/Resources")
    try! fm.createDirectory(at: resources, withIntermediateDirectories: true)
    let block = Data(count: fileSize)
    for index in 0..<fileCount {
        try! block.write(to: resources.appendingPathComponent(String(format: "f%05d.bin", index)))
    }
}

/// Zips a bundle the way a release asset is zipped (`--keepParent` so the archive
/// holds the `.app`, `--sequesterRsrc` so no stray `__MACOSX` sibling appears), using
/// the same binary `unpack` uses to read it back.
func zipBundle(_ app: URL, to zip: URL) -> Data {
    let fm = FileManager.default
    try? fm.removeItem(at: zip)
    let process = Process()
    process.executableURL = URL(fileURLWithPath: "/usr/bin/ditto")
    process.arguments = ["-c", "-k", "--sequesterRsrc", "--keepParent", app.path, zip.path]
    try! process.run()
    process.waitUntilExit()
    // A hard stop rather than a failed check: if the fixture cannot zip, every case
    // below would fail for a reason that has nothing to do with the tier, and the log
    // would blame the code under test.
    precondition(process.terminationStatus == 0, "fixture ditto -c exited \(process.terminationStatus)")
    return (try? Data(contentsOf: zip)) ?? Data()
}

/// "Which version is installed, and are those its real bytes" as one value: the
/// manifest version the user would read, plus a hash of the machine code inside it.
/// Every cancellation case compares this before and after, which is the only way to
/// state that the installed version and the install state came back exactly as they
/// were — a phase enum alone proves nothing about the bundle on disk.
func bundleFingerprint(_ app: URL) -> String {
    let infoURL = app.appendingPathComponent("Contents/Info.plist")
    guard let infoData = try? Data(contentsOf: infoURL),
          let info = (try? PropertyListSerialization.propertyList(from: infoData, format: nil))
            as? [String: Any]
    else { return "<no readable bundle>" }
    let version = (info["CFBundleShortVersionString"] as? String) ?? "<no version>"
    let exec = app.appendingPathComponent("Contents/MacOS/RetouchStudio")
    guard FileManager.default.fileExists(atPath: exec.path) else {
        return "\(version)|<no executable>"
    }
    return "\(version)|\(sha256OfFile(exec).prefix(16))"
}

/// One install attempt's whole world, built fresh per case because a completed swap
/// consumes the installed bundle it was built around.
struct InstallFixture {
    let label: String
    let parent: URL        // the staging parent, i.e. "where /Applications would be"
    let installed: URL     // parent/RetouchStudio.app
    let journal: URL       // deliberately OUTSIDE parent, so parent lists only the bundle
    let plan: UpdatePlan
    let route: String
    let bytes: Data
    let fingerprintBefore: String

    var fingerprintNow: String { bundleFingerprint(installed) }

    /// Every path under the staging parent, recursively, dot-directories included
    /// (measured: `subpaths(atPath:)` lists them).
    var listing: [String] {
        ((try? FileManager.default.subpaths(atPath: parent.path)) ?? ["<unreadable>"]).sorted()
    }

    /// Anything in that listing that is not part of the installed bundle — a staging
    /// workspace, a `.part` file, a half-unpacked payload, or a `.backup-` sibling of
    /// a swap. A survivor of the attempt has to show up here.
    var residue: [String] { listing.filter { !$0.hasPrefix("RetouchStudio.app") } }

    var journalSurvived: Bool { FileManager.default.fileExists(atPath: journal.path) }

    /// The launch-time recovery, run for real against this fixture's journal. The
    /// owner's acceptance list is about what a *later launch* does, so the recovery
    /// code path has to execute in the test rather than be described by it.
    var recoveryReadout: String {
        do { return "\(try UpdateInstaller.recover(journalURL: journal))" }
        catch let error as UpdateInstallError { return "threw \(describeInstallError(error))" }
        catch { return "threw \(error.localizedDescription)" }
    }
}

func describeInstallError(_ error: UpdateInstallError) -> String {
    switch error {
    case .unreadableJournal: return "unreadableJournal"
    case .unrecoverableJournal: return "unrecoverableJournal"
    case .notAnApp: return "notAnApp"
    case .missingCurrent: return "missingCurrent"
    case .parentNotWritable: return "parentNotWritable"
    case .differentVolumes: return "differentVolumes"
    case .swapFailed: return "swapFailed"
    case .unpackFailed: return "unpackFailed"
    case .wrongBundle: return "wrongBundle"
    case .cancelled(let stage): return "cancelled(\(stage.rawValue))"
    case .stagingResidue: return "stagingResidue"
    case .restoreFailed: return "restoreFailed"
    }
}

/// One install attempt's world, built fresh per case: a payload bundle for the 9.9.9
/// release, zipped once and served on as many routes as cases need —
/// `bytesWritten(to:)` and `sawAbort(_:)` are per path, and the cases must not inherit
/// each other's transfer history.
///
/// The plan is built by the shipped policy and then *repointed* at the loopback
/// route, which needs no new API anywhere: `UpdatePlan`'s fields are public `var`s,
/// and `UpdatePolicy.descriptor` is public, so the fixture can keep the descriptor
/// coherent with the artifact it names. Why this dance at all — `UpdatePolicy.evaluate`
/// requires `isHTTPS(artifact.url)`, and no plan with a reachable address can come out
/// of it on a machine with no TLS listener (the fixture server is plain HTTP on a
/// loopback socket; the tier has no key material and inventing certificates is out of
/// bounds, per this file's header). So the policy sees the schema-valid https artifact
/// it needs to say `available`, and only afterwards does the URL move to the socket
/// that can answer it, with `allowLocalHTTP: true` carrying it through the downloader's
/// own scheme gate — the same seam `Tests/ModelStoreTests.swift` uses.
///
/// This says nothing about the signature: the repointed plan is not signature-valid,
/// and it cannot be (the release private key is deliberately not in this repository),
/// which is fine because `installStages` verifies nothing — `performInstall` calls
/// `installAdmission` before entering it, and section [16] proves that call site
/// refuses an unbacked plan. Every case below exercises the stage sequence, the
/// size/digest gate inside `UpdateDownloader`, and the files on disk.
func makeInstallFixture(label: String, route: String, payloadZip: Data,
                        installedVersion: String = "1.0.0",
                        throttled: Bool = false) -> InstallFixture {
    let fm = FileManager.default
    let parent = destURL("install-\(label)")
    try! fm.createDirectory(at: parent, withIntermediateDirectories: true)
    let installed = parent.appendingPathComponent("RetouchStudio.app")
    writeBundle(at: installed, version: installedVersion, executable: Data("OLD-BINARY".utf8))
    let journal = destURL("journal-\(label).json")
    server.serveData(route, payloadZip, delayMicroseconds: throttled ? 100 : 0)
    guard let issued = planFor(gateArtifact(url: "https://release.example\(route)",
                                            size: payloadZip.count,
                                            sha: sha256(of: payloadZip)))
    else {
        // Unbuffered, and an exit rather than a trap: stdout is block-buffered into
        // the log file, so a `preconditionFailure` here would die with its own
        // explanation still in the buffer and leave the run unattributable.
        fputs("FIXTURE BROKEN: the policy refused a well-formed artifact for \(route)\n", stderr)
        server.stop()
        try? FileManager.default.removeItem(at: workRoot)
        exit(1)
    }
    var plan = issued
    var artifact = plan.artifact
    artifact.url = "\(server.base)\(route)"
    plan.artifact = artifact
    plan.release.artifacts = [artifact]
    plan.descriptor = UpdatePolicy.descriptor(release: plan.release, artifact: artifact)
    return InstallFixture(label: label, parent: parent, installed: installed, journal: journal,
                          plan: plan, route: route, bytes: payloadZip,
                          fingerprintBefore: bundleFingerprint(installed))
}

/// Drives the shipped sequence with a schedule and returns the phase it published.
func runInstall(_ fixture: InstallFixture, _ probe: StageProbe) -> UpdateController.Phase {
    let result = runBlocking {
        await UpdateController.installStages(plan: fixture.plan,
                                             stagingParent: fixture.parent,
                                             installedApp: fixture.installed,
                                             journalURL: fixture.journal,
                                             bundleIdentifier: "app.retouchstudio.test",
                                             allowLocalHTTP: true,
                                             cancelled: { probe.ask($0) })
    }
    if case .success(let phase) = result { return phase }
    // `installStages` does not throw; reaching here would mean the sequence escaped
    // its own error handling, which is itself a finding worth a failing line.
    return .failed("installStages threw instead of deciding a phase")
}

/// The five things the owner's decision requires of a *stopped* attempt, asserted the
/// same way for every stage so no case can quietly drop one. Each is a claim about the
/// filesystem or the phase enum, not about a returned value.
func checkStoppedCleanly(_ label: String, _ fixture: InstallFixture, _ phase: UpdateController.Phase) {
    check(phase == .cancelled, "\(label): the attempt ends as a cancellation, not an install",
          describe(phase))
    check(fixture.fingerprintNow == fixture.fingerprintBefore,
          "\(label): the installed version and bytes are exactly what they were before",
          "\(fixture.fingerprintBefore) -> \(fixture.fingerprintNow)")
    check(!fixture.journalSurvived,
          "\(label): no swap journal was written, so nothing pretends an install started")
    check(fixture.recoveryReadout == "none",
          "\(label): a later launch runs the recovery path and finds nothing interrupted",
          fixture.recoveryReadout)
    check(fixture.residue.isEmpty,
          "\(label): no partial artifact survived anywhere under the staging parent",
          fixture.residue.joined(separator: " "))
}

/// Bounded wait for the fixture server's handler thread to publish its terminal
/// `noteWrite` for a route, or for the deadline to pass.
///
/// Why this exists (R18-T4, sealed acceptance of run 47051177546, macOS Integration):
/// `cancel mid-transfer` read its two server witnesses the moment `runInstall`
/// returned, but the throttled handler only records when its NEXT one-byte write to
/// the just-closed socket fails — a client-side verdict is published before the
/// server-side one. On a loaded runner the read won: `sawAbort` false and the
/// `bytesWritten` `-1` sentinel, so two correct checks failed against correct code
/// (`sent -1 of 3251`). The witnesses are right; the READ was early. This synchronises
/// on the published state — it is the same deadline-poll shape `pump` uses, pointed at
/// the fixture's own lock-guarded counters instead of the main actor.
///
/// Cost model: when the note already exists (every settled run) the first loop
/// iteration returns and nothing is added to the suite time. When the note NEVER
/// arrives, the wait is bounded and the case falls through to the original checks,
/// which then fail with their own truthful messages — a timeout here is still a verdict
/// about the tier, never a silent pass. No `check` site is added or removed: the
/// pinned count at `checksBeforeInvariant` is untouched by construction.
@discardableResult
func awaitServerNote(timeout: TimeInterval = 5, _ settled: () -> Bool) -> Bool {
    let deadline = Date().addingTimeInterval(timeout)
    while Date() < deadline {
        if settled() { return true }
        Thread.sleep(forTimeInterval: 0.02)
    }
    return settled()
}

// Two payload bundles: a small one for the cases that must not depend on extraction
// time, and one with enough files that `ditto` is verifiably still running when the
// poll answers, so "cancel during unpack" is a real interruption rather than a race.
let smallPayload = destURL("payload-small/RetouchStudio.app")
writeBundle(at: smallPayload, version: "9.9.9", executable: Data("NEW-BINARY".utf8))
let smallZip = zipBundle(smallPayload, to: destURL("payload-small.zip"))
let smallFingerprint = "9.9.9|\(sha256(of: Data("NEW-BINARY".utf8)).prefix(16))"

let bigPayload = destURL("payload-big/RetouchStudio.app")
writeBundle(at: bigPayload, version: "9.9.9", executable: Data("NEW-BINARY".utf8),
            fileCount: 3000)
let bigZip = zipBundle(bigPayload, to: destURL("payload-big.zip"))

// A payload big enough to take a measurable time on the wire but small enough to be a
// real, verifiable zip: the executable is pseudo-random so the archive does not
// compress away, which keeps the route at roughly four thousand bytes and the throttled
// transfer at roughly four hundred milliseconds — long enough for the progress callback
// to be the thing that notices the stop, short enough not to slow the suite down.
let netPayload = destURL("payload-net/RetouchStudio.app")
let netExecutable = Data((0..<4096).map { UInt8(truncatingIfNeeded: ($0 &* 31) ^ ($0 >> 3)) })
writeBundle(at: netPayload, version: "9.9.9", executable: netExecutable)
let netZip = zipBundle(netPayload, to: destURL("payload-net.zip"))

// The control first: with no stop asked for anywhere, this tier still installs. Every
// cancellation claim below is only meaningful against a case that proves the sequence
// was capable of finishing, and it is also the guard that keeps the new stage gates
// from turning the shipped path into a no-op.
do {
    let fixture = makeInstallFixture(label: "control", route: "/install-control.zip",
                                     payloadZip: smallZip)
    let probe = StageProbe { _, _ in false }
    let phase = runInstall(fixture, probe)
    check(phase == .readyToRelaunch("9.9.9"),
          "control: an uncapped install still reaches readyToRelaunch", describe(phase))
    check(fixture.fingerprintNow == smallFingerprint,
          "control: the bundle on disk really is the new release",
          "\(fixture.fingerprintBefore) -> \(fixture.fingerprintNow)")
    check(!fixture.journalSurvived, "control: a finished swap leaves no journal")
    check(fixture.recoveryReadout == "none", "control: a finished swap needs no recovery",
          fixture.recoveryReadout)
    check(fixture.residue.isEmpty, "control: a finished swap leaves no staging workspace",
          fixture.residue.joined(separator: " "))
    check(probe.distinctStages == ["prepare", "download", "unpack", "commit"],
          "control: the sequence asks about all four stages, in order",
          probe.order.joined(separator: " "))
    check(probe.calls(for: .commit) == 1,
          "control: the commit boundary is asked exactly once, immediately before the swap",
          "\(probe.calls(for: .commit))")
}

// A stop at the very first gate: nothing has been fetched, written or moved.
do {
    let fixture = makeInstallFixture(label: "prepare", route: "/install-prepare.zip",
                                     payloadZip: smallZip)
    let before = server.count()
    let probe = StageProbe { stage, _ in stage == .prepare }
    let phase = runInstall(fixture, probe)
    checkStoppedCleanly("cancel at prepare", fixture, phase)
    check(server.count() == before,
          "cancel at prepare: the refusal happened before a socket was opened",
          "\(server.count() - before) request(s)")
    check(probe.order == ["prepare"],
          "cancel at prepare: no later stage was asked once the first one stopped",
          probe.order.joined(separator: " "))
    check(!FileManager.default.fileExists(atPath: fixture.parent
        .appendingPathComponent("RetouchStudio.app/Contents/Resources").path),
          "cancel at prepare: the installed bundle was not even rewritten")
}

// A stop at the download gate: the transfer is never started, so the server must see
// nothing at all. This is the difference between "cancelled" and "downloaded then
// thrown away", and only the request count can tell them apart.
do {
    let fixture = makeInstallFixture(label: "dlgate", route: "/install-download-gate.zip",
                                     payloadZip: smallZip)
    let before = server.count()
    let probe = StageProbe { stage, n in stage == .download && n == 1 }
    let phase = runInstall(fixture, probe)
    checkStoppedCleanly("cancel at the download gate", fixture, phase)
    check(server.count() == before,
          "cancel at the download gate: no artifact request was made",
          "\(server.count() - before) request(s)")
    check(probe.calls(for: .unpack) == 0 && probe.calls(for: .commit) == 0,
          "cancel at the download gate: unpack and commit are never reached",
          probe.order.joined(separator: " "))
}

// A stop while bytes are in flight. The throttled route makes one `didWriteData`
// callback per byte, so the download stage is asked three times before that happens:
// 1 is `installStages`' own gate, 2 is the layer's pre-session check (which must answer
// false here or no socket opens at all), and 3 is the first progress poll inside the
// transfer. The witnesses are on the server side: a short, non-zero byte count plus an
// aborted socket prove the client stopped during the body rather than reading it and
// then refusing.
do {
    let fixture = makeInstallFixture(label: "midnet", route: "/install-midnet.zip",
                                     payloadZip: netZip, throttled: true)
    let probe = StageProbe { stage, n in stage == .download && n >= 3 }
    let phase = runInstall(fixture, probe)
    checkStoppedCleanly("cancel mid-transfer", fixture, phase)
    // The R18-T4 race, closed: wait for the handler's terminal note before reading
    // the witnesses. Any note (failed write OR finished body) satisfies it; only a
    // failed write sets `sawAbort`, so a transfer that really ran to the end still
    // fails the two checks below with the same truthful messages — the wait removes
    // the read-before-publish window, not the verdict.
    awaitServerNote { server.bytesWritten(to: fixture.route) != -1 }
    check(server.sawAbort(fixture.route),
          "cancel mid-transfer: the server's socket saw the client leave")
    let sent = server.bytesWritten(to: fixture.route)
    check(sent > 0 && sent < netZip.count,
          "cancel mid-transfer: bytes were flowing and stopped before the end",
          "sent \(sent) of \(netZip.count)")
    check(probe.calls(for: .download) >= 3,
          "cancel mid-transfer: the transfer itself was polled, not only its gates",
          "\(probe.calls(for: .download)) download polls")
    check(!fixture.listing.contains { $0.hasSuffix(".part") },
          "cancel mid-transfer: no .part sibling of the archive survived",
          fixture.listing.joined(separator: " "))
}

// A stop after the archive is down and verified, before extraction: the transfer is
// complete (so this is not the previous case), yet the payload is never unpacked and
// the verified archive is thrown away with the workspace.
do {
    let fixture = makeInstallFixture(label: "validated", route: "/install-validated.zip",
                                     payloadZip: smallZip)
    let probe = StageProbe { stage, n in stage == .unpack && n == 1 }
    let phase = runInstall(fixture, probe)
    checkStoppedCleanly("cancel after validation", fixture, phase)
    check(server.bytesWritten(to: fixture.route) == smallZip.count,  // CONDITION, not detail-only: unthrottled route (:2725) notes in the single writeAll (:531-532); add awaitServerNote if it is ever throttled
          "cancel after validation: the whole artifact was transferred first",
          "\(server.bytesWritten(to: fixture.route)) of \(smallZip.count) bytes")
    check(probe.calls(for: .download) >= 1 && probe.calls(for: .commit) == 0,
          "cancel after validation: the download finished and the commit was never asked",
          probe.order.joined(separator: " "))
}

// A count proves a site RAN, never that it still tests anything. Each witness reports its own fact
// through `witness`, which now keeps two views of it: the bit set, which an erased predicate leaves
// empty, and a per-index hit count, which a report re-made from another closure overshoots (row D).
nonisolated(unsafe) var witnessMask = 0, witnessHits = [Int](repeating: 0, count: 64)   // one bit and one hit slot per registered witness
func witness(_ bit: Int, _ held: Bool) -> Bool { if held { witnessMask |= (1 << bit); witnessHits[bit] += 1 }; return held }
let witnessAll = 31, witnessOneEach = [1, 1, 1, 1, 1] + Array(repeating: 0, count: 59)   // five sites, each speaking exactly once; a hollow `witness(k, true)` left at its own site is still invisible

// A stop while `ditto` is extracting: thousands of files, so the child is provably still working
// when an ask is answered, and the shipped code must stop the process it started instead of waiting
// out a payload it is about to delete. Answering at the first iteration proves the poll exists but
// not that anything was interrupted, which is what `n >= 2` plus the staged-member witness are for.
// The old `>= 8` floor and its `>= 0.12` / `< 1.4` window were wall-clock proxies for that claim,
// and the hosted macos-15 runner unpacks this payload (~1.5 s uninterrupted on the author's machine)
// faster than the floor assumed: run 47467543455, attempt 1 job 145507976553 said "7 unpack polls"
// and FAIL (3), attempt 2 job 145519200434 said "8 unpack polls" and PASS (436). The block now
// witnesses extraction STATE and asserts no duration; PR #151 owns the stale midunpack wording in Docs/CI_GATES.md (§A midunpack rows of the R200-E correction table, and the R201-P7a Mechanism block). (FLAKE, 2026-12-06, Issue #159.)
do {
    let fixture = makeInstallFixture(label: "midunpack", route: "/install-midunpack.zip",
                                     payloadZip: bigZip)
    let members = { (paths: [String]) in paths.filter { $0.hasSuffix(".bin") && $0.contains("Contents/Resources/f") }.count }
    let stagedNow = { members(fixture.listing.filter { $0.hasPrefix(".retouch-update-") }) }
    let memberTotal = members((try? FileManager.default.subpaths(atPath: bigPayload.path)) ?? [])
    var observed = 0        // install task writes, this thread reads after runBlocking's barrier
    let probe = StageProbe { stage, n in
        guard stage == .unpack, n >= 2 else { return false }
        observed = stagedNow()
        return observed > 0
    }
    let phase = runInstall(fixture, probe)
    checkStoppedCleanly("cancel during extraction", fixture, phase)
<<<<<<< 5778bbdd89095b13b7805a4ddf123d75ac7689e9
    check(probe.calls(for: .unpack) >= 8,
          "cancel during extraction: unpack was polled while the child ran, not only at its gate",
          "\(probe.calls(for: .unpack)) unpack polls")
    check(server.bytesWritten(to: fixture.route) == bigZip.count,  // CONDITION, not detail-only: unthrottled route (:2725) notes in the single writeAll (:531-532); add awaitServerNote if it is ever throttled
=======
    check(witness(0, probe.calls(for: .unpack) >= 2 && observed > 0),
          "cancel during extraction: PREMISE — the stop was answered inside the poll loop while payload members were on disk",
          "\(observed) members staged after \(probe.calls(for: .unpack)) unpack asks")
    check(witness(1, server.bytesWritten(to: fixture.route) == bigZip.count),
>>>>>>> refs/pr/160
          "cancel during extraction: the download had already completed, so this is the unpack case",
          "\(server.bytesWritten(to: fixture.route)) of \(bigZip.count) bytes")
    check(witness(2, probe.calls(for: .commit) == 0 && probe.distinctStages == ["prepare", "download", "unpack"]),
          "cancel during extraction: the sequence stopped at the extraction and never reached the swap",
          probe.order.joined(separator: " "))
    check(witness(3, observed < memberTotal && stagedNow() == 0),
          "cancel during extraction: the child was cut off mid-payload and its partial tree is gone",
          "\(observed) of \(memberTotal) members were staged when it was answered")
}

// The half of the owner's decision that is not about stopping: once the atomic commit
// has begun, a pending stop must complete the install rather than interrupt it. The
// schedule asks the commit stage to stop; `stops(for:cancelled:)` must overrule it.
do {
    let fixture = makeInstallFixture(label: "commit", route: "/install-commit.zip",
                                     payloadZip: smallZip)
    let probe = StageProbe { stage, _ in stage == .commit }
    let phase = runInstall(fixture, probe)
    check(probe.calls(for: .commit) == 1,
          "commit boundary: the stage was asked, so the uninterruptible point is on record", probe.order.joined(separator: " "))
    check(phase == .readyToRelaunch("9.9.9"),
          "commit boundary: a stop pending at the swap completes the swap instead of cutting it", describe(phase))
    check(fixture.fingerprintNow == smallFingerprint,
          "commit boundary: the bundle that landed is the whole new release, byte for byte",
          "\(fixture.fingerprintBefore) -> \(fixture.fingerprintNow)")
    check(fixture.residue.isEmpty,
          "commit boundary: no .backup- sibling and no workspace survived the finished swap", fixture.residue.joined(separator: " "))
    check(!fixture.journalSurvived && fixture.recoveryReadout == "none",
          "commit boundary: the journal that covered the two renames is gone afterwards", fixture.recoveryReadout)
    check(probe.distinctStages == ["prepare", "download", "unpack", "commit"],
          "commit boundary: no earlier stage was made interruptible by the same request", probe.order.joined(separator: " "))
}

// The decision table itself: it is the one line that encodes the policy, and a wrong cell
// either strands the user's stop or lets that stop land inside the swap.
do {
    for stage in UpdateInstallStage.allCases {
        check(UpdateController.stops(for: stage, cancelled: false) == false,
              "stops table: \(stage.rawValue) is never interrupted without a request",
              "answered \(UpdateController.stops(for: stage, cancelled: false))")
    }
    check(UpdateController.stops(for: .prepare, cancelled: true),
          "stops table: a requested stop is honoured at prepare",
          "answered \(UpdateController.stops(for: .prepare, cancelled: true))")
    check(UpdateController.stops(for: .download, cancelled: true),
          "stops table: a requested stop is honoured during the download",
          "answered \(UpdateController.stops(for: .download, cancelled: true))")
    check(UpdateController.stops(for: .unpack, cancelled: true),
          "stops table: a requested stop is honoured during extraction",
          "answered \(UpdateController.stops(for: .unpack, cancelled: true))")
    check(UpdateController.stops(for: .commit, cancelled: true) == false,
          "stops table: the commit stage refuses to be interrupted even when asked",
          "answered \(UpdateController.stops(for: .commit, cancelled: true))")
}

// Which errors mean "the user stopped this": the list decides whether an attempt renders as a
// cancellation or as a fault, and a swallowed transport cancellation is the named failure.
do {
    check(UpdateInstaller.isCancellation(CancellationError()),
          "recognised: structured CancellationError is a stop, not a fault")
    check(UpdateInstaller.isCancellation(UpdateDownloadError.cancelled),
          "recognised: the download tier's own refusal is a stop")
    check(UpdateInstaller.isCancellation(UpdateInstallError.cancelled(.unpack)),
          "recognised: a stage refusal from the install sequence is a stop")
    check(UpdateInstaller.isCancellation(URLError(.cancelled)),
          "recognised: URLSession's transport cancellation is a stop")
    check(!UpdateInstaller.isCancellation(URLError(.networkConnectionLost)),
          "rejected: a lost connection is still a fault")
    check(!UpdateInstaller.isCancellation(UpdateDownloadError.residueSurvived("/tmp/x")),
          "rejected: surviving staging bytes are reported as a fault, never as a clean stop")
    check(!UpdateInstaller.isCancellation(UpdateInstallError.stagingResidue("/tmp/x")),
          "rejected: a failed cleanup is not a cancellation")
    check(!UpdateInstaller.isCancellation(UpdateDownloadError.tooLarge(16)),
          "rejected: the byte cap stays a refusal")
    check(!UpdateInstaller.isCancellation(UpdateInstallError.swapFailed("boom")),
          "rejected: a swap that failed stays a fault")
}

// Residue reporting has to be checked, not assumed: `try? removeItem` used to be the
// whole cleanup, which told the user "cancelled, nothing was installed" while a
// half-unpacked payload was still on disk. This case makes the removal impossible and
// asserts that the tier notices.
do {
    let fm = FileManager.default
    let trapped = destURL("residue-trap")
    let inner = trapped.appendingPathComponent("payload")
    try? fm.removeItem(at: trapped)
    try! fm.createDirectory(at: inner, withIntermediateDirectories: true)
    try! Data("half an update".utf8).write(to: inner.appendingPathComponent("update.zip.part"))
    // Removing a directory needs write permission on the directory its entries live
    // in, so taking it away from `payload` makes the recursive removal fail for a
    // reason the tier cannot mistake for "nothing was there".
    try! fm.setAttributes([.posixPermissions: 0o555], ofItemAtPath: inner.path)
    var threw = false
    var message = ""
    do { try UpdateInstaller.discardStaging(at: trapped) }
    catch let error as UpdateInstallError {
        threw = true
        message = describeInstallError(error)
    }
    catch { threw = true; message = "other: \(error.localizedDescription)" }
    check(threw, "discardStaging: an impossible cleanup is reported instead of swallowed", message)
    check(message == "stagingResidue",
          "discardStaging: the reported case is the residue case, not a generic failure", message)
    check(fm.fileExists(atPath: trapped.path), "discardStaging: the survivor really is still there, which is what the claim is about")
    // And the other direction: a path that is genuinely gone is not an error, or every
    // cancellation that raced the transfer's own cleanup would lie about residue.
    var missingThrew = false
    do { try UpdateInstaller.discardStaging(at: destURL("never-existed")) }
    catch { missingThrew = true }
    check(!missingThrew, "discardStaging: an already-absent path is a success, not a false alarm")
    try? fm.setAttributes([.posixPermissions: 0o755], ofItemAtPath: inner.path)
    try? fm.removeItem(at: trapped)
    check(!fm.fileExists(atPath: trapped.path), "discardStaging: once the permission is restored the same path removes cleanly")
}

// The download layer on its own: a stop asked for before the transfer must not open a
// socket, and must arrive as this tier's own refusal so the install sequence can
// classify it. Section [5] pins that an ordinary failure keeps its `.part` file for
// resume, so the cancellation path is also where that byte has to go.
do {
    let fm = FileManager.default
    let destination = destURL("dl-cancelled.zip")
    let before = server.count()
    let artifact = makeArtifact(url: "\(server.base)/install-control.zip", size: smallZip.count,
                                sha: sha256(of: smallZip))
    let result = runBlocking {
        try await UpdateDownloader.download(artifact, to: destination, allowLocalHTTP: true,
                                           cancelled: { true })
    }
    var message = "no error"
    switch result {
    case .success: message = "the download completed anyway"
    case .failure(let error):
        if let refusal = error as? UpdateDownloadError {
            message = refusal == .cancelled ? "cancelled" : "other refusal: \(refusal)"
        } else {
            message = "foreign error: \(error.localizedDescription)"
        }
    }
    check(message == "cancelled",
          "download layer: a stop asked for up front is refused as a cancellation", message)
    // The refusal has to be a sentence too, or the About panel shows an empty line and
    // the user cannot tell a stop from a stall.
    let sentence = UpdateDownloadError.cancelled.localizedDescription
    check(!sentence.isEmpty && sentence.lowercased().contains("cancelled"),
          "download layer: the cancellation still renders as a sentence", sentence)
    check(!sentence.contains("/") && !sentence.contains("?"),
          "download layer: that sentence names no path, host or query", sentence)
    check(server.count() == before,
          "download layer: the refused transfer never reached the network",
          "\(server.count() - before) request(s)")
    check(!fm.fileExists(atPath: destination.path)
            && !fm.fileExists(atPath: destination.appendingPathExtension("part").path),
          "download layer: neither the file nor its .part sibling exists afterwards")
}

// The two states must stay apart on screen as well as in the enum, and neither may
// carry a URL, a path or a byte count that a signed feed could choose.
do {
    let cancelledLine = UpdateStatusLine.text(for: .cancelled, strings: L10n.shared) ?? "<nil>"
    let cancelledFa = UpdateStatusLine.text(for: .cancelled, strings: PersianL10n.table) ?? "<nil>"
    let failedLine = UpdateStatusLine.text(for: .failed("The update download was cancelled."),
                                           strings: L10n.shared) ?? "<nil>"
    let failedFa = UpdateStatusLine.text(for: .failed("The update download was cancelled."),
                                         strings: PersianL10n.table) ?? "<nil>"
    check(describe(UpdateController.Phase.cancelled) == "cancelled",
          "presentation: the state has its own name, not a failed(...) shape",
          describe(UpdateController.Phase.cancelled))
    check(UpdateController.Phase.cancelled
            != UpdateController.Phase.failed("The update download was cancelled before it completed."),
          "presentation: a cancellation is a different state from the same words as a failure")
    check(cancelledLine != failedLine && cancelledFa != failedFa,
          "presentation: the cancelled line is not a failure line in either language",
          "\(cancelledLine) / \(failedLine) / \(cancelledFa) / \(failedFa)")
    check(cancelledLine == "Update cancelled. Nothing was installed.",
          "presentation: the English line is the shipped sentence", cancelledLine)
    check(cancelledFa == "به‌روزرسانی لغو شد. چیزی نصب نشد.",
          "presentation: the Persian line is its own translation, not the English one",
          cancelledFa)
    check(!cancelledLine.contains("%@") && !cancelledFa.contains("%@"),
          "presentation: neither line leaks a format specifier, because none is supplied")
    check(!cancelledFa.contains("/") && !cancelledFa.contains(":") && !cancelledLine.contains("?"),
          "presentation: the cancelled lines name no path, host, scheme or query")
    check(cancelledFa.contains("لغو") && cancelledFa.contains("نصب نشد"),
          "presentation: the Persian line says cancelled and says nothing installed", cancelledFa)
}

// A cancelled attempt must not leave the panel busy: `check()` refuses to run while
// `isBusy` is true, so a busy cancellation would strand the user with no retry and no
// way to dismiss the state.
do {
    check(UpdateController.busy(for: .cancelled) == false, "state: a cancellation is not busy, so the user can check again")
    check(UpdateController.busy(for: .downloading("9.9.9")) == true, "state: an in-flight install is still busy, so the cancel button has a job")
    check(UpdateController.busy(for: .failed("x")) == false, "state: a failure is not busy either, which is the behaviour cancellation inherits")
    check(UpdateController.busy(for: .readyToRelaunch("9.9.9")) == false, "state: a completed install is not busy")
}

// `cancelInstallation()` is the affordance the owner approved, and its whole safety
// property is that it only *requests*. Clicking it with no install in flight, or before
// the first gate runs, must not fabricate a state the app did not earn.
do {
    let journal = destURL("controller-journal.json")
    let early = onMain { () -> (String, Bool) in
        let controller = UpdateController(journalURL: journal)
        let before = describe(controller.phase)
        controller.cancelInstallation()
        return (before + " -> " + describe(controller.phase), controller.recoveryFailure == nil)
    }
    check(early.0 == "idle -> idle",
          "controller: cancelling with no attempt running changes no state, so no false "
          + "cancellation can be reported", early.0)
    check(early.1, "controller: building with an injected journal still finds no failure")

    let flag = UpdateCancelFlag()
    check(!flag.isRequested, "flag: a fresh attempt starts uncancelled")
    flag.request()
    flag.request()
    check(flag.isRequested, "flag: a stop request is sticky, so a click cannot be lost by a race")
    let seen = onMain { UpdateController.busy(for: UpdateController.Phase.cancelled) }
    check(!seen, "flag: the phase a stop leads to is not busy, read back on the main actor")
}

// MARK: - [19] TASK #269: the second residue gate, the cap's priority, re-startability

print("\n[19] gate B, the cap-before-cancel ordering, and the re-started attempt")

/// Counts every consultation of a cooperative stop and answers from that count, so a case
/// can report both *what* the tier decided and *how many times it had to ask*. The
/// consultation count is the ordering witness: an outcome alone can be produced by either
/// branch, but "refused after exactly one ask, before the session existed" identifies
/// which branch ran.
final class RS269Stop: @unchecked Sendable {
    private let lock = NSLock()
    private var asks = 0
    private let after: Int
    init(after: Int) { self.after = after }
    func ask() -> Bool {
        lock.lock(); asks += 1; let n = asks; lock.unlock()
        return n >= after
    }
    var count: Int { lock.lock(); defer { lock.unlock() }; return asks }
}

func rs269OK<T>(_ result: Result<T, Error>) -> Bool {
    if case .success = result { return true }
    return false
}

func rs269Summary<T>(_ result: Result<T, Error>) -> String {
    switch result {
    case .success: return "success"
    case .failure(let error): return "failure: \(error)"
    }
}

// ── A. gate B: a removal that reports success and changes nothing ────────────────
//
// `discardStaging` guards the residue twice, and section [18] only ever reached the first
// guard. Its chmod trap makes `removeItem` *throw*, so control leaves at that catch and
// the post-removal re-check is never consulted — measured by the acceptance round:
// hollowing the re-check (mutation M4) left this suite green at its full count, which is
// exactly the "checked, not assumed" failure the reviewer named. The stub below supplies
// the missing shape: the removal succeeds and the bundle survives. It enters through the
// `fileManager:` parameter the shipped function already takes, so no production seam was
// opened for the test.
final class LyingRemovalManager: FileManager {
    private(set) var removeCalls = 0
    private(set) var existsCalls = 0
    /// Reports success without touching the disk: what a removal that raced an external
    /// writer, a suspended volume, or an unlink the filesystem ignored can look like.
    override func removeItem(at url: URL) throws { removeCalls += 1 }
    override func fileExists(atPath path: String) -> Bool { existsCalls += 1; return true }
}

do {
    let fm = FileManager.default
    // Named in the shape a real staged bundle has, because the residue sentence quotes the
    // path back and the claim under test is about *that* name surviving.
    let staged = destURL("RetouchStudio.app.staged")
    try? fm.removeItem(at: staged)
    let executable = staged.appendingPathComponent("Contents/MacOS/RetouchStudio")
    try! fm.createDirectory(at: executable.deletingLastPathComponent(),
                            withIntermediateDirectories: true)
    try! Data("bytes that must not survive a cancelled install".utf8).write(to: executable)
    let before = sha256OfFile(executable)

    let stub = LyingRemovalManager()
    var caseName = "no error"
    var namedPath = ""
    do {
        try UpdateInstaller.discardStaging(at: staged, fileManager: stub)
    } catch let error as UpdateInstallError {
        caseName = describeInstallError(error)
        if case let .stagingResidue(path) = error { namedPath = path }
    } catch {
        caseName = "foreign: \(error.localizedDescription)"
    }

    check(stub.removeCalls == 1 && stub.existsCalls == 2,
          "discardStaging gate B: the lie was attempted once and the path looked at twice, "
          + "which is the re-check actually running",
          "removeCalls=\(stub.removeCalls) existsCalls=\(stub.existsCalls)")
    check(caseName == "stagingResidue",
          "discardStaging gate B: a successful removal that left the bundle is still a refusal",
          caseName)
    check(URL(fileURLWithPath: namedPath).lastPathComponent == staged.lastPathComponent,
          "discardStaging gate B: the refusal names the staged path the owner has to delete",
          namedPath)
    // The sentence the reviewer asked for, asserted as the tier's claim and not as prose:
    // the bytes really did survive a removal that reported success, AND `discardStaging`
    // says so. Under mutation M4 the first two conjuncts stay true (the lie leaves them), so
    // the third is what makes this label a witness of the gate rather than of the stub.
    check(fm.fileExists(atPath: staged.path) && sha256OfFile(executable) == before
            && caseName == "stagingResidue",
          staged.lastPathComponent + " survived a successful removal",
          "payload bytes unchanged: \(before.prefix(12))… · reported as \(caseName)")
    // The negative control: the same tree removed by the real manager goes away without a
    // word, so the refusal above is the lie and not the fixture.
    var honestThrew = ""
    do { try UpdateInstaller.discardStaging(at: staged) }
    catch let error as UpdateInstallError { honestThrew = describeInstallError(error) }
    catch { honestThrew = "foreign" }
    check(honestThrew.isEmpty && !fm.fileExists(atPath: staged.path),
          "discardStaging gate B: the identical path removes cleanly through the real "
          + "manager, so the stub is what the gate caught", honestThrew)
    try? fm.removeItem(at: staged)
}

// ── A′. the nested raw-text constructors on the same route ────────────────────────
//
// `swap` has two `swapFailed` sites — the current→backup rename and the staged→current
// promotion — and the second runs *after* an attempted restore. Until TASK R17-E1 each took
// `error.localizedDescription` verbatim, which is why section [20] now audits the sentence they
// emit; what this block owns is the disk, because a failed swap that leaves a journal, a backup,
// or a bundle that is not the installed one is the outcome the owner cannot recover from.
// Injecting a manager whose renames fail is what reaches either branch at all.
final class FailingRenameManager: FileManager {
    private(set) var moveCalls = 0
    /// The attempts that must fail: 1 = the current→backup rename, 2 = the
    /// staged→current promotion, 3 = the promotion's own rollback. A set so the
    /// nested failure — the reason the rollback exists — is reachable at all.
    let failOn: Set<Int>
    init(failOn: Int) { self.failOn = [failOn] }
    init(failOn: [Int]) { self.failOn = Set(failOn) }
    override func moveItem(at srcURL: URL, to dstURL: URL) throws {
        moveCalls += 1
        if failOn.contains(moveCalls) {
            throw NSError(domain: NSCocoaErrorDomain, code: NSFileWriteUnknownError,
                          userInfo: [NSLocalizedDescriptionKey:
                              "The operation couldn’t be completed (rename of "
                              + "\(srcURL.lastPathComponent) failed)"])
        }
        try super.moveItem(at: srcURL, to: dstURL)
    }
}

do {
    let fm = FileManager.default
    let parent = destURL("swap-fail")
    try? fm.removeItem(at: parent)
    try! fm.createDirectory(at: parent, withIntermediateDirectories: true)
    // Production shape: `unpack` hands `swap` a real `.app` inside the staging directory, so
    // the fixture must too. A name ending in `.staged` is refused by `isApplicationBundle`
    // (UpdateVerification.swift:179) before any rename is attempted, which would witness the
    // guard at :325 rather than the two `swapFailed` branches this block exists for.
    let staging = parent.appendingPathComponent("Staging")
    try! fm.createDirectory(at: staging, withIntermediateDirectories: true)
    let installed = parent.appendingPathComponent("RetouchStudio.app")
    let stagedApp = staging.appendingPathComponent("RetouchStudio.app")
    writeBundle(at: installed, version: "1.0.0", executable: Data("OLD-BINARY".utf8))
    writeBundle(at: stagedApp, version: "9.9.9", executable: Data("NEW-BINARY".utf8))
    let oldFingerprint = bundleFingerprint(installed)
    let newFingerprint = bundleFingerprint(stagedApp)

    // Site 1: the first rename fails. Nothing has moved, so the installed bundle must be
    // untouched and the journal this call wrote must be taken back down.
    let first = FailingRenameManager(failOn: 1)
    let journalOne = destURL("journal-swap-first.json")
    var errorOne: Error?
    var swapOne = "no error"
    do { try UpdateInstaller.swap(stagedApp: stagedApp, over: installed,
                                  journalURL: journalOne, fileManager: first) }
    catch { errorOne = error }
    if let installError = errorOne as? UpdateInstallError { swapOne = describeInstallError(installError) }
    let survivorsOne = ((try? fm.contentsOfDirectory(atPath: parent.path)) ?? [])
        .filter { $0.contains(".backup-") }
    check(swapOne == "swapFailed" && first.moveCalls == 1,
          "swap site 1: a failing current→backup rename reports swapFailed after one attempt",
          swapOne + " moveCalls=\(first.moveCalls)")
    check(!fm.fileExists(atPath: journalOne.path) && survivorsOne.isEmpty
            && bundleFingerprint(installed) == oldFingerprint
            && bundleFingerprint(stagedApp) == newFingerprint,
          "swap site 1: the failed rename leaves no journal, no backup sibling, and both "
          + "bundles exactly where they were",
          "journal=\(fm.fileExists(atPath: journalOne.path)) backups=\(survivorsOne.count) "
          + "installed=\(bundleFingerprint(installed))")

    // Site 2: the first rename succeeds and the promotion fails. The shipped code restores
    // the backup, deletes the journal, and refuses; a user who cannot tell that the old
    // version came back is the failure this branch exists to prevent.
    let second = FailingRenameManager(failOn: 2)
    let journalTwo = destURL("journal-swap-second.json")
    var errorTwo: Error?
    var swapTwo = "no error"
    do { try UpdateInstaller.swap(stagedApp: stagedApp, over: installed,
                                  journalURL: journalTwo, fileManager: second) }
    catch { errorTwo = error }
    if let installError = errorTwo as? UpdateInstallError { swapTwo = describeInstallError(installError) }
    let survivorsTwo = ((try? fm.contentsOfDirectory(atPath: parent.path)) ?? [])
        .filter { $0.contains(".backup-") }
    check(swapTwo == "swapFailed" && second.moveCalls == 3,
          "swap site 2: a failing staged→current rename is reported after the restore was attempted",
          swapTwo + " moveCalls=\(second.moveCalls)")
    check(bundleFingerprint(installed) == oldFingerprint && !fm.fileExists(atPath: journalTwo.path)
            && survivorsTwo.isEmpty,
          "swap site 2: the previous version is back in place, byte-for-byte, with no journal "
          + "and no backup left behind",
          "fingerprint=\(bundleFingerprint(installed)) journal=\(fm.fileExists(atPath: journalTwo.path))")
    check([errorOne, errorTwo].allSatisfy { error in
        guard let error else { return false }
        return !UpdateInstaller.isCancellation(error)
    }, "swap: neither rename failure is reclassified as the owner's stop, so the panel cannot "
       + "report a clean cancellation over a half-moved bundle")
    // The residue this route can leave is the staged bundle, and the real manager clears it
    // with nothing thrown — the refusal above came from the rename, not from the fixture.
    var cleanThrew = ""
    do { try UpdateInstaller.discardStaging(at: stagedApp) }
    catch let error as UpdateInstallError { cleanThrew = describeInstallError(error) }
    check(cleanThrew.isEmpty && !fm.fileExists(atPath: stagedApp.path),
          "swap: the staged bundle of a failed swap is ordinary staging, removable without a "
          + "residue claim", cleanThrew)
    try? fm.removeItem(at: parent)
    try? fm.removeItem(at: journalTwo)
}

// ── A″. site 3: the promotion fails and the rollback fails behind it ───────────────
//
// Site 2 above witnesses the restore that *works*. The branch that needs the journal is
// the one where that same restore fails: `current` does not exist, the previous bundle is
// parked at a dotted name nothing else looks for, and the shipped code deleted the journal
// on its way out. `recover` short-circuits on an absent journal (UpdateVerification.swift:389)
// and reports `.none`, so the launch path finds neither an application bundle nor a record
// that one was ever moved. Keeping the journal converts that into a transaction `recover`
// can finish, which is the whole difference between a failed update and an unbootable app.
do {
    let fm = FileManager.default
    let parent = destURL("swap-fail-restore")
    try? fm.removeItem(at: parent)
    try! fm.createDirectory(at: parent, withIntermediateDirectories: true)
    let staging = parent.appendingPathComponent("Staging")
    try! fm.createDirectory(at: staging, withIntermediateDirectories: true)
    let installed = parent.appendingPathComponent("RetouchStudio.app")
    let stagedApp = staging.appendingPathComponent("RetouchStudio.app")
    writeBundle(at: installed, version: "1.0.0", executable: Data("OLD-BINARY".utf8))
    writeBundle(at: stagedApp, version: "9.9.9", executable: Data("NEW-BINARY".utf8))
    let oldFingerprint = bundleFingerprint(installed)
    let newFingerprint = bundleFingerprint(stagedApp)
    let journalThree = destURL("journal-swap-third.json")
    try? fm.removeItem(at: journalThree)

    let third = FailingRenameManager(failOn: [2, 3])
    var errorThree: Error?
    var swapThree = "no error"
    do { try UpdateInstaller.swap(stagedApp: stagedApp, over: installed,
                                  journalURL: journalThree, fileManager: third) }
    catch { errorThree = error }
    if let installError = errorThree as? UpdateInstallError { swapThree = describeInstallError(installError) }
    let backups = ((try? fm.contentsOfDirectory(atPath: parent.path)) ?? [])
        .filter { $0.contains(".backup-") }
    check(swapThree == "restoreFailed" && third.moveCalls == 3,
          "swap site 3: a failed promotion whose rollback also fails refuses as the restore it "
          + "is, not as the promotion that started it", swapThree + " moveCalls=\(third.moveCalls)")
    check(fm.fileExists(atPath: journalThree.path) && !fm.fileExists(atPath: installed.path)
            && backups.count == 1 && bundleFingerprint(stagedApp) == newFingerprint
            && bundleFingerprint(parent.appendingPathComponent(backups.first ?? "")) == oldFingerprint,
          "swap site 3: the journal survives, so the interrupted install still names both "
          + "bundles instead of leaving one at an unrecorded path",
          "journal=\(fm.fileExists(atPath: journalThree.path)) backups=\(backups) "
          + "installed=\(fm.fileExists(atPath: installed.path))")

    // The journal is only worth keeping if `recover` can finish the transaction with it.
    var recoveryThree = "<threw>"
    do { recoveryThree = "\(try UpdateInstaller.recover(journalURL: journalThree))" }
    catch { }
    check(recoveryThree == "completed" && bundleFingerprint(installed) == newFingerprint
            && !fm.fileExists(atPath: journalThree.path),
          "swap site 3 recovery: with the staged bundle still on disk the promotion completes on "
          + "the next pass and the record clears itself",
          "recovery=\(recoveryThree) installed=\(bundleFingerprint(installed)) "
          + "journal=\(fm.fileExists(atPath: journalThree.path))")
    try? fm.removeItem(at: parent)
    try? fm.removeItem(at: journalThree)

    // The other half of the same record: staged is gone (discarded, or never copied back),
    // so only the backup can be salvaged. Without the journal this state is indistinguishable
    // from "there was never an install".
    let parentB = destURL("swap-fail-restore-b")
    try? fm.removeItem(at: parentB)
    try! fm.createDirectory(at: parentB, withIntermediateDirectories: true)
    let stagingB = parentB.appendingPathComponent("Staging")
    try! fm.createDirectory(at: stagingB, withIntermediateDirectories: true)
    let installedB = parentB.appendingPathComponent("RetouchStudio.app")
    let stagedB = stagingB.appendingPathComponent("RetouchStudio.app")
    writeBundle(at: installedB, version: "1.0.0", executable: Data("OLD-BINARY".utf8))
    writeBundle(at: stagedB, version: "9.9.9", executable: Data("NEW-BINARY".utf8))
    let journalFour = destURL("journal-swap-fourth.json")
    try? fm.removeItem(at: journalFour)
    let fourth = FailingRenameManager(failOn: [2, 3])
    do { try UpdateInstaller.swap(stagedApp: stagedB, over: installedB,
                                  journalURL: journalFour, fileManager: fourth) }
    catch { }
    try? fm.removeItem(at: stagedB)
    var recoveryFour = "<threw>"
    do { recoveryFour = "\(try UpdateInstaller.recover(journalURL: journalFour))" }
    catch { }
    check(recoveryFour == "rolledBack" && bundleFingerprint(installedB) == oldFingerprint
            && !fm.fileExists(atPath: journalFour.path)
            && ((try? fm.contentsOfDirectory(atPath: parentB.path)) ?? [])
                .filter { $0.contains(".backup-") }.isEmpty,
          "swap site 3 recovery without the staged bundle: the kept journal restores the "
          + "previous version, clears the record, and leaves no backup sibling",
          "recovery=\(recoveryFour) installed=\(bundleFingerprint(installedB)) "
          + "journal=\(fm.fileExists(atPath: journalFour.path))")
    try? fm.removeItem(at: parentB)
    try? fm.removeItem(at: journalFour)
}

// ── C. the cap's priority over the stop ──────────────────────────────────────────
//
// `didWriteData` tests the byte budget before it asks about cancellation, and the shipped
// comment says that order is deliberate. Nothing pinned it: putting `!cancelled() &&` in
// front of the budget test — which reads like a harmless tidy-up, "no need to complain
// about size if we are stopping anyway" — relabels a hostile over-budget body as a user
// cancellation, and the tier then reports a clean stop, deletes the resume byte, and says
// nothing about the feed that overran its signed length. Both halves of the ordering are
// asserted here on one mechanism: a stop that is already wanted from the first progress
// callback onward.
//
// Determinism note: the over-budget case relies on the first `didWriteData` of an
// unthrottled 64 KiB loopback body carrying more than the 8-byte signed budget. That is
// how Foundation reads a socket that already has the bytes; a first callback of ≤8 bytes
// would show up as a red "cancelled" line naming the outcome and the ask count, so the
// assumption fails loudly rather than quietly. The in-budget case is throttled to one byte
// per callback, which makes its first callback 1 byte and needs no such assumption.
do {
    let fm = FileManager.default
    let overRoute = "/stop-vs-cap.zip"
    let underRoute = "/stop-under-cap.zip"
    server.serveData(overRoute, Data(repeating: 0x42, count: 65_536))
    server.serveData(underRoute, Data(repeating: 0x43, count: 256), delayMicroseconds: 100)

    let stop = RS269Stop(after: 2)
    let over = makeArtifact(url: "\(server.base)\(overRoute)", size: 8,
                            sha: String(repeating: "0", count: 64))
    let overDest = destURL("stop-vs-cap.zip")
    try? fm.removeItem(at: overDest)
    var overVerdict = "success"
    switch runBlocking({ try await UpdateDownloader.download(over, to: overDest,
                                                             allowLocalHTTP: true,
                                                             cancelled: { stop.ask() }) }) {
    case .success: overVerdict = "the over-budget body was accepted"
    case .failure(let error):
        overVerdict = (error as? UpdateDownloadError).map { "\($0)" } ?? "foreign: \(error)"
    }
    check(overVerdict == "tooLarge(8)",
          "the byte cap outranks a stop that was already wanted on the same callback",
          "outcome=\(overVerdict) asks=\(stop.count) sent=\(server.bytesWritten(to: overRoute))")
    check(stop.count == 1,
          "the over-budget refusal is the cap branch deciding: the stop was consulted once, "
          + "before the session existed, and never during the transfer", "asks=\(stop.count)")

    // The complement, so the ordering claim cannot be satisfied by a tier that ignores
    // cancellation: while the body is still inside its signed budget, the very same
    // already-wanted stop wins and is refused as a cancellation.
    let soon = RS269Stop(after: 2)
    let under = makeArtifact(url: "\(server.base)\(underRoute)", size: 256,
                             sha: String(repeating: "0", count: 64))
    let underDest = destURL("stop-under-cap.zip")
    try? fm.removeItem(at: underDest)
    var underVerdict = "success"
    switch runBlocking({ try await UpdateDownloader.download(under, to: underDest,
                                                             allowLocalHTTP: true,
                                                             cancelled: { soon.ask() }) }) {
    case .success: underVerdict = "the transfer completed despite the stop"
    case .failure(let error):
        underVerdict = (error as? UpdateDownloadError).map { "\($0)" } ?? "foreign: \(error)"
    }
    check(underVerdict == "cancelled",
          "inside the signed budget the same stop is honoured mid-transfer, not deferred to a boundary",
          "outcome=\(underVerdict) asks=\(soon.count) sent=\(server.bytesWritten(to: underRoute))")
    check(!fm.fileExists(atPath: overDest.path) && !fm.fileExists(atPath: underDest.path),
          "neither a cap refusal nor a cancellation promotes a destination file",
          "over-cap part=\(fm.fileExists(atPath: overDest.appendingPathExtension("part").path)) "
          + "cancelled part=\(fm.fileExists(atPath: underDest.appendingPathExtension("part").path))")
}

// ── D. re-startability: the claim a probe made and no check held ──────────────────
//
// An owner who presses Cancel and then presses Install again must be able to finish. The
// acceptance round proved that only with a throwaway probe, so nothing committed here
// could catch a change that broke it. Five shapes are committed below: the stop itself, a
// fresh route, the *same* route whose connection was aborted, a destination whose `.part`
// was left by an unrelated crashed attempt, and the same destination twice. Each asserts
// real bytes at the destination, and one witness says *how* the retry happened: the fixture
// server now records whether any request carried a `Range:` header, so "re-startable"
// cannot quietly become "resumed from a stale offset".
do {
    let fm = FileManager.default
    let body = Data(repeating: 0x5A, count: 4096)
    let digest = sha256(of: body)
    let abortedRoute = "/restart-aborted.zip"
    let freshRoute = "/restart-fresh.zip"
    server.serveData(abortedRoute, body, delayMicroseconds: 60)
    server.serveData(freshRoute, body)

    // 1. Stop a transfer that is genuinely mid-body. The fixture writes one byte per 60 µs, so
    //    the layer consults the stop many times before the body ends; asking from the third
    //    consultation means the first progress callback sees it live. Measured on this machine:
    //    four consultations, then the refusal — hence `>= 3` rather than an exact count, because
    //    the exact figure is URLSession's chunking decision, not a tier invariant.
    let stop = RS269Stop(after: 3)
    let first = makeArtifact(url: "\(server.base)\(abortedRoute)", size: body.count, sha: digest)
    let firstDest = destURL("restart-aborted.zip")
    try? fm.removeItem(at: firstDest)
    var stopVerdict = "success"
    switch runBlocking({ try await UpdateDownloader.download(first, to: firstDest,
                                                             allowLocalHTTP: true,
                                                             cancelled: { stop.ask() }) }) {
    case .success: stopVerdict = "the throttled transfer finished before the stop asked"
    case .failure(let error):
        stopVerdict = (error as? UpdateDownloadError).map { "\($0)" } ?? "foreign: \(error)"
    }
    // The client-side facts only. `sawAbort` is deliberately *not* asserted here: the fixture
    // serves one byte per 60 µs, so its own write loop is still running when this call returns
    // and `noteWrite` cannot have recorded yet. The same witness is asserted after the retry
    // below, where it is settled — asserting a lagging server counter here would test the
    // fixture's threading, not the tier.
    check(stopVerdict == "cancelled" && stop.count >= 3,
          "re-startability setup: the throttled route is stopped while its body is still in flight",
          "outcome=\(stopVerdict) asks=\(stop.count) of the \(body.count)-byte body, so the stop "
          + "landed mid-transfer (server abort witness asserted after the retry)")
    check(!fm.fileExists(atPath: firstDest.path)
            && !fm.fileExists(atPath: firstDest.appendingPathExtension("part").path),
          "re-startability setup: the stopped attempt leaves no destination and no .part sibling")

    // 2. The ordinary retry: a different route, a different destination, no stop asked.
    let retry = makeArtifact(url: "\(server.base)\(freshRoute)", size: body.count, sha: digest)
    let retryDest = destURL("restart-fresh.zip")
    try? fm.removeItem(at: retryDest)
    let retryResult = runBlocking({ try await UpdateDownloader.download(retry, to: retryDest,
                                                                       allowLocalHTTP: true) })
    let retryBytes = (try? Data(contentsOf: retryDest)) ?? Data()
    check(rs269OK(retryResult) && retryBytes == body,
          "re-startability: the next attempt on a fresh route downloads every signed byte",
          "outcome=\(rs269Summary(retryResult)) bytes=\(retryBytes.count) of \(body.count)")

    // 3. The hostile retry: the same route whose previous connection was aborted. A fixture
    //    that kept the dead socket, or a client that trusted a stale offset, fails here
    //    instead of in the owner's About panel.
    let again = makeArtifact(url: "\(server.base)\(abortedRoute)", size: body.count, sha: digest)
    let againDest = destURL("restart-same-route.zip")
    try? fm.removeItem(at: againDest)
    let againResult = runBlocking({ try await UpdateDownloader.download(again, to: againDest,
                                                                       allowLocalHTTP: true) })
    let againBytes = (try? Data(contentsOf: againDest)) ?? Data()
    check(rs269OK(againResult) && againBytes == body,
          "re-startability: retrying the aborted route returns the whole payload, not the tail of a dead socket",
          "outcome=\(rs269Summary(againResult)) bytes=\(againBytes.count) of \(body.count)")
    // The comment above asserted the abort witness "after the retry, where it is
    // settled" — but the retry is a different socket and does not schedule the dead
    // connection's handler, so "settled" was an assumption, not a synchronisation.
    // Enforce it with the same bounded wait the mid-transfer case uses. The needed
    // state here is specifically the ABORT record: this route's `bytesWritten` also
    // carries the retry's complete body, so a sentinel-based wait could be satisfied
    // by request 2 while request 1 is still unrecorded.
    awaitServerNote { server.sawAbort(abortedRoute) }
    let routeRequests = server.paths().filter { $0 == abortedRoute }.count
    check(routeRequests == 2 && server.sawAbort(abortedRoute),
          "re-startability: the aborted route was asked twice and its first response really died "
          + "mid-body, so the retry transferred instead of reusing a dead socket",
          "\(routeRequests) requests, \(server.bytesWritten(to: abortedRoute)) bytes written in total, "
          + "an interrupted response=\(server.sawAbort(abortedRoute))")
    check(!server.sawRangeHeader(abortedRoute) && !server.sawRangeHeader(freshRoute)
            && server.rangeRequests == 0,
          "re-startability: no request in the run carried a Range header, so a retry is a fresh "
          + "full GET and not a resume from a stale offset",
          "range-bearing requests=\(server.rangeRequests)")

    // 4. A stale `.part` the tier did not write: 9 999 random bytes planted under the
    //    staging name, as a crashed attempt would leave. A resume-merging client produces a
    //    corrupt file here; the shipped pre-flight clear is what makes the digest pass.
    let staleDest = destURL("restart-stale.zip")
    let stalePart = staleDest.appendingPathExtension("part")
    try? fm.removeItem(at: staleDest)
    try! Data((0..<9_999).map { _ in UInt8.random(in: 0...255) }).write(to: stalePart)
    let stale = makeArtifact(url: "\(server.base)\(freshRoute)", size: body.count, sha: digest)
    let staleResult = runBlocking({ try await UpdateDownloader.download(stale, to: staleDest,
                                                                       allowLocalHTTP: true) })
    let staleBytes = (try? Data(contentsOf: staleDest)) ?? Data()
    check(rs269OK(staleResult) && staleBytes == body,
          "re-startability: foreign bytes under the .part name are replaced, never merged into the payload",
          "outcome=\(rs269Summary(staleResult)) bytes=\(staleBytes.count) planted=9999")
    check(!fm.fileExists(atPath: stalePart.path),
          "re-startability: the successful run consumes the stale staging name it inherited")

    // 5. The same destination twice with no stop asked at all: idempotent promotion.
    let twice = destURL("restart-twice.zip")
    try? fm.removeItem(at: twice)
    let one = makeArtifact(url: "\(server.base)\(freshRoute)", size: body.count, sha: digest)
    _ = runBlocking({ try await UpdateDownloader.download(one, to: twice, allowLocalHTTP: true) })
    let two = makeArtifact(url: "\(server.base)\(freshRoute)", size: body.count, sha: digest)
    let secondResult = runBlocking({ try await UpdateDownloader.download(two, to: twice,
                                                                        allowLocalHTTP: true) })
    let twiceBytes = (try? Data(contentsOf: twice)) ?? Data()
    check(rs269OK(secondResult) && twiceBytes == body,
          "re-startability: a second attempt at the same destination overwrites instead of erroring",
          "outcome=\(rs269Summary(secondResult)) bytes=\(twiceBytes.count)")
    try? fm.removeItem(at: twice)
}

// MARK: - [20] R17-E1: the child that will not die, and the foreign string that gets quoted

print("\n[20] R17-E1: bounded reap, the swap payload witnesses, and the funnel's recorded boundary")

// Two residuals from the update-tier register, both about what happens when a step this tier
// started does not answer. The first is a child process: until this slice the extraction step
// ended in an unbounded `waitUntilExit()`, so a `ditto` that ignored SIGTERM was
// indistinguishable from a slow machine and the install thread simply stopped returning. The
// second is a string: three constructors took `error.localizedDescription` verbatim, so
// whatever Foundation chose to put in that sentence — including a request URL with its
// signature — reached the About panel. Section [17] already audits the funnel itself, and
// section [19] A′ already audits the *disk* outcome of both `swap` failure branches; what
// neither can see is what those branches now *say*, which is what the payload witnesses below
// are for. The funnel's own `"://"` precondition — an instance of the S-4 class
// `Docs/UPDATE_SYSTEM.md:333` names — is recorded open at the end of this section, not widened.

/// A scripted stand-in for the extraction child. `ignoresTerm` is not a hypothetical:
/// `Process.terminate()` is SIGTERM, and SIGTERM is catchable — measured before this seam was
/// written, a `/bin/sh` child that trapped TERM stayed `isRunning == true` indefinitely.
/// `survivesKill` is the branch no real child can be made to produce deterministically, which
/// is exactly why `reapBounded` takes three closures instead of a `Process`.
final class ScriptedChild {
    private(set) var terminateCalls = 0
    private(set) var killCalls = 0
    var alive = true
    let ignoresTerm: Bool
    let survivesKill: Bool
    init(ignoresTerm: Bool = false, survivesKill: Bool = false) {
        self.ignoresTerm = ignoresTerm
        self.survivesKill = survivesKill
    }
    var isRunning: Bool { alive }
    func terminate() { terminateCalls += 1; if !ignoresTerm { alive = false } }
    func forceKill() { killCalls += 1; if !survivesKill { alive = false } }
}

/// Drives the shipped seam with a scripted child and millisecond bounds, so the suite pays the
/// wait in the same proportions the tier does without sleeping for two `reapDeadline`s.
func reapScripted(_ child: ScriptedChild, soft: TimeInterval, hard: TimeInterval)
    -> (outcome: UpdateInstaller.UpdateChildOutcome, elapsed: TimeInterval) {
    let started = Date()
    let outcome = UpdateInstaller.reapBounded(isRunning: { child.isRunning },
                                             terminate: { child.terminate() },
                                             forceKill: { child.forceKill() },
                                             softBound: soft, hardBound: hard, poll: 0.01)
    return (outcome, Date().timeIntervalSince(started))
}

do {
    // The ordinary case: one signal, no escalation. A seam that always escalated to SIGKILL
    // would still pass the two checks below, which is why `killCalls == 0` is asserted here.
    let obedient = ScriptedChild()
    let quick = reapScripted(obedient, soft: 0.5, hard: 0.5)
    check(quick.outcome == .terminated && obedient.terminateCalls == 1
            && obedient.killCalls == 0 && !obedient.isRunning,
          "reap gate 1: a child that obeys SIGTERM is reaped by the first signal and never escalated",
          "outcome=\(quick.outcome) terminate=\(obedient.terminateCalls) kill=\(obedient.killCalls)")

    // The case the register described: TERM is trapped, so the tier must break its own child to
    // be entitled to delete the tree it was writing into. `.forceKilled` and not `.terminated`
    // is the honest verdict, and the caller's refusal text depends on which one it got.
    let stubborn = ScriptedChild(ignoresTerm: true)
    let escalated = reapScripted(stubborn, soft: 0.3, hard: 0.3)
    check(escalated.outcome == .forceKilled && stubborn.killCalls == 1 && !stubborn.isRunning,
          "reap gate 2: a child that traps TERM is broken by SIGKILL and the verdict says so",
          "outcome=\(escalated.outcome) terminate=\(stubborn.terminateCalls) kill=\(stubborn.killCalls)")

    // The refusal branch. No signal the tier may send can produce this against a real process,
    // so the seam's contract is the one thing under test: it must *return*, and it must return
    // "survived" rather than keep waiting. The bound is measured, not assumed, because a caller
    // that looped on the two signals instead of answering would otherwise stay green forever.
    let unkillable = ScriptedChild(ignoresTerm: true, survivesKill: true)
    let survived = reapScripted(unkillable, soft: 0.2, hard: 0.2)
    check(survived.outcome == .survived && unkillable.terminateCalls == 1
            && unkillable.killCalls == 1 && survived.elapsed < 1.5,
          "reap gate 3: a child no signal takes is reported as survived in bounded time, "
          + "not waited out", String(format: "outcome=%@ elapsed=%.2fs against a 0.2s+0.2s configured "
                                     + "bound; the asserted wall-clock ceiling is 1.5s",
                                     "\(survived.outcome)", survived.elapsed))

    // And the seam against a real process, because the three scripted cases above only prove the
    // closures are called in the right order — the SIGKILL escalation, the half this tier adds to
    // Foundation, is only exercised here. Measured before this block was written, with four shells
    // and a 3 s observation window: an untrapped `/bin/sh` under `terminate()` flipped
    // `isRunning` in 0.03 s and died with status 15, while `trap '' TERM` survived the whole
    // window and only died to `kill(pid, SIGKILL)` with status 9. So the child's own
    // `terminationStatus` is the evidence that the escalation did the work, and 15 here means the
    // signal the tier sends first is what killed it.
    //
    // The loop keeps `sh` as the parent of its own `sleep`, so the kill leaves at most a
    // five-second orphan. `SIGKILL` cannot be caught or ignored, which is why the trailing
    // `waitUntilExit()` is not the unbounded wait this slice exists to remove: either the seam
    // already saw the child die, or the last possible signal is about to take it.
    let shell = Process()
    shell.executableURL = URL(fileURLWithPath: "/bin/sh")
    // The readiness file is not decoration. bash 3.2 (this machine's /bin/sh) has to *execute*
    // the trap builtin before SIGTERM is ignorable, and a child launched and signalled ten
    // milliseconds apart dies during its own startup: measured as a first run of this block,
    // where the seam reported `.terminated` for a shell that never got as far as the trap. The
    // poll below makes "the trap is installed" a condition instead of an assumption, with a bound
    // so a machine that cannot start /bin/sh reports a failure rather than hanging the suite.
    let ready = destURL("term-trapper-ready")
    try? FileManager.default.removeItem(at: ready)
    shell.arguments = ["-c", "trap '' TERM; : > '\(ready.path)'; while :; do sleep 5; done"]
    var realOutcome = "could not launch"
    var realStatus = Int32(-1)
    do {
        try shell.run()
        let announcedBy = Date().addingTimeInterval(10)
        while !FileManager.default.fileExists(atPath: ready.path) && Date() < announcedBy {
            Thread.sleep(forTimeInterval: 0.02)
        }
        realOutcome = String(describing: UpdateInstaller.reapBounded(
            isRunning: { shell.isRunning },
            terminate: { shell.terminate() },
            forceKill: { kill(shell.processIdentifier, SIGKILL) },
            softBound: 1.0, hardBound: 5.0, poll: 0.02))
        shell.waitUntilExit()
        realStatus = shell.terminationStatus
    } catch {
        // Left as a failed check with the launch error as its detail rather than a skip: a
        // machine where /bin/sh is not runnable must say so on the log instead of quietly
        // dropping the one behavioural witness for the SIGKILL path.
        realOutcome = "launch failed: \(error.localizedDescription)"
    }
    check(realOutcome == "forceKilled" && realStatus == 9
            && FileManager.default.fileExists(atPath: ready.path),
          "reap gate 4: against a real /bin/sh child that has installed a TERM trap, the shipped "
          + "SIGKILL escalation is what ends the wait",
          "outcome=\(realOutcome) terminationStatus=\(realStatus) "
          + "(9 = SIGKILL, 15 = the first signal took it) ready=\(ready.lastPathComponent)")
    try? FileManager.default.removeItem(at: ready)
    if shell.isRunning { kill(shell.processIdentifier, SIGKILL) }
}

// ── The consequence of the verdict: only `.survived` is a refusal ─────────────────────
//
// Gate 3 proves the seam answers "survived"; nothing above proves anyone acts on the answer.
// That is exactly where a hang used to be readable as success: if `.survived` fell through to
// the caller's cleanup path, an install with a live writer still inside the staging tree would
// have reported a clean, refusal-free result. The two non-refusal arms are checked too, because
// a seam that refused every outcome would also "fix" the hang while breaking every ordinary
// install. Dated correction, 2026-12-01 (TASK R18-C, handoff H7): the sentence below is NOT "a literal, not
// a value rebuilt through the helper" — gate 5 composes it from `UpdateInstaller.unpackDeadline` and
// `.reapDeadline`, the same two constants the tier interpolates at `UpdateVerification.swift:538`, so gate 5
// pins the *composition* of the disclosure and can never pin the numbers. Section [17] site 7's reason still
// holds for the shape; the values are asserted by reap gate 9, added under H7 for exactly that gap.
do {
    let why = "outlived \(Int(UpdateInstaller.unpackDeadline))s of extraction"
    let sentence = "ditto \(why) and survived SIGTERM and SIGKILL "
        + "(\(Int(UpdateInstaller.reapDeadline))s each)"
    let refusal = UpdateInstaller.extractionRefusal(.survived, why: why)
    var detail = "<nil>"
    var caseName = "<nil>"
    if let refusal {
        caseName = describeInstallError(refusal)
        if case .unpackFailed(let text) = refusal { detail = text }
    }
    check(refusal != nil && detail == sentence,
          "reap gate 5: a child that survived both signals is refused with a sentence naming both "
          + "signals, both bounds and the reason the wait ended",
          "case=\(caseName) detail=\(detail)")
    check(caseName == "unpackFailed",
          "reap gate 6: the survival refusal reuses the case the callers' cleanup paths already "
          + "render, so no residue rule had to be widened for it", caseName)
    check(UpdateInstaller.extractionRefusal(.terminated, why: why) == nil,
          "reap gate 7: a child that obeyed SIGTERM raises no refusal", "terminated")
    check(UpdateInstaller.extractionRefusal(.forceKilled, why: why) == nil,
          "reap gate 8: escalating to SIGKILL is not itself a failure, so it raises no refusal",
          "forceKilled")
}

// ── The two bounds themselves (TASK R18-C, handoff H7) ────────────────────────────────
//
// Gates 1-8 above prove the seam waits, escalates, answers and refuses. None of them can see the
// numbers: gate 5 rebuilds its sentence from the same constants the tier interpolates, and the
// scripted reap passes 0.2 s of its own. So until this section, `unpackDeadline = 900`,
// `reapDeadline = 60` and `reapPoll = 0.02` were load-bearing only as prose — an edit to any of
// the three was invisible to the suite, and each of them is the difference between "an install
// stops implying it might still succeed" and an unbounded wait wearing a bound's name. 900 and 60
// are measured, not tuned (the source comments at `UpdateVerification.swift:456-472` record the
// measurements), which is why asserting them is a regression gate and not a pin to today's
// preference: changing one is a deliberate product decision that should cost a commit here.
// This section changes no production behaviour and widens no disclosure boundary; it reads.
do {
    check(UpdateInstaller.unpackDeadline == 900 && UpdateInstaller.reapDeadline == 60
            && UpdateInstaller.reapPoll == 0.02,
          "reap gate 9: the extraction bound is 900 s, each signal bound is 60 s and the reap polls every "
          + "20 ms, the values the source records as measured",
          "unpack=\(UpdateInstaller.unpackDeadline) reap=\(UpdateInstaller.reapDeadline) "
          + "poll=\(UpdateInstaller.reapPoll)")
}

// ── The shapes the payload checks cannot see, anchored where they live ─────────────────
// The counts below would not go red on a revert of the routing, so they are not the primary
// witness: they exist for what no fixture reaches — a wait hidden behind a new condition, a
// signal a second code path duplicates, a fourth constructor that takes a raw description.

do {
    let root = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let verificationURL = URL(fileURLWithPath: root)
        .appendingPathComponent("Sources/RetouchStudio/Core/UpdateVerification.swift")
    let controllerURL = URL(fileURLWithPath: root)
        .appendingPathComponent("Sources/RetouchStudio/Core/UpdateController.swift")
    let verificationText = (try? Data(contentsOf: verificationURL)).flatMap {
        String(data: $0, encoding: .utf8)
    }
    let controllerText = (try? Data(contentsOf: controllerURL)).flatMap {
        String(data: $0, encoding: .utf8)
    }
    check(verificationText != nil && controllerText != nil,
          "both update-tier sources are readable for the R17-E1 site anchors",
          "RETOUCH_TESTS_ROOT=[\(root)]")
    let verificationLines = (verificationText ?? "").components(separatedBy: "\n")
    let controllerLines = (controllerText ?? "").components(separatedBy: "\n")

    // One wait, and it is the guarded one: exactly the call shape the bounded loop is supposed
    // to have left behind. The dot is what keeps the four comments in `unpack` that *name*
    // `waitUntilExit()` from counting as call sites.
    let waits = verificationLines.filter { $0.contains(".waitUntilExit()") }.count
    let reapCalls = verificationLines.filter { $0.contains("try reapExtraction(process") }.count
    let polls = verificationLines.filter { $0.hasPrefix(
        "        while process.isRunning && Date() < extractionEnds {") }.count
    // The signal the cancel branch owes its child, and the reap it must precede: no payload can see it — `reapExtraction` reaches the same
    // `Process` through `stop(... terminate:)` and signals again, so a deleted call changes nothing readable. The term is therefore textual,
    // keyed to the line `reapCalls` pins: it counts LINES whose trimmed text does not start with //, so RED are a deleted call, a move past the
    // first reap, or any second such line before it, while a whole-line // mention, a mention on the call's own line, indentation and joins stay GREEN.
    let askedReap = verificationLines.firstIndex { $0.contains("try reapExtraction(process") } ?? verificationLines.count
    let cancelSignals = verificationLines.prefix(askedReap).filter { !$0.trimmingCharacters(in: .whitespaces).hasPrefix("//") && $0.contains(".terminate()") }.count
    check(witness(4, waits == 1 && reapCalls == 2 && polls == 1 && cancelSignals == 1),
          "unpack has exactly one wait, it follows a bounded loop, both fall-through paths run the reap, and the cancel branch signals its own child before reaping it",
          "waits=\(waits) reapCalls=\(reapCalls) boundedLoop=\(polls) cancelSignals=\(cancelSignals)")

    // No constructor in the tier takes a foreign sentence verbatim any more, and the count of
    // the routed form is pinned so a fourth raw site cannot be added unnoticed.
    let raw = verificationLines.filter { $0.contains("Failed(error.localizedDescription)") }.count
    let routed = verificationLines.filter {
        $0.contains("Failed(UpdateRedaction.redact(in: error.localizedDescription))")
    }.count
    check(raw == 0 && routed == 3,
          "no UpdateInstallError constructor in the tier takes an error's raw description, "
          + "and three route through the funnel", "raw=\(raw) routed=\(routed)")

    // `check()`'s recovery refusal is the third funnel site and the only one in the controller.
    // It is anchored textually rather than behaviourally, and the reason is recorded on the
    // source: every `UpdateInstallError` payload this route can carry is a path or a number, a
    // single path component cannot contain "//", and `recoveryFailure` has no setter outside
    // `init`. So there is no input the suite can build that reaches line 109 with a URL-shaped
    // payload — which is a claim about today, and this anchor is what makes tomorrow's change
    // visible instead of silent.
    let rawRecovery = controllerLines.filter {
        $0.contains(".failed(recoveryFailure.localizedDescription)")
    }.count
    let routedRecovery = controllerLines.filter {
        $0.contains("phase = .failed(Self.diagnosticText(for: recoveryFailure))")
    }.count
    check(rawRecovery == 0 && routedRecovery == 1,
          "the launch-time recovery refusal reaches its label through the funnel",
          "raw=\(rawRecovery) routed=\(routedRecovery)")

    // Reap gate 10 (TASK R18-C, handoff H7): each bound reaches the tier through exactly one call
    // site. Gate 9 proves the values exist; this proves they are the values in use, so a second
    // reap path built on a hardcoded literal, or a reap that quietly stops passing the bound, is a
    // failure here instead of a diff a reviewer has to notice. One site each is the current truth,
    // measured at `UpdateVerification.swift`: 230 for the extraction bound, 551 for the signal
    // bounds, 522 for the poll.
    let extractionUses = verificationLines.filter {
        $0.contains("addingTimeInterval(unpackDeadline)")
    }.count
    let signalUses = verificationLines.filter {
        $0.contains("stop(process, softBound: reapDeadline, hardBound: reapDeadline)")
    }.count
    let pollUses = verificationLines.filter { $0.contains("poll: reapPoll") }.count
    check(extractionUses == 1 && signalUses == 1 && pollUses == 1,
          "reap gate 10: the extraction bound, the signal bound and the poll interval are each wired "
          + "to exactly one call site",
          "unpackDeadline=\(extractionUses) reapDeadline=\(signalUses) reapPoll=\(pollUses)")

    // Funnel precondition (TASK R18-C, handoff H3). The two scheme-separator tests below are the
    // gates the redaction shape table measures, so they are anchored as text where they live.
    // This is not a
    // demand that they stay: closing S-4 edits these lines on purpose, and the boundary rows of the
    // table are what make such an edit visible instead of silent. What it does refuse is the drift
    // nobody chose — a whole-text guard replaced by a query test, which reads like hardening while
    // it changes what every ordinary refusal sentence renders as on screen.
    let textGate = verificationLines.filter {
        $0.contains("guard text.contains(\"://\") else { return text }")
    }.count
    let tokenGate = verificationLines.filter { $0.contains("if token.contains(\"://\") {") }.count
    let queryGate = verificationLines.filter { $0.contains("text.contains(\"?\")") }.count
    check(textGate == 1 && tokenGate == 1 && queryGate == 0,
          "the funnel still gates on the scheme separator at both levels, and the whole-text guard "
          + "has not drifted to a query test",
          "textGate=\(textGate) tokenGate=\(tokenGate) queryTest=\(queryGate)")
}

// ── The swap payloads: the same two branches, audited on what they emit ───────────────

/// A rename manager whose failure text has the shape Foundation's own has — a sentence quoting
/// the endpoints — with one difference: the path it names carries a signed URL.
/// `FailingRenameManager` in section [19] composes its message from `srcURL.lastPathComponent`,
/// which can never contain `"://"`, so it cannot witness the disclosure clause at all.
final class SignedURLRenameManager: FileManager {
    private(set) var moveCalls = 0
    /// 1 = the current→backup rename fails, 2 = the staged→current rename fails.
    let failOn: Int
    let message: String
    init(failOn: Int, message: String) {
        self.failOn = failOn
        self.message = message
    }
    override func moveItem(at srcURL: URL, to dstURL: URL) throws {
        moveCalls += 1
        if moveCalls == failOn {
            throw NSError(domain: NSCocoaErrorDomain, code: NSFileWriteUnknownError,
                          userInfo: [NSLocalizedDescriptionKey: message])
        }
        try super.moveItem(at: srcURL, to: dstURL)
    }
}

do {
    let fm = FileManager.default
    let parent = destURL("swap-redact")
    try? fm.removeItem(at: parent)
    try! fm.createDirectory(at: parent, withIntermediateDirectories: true)
    let staging = parent.appendingPathComponent("Staging")
    try! fm.createDirectory(at: staging, withIntermediateDirectories: true)
    let installed = parent.appendingPathComponent("RetouchStudio.app")
    let stagedApp = staging.appendingPathComponent("RetouchStudio.app")
    writeBundle(at: installed, version: "1.0.0", executable: Data("OLD-BINARY".utf8))
    writeBundle(at: stagedApp, version: "9.9.9", executable: Data("NEW-BINARY".utf8))
    let oldFingerprint = bundleFingerprint(installed)
    let signed = "The operation “RetouchStudio.app” couldn’t be moved because "
        + "https://release.example/a/RetouchStudio-2.0.1.zip?X-Amz-Algorithm=AWS4-HMAC-SHA256"
        + "&X-Amz-Signature=SWAPSECRET is on a read-only volume "
        + "(see https://cdn.example/b/status?token=SWAPTOKEN)."
    // The expectation is a literal, not `UpdateRedaction.redact(in: signed)`. Computing the
    // expected value with the same helper the site under audit calls would stay green if the
    // helper became an identity function, which is the exact failure this tier is about; section
    // [17]'s site 7 pins its sentence the same way for the same reason.
    let bounded = "The operation “RetouchStudio.app” couldn’t be moved because "
        + "https://release.example/a/RetouchStudio-2.0.1.zip is on a read-only volume "
        + "(see https://cdn.example/b/status)."
    let secrets = ["X-Amz-Algorithm", "X-Amz-Signature", "SWAPSECRET", "SWAPTOKEN", "token=",
                   "AWS4-HMAC-SHA256"]
    let keeps = ["https://release.example/a/RetouchStudio-2.0.1.zip",
                 "https://cdn.example/b/status"]

    /// One site per call. Neither branch consumes the fixture: site 1 fails before any rename
    /// lands, and site 2 restores the backup and leaves the staged bundle in place, so the second
    /// call starts from exactly the tree the first one saw.
    func attempt(_ failOn: Int, _ journalName: String)
        -> (caseName: String, payload: String, moveCalls: Int, journalLeft: Bool, backups: Int) {
        let manager = SignedURLRenameManager(failOn: failOn, message: signed)
        let journal = destURL(journalName)
        var caseName = "no error"
        var payload = ""
        do { try UpdateInstaller.swap(stagedApp: stagedApp, over: installed,
                                      journalURL: journal, fileManager: manager) }
        catch let error as UpdateInstallError {
            caseName = describeInstallError(error)
            if case .swapFailed(let detail) = error { payload = detail }
        } catch { caseName = "foreign" }
        let backups = ((try? fm.contentsOfDirectory(atPath: parent.path)) ?? [])
            .filter { $0.contains(".backup-") }.count
        return (caseName, payload, manager.moveCalls, fm.fileExists(atPath: journal.path), backups)
    }

    let first = attempt(1, "journal-redact-one.json")
    checkRedaction("swap site 1: the current→backup refusal",
                   reached: first.caseName == "swapFailed" && first.moveCalls == 1
                       && first.payload.contains("read-only volume"),
                   text: first.payload, secrets: secrets, keeps: keeps)
    check(first.payload == bounded && !first.journalLeft && first.backups == 0
            && bundleFingerprint(installed) == oldFingerprint,
          "swap site 1: the emitted sentence is the bounded one and nothing on disk moved",
          "journal=\(first.journalLeft) backups=\(first.backups) payload=\(first.payload)")

    let second = attempt(2, "journal-redact-two.json")
    checkRedaction("swap site 2: the promotion refusal, raised after the rollback",
                   reached: second.caseName == "swapFailed" && second.moveCalls == 3
                       && second.payload.contains("read-only volume"),
                   text: second.payload, secrets: secrets, keeps: keeps)
    check(second.payload == bounded && !second.journalLeft && second.backups == 0
            && bundleFingerprint(installed) == oldFingerprint,
          "swap site 2: the rollback still restores the previous bundle and the sentence it "
          + "refuses with is still bounded",
          "journal=\(second.journalLeft) backups=\(second.backups) "
          + "fingerprint=\(bundleFingerprint(installed))")
    try? fm.removeItem(at: parent)
    try? fm.removeItem(at: destURL("journal-redact-one.json"))
    try? fm.removeItem(at: destURL("journal-redact-two.json"))
}

// The boundary of the funnel, recorded rather than closed. `redact(in:)` only inspects a token
// once the text carries `"://"` somewhere, so a protocol-relative URL — the shape a signed CDN link
// takes when a proxy rewrote it — passes through with its query intact: one case of the class
// `Docs/UPDATE_SYSTEM.md:333` names S-4. It is deliberately NOT fixed here: widening it makes
// every ordinary sentence that contains a `?` a rewrite candidate, which changes what a user
// reads on a refusal, and that is an owner decision rather than gate hardening. The check exists
// so that when someone does widen the funnel, this line goes red and the decision gets made in
// the open instead of by accretion.
do {
    let blind = UpdateRedaction.redact(in: "retry //cdn.example/a.zip?sig=BLINDSECRET later")
    check(blind.contains("BLINDSECRET"),
          "R17-E1 recorded boundary (S-4 class): a scheme-less signed URL still passes the funnel "
          + "— widening the precondition is an owner decision, not gate hardening", blind)
}

// The redaction shape table (TASK R18-C, handoff H3). The block above records one leak; this table
// records the funnel's shape from both sides, and its rows are labelled by class because the two
// classes do opposite jobs:
//
//   control  — a shape the funnel is required to redact. If `redact(in:)` were mutated into the
//              identity function these rows go red even though every boundary row would still
//              "pass", which is what stops the table from being a set of tautologies.
//   boundary — a shape the funnel is documented NOT to catch, asserted as a leak on purpose, in the
//              same spirit as the R17-E1 row above. Closing S-4 flips these rows; that is the
//              decision surfacing, not a regression.
//
// L1 is not a restatement of the row above it. The row above is explained by the whole-text guard;
// L1's sentence carries a scheme, so the guard is passed, the loop runs, the neighbouring token is
// redacted, and the protocol-relative token still survives byte-for-byte. That isolates the
// per-token gate, which is the half a token-only fix would close while leaving the guard alone.
//
// A third shape was measured and deliberately left unasserted. A scheme-bearing URL whose PATH
// contains an `@` — `https://cdn.example/Users/user/mail/q@x?sig=…`, the shape a mail-queue or
// avatar path takes — parses, so the query makes `carriesSecret` true, `subject` rebuilds
// scheme+host+path, and the last line of `subject` then refuses any rebuilt form containing `@`.
// The result is `an unreadable URL`: nothing leaks, and the operator also loses the path that made
// the sentence actionable. Collapse-versus-keep-the-path is an owner decision on the same axis as
// S-4, so pinning either half of it here would turn one side of that decision into a test failure.
// The measured output is in the round's evidence log, taken by compiling these sources against a
// probe rather than by reading `subject` and guessing what Foundation does. Two further shapes from
// the same probe are findings rather than pins: `https://cdn.example/%zz?sig=…` is not the
// unparseable case its spelling suggests — it parses, the query is dropped, and the path is
// re-encoded to `%25zz`, so the redacted sentence can name a location whose spelling differs from
// the one it was handed; and a query-bearing token that carries no `://` at all, of which
// `mailto:user@example.com?sig=…` is the readable example, leaves the funnel unchanged.
do {
    // C1 control — scheme plus query: the query goes, the actionable half stays.
    let c1 = UpdateRedaction.redact(in: "retry https://cdn.example/a.zip?sig=CTRLSIGNED later")
    check(!c1.contains("CTRLSIGNED") && c1.contains("https://cdn.example/a.zip"),
          "redaction table C1 (control): a scheme-bearing signed URL keeps scheme, host and path and "
          + "loses its query", c1)

    // C2 control — scheme plus userinfo: the credential half never survives.
    let c2 = UpdateRedaction.redact(in: "from https://user:CTRLCREDS@cdn.example/a.zip now")
    check(!c2.contains("CTRLCREDS") && c2.contains("cdn.example/a.zip"),
          "redaction table C2 (control): an authority carrying userinfo does not reach the sentence "
          + "with the credential half intact", c2)

    // C3 control — the hostless branch, which the doc comment on `subject` claims renders the same
    // text with a query as without one. Pinned because that branch is a separate code path from C1
    // and C2 and is the shape a local staging path arrives as.
    let c3 = UpdateRedaction.redact(in: "read file:///tmp/stage/a.zip?tok=CTRLFILE end")
    check(!c3.contains("CTRLFILE") && c3.contains("file:///tmp/stage/a.zip"),
          "redaction table C3 (control): a hostless file URL with a query keeps its path and loses "
          + "the token, the same text the query-free form renders", c3)

    // L1 boundary — the per-token gate, measured while the funnel is demonstrably active.
    let l1 = UpdateRedaction.redact(in: "see https://cdn.example/pub.log then "
        + "//cdn.example/a.zip?sig=LEAKTOKEN end")
    check(l1.contains("LEAKTOKEN") && l1.contains("https://cdn.example/pub.log"),
          "redaction table L1 (boundary): with the funnel active on one token, a scheme-less token in "
          + "the same sentence keeps its signature — per-token gating is an owner decision", l1)

    // L2 boundary — the mechanism probe. This token HAS a scheme, and it still passes, which is what
    // proves the gate is the two-slash authority marker rather than the presence of a scheme. The
    // shape is not a CDN link; it is here because any fix reasoned from "URLs get redacted" instead
    // of from this line would leave the whole class of `scheme:`-without-`//` tokens — and with them
    // every protocol-relative signed link the row above records — still leaking.
    let l2 = UpdateRedaction.redact(in: "contact mailto:user@example.com?sig=LEAKMAILTO now")
    check(l2.contains("LEAKMAILTO"),
          "redaction table L2 (boundary): a scheme without an authority is not a token the funnel "
          + "examines, so its query survives — the gate is `//`, not `scheme:`", l2)

    // L3 boundary — the security-shaped member of the L1 class. L1 records a signature that survives;
    // this records a userinfo credential that survives, which is the half an operator would call a
    // secret. The sentence also carries a scheme-bearing signed URL, and the row requires that one to
    // be redacted by the same call: without that second half the row would pass equally well on a
    // funnel that returned its input untouched, which is the tautology the control rows exist to kill.
    let l3 = UpdateRedaction.redact(in: "mirror //user:LEAKCREDS@cdn.example/a.zip after "
        + "https://cdn.example/b.zip?sig=CTRLSIGNED3 done")
    check(l3.contains("user:LEAKCREDS@cdn.example") && !l3.contains("CTRLSIGNED3"),
          "redaction table L3 (boundary): a scheme-less token carrying userinfo keeps the credential "
          + "while the scheme-bearing token beside it loses its query — the gate needs `://`, so "
          + "widening it to any `//` authority is an owner decision", l3)
}

// ── [21] MF-4: the journal's version tag and its durability ─────────────────────────
//
// `UpdateJournal` was three plain strings with no version marker, and `swap` wrote it with
// `.atomic` and no flush. Both halves of that gap are the trigger `Docs/UPDATER_TRANSACTION_DESIGN.md:104-107`
// describes: a record that cannot tell a future reader what it means, and a record whose bytes
// are not on stable storage before the renames the record exists to make recoverable begin.
// Rows 1 and 3 are behavioural. Rows 4 and 5 anchor the flush, which no headless suite can
// observe — power loss is not a fixture — so the *ordering* is what can be made to go red.
// Row 2 is the back-compat control: it passes before and after, and its job is to fail the day
// the version tag stops meaning "absent is version 1".
do {
    let fm = FileManager.default

    // 1. What the tier writes now, read back as data rather than as a substring, because
    //    JSONEncoder's key order is not part of the contract.
    let encoded = try! JSONEncoder().encode(UpdateJournal(current: "/Applications/RetouchStudio.app",
                                                          staged: "/tmp/a/RetouchStudio.app",
                                                          backup: "/tmp/b"))
    let asObject = (try? JSONSerialization.jsonObject(with: encoded)) as? [String: Any] ?? [:]
    check(asObject["version"] as? Int == 1,
          "journal version: the record `swap` writes carries a version marker, and the marker is 1",
          "keys=\(asObject.keys.sorted()) version=\(String(describing: asObject["version"]))")

    // 2. Control — the promise at `UpdateVerification.swift:402` is that a record left by an older
    //    build is still interpretable on disk. A keyless journal must decode as version 1 and finish
    //    its own branch, which means it must not land in either refusal. This row passes before and
    //    after the source change on purpose: its job is to go red the day "key absent" stops
    //    meaning "version 1". The tree is real (`current` exists, `staged` and `backup` do not) so
    //    the record reaches `.cleared` instead of falling off the end into `unrecoverableJournal`.
    let legacyWorld = destURL("journal-legacy-world")
    let legacyCurrent = legacyWorld.appendingPathComponent("RetouchStudio.app")
    let legacy = destURL("journal-legacy.json")
    try! fm.createDirectory(at: legacyCurrent.deletingLastPathComponent(),
                            withIntermediateDirectories: true)
    try! Data("bundle".utf8).write(to: legacyCurrent)
    let legacyJSON = """
    {"current":"\(legacyCurrent.path)","staged":"\(legacyWorld.appendingPathComponent("staged.app").path)","backup":"\(legacyWorld.appendingPathComponent(".backup").path)"}
    """
    try! Data(legacyJSON.utf8).write(to: legacy)
    var legacyOutcome = "<threw>"
    do { legacyOutcome = "\(try UpdateInstaller.recover(journalURL: legacy))" } catch { }
    check(legacyOutcome == "cleared" && !fm.fileExists(atPath: legacy.path),
          "journal version: a record written before the version key existed is still read as "
          + "version 1 rather than refused",
          "outcome=\(legacyOutcome) kept=\(fm.fileExists(atPath: legacy.path))")

    // 3. The inertness half: a record this build cannot interpret must be refused, and must not
    //    be consumed. Silently decoding a future layout is how a v2 journal would be *deleted* by
    //    a v1 reader that thought it had cleaned up.
    let future = destURL("journal-future.json")
    try! Data(#"{"version":2,"current":"X","staged":"Y","backup":"Z"}"#.utf8).write(to: future)
    var futureOutcome = "<no error>"
    do { futureOutcome = "\(try UpdateInstaller.recover(journalURL: future))" }
    catch let error as UpdateInstallError { futureOutcome = describeInstallError(error) }
    check(futureOutcome == "unreadableJournal" && fm.fileExists(atPath: future.path),
          "journal version: a record naming a version this build cannot interpret is refused and "
          + "left on disk instead of being tidied away",
          "outcome=\(futureOutcome) kept=\(fm.fileExists(atPath: future.path))")

    // 4-5. Source anchors for the flush and the field.
    let testsRoot = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let verificationURL = URL(fileURLWithPath: testsRoot)
        .appendingPathComponent("Sources/RetouchStudio/Core/UpdateVerification.swift")
    let lines = (try? String(contentsOf: verificationURL, encoding: .utf8) ?? "")
        .map { $0.components(separatedBy: "\n") } ?? []
    let writeLine = lines.firstIndex { $0.contains("encode(journal).write(to: journalURL") }
    let firstRename = lines.firstIndex { $0.contains("moveItem(at: currentApp, to: backup)") }
    let flushLine = lines.firstIndex { $0.contains("makeDurable(journalURL)") }
    check(writeLine != nil && firstRename != nil && flushLine != nil
            && writeLine! < flushLine! && flushLine! < firstRename!,
          "journal durability: the record is flushed after it is written and before the first "
          + "rename it is supposed to protect",
          "write=\(String(describing: writeLine)) flush=\(String(describing: flushLine)) "
          + "rename=\(String(describing: firstRename))")
    let structAt = lines.firstIndex { $0.contains("struct UpdateJournal") }
    var body: [String] = []
    if let structAt {
        body = Array(lines[(structAt + 1)...].prefix(while: { !$0.hasPrefix("}") }))
    }
    check(body.contains { $0.contains("var version") },
          "journal version: `UpdateJournal` declares the field rather than relying on a key that "
          + "happens to be in the JSON",
          "structAt=\(String(describing: structAt)) bodyLines=\(body)")
    try? fm.removeItem(at: legacy)
    try? fm.removeItem(at: legacyWorld)
    try? fm.removeItem(at: future)
}

// ── [22] MF-8 · the two refusals that quote the archive's own words ──────────────────
//
// TASK R18-F, dated 2026-12-01. `unpack` built two `wrongBundle` sentences by
// interpolating values read out of the downloaded bundle. A release asset is
// attacker-chosen text, so an Info.plist whose identifier *is* a signed URL used to be
// spliced verbatim into `errorDescription` (`UpdateVerification.swift:169`) and rendered
// on the About panel — the same disclosure path F-C closed for transport errors. Both
// sites now go through the funnel. What must *not* move is the refusal itself: same
// trigger, same words, same diagnostic value. So these checks buy three separate things:
// the credential cannot be rebuilt, the host is still named, and an ordinary mismatch is
// returned byte-for-byte. That third one is what keeps this hardening and not a silent
// behaviour change.

do {
    let fm = FileManager.default

    /// Both strings a user could actually see for a `wrongBundle` refusal: the associated
    /// payload and the localized sentence the panel renders from it. A check on the payload
    /// alone would pass a fix that redacted one and forgot the other.
    func refusal(_ archive: URL, into workspace: URL, expected: String,
                 bundle: String) -> (payload: String, panel: String) {
        do {
            _ = try UpdateInstaller.unpack(archive: archive, into: workspace,
                                           expectedVersion: expected,
                                           bundleIdentifier: bundle)
            return ("<no refusal>", "<no refusal>")
        } catch let error as UpdateInstallError {
            guard case .wrongBundle(let reason) = error else {
                return ("<other refusal: \(error)>", "<other refusal>")
            }
            return (reason, (error as? LocalizedError)?.errorDescription ?? "<none>")
        } catch {
            return ("<other error: \(error)>", "<other error>")
        }
    }

    // (a) The identifier is a signed URL. Signature and query are gone; the host is not.
    let idApp = destURL("mf8-evil-id.app")
    writeBundle(at: idApp, version: "9.9.9", executable: Data("#!/bin/sh\n".utf8),
                identifier: "https://cdn.retouch.example/RetouchStudio-9.9.9.app.zip"
                    + "?X-Amz-Signature=AKIAXEXAMPLESECRET")
    let idZip = destURL("mf8-evil-id.zip")
    _ = zipBundle(idApp, to: idZip)
    let idWorkspace = destURL("mf8-evil-id-workspace")
    let idResult = refusal(idZip, into: idWorkspace, expected: "9.9.9",
                           bundle: "app.retouchstudio.test")
    check(!idResult.payload.contains("X-Amz-Signature")
            && !idResult.payload.contains("AKIAXEXAMPLESECRET")
            && !idResult.panel.contains("X-Amz-Signature")
            && !idResult.panel.contains("AKIAXEXAMPLESECRET")
            && !idResult.payload.contains("?") && !idResult.panel.contains("?"),
          "MF-8: a bundle whose identifier is a signed URL cannot put its credentials on the "
          + "About panel",
          "payload=[\(idResult.payload)] panel=[\(idResult.panel)]")
    check(idResult.payload.contains("bundle identifier")
            && idResult.payload.contains("cdn.retouch.example"),
          "MF-8: the redacted identifier refusal still names the host it rejected",
          "payload=[\(idResult.payload)]")

    // (b) The version branch quotes the other plist field, same shape.
    let verApp = destURL("mf8-evil-version.app")
    writeBundle(at: verApp, version: "https://cdn.retouch.example/v/9?sig=SECRETVER",
                executable: Data("#!/bin/sh\n".utf8))
    let verZip = destURL("mf8-evil-version.zip")
    _ = zipBundle(verApp, to: verZip)
    let verWorkspace = destURL("mf8-evil-version-workspace")
    let verResult = refusal(verZip, into: verWorkspace, expected: "9.9.9",
                            bundle: "app.retouchstudio.test")
    check(!verResult.payload.contains("SECRETVER") && !verResult.panel.contains("SECRETVER")
            && verResult.payload.contains("expected 9.9.9"),
          "MF-8: a version refusal quoting a URL-shaped version drops its query and still "
          + "states what was wanted",
          "payload=[\(verResult.payload)] panel=[\(verResult.panel)]")
    try? fm.removeItem(at: verWorkspace)

    // (c) Control: a real mismatch has no `://`, so the funnel is a pass-through and the
    //     sentence is the pre-fix text byte-for-byte.
    let plainApp = destURL("mf8-plain-id.app")
    writeBundle(at: plainApp, version: "9.9.9", executable: Data("#!/bin/sh\n".utf8),
                identifier: "com.someother.app")
    let plainZip = destURL("mf8-plain-id.zip")
    _ = zipBundle(plainApp, to: plainZip)
    let plainWorkspace = destURL("mf8-plain-id-workspace")
    let plainResult = refusal(plainZip, into: plainWorkspace, expected: "9.9.9",
                              bundle: "app.retouchstudio.test")
    check(plainResult.payload == "bundle identifier com.someother.app"
            && plainResult.panel == "The unpacked application is not the expected release: "
                + "bundle identifier com.someother.app",
          "MF-8: an ordinary identifier mismatch still reads exactly as it did before the funnel",
          "payload=[\(plainResult.payload)] panel=[\(plainResult.panel)]")
    try? fm.removeItem(at: plainWorkspace)

    // (d) The shape, at the construction site: two refusals quote plist values and both
    //     are funnelled; the two that carry this tier's own static text stay plain, so the
    //     count is pinned rather than "at least one". Same precedent as section [8].
    let root = ProcessInfo.processInfo.environment["RETOUCH_TESTS_ROOT"] ?? ""
    let lines = ((try? String(contentsOf: URL(fileURLWithPath: root)
        .appendingPathComponent("Sources/RetouchStudio/Core/UpdateVerification.swift"))) ?? "")
        .components(separatedBy: "\n")
    let quoted = lines.filter { $0.contains("wrongBundle(") && $0.contains("info[") }
    let funnelled = quoted.filter { $0.contains("wrongBundle(UpdateRedaction.redact(in:") }
    check(quoted.count == 2 && funnelled.count == 2,
          "MF-8: every `wrongBundle` that interpolates a value from the archive routes through "
          + "the funnel, and there are still exactly two of them",
          "quoted=\(quoted.count) funnelled=\(funnelled.count)")

    for url in [idApp, idZip, verApp, verZip, plainApp, plainZip, idWorkspace] {
        try? fm.removeItem(at: url)
    }
}

// F-C invariant, last so every section above has already reported its count. A skipped or duplicated
// check site, an emptied witness bit, and a bit that another closure refilled all fail the suite on any
// machine instead of quietly changing the number on the PASS line.
check(checks == checksBeforeInvariant && witnessMask == witnessAll && witnessHits == witnessOneEach,
      "no check site was silently skipped and no registered witness was hollowed (F-C)",
      "seen \(checks), expected \(checksBeforeInvariant); witness mask \(witnessMask)/\(witnessAll) hits \(witnessHits.prefix(5)) outside \(witnessHits.dropFirst(5).reduce(0, +)) "
      + "— update checksBeforeInvariant and the ci.yml literal together, deliberately")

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
