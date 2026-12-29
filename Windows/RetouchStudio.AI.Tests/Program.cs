using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using RetouchStudio.AI;
using RetouchStudio.AI.Tests;

RetouchStudio.AI.Tests.ModelStoreChecks.RunChildIfRequested(args);

var failures = new List<string>();
void Check(bool condition, string label, string? detail = null)
{
    if (condition)
    {
        Console.WriteLine($"  OK {label}");
        return;
    }
    Console.WriteLine($"  FAIL {label}{(detail is null ? "" : $" — {detail}")}");
    failures.Add(label);
}

var fixture = FindFixture();
Console.WriteLine("[A] the shared contract fixture");
Check(fixture is not null, "the protocol-2 fixture is readable");
var contract = fixture is null ? null : JsonNode.Parse(File.ReadAllText(fixture))!.AsObject();
var requiredMethods = contract?["requiredMethods"]?.AsArray()
    .Select(node => node!.GetValue<string>()).ToArray() ?? Array.Empty<string>();
Check(requiredMethods.Contains("health") && requiredMethods.Contains("provider.list"),
    "the fixture lists the handshake methods");

Console.WriteLine("[B] ONNX Runtime CPU initialises without a model");
var provider = Providers.Ensure();
Check(provider.Available, "the CPU execution provider loaded", provider.Error);
Check(Providers.ExecutionProviders.SequenceEqual(new[] { "CPU" }),
    "only the CPU provider is advertised");

var worker = Environment.GetEnvironmentVariable("RETOUCH_AI_WORKER")
    ?? Path.Combine(AppContext.BaseDirectory, "RetouchStudio.AI.Worker.exe");
Console.WriteLine("[C] a real worker completes the protocol-2 handshake");
Check(File.Exists(worker), "the worker executable is built beside the tests", worker);
if (File.Exists(worker))
{
    var directory = Path.Combine(Path.GetTempPath(), $"rsai-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    var registryPath = Path.Combine(directory, WorkerRegistry.FileName);
    var pipe = $"retouch-ai-{Guid.NewGuid():N}";
    var generation = Guid.NewGuid().ToString();
    var nonce = Guid.NewGuid().ToString();
    var log = Path.Combine(directory, "worker.log");

    var parent = new ProcessIdentityPlaceholder(Environment.ProcessId);
    File.WriteAllText(registryPath, new JsonObject
    {
        ["schema"] = 2,
        ["protocol_version"] = 2,
        ["generation"] = generation,
        ["launch_nonce"] = nonce,
        ["revision"] = 1,
        ["state"] = "starting",
        ["parent"] = parent.Json,
        ["helper"] = null,
        ["socket"] = pipe,
        ["created_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
        ["updated_at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0,
        ["shutdown"] = null,
        ["clients"] = new JsonArray(),
        ["last_error"] = null,
    }.ToJsonString());

    using var child = ContainedWorker.Start(worker, new[]
    {
        "--pipe", pipe,
        "--protocol-version", "2",
        "--helper-generation", generation,
        "--launch-nonce", nonce,
        "--registry", registryPath,
    }, directory, log);

    var ready = WaitForReady(registryPath, generation, nonce, TimeSpan.FromSeconds(30));
    Check(ready is not null, "the helper publishes a ready registry record",
        ready is null ? ReadTail(log) : null);
    if (ready is not null)
    {
        Check(ready["state"]?.GetValue<string>() == "ready", "the record state is ready");
        Check(ready["helper"]?["pid"]?.GetValue<int>() == child.Pid,
            "readiness names the started process");
        Check(ready["parent"]?["pid"]?.GetValue<int>() == Environment.ProcessId,
            "the host's parent identity survives the worker's write");

        using var client = new PipeClient(pipe);
        try
        {
            client.Connect(TimeSpan.FromSeconds(10));
            var health = client.Call("health");
            Check(health?["result"]?["protocol_version"]?.GetValue<int>() == 2,
                "health reports protocol_version 2");
            Check(health?["result"]?["contractVersion"]?.GetValue<string>() == "1",
                "health echoes contractVersion 1");
            Check(health?["result"]?["helper_generation"]?.GetValue<string>() == generation,
                "health echoes the generation");
            Check(health?["result"]?["launch_nonce"]?.GetValue<string>() == nonce,
                "health echoes the launch nonce");
            Check(health?["result"]?["providers"]?[0]?["execution_providers"]?[0]
                    ?.GetValue<string>() == "CPU",
                "health reports an initialised CPU provider");

            foreach (var required in requiredMethods)
            {
                if (required == "shutdown") continue;
                var response = client.Call(required);
                Check(response?["result"] is not null,
                    $"fixture method {required} answers",
                    response?.ToJsonString());
            }

            var healthFields = contract?["health"]?["result"]?.AsObject();
            Check(healthFields is not null && healthFields
                    .All(field => health?["result"]?[field.Key] is not null),
                "health replies with every field the shared fixture requires");

            var listed = client.Call("provider.list");
            var listedResult = listed?["result"];
            Check(listedResult?["contractVersion"]?.GetValue<string>() == "1" &&
                  listedResult?["providers"]?[0]?["id"] is not null,
                "provider.list echoes contractVersion and a provider",
                listed?.ToJsonString());

            // The shared fixture types a provider as {id, state,
            // execution_providers}; the explanation for an unavailable state is
            // `reason` on both platforms (the macOS suite asserts the same
            // field). This runner can only observe the available shape, so the
            // unavailable branch of this check is enforced by construction
            // here and exercised live by the macOS helper test.
            var record = listedResult?["providers"]?[0];
            var recordState = record?["state"]?.GetValue<string>();
            Check(record?["execution_providers"] is JsonArray &&
                  (recordState == "available" || recordState == "unavailable") &&
                  (recordState != "unavailable" ||
                   !string.IsNullOrWhiteSpace(record?["reason"]?.GetValue<string>())),
                "provider.list matches the shared fixture shape",
                listed?.ToJsonString());

            var ping = client.Call("ping");
            Check(ping?["result"]?["pong"]?.GetValue<bool>() == true,
                "ping answers pong", ping?.ToJsonString());

            var hello = client.Call("hello");
            Check(hello?["result"]?["pid"]?.GetValue<int>() == child.Pid,
                "hello names the worker pid");

            var capabilityReply = client.Call("capability.list");
            var capabilityResult = capabilityReply?["result"];
            Check(capabilityResult?["vocabulary"]?.GetValue<string>() ==
                  Capabilities.Vocabulary,
                "capability.list reports the frozen vocabulary",
                capabilityReply?.ToJsonString());
            Check(capabilityResult?["platform"]?.GetValue<string>() ==
                  RetouchStudio.AI.Models.ModelCatalog.Platform,
                "capability.list names the Windows platform");
            Check(capabilityResult?["provider"]?.GetValue<string>() == Providers.Id,
                "capability.list names the Windows provider");
            var capabilityRecords = capabilityResult?["capabilities"]?.AsArray();
            Check(capabilityRecords?.Count == Capabilities.VocabularyIds.Count,
                "capability.list covers every frozen id");
            Check(capabilityRecords is not null && capabilityRecords.All(record =>
                    record?["state"]?.GetValue<string>() != Capabilities.Supported),
                "the adapter claims no support");
            Check(capabilityRecords is not null && capabilityRecords.All(record =>
                    record?["state"]?.GetValue<string>() == Capabilities.Supported ||
                    !string.IsNullOrWhiteSpace(record?["reason"]?.GetValue<string>())),
                "every non-supported capability carries a reason");
            var unsupportedJob = client.Call("job.submit",
                parameters: new JsonObject { ["capabilityId"] = "upscale.4x" });
            Check(unsupportedJob?["error"]?["code"]?.GetValue<int>() == -32020,
                "job.submit refuses an unsupported capability",
                unsupportedJob?.ToJsonString());
            Check(unsupportedJob?["error"]?["data"]?["state"]?.GetValue<string>() is
                    Capabilities.Blocked or Capabilities.Unsupported,
                "the refusal carries the recorded state");
            var unknownJob = client.Call("job.submit",
                parameters: new JsonObject { ["capabilityId"] = "not.a.capability" });
            Check(unknownJob?["error"]?["code"]?.GetValue<int>() == -32602,
                "an unknown capability is an invalid parameter",
                unknownJob?.ToJsonString());

            // The Windows adapter has no kind-only path at all: a submission
            // without a capability id is refused, never run.
            var kindOnlyJob = client.Call("job.submit",
                parameters: new JsonObject { ["kind"] = "upscale" });
            Check(kindOnlyJob?["error"]?["code"]?.GetValue<int>() == -32602,
                "a kind-only job submission is refused",
                kindOnlyJob?.ToJsonString());

            var rejected = client.Call("ping", contractVersion: "999");
            Check(rejected?["error"]?["code"]?.GetValue<int>() == -32600,
                "a foreign contract version is refused", rejected?.ToJsonString());

            var shutdown = client.Call("shutdown");
            Check(shutdown?["result"]?["stopping"]?.GetValue<bool>() == true,
                "shutdown is acknowledged");
            Check(child.WaitForExit(TimeSpan.FromSeconds(10)),
                "the worker exits after shutdown", ReadTail(log));
        }
        catch (Exception error)
        {
            Check(false, "the pipe handshake completed", error.ToString());
        }
    }
}

Console.WriteLine("[D] the Job Object contains the worker");
if (File.Exists(worker))
{
    var directory = Path.Combine(Path.GetTempPath(), $"rsai-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    var pipe = $"retouch-ai-{Guid.NewGuid():N}";
    var generation = Guid.NewGuid().ToString();
    var nonce = Guid.NewGuid().ToString();
    var contained = ContainedWorker.Start(worker, new[]
    {
        "--pipe", pipe,
        "--protocol-version", "2",
        "--helper-generation", generation,
        "--launch-nonce", nonce,
        "--registry", Path.Combine(directory, WorkerRegistry.FileName),
    }, directory);
    var started = !contained.HasExited;
    contained.Dispose();
    Check(started, "the contained worker started");
    Check(contained.ContainedExited, "closing the job terminates the worker");
}

Console.WriteLine("[E] an unsupported protocol version is refused");
if (File.Exists(worker))
{
    var directory = Path.Combine(Path.GetTempPath(), $"rsai-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    using var process = Process.Start(new ProcessStartInfo(worker)
    {
        UseShellExecute = false,
        RedirectStandardError = true,
        WorkingDirectory = directory,
        ArgumentList =
        {
            "--pipe", "unused",
            "--protocol-version", "1",
            "--registry", Path.Combine(directory, WorkerRegistry.FileName),
        },
    })!;
    Check(process.WaitForExit(10000), "the worker exits promptly");
    Check(process.ExitCode == 64, "the worker rejects protocol 1",
        process.StandardError.ReadToEnd());
}

Console.WriteLine("[F] the host capability adapter");
if (File.Exists(worker))
{
    var directory = Path.Combine(Path.GetTempPath(), $"rsai-{Guid.NewGuid():N}");
    Directory.CreateDirectory(directory);
    var pipe = $"retouch-ai-{Guid.NewGuid():N}";
    using var contained = ContainedWorker.Start(worker, new[]
    {
        "--pipe", pipe,
        "--protocol-version", "2",
        "--registry", Path.Combine(directory, WorkerRegistry.FileName),
    }, directory);
    try
    {
        var report = await CapabilityAdapter.FetchAsync(pipe, TimeSpan.FromSeconds(20));
        Check(report.Vocabulary == Capabilities.Vocabulary,
            "the adapter validates the vocabulary");
        Check(report.Provider == Providers.Id,
            "the adapter reads the Windows provider");
        Check(report.Records.Count == Capabilities.VocabularyIds.Count,
            "the parsed report keeps every capability");
        Check(report.Records.All(record =>
                record.State == Capabilities.Supported ||
                !string.IsNullOrWhiteSpace(record.Reason)),
            "the adapter rejects unsupported records without a reason");
        Check(report.Find("upscale.4x")?.State == Capabilities.Blocked,
            "the 4× upscale stays blocked without an approved artifact");
    }
    catch (AIWorkerException error)
    {
        Check(false, "the adapter fetched capability.list",
            $"{error.TypedCode}: {error.Message}");
    }

    try
    {
        await new WorkerClient(pipe).CallAsync("job.submit",
            new JsonObject { ["capabilityId"] = "upscale.4x" });
        Check(false, "the adapter surfaces an unsupported job");
    }
    catch (AIWorkerException error)
    {
        Check(error.TypedCode == "E_UNSUPPORTED" && error.Code == -32020,
            "an unsupported job maps to E_UNSUPPORTED",
            $"{error.TypedCode} / {error.Code}");
        Check(error.Data?["reason"] is JsonValue,
            "the typed error keeps the worker's reason");
    }
}

Console.WriteLine("[G] a stopped worker fails fast");
{
    var watch = Stopwatch.StartNew();
    try
    {
        await CapabilityAdapter.FetchAsync($"retouch-ai-{Guid.NewGuid():N}",
            TimeSpan.FromSeconds(2));
        Check(false, "a missing worker is reported as unreachable");
    }
    catch (AIWorkerException error)
    {
        Check(error.TypedCode == "E_WORKER_MISSING",
            "a missing worker is E_WORKER_MISSING", error.TypedCode);
        Check(watch.Elapsed < TimeSpan.FromSeconds(8),
            "the missing worker fails inside its probe timeout",
            watch.Elapsed.ToString());
    }
}

Console.WriteLine("[G2] a fetch never resumes on the caller's captured context");
{
    // W4 F-1 residual (packaged live acceptance, §6.3): the Model-Manager
    // rebind chain runs synchronously on the WPF dispatcher until the
    // capability fetch, and OnClosed then blocks that same dispatcher while
    // waiting on the start gate whose holder is the fetch. FetchAsync's await
    // of WorkerClient.CallAsync captured the dispatcher context, so the
    // continuation was posted to a thread the close parks — the fetch never
    // completed, the gate never released, and the close burned 10 s plus the
    // exit net's 30 s with the owned temp root surviving. WorkerClient is
    // ConfigureAwait(false) on purpose; the adapter hop has to be too.
    // Headless stand-in for the blocked dispatcher: a context that accepts
    // posts and never runs them. No worker, no pipe, no model — strictly
    // deterministic: the pre-fix fetch stays pending for the whole bound.
    var previous = SynchronizationContext.Current;
    var stranded = new StrandedSyncContext();
    try
    {
        SynchronizationContext.SetSynchronizationContext(stranded);
        var pending = CapabilityAdapter.FetchAsync(
            $"retouch-ai-{Guid.NewGuid():N}", TimeSpan.FromMilliseconds(400));
        var done = false;
        AggregateException? fault = null;
        try
        {
            done = pending.Wait(TimeSpan.FromSeconds(5));
        }
        catch (AggregateException error)
        {
            done = true;
            fault = error;
        }
        Check(done,
            "the fetch completes while the caller's context never runs posts",
            done ? "completed" : "still pending after 5 s — the completion "
                 + "was posted to the caller's captured context");
        var inner = fault?.Flatten().InnerExceptions.FirstOrDefault();
        Check(inner is AIWorkerException missing
              && missing.TypedCode == "E_WORKER_MISSING",
            "the fetch reports the missing worker even off the caller's context",
            inner is null && !done ? "not completed"
            : inner?.GetType().Name ?? "completed without error");
        Check(stranded.PostedCount == 0,
            "the adapter posts nothing to the caller's context",
            $"{stranded.PostedCount} post(s) captured");
    }
    finally
    {
        SynchronizationContext.SetSynchronizationContext(previous);
    }
}

Console.WriteLine("[H] the catalog defect is not an install");
{
    // The macOS host was measured to fall through -32021 to E_INTERNAL while
    // -32011/-32016 queued a download that repairs nothing. The Windows host
    // derives names from the same table, so the same class must stay out of
    // the installable E_MODEL_MISSING name here too.
    var error = AIWorkerException.FromRpc(new JsonObject
    {
        ["code"] = -32021,
        ["message"] = "flux2-klein-4b-q4 models/flux2.safetensors has no recorded SHA-256, "
                    + "so its bytes cannot be verified",
        ["data"] = new JsonObject
        {
            ["model"] = "flux2-klein-4b-q4",
            ["reason"] = "missing-digest",
        },
    });
    Check(error.Code == -32021,
        "the catalog code is kept for diagnostics", error.Code.ToString());
    Check(error.TypedCode == "E_MODEL_UNVERIFIED",
        "a catalog defect is the unverified class, not E_INTERNAL", error.TypedCode);
    Check(error.TypedCode != AIWorkerException.TypedCodeFor(-32011)
          && error.TypedCode != AIWorkerException.TypedCodeFor(-32016),
        "it is not the installable class, so no download is offered for it",
        error.TypedCode);
    Check(error.Data?["model"] is JsonValue,
        "the model the defect belongs to survives the mapping");
    Check(AIWorkerException.TypedCodeFor(-32019) == error.TypedCode,
        "damaged weights and an unusable catalog pin share the honest label");
}

ModelStoreChecks.Run((condition, label, detail) => Check(condition, label, detail));

Console.WriteLine("[H2] the executor pads up with the engine floor-mod rule");
Check(UpscaleExecutor.PadToWindow(256) == 0 && UpscaleExecutor.PadToWindow(8) == 0
    && UpscaleExecutor.PadToWindow(100) == 4 && UpscaleExecutor.PadToWindow(102) == 2
    && UpscaleExecutor.PadToWindow(7) == 1 && UpscaleExecutor.PadToWindow(1) == 7,
    "the pad equals Python's (-span) % 8 for the known spans");
var padOk = true;
for (var span = 2; span <= 2048; span++)
{
    var pad = UpscaleExecutor.PadToWindow(span);
    padOk &= pad >= 0 && pad < 8 && (span + pad) % 8 == 0;
}
Check(padOk, "every span from 2 to 2048 pads up into a multiple of eight");

Console.WriteLine("[H3] the inflater is bounded before it expands (MINOR-1)");
{
    // (a) The bomb: a 4x4 declared image whose IDAT inflates a billion-fold
    // past it. The bounded inflater refuses on its first 64 KiB read, and the
    // private memory it was allowed to use stays tiny — that growth figure is
    // the observable proof the stream never expanded (the old unbounded
    // CopyTo would have pulled the whole billion bytes into a MemoryStream).
    var bomb = CraftPng(4, 4, 2, ZlibOfZeros(1024L * 1024 * 1024));
    var bombPath = Path.Combine(Path.GetTempPath(), $"rsai-bomb-{Guid.NewGuid():N}.png");
    File.WriteAllBytes(bombPath, bomb);
    var current = Process.GetCurrentProcess();
    GC.Collect();
    GC.WaitForPendingFinalizers();
    var memoryBefore = current.PrivateMemorySize64;
    var bombWatch = Stopwatch.StartNew();
    Exception? bombError = null;
    try
    {
        PngCodec.DecodeFile(bombPath);
    }
    catch (Exception error)
    {
        bombError = error;
    }
    bombWatch.Stop();
    var grown = current.PrivateMemorySize64 - memoryBefore;
    Check(bombError is InvalidDataException && grown < 200L * 1024 * 1024,
        "a bomb inflating far past the declared size is refused without expanding",
        $"{bombError?.GetType().Name ?? "no error"} after "
        + $"{bombWatch.Elapsed.TotalMilliseconds:F0} ms; private memory grew "
        + $"{grown / (1024.0 * 1024.0):F1} MiB");
    File.Delete(bombPath);

    // (b) Hostile dimensions: width 0x40000000 with 4 channels makes the old
    // int stride wrap to 0, and a one-byte expansion then reached
    // `new byte[width * height * 3]` with a negative (overflowed) size — an
    // OverflowException. The refusal must be the typed InvalidDataException,
    // computed in long arithmetic before anything is allocated.
    var hostile = CraftPng(0x40000000, 1, 6, ZlibOf(new byte[] { 0 }));
    var hostilePath = Path.Combine(Path.GetTempPath(),
        $"rsai-hostile-{Guid.NewGuid():N}.png");
    File.WriteAllBytes(hostilePath, hostile);
    Exception? hostileError = null;
    try
    {
        PngCodec.DecodeFile(hostilePath);
    }
    catch (Exception error)
    {
        hostileError = error;
    }
    Check(hostileError is InvalidDataException,
        "hostile dimensions are refused as invalid data, never an overflow",
        hostileError?.GetType().Name ?? "no error");
    File.Delete(hostilePath);

    // (c) The valid path is unchanged: encode → decode is byte-identical, and
    // the F01 fixture decodes to its known 512x512 shape, stably across two
    // independent decodes (byte compare).
    var roundPath = Path.Combine(Path.GetTempPath(),
        $"rsai-round-{Guid.NewGuid():N}.png");
    var pattern = new byte[8 * 6 * 3];
    for (var i = 0; i < pattern.Length; i++) pattern[i] = (byte)(i * 7 + 3);
    PngCodec.EncodeRgbFile(roundPath, 8, 6, pattern);
    var roundImage = PngCodec.DecodeFile(roundPath);
    Check(roundImage.Width == 8 && roundImage.Height == 6
          && roundImage.Rgb.AsSpan().SequenceEqual(pattern),
        "a valid encode decodes back byte-identically",
        $"{roundImage.Width}x{roundImage.Height}, {roundImage.Rgb.Length} bytes");
    File.Delete(roundPath);

    var f01 = FindRepoFile("Tests/Corpus/Fixtures/F01_portrait_srgb_8.png");
    PngCodec.RgbImage? f01Image = f01 is null ? null : PngCodec.DecodeFile(f01);
    PngCodec.RgbImage? f01Again = f01 is null ? null : PngCodec.DecodeFile(f01);
    Check(f01Image is not null && f01Image.Value.Width == 512
          && f01Image.Value.Height == 512
          && f01Image.Value.Rgb.Length == 512 * 512 * 3
          && f01Again is not null
          && f01Image.Value.Rgb.AsSpan().SequenceEqual(f01Again.Value.Rgb),
        "the F01 fixture decodes to its known shape, byte-stable across decodes",
        f01 ?? "the F01 fixture was not found from the test binary's directory");
}

Console.WriteLine("[H4] the provider-unavailable flag is structured and additive (NIT-1)");
{
    var flagged = new Capabilities.CapabilityRecord("upscale.4x",
        Capabilities.Blocked, Providers.Id, null, null, null,
        "the windows-onnxruntime provider did not initialise: some reason",
        ProviderUnavailable: true);
    var flaggedJson = flagged.ToJson();
    var flaggedRound = Capabilities.CapabilityRecord.Parse(flaggedJson, Providers.Id);
    Check(flaggedJson["providerUnavailable"]?.AsValue().GetValue<bool>() == true
          && flaggedRound.ProviderUnavailable == true
          && flaggedRound.CapabilityId == flagged.CapabilityId
          && flaggedRound.State == flagged.State
          && flaggedRound.Provider == flagged.Provider
          && flaggedRound.Reason == flagged.Reason,
        "the unavailable-provider flag serialises and round-trips through Parse",
        flaggedJson.ToJsonString());

    var legacy = new Capabilities.CapabilityRecord("upscale.4x",
        Capabilities.Blocked, Providers.Id, null, null, null,
        "the Windows Swin2SR x4 ONNX artifact is not approved; W5-4 Windows is blocked");
    var legacyJson = legacy.ToJson();
    var legacyRound = Capabilities.CapabilityRecord.Parse(legacyJson, Providers.Id);
    Check(!legacyJson.ContainsKey("providerUnavailable")
          && legacyRound.ProviderUnavailable is null
          && legacyRound.CapabilityId == legacy.CapabilityId
          && legacyRound.State == legacy.State
          && legacyRound.Reason == legacy.Reason,
        "a record without the flag keeps the exact legacy shape",
        legacyJson.ToJsonString());
}

Console.WriteLine("[I] the real inference path (opt-in)");
var inferModel = Environment.GetEnvironmentVariable("RETOUCH_AI_INFERENCE_MODEL");
var inferSha = Environment.GetEnvironmentVariable("RETOUCH_AI_INFERENCE_MODEL_SHA256");
var inferInput = Environment.GetEnvironmentVariable("RETOUCH_AI_INFERENCE_INPUT");
var inferOutput = Environment.GetEnvironmentVariable("RETOUCH_AI_INFERENCE_OUTPUT");
if (string.IsNullOrWhiteSpace(inferModel) || string.IsNullOrWhiteSpace(inferInput))
{
    // Opt-in only: nothing here runs, nothing is asserted, and the verdict
    // and check counts of the default environment stay exactly as before.
    Console.WriteLine("  SKIP [I] real inference is opt-in: set "
        + "RETOUCH_AI_INFERENCE_MODEL and RETOUCH_AI_INFERENCE_INPUT to run it");
    Console.WriteLine("  SKIP [I] RETOUCH_AI_INFERENCE_OUTPUT (a PNG copy of the "
        + "first run) is optional; RETOUCH_AI_INFERENCE_MODEL_SHA256 is not: the "
        + "opt-in run fails its own check when the digest is blank");
}
else
{
    var modelPath = Path.GetFullPath(inferModel!);
    Check(File.Exists(modelPath), "[I] the model artifact exists", modelPath);
    Check(!string.IsNullOrWhiteSpace(inferSha),
        "[I] the opt-in run names the expected model SHA-256");
    var expectedSha = UpscaleModel.NormaliseSha(inferSha);
    Check(expectedSha is not null, "[I] the expected digest is 64 hex characters",
        inferSha);
    string? inputPath = Path.IsPathRooted(inferInput!) ? inferInput
        : FindRepoFile(inferInput!) ?? Path.GetFullPath(inferInput!);
    Check(inputPath is not null && File.Exists(inputPath),
        "[I] the input image is readable", inputPath);
    if (File.Exists(modelPath) && expectedSha is not null &&
        inputPath is not null && File.Exists(inputPath))
    {
        var actualSha = UpscaleModel.Sha256File(modelPath);
        Check(actualSha == expectedSha,
            "[I] the artifact bytes match the expected digest", actualSha);
        Console.WriteLine($"  [I] artifact {new FileInfo(modelPath).Length} B " +
            $"sha256 {actualSha}");

        var sourceImage = PngCodec.DecodeFile(inputPath!);
        Console.WriteLine($"  [I] input {sourceImage.Width}x{sourceImage.Height} " +
            $"-> expected output {sourceImage.Width * 4}x{sourceImage.Height * 4}");

        var runDirectory = Path.Combine(Path.GetTempPath(),
            "rsai-inference-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runDirectory);
        var firstPath = Path.Combine(runDirectory, "run1.png");
        var secondPath = Path.Combine(runDirectory, "run2.png");
        var peakBefore = Process.GetCurrentProcess().PeakWorkingSet64;
        var peakBeforeCurrent = Environment.WorkingSet;

        try
        {
            var first = UpscaleExecutor.Run(modelPath, expectedSha, inputPath!,
                firstPath, onTileProgress: (done, tiles) =>
                {
                    if (done % 3 == 0 || done == tiles)
                        Console.WriteLine($"  [I] in-process tile {done}/{tiles}");
                });
            Check(first.OutputWidth == sourceImage.Width * 4 &&
                  first.OutputHeight == sourceImage.Height * 4 && first.Scale == 4,
                "[I] the executor produced a 4x output",
                $"{first.OutputWidth}x{first.OutputHeight}");
            Check(first.Tiles >= 1 && first.Tile is >= 64 and <= 512 &&
                  first.Overlap >= 8, "[I] the tile plan is inside the contract",
                $"tiles={first.Tiles} tile={first.Tile} overlap={first.Overlap}");
            var firstImage = PngCodec.DecodeFile(firstPath);
            Check(firstImage.Width == first.OutputWidth &&
                  firstImage.Height == first.OutputHeight,
                "[I] the published PNG matches the reported size");
            Check(firstImage.Rgb.LongLength ==
                  (long)first.OutputWidth * first.OutputHeight * 3L,
                "[I] the output PNG is RGB with no alpha plane");
            byte minimum = 255, maximum = 0;
            foreach (var value in firstImage.Rgb)
            {
                if (value < minimum) minimum = value;
                if (value > maximum) maximum = value;
            }
            Check(maximum > minimum, "[I] the output carries real structure",
                $"min={minimum} max={maximum}");
            var psnr = NnUpscalePsnr(sourceImage, firstImage);
            Check(psnr > 15.0,
                "[I] the output stays close to the input's own colors",
                $"PSNR vs the 4x-nearest input upscale: {psnr:F2} dB");
            Console.WriteLine($"  [I] PSNR vs 4x-nearest upscale: {psnr:F2} dB");
            Console.WriteLine($"  [I] timing init={first.InitSeconds:F3}s " +
                $"inference={first.InferenceSeconds:F3}s total={first.TotalSeconds:F3}s " +
                $"per-tile={first.InferenceSeconds / first.Tiles:F3}s " +
                $"threads={first.IntraOpNumThreads} provider={first.ProviderId}");
            Check(first.ProviderId == Providers.Id &&
                  first.ModelSha256 == expectedSha,
                "[I] the result names the CPU provider and the verified bytes");

            var second = UpscaleExecutor.Run(modelPath, expectedSha, inputPath!,
                secondPath);
            var hash1 = UpscaleModel.Sha256File(firstPath);
            var hash2 = UpscaleModel.Sha256File(secondPath);
            Console.WriteLine($"  [I] run1 sha256 {hash1}");
            Console.WriteLine($"  [I] run2 sha256 {hash2}");
            Check(hash1 == hash2, "[I] repeat runs are byte-identical");

            if (!string.IsNullOrWhiteSpace(inferOutput))
            {
                var destination = Path.GetFullPath(inferOutput!);
                Directory.CreateDirectory(
                    Path.GetDirectoryName(destination)!);
                File.Copy(firstPath, destination, overwrite: true);
                Check(File.Exists(destination) &&
                      new FileInfo(destination).Length == new FileInfo(firstPath).Length,
                    "[I] the requested output copy was written", destination);
            }

            var peakAfter = Process.GetCurrentProcess().PeakWorkingSet64;
            Console.WriteLine($"  [I] process peak working set {peakAfter / 1048576.0:F1}" +
                $" MiB (before the runs: {peakBefore / 1048576.0:F1} MiB, current " +
                $"{Environment.WorkingSet / 1048576.0:F1} MiB)");

            // Typed refusals on the production path, no inference involved.
            var mismatch = false;
            try
            {
                UpscaleExecutor.Run(modelPath, new string('0', 64), inputPath!,
                    Path.Combine(runDirectory, "never.png"));
            }
            catch (UpscaleJobException error)
            {
                mismatch = error.Code == -32019 &&
                    !File.Exists(Path.Combine(runDirectory, "never.png"));
            }
            Check(mismatch, "[I] a wrong digest is refused before the model loads");
            var budget = false;
            try
            {
                var bigSource = new byte[3200L * 3200 * 3];
                var big = Path.Combine(runDirectory, "big.png");
                PngCodec.EncodeRgbFile(big, 3200, 3200, bigSource);
                UpscaleExecutor.Run(modelPath, expectedSha, big,
                    Path.Combine(runDirectory, "never2.png"));
            }
            catch (UpscaleJobException error)
            {
                budget = error.Code == -32602 &&
                    error.Data?["pixels"] is not null &&
                    !File.Exists(Path.Combine(runDirectory, "never2.png"));
            }
            Check(budget, "[I] the 40M-pixel output budget is enforced");

            // MAJOR-1 regression: a single full-span tile that is not a
            // multiple of eight must pad UP like engine.py's floor-mod, never
            // down — a shrunk frame makes the graph answer short (-32603).
            var oddPixels = new byte[100L * 100 * 3];
            for (var y = 0; y < 100; y++)
            {
                for (var x = 0; x < 100; x++)
                {
                    var at = (y * 100 + x) * 3;
                    oddPixels[at] = (byte)((x * 2 + y) & 0xFF);
                    oddPixels[at + 1] = (byte)(255 - ((y * 2 + x) & 0xFF));
                    oddPixels[at + 2] = (byte)((x ^ y) & 0xFF);
                }
            }
            var oddSource = Path.Combine(runDirectory, "odd-100.png");
            PngCodec.EncodeRgbFile(oddSource, 100, 100, oddPixels);
            var oddPath = Path.Combine(runDirectory, "odd-400.png");
            var odd = UpscaleExecutor.Run(modelPath, expectedSha, oddSource,
                oddPath);
            var oddImage = PngCodec.DecodeFile(oddPath);
            Check(odd.OutputWidth == 400 && odd.OutputHeight == 400
                  && oddImage.Width == 400 && oddImage.Height == 400,
                "[I] a non-multiple-of-8 source pads up and answers exactly 4x",
                $"{odd.OutputWidth}x{odd.OutputHeight}, file "
                + $"{oddImage.Width}x{oddImage.Height}, tile {odd.Tile}");
            byte oddMinimum = 255, oddMaximum = 0;
            foreach (var value in oddImage.Rgb)
            {
                if (value < oddMinimum) oddMinimum = value;
                if (value > oddMaximum) oddMaximum = value;
            }
            Check(oddMaximum > oddMinimum,
                "[I] the odd-size output carries real structure",
                $"min={oddMinimum} max={oddMaximum}");
            Console.WriteLine($"  [I] odd-size 100x100 → 400x400 in "
                + $"{odd.TotalSeconds:F1}s, sha256 {UpscaleModel.Sha256File(oddPath)}");

            Console.WriteLine("[I] the worker runs the job over its pipe");
            var workerScratch = Path.Combine(runDirectory, "scratch");
            Directory.CreateDirectory(workerScratch);
            File.Copy(inputPath!, Path.Combine(workerScratch, "in.png"));
            var workerDirectory = Path.Combine(runDirectory, "worker");
            Directory.CreateDirectory(workerDirectory);
            var workerPipe = $"retouch-ai-{Guid.NewGuid():N}";
            using var modelWorker = ContainedWorker.Start(worker, new[]
            {
                "--pipe", workerPipe,
                "--protocol-version", "2",
                "--registry", Path.Combine(workerDirectory, WorkerRegistry.FileName),
                "--upscale-model", modelPath,
                "--upscale-model-sha256", expectedSha,
                "--scratch-root", workerScratch,
            }, workerDirectory, Path.Combine(workerDirectory, "worker.log"));
            var report = await CapabilityAdapter.FetchAsync(workerPipe,
                TimeSpan.FromSeconds(60));
            var upscaleRecord = report.Find("upscale.4x");
            Check(upscaleRecord?.State == Capabilities.Supported,
                "[I] a verified model flips upscale.4x to supported",
                upscaleRecord?.State);
            Check(upscaleRecord?.ModelId == UpscaleModel.ModelId &&
                  upscaleRecord?.ModelVersion == UpscaleModel.ModelVersion,
                "[I] the supported record names the model identity");
            var ledgerFile = FindRepoFile(
                "Windows/RetouchStudio.AI/capability-evidence.windows.json");
            var ledger = ledgerFile is null ? null
                : JsonNode.Parse(File.ReadAllText(ledgerFile))?.AsObject()
                    ?["entries"]?.AsArray()?.FirstOrDefault()?
                    .AsObject()?["evidence"]?.GetValue<string>();
            Check(!string.IsNullOrWhiteSpace(upscaleRecord?.Evidence) &&
                  upscaleRecord?.Evidence == ledger,
                "[I] the evidence equals the windows ledger entry", ledgerFile);
            Check(report.Find("upscale.2x")?.State == Capabilities.Unsupported &&
                  report.Find("face.analysis")?.State == Capabilities.Blocked,
                "[I] every other capability kept its fixed answer");

            using var jobClient = new PipeClient(workerPipe);
            jobClient.Connect(TimeSpan.FromSeconds(30));
            var submitted = jobClient.Call("job.submit", null, new JsonObject
            {
                ["capabilityId"] = "upscale.4x",
                ["image"] = "in.png",
                ["output"] = "out.png",
            });
            var jobId = submitted?["result"]?["job_id"]?.GetValue<string>();
            Check(jobId is not null, "[I] the worker accepts the named job",
                submitted?.ToJsonString());
            var sawProgress = false;
            string jobState = "queued";
            JsonObject? lastStatus = null;
            var pollUntil = DateTime.UtcNow + TimeSpan.FromSeconds(900);
            while (DateTime.UtcNow < pollUntil)
            {
                lastStatus = jobClient.Call("job.status", null,
                    new JsonObject { ["job_id"] = jobId });
                jobState = lastStatus?["result"]?["state"]?.GetValue<string>() ?? "?";
                var tile = lastStatus?["result"]?["progress"]?["tile"]
                    ?.GetValue<int>() ?? 0;
                if (tile >= 1) sawProgress = true;
                if (jobState is "succeeded" or "failed" or "cancelled") break;
                Thread.Sleep(500);
            }
            Check(sawProgress, "[I] the job reported tile progress",
                lastStatus?.ToJsonString());
            Check(jobState == "succeeded", "[I] the job reached the succeeded state",
                jobState);
            var resultReply = jobClient.Call("job.result", null,
                new JsonObject { ["job_id"] = jobId });
            var resultRecord = resultReply?["result"]?["result"];
            var workerOutput = resultRecord?["output"]?.GetValue<string>();
            Check(workerOutput is not null && File.Exists(workerOutput),
                "[I] the result names the published artifact", workerOutput);
            PngCodec.RgbImage? workerImage = null;
            if (workerOutput is not null && File.Exists(workerOutput))
                workerImage = PngCodec.DecodeFile(workerOutput);
            Check(workerImage?.Width == sourceImage.Width * 4 &&
                  workerImage?.Height == sourceImage.Height * 4,
                "[I] the artifact has the 4x dimensions");
            if (workerOutput is not null && File.Exists(workerOutput))
            {
                var workerHash = UpscaleModel.Sha256File(workerOutput);
                Console.WriteLine($"  [I] worker job output sha256 {workerHash}");
                Check(workerHash == hash1,
                    "[I] the worker job is byte-identical to the in-process run");
            }
            var modelSeconds = resultRecord?["seconds"];
            Check(modelSeconds?["init"]?.GetValue<double>() > 0 &&
                  modelSeconds?["inference"]?.GetValue<double>() > 0,
                "[I] the result carries init and inference durations");

            var outside = jobClient.Call("job.submit", null, new JsonObject
            {
                ["capabilityId"] = "upscale.4x",
                ["image"] = Path.Combine(workerDirectory, "..", "..", "escape.png"),
                ["output"] = "out-escape.png",
            });
            Check(outside?["error"]?["code"]?.GetValue<int>() == -32015,
                "[I] a path outside the scratch root is refused",
                outside?.ToJsonString());

            var cancelledSubmission = jobClient.Call("job.submit", null,
                new JsonObject
                {
                    ["capabilityId"] = "upscale.4x",
                    ["image"] = "in.png",
                    ["output"] = "out2.png",
                });
            var cancelId = cancelledSubmission?["result"]?["job_id"]
                ?.GetValue<string>();
            Check(cancelId is not null, "[I] the cancel-target job was accepted");
            string cancelState = "queued";
            var cancelPoll = DateTime.UtcNow + TimeSpan.FromSeconds(120);
            while (DateTime.UtcNow < cancelPoll)
            {
                var status = jobClient.Call("job.status", null,
                    new JsonObject { ["job_id"] = cancelId });
                cancelState = status?["result"]?["state"]?.GetValue<string>() ?? "?";
                if (cancelState is "running" or "cancelling" or "succeeded") break;
                Thread.Sleep(200);
            }
            var ackWatch = Stopwatch.StartNew();
            var acknowledged = jobClient.Call("job.cancel", null,
                new JsonObject { ["job_id"] = cancelId });
            ackWatch.Stop();
            Check(acknowledged?["result"]?["cancel_requested"]?.GetValue<bool>()
                    == true && ackWatch.Elapsed < TimeSpan.FromSeconds(2),
                "[I] the cancel is acknowledged immediately",
                acknowledged?.ToJsonString());
            var settled = DateTime.UtcNow + TimeSpan.FromSeconds(300);
            while (DateTime.UtcNow < settled)
            {
                var status = jobClient.Call("job.status", null,
                    new JsonObject { ["job_id"] = cancelId });
                cancelState = status?["result"]?["state"]?.GetValue<string>() ?? "?";
                if (cancelState is "succeeded" or "failed" or "cancelled") break;
                Thread.Sleep(250);
            }
            Check(cancelState == "cancelled",
                "[I] the cancel lands at a tile boundary", cancelState);
            var cancelledResult = jobClient.Call("job.result", null,
                new JsonObject { ["job_id"] = cancelId });
            Check(cancelledResult?["result"]?["error"]?["code"]
                    ?.GetValue<int>() == -32014,
                "[I] the cancelled job carries the typed cancellation error");
            Check(!File.Exists(Path.Combine(workerScratch, "out2.png")),
                "[I] a cancelled job leaves no artifact");

            var stopping = jobClient.Call("shutdown");
            Check(stopping?["result"]?["stopping"]?.GetValue<bool>() == true,
                "[I] the model worker answers shutdown");
            Check(modelWorker.WaitForExit(TimeSpan.FromSeconds(15)),
                "[I] the model worker exits",
                ReadTail(Path.Combine(workerDirectory, "worker.log")));
        }
        catch (Exception error)
        {
            Check(false, "[I] the real inference run completed", error.ToString());
        }
        finally
        {
            try
            {
                Directory.Delete(runDirectory, recursive: true);
            }
            catch (Exception)
            {
                Console.WriteLine($"  [I] scratch left for inspection: {runDirectory}");
            }
        }
    }
}

Console.WriteLine();
if (failures.Count == 0)
{
    Console.WriteLine("AI RUNTIME TESTS: PASS");
    return 0;
}
Console.WriteLine($"AI RUNTIME TESTS: FAIL ({failures.Count})");
foreach (var failure in failures) Console.WriteLine($"  - {failure}");
return 1;

static string? FindFixture()
{
    var root = Environment.GetEnvironmentVariable("RETOUCH_TESTS_ROOT");
    if (root is not null)
    {
        var candidate = Path.Combine(root, "Tests/Contract/protocol2.json");
        if (File.Exists(candidate)) return candidate;
    }
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, "Tests/Contract/protocol2.json");
        if (File.Exists(candidate)) return candidate;
        directory = directory.Parent;
    }
    return null;
}

static JsonObject? WaitForReady(string path, string generation, string nonce,
    TimeSpan timeout)
{
    var deadline = DateTime.UtcNow + timeout;
    while (DateTime.UtcNow < deadline)
    {
        try
        {
            var record = JsonNode.Parse(File.ReadAllText(path))?.AsObject();
            if (record?["state"]?.GetValue<string>() == "ready" &&
                record["generation"]?.GetValue<string>() == generation &&
                record["launch_nonce"]?.GetValue<string>() == nonce)
            {
                return record;
            }
        }
        catch (IOException) { }
        catch (System.Text.Json.JsonException) { }
        Thread.Sleep(50);
    }
    return null;
}

static string ReadTail(string path)
{
    try
    {
        var text = File.ReadAllText(path);
        return text.Length <= 600 ? text : text[^600..];
    }
    catch (IOException)
    {
        return "(no log)";
    }
}

static string? FindRepoFile(string relative)
{
    var directory = new DirectoryInfo(AppContext.BaseDirectory);
    while (directory is not null)
    {
        var candidate = Path.Combine(directory.FullName, relative);
        if (File.Exists(candidate)) return candidate;
        directory = directory.Parent;
    }
    return null;
}

/// <summary>
/// A minimal but structurally valid PNG (signature, IHDR, IDAT, IEND with
/// local CRC32 copies — the production codec's helpers are private) carrying
/// the given zlib payload. The [H3] bomb and hostile-dimension cases are
/// crafted, never downloaded or copied from any corpus.
/// </summary>
static byte[] CraftPng(int width, int height, int colorType, byte[] zlibPayload)
{
    var file = new MemoryStream();
    file.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
    var header = new byte[13];
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), (uint)width);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), (uint)height);
    header[8] = 8; // bit depth
    header[9] = (byte)colorType;
    Chunk(file, "IHDR", header);
    Chunk(file, "IDAT", zlibPayload);
    Chunk(file, "IEND", Array.Empty<byte>());
    return file.ToArray();

    static void Chunk(Stream stream, string type, byte[] data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        var typeBytes = Encoding.ASCII.GetBytes(type);
        stream.Write(typeBytes);
        stream.Write(data);
        Span<byte> crc = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32Local(typeBytes, data));
        stream.Write(crc);
    }
}

/// <summary>CRC-32 over the chunk type + data, table built inline.</summary>
static uint Crc32Local(byte[] type, byte[] data)
{
    var table = new uint[256];
    for (uint i = 0; i < 256; i++)
    {
        var value = i;
        for (var bit = 0; bit < 8; bit++)
            value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
        table[i] = value;
    }
    var crc = 0xFFFFFFFFu;
    foreach (var value in type) crc = table[(crc ^ value) & 0xFF] ^ (crc >> 8);
    foreach (var value in data) crc = table[(crc ^ value) & 0xFF] ^ (crc >> 8);
    return crc ^ 0xFFFFFFFFu;
}

/// <summary>A zlib stream over the given raw bytes (same layout the codec emits).</summary>
static byte[] ZlibOf(byte[] raw)
{
    using var ms = new MemoryStream();
    ms.WriteByte(0x78);
    ms.WriteByte(0x9C);
    using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
    {
        deflate.Write(raw);
    }
    uint a = 1, b = 0;
    foreach (var value in raw)
    {
        a = (a + value) % 65521;
        b = (b + a) % 65521;
    }
    Span<byte> adler = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(adler, (b << 16) | a);
    ms.Write(adler);
    return ms.ToArray();
}

/// <summary>
/// A zlib stream that decompresses to <paramref name="total"/> zero bytes.
/// Written in chunks so the gigabyte never materialises; the Adler-32 of
/// all-zero input is closed-form (a stays 1, b is the byte count mod 65521).
/// </summary>
static byte[] ZlibOfZeros(long total)
{
    using var ms = new MemoryStream();
    ms.WriteByte(0x78);
    ms.WriteByte(0x9C);
    using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
    {
        var chunk = new byte[65536];
        var left = total;
        while (left > 0)
        {
            var count = (int)Math.Min(chunk.Length, left);
            deflate.Write(chunk, 0, count);
            left -= count;
        }
    }
    var b = (uint)(total % 65521);
    Span<byte> adler = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(adler, (b << 16) | 1);
    ms.Write(adler);
    return ms.ToArray();
}

/// <summary>
/// PSNR of the produced PNG against the input nearest-neighbour-upscaled to
/// the same size: a cheap sanity metric — a real super-resolution output must
/// hover near its own blurred upscaled (typically 18-26 dB), while noise, a
/// wrong channel order or an inverted scale falls far below 15 dB.
/// </summary>
static double NnUpscalePsnr(PngCodec.RgbImage source, PngCodec.RgbImage output)
{
    double squared = 0;
    var pixels = (long)output.Width * output.Height;
    for (var y = 0; y < output.Height; y++)
    {
        var sy = (int)((long)y * source.Height / output.Height);
        for (var x = 0; x < output.Width; x++)
        {
            var sx = (int)((long)x * source.Width / output.Width);
            var from = ((long)sy * source.Width + sx) * 3;
            var to = ((long)y * output.Width + x) * 3;
            for (var channel = 0; channel < 3; channel++)
            {
                var difference = output.Rgb[to + channel] - source.Rgb[from + channel];
                squared += difference * difference;
            }
        }
    }
    var mse = squared / (pixels * 3.0);
    if (mse <= 0) return double.PositiveInfinity;
    return 10.0 * Math.Log10(255.0 * 255.0 / mse);
}

sealed class PipeClient : IDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private int _next = 1;

    public PipeClient(string name)
    {
        _pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous);
        _reader = new StreamReader(_pipe, Encoding.UTF8);
        // AutoFlush would write the UTF-8 preamble during construction, which
        // throws until the pipe connects; enable it on connect instead.
        _writer = new StreamWriter(_pipe, new UTF8Encoding(false));
    }

    public void Connect(TimeSpan timeout)
    {
        _pipe.Connect((int)timeout.TotalMilliseconds);
        _writer.AutoFlush = true;
    }

    public JsonObject? Call(string method, string? contractVersion = null,
        JsonObject? parameters = null)
    {
        var request = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = _next++,
            ["method"] = method,
            ["params"] = parameters ?? new JsonObject(),
        };
        if (contractVersion is not null) request["contractVersion"] = contractVersion;
        _writer.WriteLine(request.ToJsonString());
        var line = _reader.ReadLine();
        return line is null ? null : JsonNode.Parse(line)?.AsObject();
    }

    public void Dispose()
    {
        // Disposing the writer flushes, which throws if the pipe never connected.
        if (_pipe.IsConnected) _writer.Dispose();
        _reader.Dispose();
        _pipe.Dispose();
    }
}

sealed class ProcessIdentityPlaceholder
{
    public ProcessIdentityPlaceholder(int pid)
    {
        var start = ProcessIdentity.Start(pid);
        Json = new JsonObject
        {
            ["pid"] = pid,
            ["start_seconds"] = start.Seconds,
            ["start_microseconds"] = start.Microseconds,
            ["executable"] = Environment.ProcessPath,
        };
    }

    public JsonObject Json { get; }
}

/// <summary>
/// A SynchronizationContext that accepts posts and never runs them — the
/// exact shape of a WPF dispatcher whose thread is blocked in a bounded
/// wait and then shut down. Any await that captures this context is
/// stranded forever, which is what held the start gate during the
/// packaged 40.1 s close (W4 F-1 residual).
/// </summary>
sealed class StrandedSyncContext : SynchronizationContext
{
    private int _posted;

    public int PostedCount => Volatile.Read(ref _posted);

    public override void Post(SendOrPostCallback callback, object? state) =>
        Interlocked.Increment(ref _posted);

    public override SynchronizationContext CreateCopy() => this;
}
