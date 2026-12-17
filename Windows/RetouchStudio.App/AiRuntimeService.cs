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
/// The model is never downloaded and never resolved from a catalogue: it comes
/// from launch configuration only — the explicit options, else the
/// RETOUCH_AI_UPSCALE_MODEL / RETOUCH_AI_UPSCALE_MODEL_SHA256
/// environment, and a RETOUCH_AI_UPSCALE_SCRATCH (or per-session temp) scratch
/// root. A missing or unverified artifact is reported as Model not installed,
/// honestly, and no worker is launched for it.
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

    public AiRuntimeService(Options? options = null)
    {
        _options = options ?? Options.FromEnvironment();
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
            if (_disposed || State != AiRuntimeState.Available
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
        if (_disposed) return;
        _disposed = true;
        var worker = Interlocked.Exchange(ref _worker, null);
        var pipe = _pipeName;
        if (worker is not null && pipe is not null)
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
            worker.Dispose();
        }
        var scratch = Interlocked.Exchange(ref _scratchRoot, null);
        if (scratch is not null && _ownsScratchRoot)
        {
            // The killed worker can still be closing its last handle to the log
            // for a moment; disposal owns the directory, so it waits that long
            // out rather than declaring the sweep done. What it cannot remove —
            // a wedged process holding a file — stays in %TEMP% and never holds
            // model bytes, only job copies.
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
        lock (_stateLock)
        {
            _upscaleRecord = null;
            State = AiRuntimeState.NotInstalled;
            StateReason = "the AI runtime service has been disposed";
            Phase = AiJobPhase.Idle;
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
            var previous = Interlocked.Exchange(ref _worker, null);
            previous?.Dispose();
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
            SetAvailability(AiRuntimeState.RuntimeUnavailable,
                $"the AI worker could not be started: {error.Message}", record: null);
            return;
        }
        _worker = worker;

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
            SetAvailability(AiRuntimeState.RuntimeUnavailable,
                worker.HasExited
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
        // A provider that did not initialise blocks every capability with a
        // reason naming the provider; that is the unsupported-hardware story,
        // distinct from "no model installed".
        var providerMissing = record.Reason is not null &&
            record.Reason.Contains("did not initialise", StringComparison.Ordinal);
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
        if (_disposed)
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
