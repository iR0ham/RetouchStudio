using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using RetouchStudio.AI;
using RetouchStudio.Core.Render;

namespace RetouchStudio.App;

/// <summary>
/// Where the local AI upscale stands on this machine, from the app's side.
/// The states are the ones the UI can honestly speak about; the reason string
/// carries the exact words the probe or the capability report produced.
/// </summary>
public enum AiRuntimeState
{
    /// <summary>
    /// No launch configuration names a model, the configured file is missing,
    /// or its bytes do not verify. Nothing was downloaded, nothing will be.
    /// </summary>
    NotInstalled,

    /// <summary>
    /// The state a downloader would use. The Windows service never enters it:
    /// this stage resolves the model only from verified local configuration
    /// and has no download path at all, so no UI copy may claim otherwise.
    /// </summary>
    ModelDownloading,

    /// <summary>
    /// The runtime is up but exposes no CPU execution provider, so the model
    /// could not run even though its bytes verify.
    /// </summary>
    ProviderMissing,

    /// <summary>
    /// The worker process or the pipe handshake failed; the model itself may
    /// be perfectly fine.
    /// </summary>
    RuntimeUnavailable,

    /// <summary>The verified model plus a live, supported capability record.</summary>
    Available,
}

/// <summary>The lifecycle of the upscale job the service is running.</summary>
public enum AiJobPhase
{
    Idle,
    Running,
    Completed,
    Failed,
    Cancelled,
}

/// <summary>
/// Production owner of the AI worker lifecycle for the app: it resolves the
/// bundled worker, starts it contained, keeps the capability report, runs one
/// upscale job at a time through the real <c>job.*</c> protocol, and shuts the
/// whole thing down again.
///
/// The worker is launched only when an AI action needs it (the capability
/// probe that runs when a document is adopted or the export-sheet toggle
/// changes, or an upscale request); constructing the service starts nothing.
/// This service never downloads a model and never reads a catalogue itself:
/// it takes launch configuration only — the explicit options, else the
/// RETOUCH_AI_UPSCALE_MODEL / RETOUCH_AI_UPSCALE_MODEL_SHA256
/// environment, and a RETOUCH_AI_UPSCALE_SCRATCH (or per-session temp) scratch
/// root. On the shipped path the app's provisioning seam
/// (<see cref="UpscaleProvisioning"/>) resolves the installed, hash-verified
/// catalogue artifact into those explicit options, with the environment still
/// taking precedence when set. A missing or unverified artifact is reported
/// as Model not installed, honestly, and no worker is launched for it.
///
/// Files reach the worker only as names inside its scratch root: the input is
/// copied in, the output is moved back out, and worker errors are relayed
/// without absolute user paths (the protocol already keeps them out).
/// </summary>
public sealed class AiRuntimeService : IAiUpscaler, IAsyncDisposable
{
    /// <summary>Launch configuration. Null fields fall back to the environment.</summary>
    public sealed record Options(
        string? ModelPath = null,
        string? ModelSha256 = null,
        string? ScratchRoot = null,
        string? WorkerPath = null)
    {
        public static Options FromEnvironment() => new(
            Environment.GetEnvironmentVariable("RETOUCH_AI_UPSCALE_MODEL"),
            Environment.GetEnvironmentVariable("RETOUCH_AI_UPSCALE_MODEL_SHA256"),
            Environment.GetEnvironmentVariable("RETOUCH_AI_UPSCALE_SCRATCH"),
            Environment.GetEnvironmentVariable("RETOUCH_AI_WORKER"));
    }

    private readonly Options _options;
    private readonly SemaphoreSlim _startGate = new(1, 1);
    private readonly object _stateLock = new();

    private ContainedWorker? _worker;
    private string? _pipeName;
    private string? _scratchRoot;
    private bool _ownsScratchRoot;
    private Capabilities.CapabilityRecord? _upscaleRecord;
    private bool _disposed;

    // ---- R4 exit net: the guaranteed reclamation owner ------------------------
    // The C4-B orphan class this closes: a service that spawned a worker whose
    // owning view model is never disposed. DisposeAsync and the replace path
    // reclaim the worker a service still owns; this registry guarantees the
    // worker is reclaimed even when its owner never disposes - the process-exit
    // handler is the single reclamation owner of last resort, so no owned
    // scratch root and no live worker outlives the host process. Behaviour is
    // unchanged by default: the net arms itself only when a service first takes
    // a scratch root, and a default (unopted) run never gets there.
    private static readonly System.Collections.Concurrent
        .ConcurrentDictionary<AiRuntimeService, byte> ExitNetLive = new();
    private static int _exitNetArmed;

    public AiRuntimeService(Options? options = null)
    {
        _options = options ?? Options.FromEnvironment();
        AiLifecycleTrace.Log($"svc-ctor id={AiLifecycleTrace.Id(this)} path={AiLifecycleTrace.Stack(12)}"); // R4-TRACE (default-off)
    }

    public AiRuntimeState State { get; private set; } = AiRuntimeState.NotInstalled;
    public string? StateReason { get; private set; } =
        "no refresh has been attempted yet";
    public AiJobPhase Phase { get; private set; } = AiJobPhase.Idle;

    /// <summary>
    /// The live upscale.4x record for UI copy: state, model id/version and
    /// evidence straight from the worker. Null until a refresh answered.
    /// </summary>
    public Capabilities.CapabilityRecord? UpscaleRecord
    {
        get { lock (_stateLock) return _upscaleRecord; }
    }

    public int? WorkerProcessId => _worker is { HasExited: false } live
        ? live.Pid : null;
    public string? ScratchPath => _scratchRoot;

    public bool IsAvailable
    {
        get { lock (_stateLock) return State == AiRuntimeState.Available; }
    }

    public string? UnavailableReason
    {
        get { lock (_stateLock) return State == AiRuntimeState.Available
            ? null : StateReason; }
    }

    /// <summary>
    /// Updates availability. This is the AI action behind the export-sheet
    /// toggle: it may start the worker once, and it caches the report. Cheap
    /// on later calls while the worker is alive and available.
    /// </summary>
    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return EnsureStartedAsync(cancellationToken);
    }

    /// <summary>
    /// Runs one 4x upscale of <paramref name="inputPath"/> into
    /// <paramref name="outputPath"/> through the real worker job protocol.
    /// The output file is written only when the job succeeded; a cancelled or
    /// failed job leaves nothing at the destination.
    /// </summary>
    public async Task UpscaleAsync(string inputPath, string outputPath,
        IProgress<AiUpscaleProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        try
        {
            await EnsureStartedAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // A dispose between the entry check and the start gate is still a
            // caller-facing refusal of the same typed kind.
            throw new AiUpscaleUnavailableException(
                "the AI runtime service has been disposed");
        }
        string scratchRoot;
        string pipeName;
        lock (_stateLock)
        {
            // Capture the scratch root and pipe under the same lock that says
            // the runtime is available: a dispose that lands during the await
            // above would otherwise null these fields and turn the job into a
            // NullReferenceException after the phase already read Running.
            if (Volatile.Read(ref _disposed) || State != AiRuntimeState.Available
                || _scratchRoot is null || _pipeName is null)
            {
                throw new AiUpscaleUnavailableException(StateReason
                    ?? "the AI runtime is not available");
            }
            scratchRoot = _scratchRoot;
            pipeName = _pipeName;
        }

        // The phase becomes Running only once there is actually a job about to
        // run. A missing input is a pre-flight failure: marking it Failed here,
        // rather than leaving a stale Running, is what lets the UI say so.
        var fullInput = Path.GetFullPath(inputPath);
        var fullOutput = Path.GetFullPath(outputPath);
        if (!File.Exists(fullInput))
        {
            SetPhase(AiJobPhase.Failed);
            // No file name in the message: the UI quotes this text straight
            // into the status line, and a full user path does not belong there.
            throw new FileNotFoundException(
                "the file to upscale does not exist");
        }
        SetPhase(AiJobPhase.Running);
        var tag = Guid.NewGuid().ToString("N")[..8];
        var inName = $"app-in-{tag}.png";
        var outName = $"app-out-{tag}.png";
        var inPath = Path.Combine(scratchRoot, inName);
        var outPath = Path.Combine(scratchRoot, outName);
        var client = new WorkerClient(pipeName);
        try
        {
            File.Copy(fullInput, inPath);
            var submitted = await client.CallAsync("job.submit", new JsonObject
            {
                ["capabilityId"] = UpscaleModel.CapabilityId,
                ["image"] = inName,
                ["output"] = outName,
            }, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var jobId = submitted["job_id"]?.GetValue<string>()
                ?? throw new InvalidOperationException(
                    "the worker accepted the job without a job id");

            using var registration = cancellationToken.Register(() =>
            {
                // Fire the cancel request at the worker; the poll loop notices
                // the request and lands the job at a tile boundary.
                _ = RequestCancelAsync(client, jobId);
            });
            await WaitForTerminalAsync(client, jobId, progress, cancellationToken)
                .ConfigureAwait(false);

            if (cancellationToken.IsCancellationRequested)
            {
                SetPhase(AiJobPhase.Cancelled);
                throw new OperationCanceledException(
                    "the AI upscale was cancelled before it finished");
            }
            var result = await client.CallAsync("job.result", new JsonObject
            {
                ["job_id"] = jobId,
            }, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var state = result["state"]?.GetValue<string>();
            if (state == "succeeded" && File.Exists(outPath))
            {
                if (File.Exists(fullOutput)) File.Delete(fullOutput);
                File.Move(outPath, fullOutput);
                SetPhase(AiJobPhase.Completed);
                return;
            }
            var error = result["error"] as JsonObject;
            var code = error?["code"] is JsonValue codeValue &&
                       codeValue.TryGetValue<int>(out var number) ? number : 0;
            var message = error?["message"] is JsonValue text &&
                          text.TryGetValue<string>(out var detail)
                ? detail : "the AI upscale job did not finish";
            // The model vanished or stopped verifying mid-run: refresh so the
            // next UI read tells the current truth, not the cached one.
            if (code is -32011 or -32019) InvalidateAvailability(message);
            if (code == -32014)
            {
                SetPhase(AiJobPhase.Cancelled);
                throw new OperationCanceledException(message);
            }
            SetPhase(AiJobPhase.Failed);
            throw new AiUpscaleUnavailableException(message);
        }
        catch (AIWorkerException failure)
        {
            // A dead pipe means a dead worker: the next refresh re-checks it.
            InvalidateAvailability(failure.Message);
            SetPhase(cancellationToken.IsCancellationRequested
                ? AiJobPhase.Cancelled : AiJobPhase.Failed);
            if (cancellationToken.IsCancellationRequested) throw;
            if (failure.Code == -32602 &&
                failure.Data?["reason"] is JsonValue reason &&
                reason.TryGetValue<string>(out var why) && why == "busy")
                throw new InvalidOperationException(
                    "another AI job is already running on this machine", failure);
            throw new AiUpscaleUnavailableException(failure.Message);
        }
        catch (OperationCanceledException)
        {
            SetPhase(AiJobPhase.Cancelled);
            throw;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            SetPhase(AiJobPhase.Failed);
            throw;
        }
        finally
        {
            TryDelete(inPath);
            TryDelete(outPath);
            TryDelete(outPath + ".tmp");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Volatile.Read(ref _disposed)) return;
        // Join the start gate before any field is touched (CR F2): an in-flight
        // EnsureStartedAsync/StartAsync holds the gate only across the start and
        // handshake — never across an upscale RPC — so it completes first and
        // this disposal reclaims its worker and owned scratch root instead of
        // orphaning them. Later starts are refused by the in-gate disposed check
        // in EnsureStartedAsync. A plain Volatile write cannot do this: the bug
        // was non-atomicity between the start checks and the field exchanges,
        // which needs mutual exclusion, not just visibility.
        await _startGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Idempotence: a concurrent or later dispose that lost the race for
            // the gate finds the service already disposed and has nothing left
            // to clean; it must not double-dispose or throw.
            if (Volatile.Read(ref _disposed)) return;
            Volatile.Write(ref _disposed, true);
            var worker = Interlocked.Exchange(ref _worker, null);
            AiLifecycleTrace.Log($"dispose-enter id={AiLifecycleTrace.Id(this)} worker={worker?.Pid.ToString() ?? "null"} root={_scratchRoot} pipe={_pipeName ?? "null"}"); // R4-TRACE (default-off)
            await ReclaimWorkerAsync(worker, _pipeName).ConfigureAwait(false);
            await ReclaimScratchAsync().ConfigureAwait(false);
            lock (_stateLock)
            {
                _upscaleRecord = null;
                State = AiRuntimeState.NotInstalled;
                StateReason = "the AI runtime service has been disposed";
                Phase = AiJobPhase.Idle;
            }
        }
        finally
        {
            _startGate.Release();
            // The service no longer owns a live worker or root: the exit net
            // has nothing left to reclaim for it.
            ExitNetLive.TryRemove(this, out _);
        }
    }

    /// <summary>
    /// One worker's end, in the one order that leaves the registry honest: a
    /// polite shutdown RPC first, then the Job Object teardown. Shared by
    /// DisposeAsync and the replace path in EnsureStartedAsync (C4-B), so a
    /// replaced or failed-start worker is reclaimed exactly the way a disposed
    /// one is - never killed silently with its scratch root left behind.
    /// </summary>
    private async Task ReclaimWorkerAsync(ContainedWorker? worker, string? pipe)
    {
        if (worker is null) return;
        if (pipe is not null)
        {
            try
            {
                await new WorkerClient(pipe).CallAsync("shutdown", null,
                    TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // A worker that will not shut down politely is killed the
                // moment the Job Object handle closes inside Dispose.
            }
        }
        try
        {
            worker.Dispose();
        }
        catch (Exception)
        {
            // CR F3: a failed worker disposal must never skip the scratch
            // reclaim or the state reset that follow it; the Job Object
            // kill-on-close is the backstop either way.
        }
    }

    /// <summary>
    /// Removes this service's owned scratch root under %TEMP% (a configured
    /// root is never deleted - the caller owns it). The killed worker can
    /// still be closing its last handle to the log for a moment, so the delete
    /// waits that long out rather than declaring the sweep done; what it
    /// cannot remove - a wedged process holding a file - stays in %TEMP% and
    /// never holds model bytes, only job copies. Shared by DisposeAsync, the
    /// replace path and the failed-start paths so no owned root is ever
    /// abandoned by a start that will not be kept (C4-B).
    /// </summary>
    private async Task ReclaimScratchAsync()
    {
        var scratch = Interlocked.Exchange(ref _scratchRoot, null);
        if (scratch is null || !_ownsScratchRoot) return;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(scratch, recursive: true);
                break;
            }
            catch (Exception) when (attempt < 10)
            {
                await Task.Delay(300).ConfigureAwait(false);
            }
            catch (Exception)
            {
                break;
            }
        }
    }

    // ---- R4 exit net ------------------------------------------------------------

    /// <summary>
    /// Registers this service with the exit net and arms the process-exit
    /// handler on first registration. Called when a start takes a scratch root,
    /// before the worker is launched, so even a process that dies between root
    /// acquisition and spawn leaves a registered owner the net can reclaim.
    /// </summary>
    private static void RegisterForExitNet(AiRuntimeService service)
    {
        ExitNetLive[service] = 0;
        AiLifecycleTrace.Log($"exit-net-register id={AiLifecycleTrace.Id(service)}"); // R4-TRACE (default-off)
        if (Interlocked.Exchange(ref _exitNetArmed, 1) == 0)
        {
            System.AppDomain.CurrentDomain.ProcessExit += OnExitNetProcessExit;
        }
    }

    private static void OnExitNetProcessExit(object? sender, EventArgs e) =>
        ReclaimLiveForExit();

    /// <summary>
    /// R4: the guaranteed reclamation owner. Reclaims every registered service
    /// still live - politely shutting each worker down, disposing its job
    /// handle and deleting its owned scratch root through the same path
    /// DisposeAsync uses - so the C4-B orphan class (shutdown=null registry,
    /// dead pid) cannot outlive the host process even when the owning view
    /// model was never disposed. Idempotent and safe to call twice: the gated
    /// regression test invokes it directly and the process-exit handler
    /// invokes it at termination. Bounded best effort - a service whose
    /// reclaim throws stays in %TEMP% like any delete the retry loop gives up
    /// on, and never throws into the exit path.
    /// </summary>
    internal static void ReclaimLiveForExit()
    {
        foreach (var service in ExitNetLive.Keys.ToArray())
        {
            try
            {
                // R4-fix: never block the caller's own thread on the reclaim.
                // The gated regression test invokes this seam on a dispatcher
                // thread; a direct GetResult there blocks that thread's message
                // pump while the worker RPC's continuations post back to it, and
                // the net deadlocks (measured in matrix run 1: exit-net-reclaim
                // logged, no exit-net-done, eight-minute timeout, two orphan
                // roots). The reclaim runs on the thread pool, where no
                // SynchronizationContext is captured, and the bounded wait keeps
                // one wedged service from stopping the reclaim of the rest.
                var reclaim = Task.Run(service.ReclaimForExitAsync);
                if (!reclaim.Wait(TimeSpan.FromSeconds(30)))
                {
                    // Keep a late failure observed so it can never surface as an
                    // unobserved-task exception; the task's own RPC timeouts keep
                    // it bounded, and the service simply stays in %TEMP% like any
                    // delete the retry loop gives up on.
                    reclaim.ContinueWith(static faulted => _ = faulted.Exception,
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted,
                        TaskScheduler.Default);
                }
            }
            catch (Exception)
            {
                // Process exit is not the place for a cleanup to throw.
            }
            finally
            {
                ExitNetLive.TryRemove(service, out _);
            }
        }
    }

    /// <summary>
    /// One service's end through the exit net: joins the start gate so an
    /// in-flight start finishes first (exactly as DisposeAsync does - CR F2),
    /// then reclaims worker and owned root in the one order that leaves the
    /// registry honest.
    /// </summary>
    private async Task ReclaimForExitAsync()
    {
        await _startGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed)) return;
            Volatile.Write(ref _disposed, true);
            var worker = Interlocked.Exchange(ref _worker, null);
            AiLifecycleTrace.Log($"exit-net-reclaim id={AiLifecycleTrace.Id(this)} pid={worker?.Pid.ToString() ?? "null"} root={_scratchRoot} pipe={_pipeName ?? "null"}"); // R4-TRACE (default-off)
            await ReclaimWorkerAsync(worker, _pipeName).ConfigureAwait(false);
            await ReclaimScratchAsync().ConfigureAwait(false);
            AiLifecycleTrace.Log($"exit-net-done id={AiLifecycleTrace.Id(this)}"); // R4-TRACE (default-off)
        }
        finally
        {
            _startGate.Release();
        }
    }

    // ---- startup / availability ------------------------------------------------

    /// <summary>
    /// One-time contained start plus the capability handshake. Every AI action
    /// funnels through here; concurrent callers wait and see one worker.
    /// </summary>
    private async Task EnsureStartedAsync(CancellationToken cancellationToken)
    {
        // A disposed service never starts another worker: the flag is checked
        // before the fast path and re-checked inside the gate, so a dispose
        // cannot slip between a caller's wait and the launch.
        if (Volatile.Read(ref _disposed))
            throw new ObjectDisposedException(nameof(AiRuntimeService));
        if (IsAvailable && _worker is { HasExited: false }) return;
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed))
                throw new ObjectDisposedException(nameof(AiRuntimeService));
            if (IsAvailable && _worker is { HasExited: false }) return;
            // The replace path (C4-B): this runs only when the previous worker
            // is gone or the previous start failed, so the old worker and its
            // owned scratch root are reclaimed here - politely shut down,
            // disposed, root deleted - before StartAsync overwrites the fields.
            // The old code killed the worker with no shutdown RPC and abandoned
            // the root, which is exactly the shutdown=null survivor class the
            // C4-B measurement caught.
            var previous = Interlocked.Exchange(ref _worker, null);
            var previousPipe = _pipeName;
            await ReclaimWorkerAsync(previous, previousPipe).ConfigureAwait(false);
            await ReclaimScratchAsync().ConfigureAwait(false);
            await StartAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _startGate.Release();
        }
    }

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        // Config first: an unverified or absent artifact must never cause a
        // worker launch, so the model check is the cheapest gate and runs
        // without touching the runtime. (The service hashes in-process rather
        // than calling UpscaleModel.Probe so the AI library's static config
        // stays owned by the worker process alone.)
        var modelPath = _options.ModelPath;
        var sha = UpscaleModel.NormaliseSha(_options.ModelSha256);
        if (string.IsNullOrWhiteSpace(modelPath) || sha is null)
        {
            SetAvailability(AiRuntimeState.NotInstalled,
                "the 4x upscale stays blocked: the model is not installed and no "
                + "approved artifact is configured", record: null);
            return;
        }
        if (!File.Exists(modelPath))
        {
            SetAvailability(AiRuntimeState.NotInstalled,
                "the configured upscale model file is missing", record: null);
            return;
        }
        if (!string.Equals(Sha256File(modelPath), sha, StringComparison.Ordinal))
        {
            SetAvailability(AiRuntimeState.NotInstalled,
                "the upscale model bytes do not match the recorded SHA-256",
                record: null);
            return;
        }

        // The worker executable: the explicit/dev override first (the suites
        // use it), then the published layout — build-windows.ps1 drops the
        // worker into AI/ under the app directory and the payload rules ship
        // it there, so AppContext.BaseDirectory\AI is the production answer.
        var workerPath = _options.WorkerPath
            ?? Path.Combine(AppContext.BaseDirectory, "AI",
                            "RetouchStudio.AI.Worker.exe");
        if (!File.Exists(workerPath))
        {
            SetAvailability(AiRuntimeState.RuntimeUnavailable,
                "the bundled AI worker executable is missing from the app",
                record: null);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var (scratch, owned) = ResolveScratchRoot();
        Directory.CreateDirectory(scratch);
        _scratchRoot = scratch;
        _ownsScratchRoot = owned;
        // R4: registered before the launch, so the exit net owns this root and
        // worker even if the process dies mid-start or the owning view model
        // is never disposed (the proven C4-B orphan class).
        RegisterForExitNet(this);
        var pipe = $"retouch-studio-ai-{Guid.NewGuid():N}";
        _pipeName = pipe;
        var arguments = new[]
        {
            "--pipe", pipe,
            "--protocol-version", "2",
            "--registry", Path.Combine(scratch, "helper-registry.json"),
            "--upscale-model", modelPath!,
            "--upscale-model-sha256", sha!,
            "--scratch-root", scratch,
        };
        ContainedWorker worker;
        try
        {
            worker = ContainedWorker.Start(workerPath, arguments,
                Path.GetDirectoryName(workerPath),
                Path.Combine(scratch, "worker.log"));
        }
        catch (Exception error)
        {
            // C4-B: the scratch root and pipe name were assigned above, and
            // ContainedWorker.Start may have created the root before it threw.
            // A start that will not be kept must not abandon its owned root;
            // delete it here instead of leaving it for the next replace path.
            await ReclaimScratchAsync().ConfigureAwait(false);
            SetAvailability(AiRuntimeState.RuntimeUnavailable,
                $"the AI worker could not be started: {error.Message}", record: null);
            return;
        }
        _worker = worker;
        AiLifecycleTrace.Log($"spawn id={AiLifecycleTrace.Id(this)} pid={worker.Pid} root={_scratchRoot} pipe={pipe} path={AiLifecycleTrace.Stack(14)}"); // R4-TRACE (default-off)

        // The pipe takes a moment to appear; only the missing-pipe refusal is
        // retried, anything else is a real handshake failure right now.
        var deadline = Environment.TickCount64 + 20_000;
        CapabilityReport? report = null;
        while (true)
        {
            try
            {
                report = await CapabilityAdapter.FetchAsync(pipe,
                    TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                break;
            }
            catch (AIWorkerException failure) when (
                failure.TypedCode == "E_WORKER_MISSING" &&
                Environment.TickCount64 < deadline && !worker.HasExited)
            {
                await Task.Delay(250, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception)
            {
                break;
            }
        }
        if (report is null)
        {
            // C4-B: capture the exit state before reclaiming. The worker here
            // is either dead (exited before answering) or alive but wedged;
            // either way this start will not be kept, so shut it down politely
            // (a dead pipe refuses fast), dispose it and delete the owned
            // scratch root - otherwise a live worker and its root survive as
            // a shutdown=null leak class until something else replaces them.
            var exited = worker.HasExited;
            Interlocked.Exchange(ref _worker, null);
            await ReclaimWorkerAsync(worker, _pipeName).ConfigureAwait(false);
            await ReclaimScratchAsync().ConfigureAwait(false);
            SetAvailability(AiRuntimeState.RuntimeUnavailable,
                exited
                    ? "the AI worker exited before it answered the handshake"
                    : "the AI worker did not answer the capability handshake",
                record: null);
            return;
        }
        var record = report.Find(UpscaleModel.CapabilityId);
        if (record is null)
        {
            SetAvailability(AiRuntimeState.RuntimeUnavailable,
                "the worker reported no upscale capability", record: null);
            return;
        }
        if (record.State == Capabilities.Supported)
        {
            SetAvailability(AiRuntimeState.Available, null, record);
            return;
        }
        // NIT-1: the worker's structured providerUnavailable flag says the
        // provider never came up — that is the unsupported-hardware story,
        // distinct from "no model installed". The reason text is for humans
        // and is never parsed for classification.
        var providerMissing = record.ProviderUnavailable == true;
        SetAvailability(providerMissing ? AiRuntimeState.ProviderMissing
                       : AiRuntimeState.NotInstalled,
            record.Reason ?? $"the worker reports upscale.4x as {record.State}",
            record);
    }

    private (string Root, bool Owned) ResolveScratchRoot()
    {
        var configured = _options.ScratchRoot;
        if (!string.IsNullOrWhiteSpace(configured))
            return (Path.GetFullPath(configured), Owned: false);
        return (Path.Combine(Path.GetTempPath(),
                "retouchstudio-ai-" + Guid.NewGuid().ToString("N")), Owned: true);
    }

    private static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    // ---- job helpers -----------------------------------------------------------

    private async Task WaitForTerminalAsync(WorkerClient client, string jobId,
        IProgress<AiUpscaleProgress>? progress, CancellationToken cancel)
    {
        // The macOS host waits 1500 s for a job; the same ceiling applies here.
        var deadline = Environment.TickCount64 + 1_500_000;
        var cancelDeadline = 0L;
        while (true)
        {
            var status = await client.CallAsync("job.status", new JsonObject
            {
                ["job_id"] = jobId,
            }, TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            var state = status["state"]?.GetValue<string>();
            if (status["progress"] is JsonObject tile)
            {
                var done = tile["tile"] is JsonValue doneValue &&
                           doneValue.TryGetValue<int>(out var number) ? number : 0;
                var total = tile["tiles"] is JsonValue totalValue &&
                            totalValue.TryGetValue<int>(out var count) ? count : 0;
                if (total > 0) progress?.Report(new AiUpscaleProgress(done, total));
            }
            if (state is "succeeded" or "failed" or "cancelled") return;
            if (cancelDeadline == 0 &&
                (cancel.IsCancellationRequested || state == "cancelling"))
            {
                // The owner asked to stop; give the worker time to land at
                // the next tile boundary (macOS waits for the same safe point).
                cancelDeadline = Environment.TickCount64 + 120_000;
            }
            if (cancelDeadline != 0 && Environment.TickCount64 > cancelDeadline)
                throw new OperationCanceledException(
                    "the AI worker did not stop the job after cancellation");
            if (Environment.TickCount64 > deadline)
                throw new AiUpscaleUnavailableException(
                    "the AI upscale job did not finish in time");
            await Task.Delay(500, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task RequestCancelAsync(WorkerClient client, string jobId)
    {
        try
        {
            await client.CallAsync("job.cancel", new JsonObject
            {
                ["job_id"] = jobId,
            }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The poll loop keeps watching the state; if the cancel never
            // reached the worker the deadline turns it into an honest failure.
        }
    }

    // ---- state helpers ---------------------------------------------------------

    private void SetAvailability(AiRuntimeState state, string? reason,
        Capabilities.CapabilityRecord? record)
    {
        lock (_stateLock)
        {
            State = state;
            StateReason = reason;
            _upscaleRecord = record;
        }
    }

    private void InvalidateAvailability(string reason)
    {
        lock (_stateLock)
        {
            State = AiRuntimeState.RuntimeUnavailable;
            StateReason = $"the AI runtime stopped answering: {reason}";
            _upscaleRecord = null;
        }
    }

    private void SetPhase(AiJobPhase phase)
    {
        lock (_stateLock) Phase = phase;
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed))
            throw new ObjectDisposedException(nameof(AiRuntimeService));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
