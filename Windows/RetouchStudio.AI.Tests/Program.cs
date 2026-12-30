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
            // The inpaint capability is gated the same way, and the gate has to come
            // first: a worker with no MI-GAN artifact must refuse inpaint.spot before
            // InpaintJobs.Submit ever sees the parameters, so it never registers a job,
            // probes a model or allocates. The deliberately out-of-range dilate is what
            // proves the order — were the dispatch reordered to submit first, the reply
            // here would be the -32602 parameter refusal instead of this -32020 one.
            var blockedInpaint = client.Call("job.submit",
                parameters: new JsonObject
                {
                    ["capabilityId"] = "inpaint.spot",
                    ["image"] = "image.png",
                    ["mask"] = "mask.png",
                    ["output"] = "result.png",
                    ["dilate"] = 100000,
                    ["feather"] = 100000,
                });
            Check(blockedInpaint?["error"]?["code"]?.GetValue<int>() == -32020,
                "job.submit refuses inpaint.spot on a worker with no artifact",
                blockedInpaint?.ToJsonString());
            Check(blockedInpaint?["error"]?["data"]?["state"]?.GetValue<string>() is
                    Capabilities.Blocked or Capabilities.Unsupported,
                "the inpaint refusal carries the recorded state");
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
        Check(report.Find("inpaint.spot")?.State == Capabilities.Blocked,
            "inpaint.spot stays blocked on a worker with no MI-GAN artifact "
            + "configured");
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
            // Selected by capability id, not by position: the ledger now carries an
            // inpaint.spot row, and a positional read would silently compare the
            // upscale evidence against whichever entry happens to be first.
            var ledger = ledgerFile is null ? null
                : JsonNode.Parse(File.ReadAllText(ledgerFile))?.AsObject()
                    ?["entries"]?.AsArray()?.FirstOrDefault(node =>
                        node?.AsObject()?["capabilityId"]?.GetValue<string>()
                        == UpscaleModel.CapabilityId)?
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

Console.WriteLine("[N] the inpaint.spot path refuses cleanly without real weights");
{
    // No MI-GAN bytes are needed here: every executor check that matters fires
    // before the runtime loads, so a dummy file carrying its own digest drives
    // the whole validation order, and the job store fails an unverified model at
    // submit. This keeps the default (no-weights) environment a real test.
    var ndir = Path.Combine(Path.GetTempPath(),
        "rsai-inpaint-n-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(ndir);
    const int N = 32;
    var img = new byte[N * N * 3];
    for (var i = 0; i < img.Length; i++) img[i] = (byte)(i % 251);
    var imgPath = Path.Combine(ndir, "img.png");
    PngCodec.EncodeRgbFile(imgPath, N, N, img);
    string GrayMask(string name, Func<int, int, bool> hole)
    {
        var px = new byte[N * N * 3];
        for (var y = 0; y < N; y++)
            for (var x = 0; x < N; x++)
            {
                var v = hole(x, y) ? (byte)255 : (byte)0;
                var at = (y * N + x) * 3;
                px[at] = v; px[at + 1] = v; px[at + 2] = v;
            }
        var path = Path.Combine(ndir, name);
        PngCodec.EncodeRgbFile(path, N, N, px);
        return path;
    }
    var emptyMask = GrayMask("empty.png", (x, y) => false);
    var fullMask = GrayMask("full.png", (x, y) => true);
    var patchMask = GrayMask("patch.png", (x, y) => x >= 10 && x < 16 && y >= 10 && y < 16);
    var fakeModel = Path.Combine(ndir, "migan-fake.onnx");
    File.WriteAllBytes(fakeModel,
        new byte[] { 0x08, 0x00, 0x00, 0x00, 0x12, 0x04, 0x66, 0x61, 0x6B, 0x65 });
    var fakeSha = InpaintModel.Sha256File(fakeModel);

    InpaintJobException? TryRun(string modelPath, string? sha, string imagePath,
        string maskPath, string outPath, int? dilate = null, int? feather = null)
    {
        try
        {
            InpaintExecutor.Run(modelPath, sha, imagePath, maskPath, outPath,
                dilate: dilate ?? InpaintExecutor.DefaultDilate,
                feather: feather ?? InpaintExecutor.DefaultFeather);
            return null;
        }
        catch (InpaintJobException e) { return e; }
    }

    var noDigest = TryRun(fakeModel, "not-hex", imgPath, patchMask, Path.Combine(ndir, "o1.png"));
    Check(noDigest is { Code: -32019 } &&
          noDigest.Data?["reason"]?.GetValue<string>() == "missing-digest",
        "[N] a malformed digest is refused before anything loads",
        noDigest?.Code.ToString());
    var noFile = TryRun(Path.Combine(ndir, "ghost.onnx"), fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "o2.png"));
    Check(noFile is { Code: -32011 } &&
          noFile.Data?["reason"]?.GetValue<string>() == "missing-file",
        "[N] a missing model file is refused", noFile?.Code.ToString());
    var dupOut = Path.Combine(ndir, "exists.png");
    File.WriteAllText(dupOut, "x");
    var outTaken = TryRun(fakeModel, fakeSha, imgPath, patchMask, dupOut);
    Check(outTaken is { Code: -32602 }, "[N] an existing output is never overwritten",
        outTaken?.Code.ToString());
    var badSum = TryRun(fakeModel, new string('0', 64), imgPath, patchMask,
        Path.Combine(ndir, "o3.png"));
    Check(badSum is { Code: -32019 } &&
          badSum.Data?["reason"]?.GetValue<string>() == "checksum-mismatch",
        "[N] bytes that fail the recorded digest are refused before load",
        badSum?.Code.ToString());
    var imgGone = TryRun(fakeModel, fakeSha, Path.Combine(ndir, "noimg.png"), patchMask,
        Path.Combine(ndir, "o4.png"));
    Check(imgGone is { Code: -32015 }, "[N] an unreadable input image is refused",
        imgGone?.Code.ToString());
    var maskEmpty = TryRun(fakeModel, fakeSha, imgPath, emptyMask, Path.Combine(ndir, "o5.png"));
    Check(maskEmpty is { Code: -32602 } && maskEmpty.Message == "mask is empty",
        "[N] an empty mask is refused", maskEmpty?.Message);
    var maskBig = TryRun(fakeModel, fakeSha, imgPath, fullMask, Path.Combine(ndir, "o6.png"));
    Check(maskBig is { Code: -32602 } && maskBig.Message.Contains("too large") &&
          maskBig.Data?["limit"] is not null,
        "[N] a mask above the fraction gate is refused with its fraction",
        maskBig?.Message);
    Check(!File.Exists(Path.Combine(ndir, "o3.png")) &&
          !File.Exists(Path.Combine(ndir, "o5.png")) &&
          !File.Exists(Path.Combine(ndir, "o6.png")),
        "[N] every pre-load refusal wrote no artifact");

    // The morphology radii are bounded before anything is decoded, allocated or
    // loaded, so the bounds need no MI-GAN bytes: the gate sits ahead of the digest
    // pass. Out-of-range radii used to reach the kernel maths, where the extent
    // products wrapped and the allocator was asked for a giant (or nonsense) buffer
    // — an OOM that crossed the wire as -32603. They are now a -32602 refusal whose
    // payload names the bound, and nothing is written.
    string RefusalReason(InpaintJobException? e) =>
        e?.Data?["reason"]?.GetValue<string>() ?? "";
    var negDilate = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r1.png"), dilate: -1);
    Check(negDilate is { Code: -32602 } &&
          RefusalReason(negDilate) == "parameter-out-of-range",
        "[N] a negative dilate is refused as an invalid parameter", negDilate?.Code.ToString());
    var negFeather = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r2.png"), feather: -1);
    Check(negFeather is { Code: -32602 } &&
          RefusalReason(negFeather) == "parameter-out-of-range",
        "[N] a negative feather is refused as an invalid parameter",
        negFeather?.Code.ToString());
    var wideDilate = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r3.png"), dilate: 100000);
    Check(wideDilate is { Code: -32602 } &&
          RefusalReason(wideDilate) == "parameter-out-of-range" &&
          wideDilate.Data?["maxDilate"]?.GetValue<int>() == InpaintExecutor.MaxDilate,
        "[N] an enormous dilate is refused with its bound, not an internal error",
        wideDilate?.Code.ToString());
    var wideFeather = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r4.png"), feather: 100000);
    Check(wideFeather is { Code: -32602 } &&
          RefusalReason(wideFeather) == "parameter-out-of-range",
        "[N] an enormous feather is refused with its bound", wideFeather?.Code.ToString());
    var maxInt = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r5.png"), dilate: int.MaxValue, feather: int.MaxValue);
    Check(maxInt is { Code: -32602 } && RefusalReason(maxInt) == "parameter-out-of-range" &&
          maxInt.Data?["dilate"]?.GetValue<int>() == int.MaxValue,
        "[N] int.MaxValue radii are refused without allocating", maxInt?.Code.ToString());
    var overByOne = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r7.png"), dilate: InpaintExecutor.MaxDilate + 1);
    Check(overByOne is { Code: -32602 } &&
          RefusalReason(overByOne) == "parameter-out-of-range",
        "[N] one step past the dilation bound is refused", overByOne?.Code.ToString());
    Check(!File.Exists(Path.Combine(ndir, "r1.png")) &&
          !File.Exists(Path.Combine(ndir, "r2.png")) &&
          !File.Exists(Path.Combine(ndir, "r3.png")) &&
          !File.Exists(Path.Combine(ndir, "r4.png")) &&
          !File.Exists(Path.Combine(ndir, "r5.png")) &&
          !File.Exists(Path.Combine(ndir, "r7.png")),
        "[N] no radius refusal wrote an artifact");
    // The bounds are inclusive, and the only way to show the gate accepted rather
    // than quietly refused them is to watch the run fail somewhere else: with the
    // dummy artifact the next refusal is the runtime load (-32603), which proves the
    // request shape passed validation. Zero radii are the other legal edge.
    var boundaryRadii = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r6.png"),
        dilate: InpaintExecutor.MaxDilate, feather: InpaintExecutor.MaxFeather);
    Check(boundaryRadii is { Code: -32603 } &&
          boundaryRadii.Message == "the inpaint model could not be loaded",
        "[N] the boundary radii are accepted and fail later at the runtime",
        boundaryRadii?.Code.ToString());
    var zeroRadii = TryRun(fakeModel, fakeSha, imgPath, patchMask,
        Path.Combine(ndir, "r8.png"), dilate: 0, feather: 0);
    Check(zeroRadii is { Code: -32603 },
        "[N] zero radii are accepted and fail later at the runtime",
        zeroRadii?.Code.ToString());
    Check(!File.Exists(Path.Combine(ndir, "r6.png")) &&
          !File.Exists(Path.Combine(ndir, "r8.png")),
        "[N] a refusal at the runtime wrote no artifact");

    // Deterministic cancellation: the token is checked before the digest or the
    // runtime, so a pre-cancelled run returns the typed cancellation code with
    // no artifact and no session load — the same -32014 a pipe cancel surfaces.
    var cancelCode = 0;
    var cancelMsg = "";
    try
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _ = InpaintExecutor.Run(fakeModel, fakeSha, imgPath, patchMask,
            Path.Combine(ndir, "cancelled.png"), cancel: cts.Token);
    }
    catch (InpaintJobException e) { cancelCode = e.Code; cancelMsg = e.Message; }
    Check(cancelCode == -32014 && !File.Exists(Path.Combine(ndir, "cancelled.png")),
        "[N] a cancelled run is refused with the typed cancellation code", cancelMsg);

    var jobs = new InpaintJobs(ndir);
    var noScratch = new InpaintJobs(null).Submit(0, new JsonObject
    {
        ["capabilityId"] = "inpaint.spot",
    });
    Check(noScratch?["error"]?["code"]?.GetValue<int>() == -32602,
        "[N] a worker without a scratch root refuses an inpaint job",
        noScratch?.ToJsonString());
    var wrongCap = jobs.Submit(1, new JsonObject { ["capabilityId"] = "upscale.4x" });
    Check(wrongCap?["error"]?["code"]?.GetValue<int>() == -32602,
        "[N] the inpaint store rejects a non-inpaint capability", wrongCap?.ToJsonString());
    var outside = jobs.Submit(2, new JsonObject
    {
        ["capabilityId"] = "inpaint.spot",
        ["image"] = Path.Combine(Path.GetTempPath(), "elsewhere.png"),
        ["mask"] = "patch.png",
        ["output"] = "o.png",
    });
    Check(outside?["error"]?["code"]?.GetValue<int>() == -32015,
        "[N] an image outside the scratch root is refused", outside?.ToJsonString());
    var missIn = jobs.Submit(3, new JsonObject
    {
        ["capabilityId"] = "inpaint.spot",
        ["image"] = "ghost.png",
        ["mask"] = "patch.png",
        ["output"] = "o.png",
    });
    Check(missIn?["error"]?["code"]?.GetValue<int>() == -32015,
        "[N] a missing scratch input is refused", missIn?.ToJsonString());
    var badInt = jobs.Submit(4, new JsonObject
    {
        ["capabilityId"] = "inpaint.spot",
        ["image"] = "img.png",
        ["mask"] = "patch.png",
        ["output"] = "o.png",
        ["dilate"] = "four",
    });
    Check(badInt?["error"]?["code"]?.GetValue<int>() == -32602,
        "[N] a non-integer dilate is refused", badInt?.ToJsonString());
    var wideSubmit = jobs.Submit(7, new JsonObject
    {
        ["capabilityId"] = "inpaint.spot",
        ["image"] = "img.png",
        ["mask"] = "patch.png",
        ["output"] = "o.png",
        ["dilate"] = 100000,
    });
    Check(wideSubmit?["error"]?["code"]?.GetValue<int>() == -32602 &&
          wideSubmit?["error"]?["data"]?["reason"]?.GetValue<string>() ==
              "parameter-out-of-range" &&
          wideSubmit?["result"] is null,
        "[N] the store refuses an out-of-range dilate before it registers a job",
        wideSubmit?.ToJsonString());
    var negSubmit = jobs.Submit(8, new JsonObject
    {
        ["capabilityId"] = "inpaint.spot",
        ["image"] = "img.png",
        ["mask"] = "patch.png",
        ["output"] = "o.png",
        ["feather"] = -5,
    });
    Check(negSubmit?["error"]?["code"]?.GetValue<int>() == -32602 &&
          negSubmit?["result"] is null,
        "[N] the store refuses a negative feather", negSubmit?.ToJsonString());
    Check(!File.Exists(Path.Combine(ndir, "o.png")),
        "[N] a refused inpaint submission wrote no artifact");

    // InpaintModel.Configure writes process-global capability state, so the restore
    // belongs in a finally: a check that throws between these calls — or one added
    // later — must not leave inpaint.spot reporting "supported" against a dummy
    // artifact for the rest of the process and poison every group after this one.
    try
    {
        InpaintModel.Configure(Path.Combine(ndir, "absent.onnx"), fakeSha);
        var unverifiedRec = Capabilities.Find("inpaint.spot");
        Check(unverifiedRec?.State == Capabilities.Blocked,
            "[N] an unverified inpaint config keeps inpaint.spot blocked",
            unverifiedRec?.State);
        InpaintModel.Configure(fakeModel, fakeSha);
        var flipRec = Capabilities.Find("inpaint.spot");
        Check(flipRec?.State == Capabilities.Supported &&
              flipRec?.ModelId == InpaintModel.ModelId &&
              flipRec?.ModelVersion == InpaintModel.ModelVersion,
            "[N] verified inpaint bytes flip inpaint.spot to supported in-process",
            flipRec?.State);

        // With no verified model at submit the job fails synchronously, typed -32011.
        InpaintModel.Configure(Path.Combine(ndir, "absent.onnx"), fakeSha);
        var accepted = jobs.Submit(5, new JsonObject
        {
            ["capabilityId"] = "inpaint.spot",
            ["image"] = "img.png",
            ["mask"] = "patch.png",
            ["output"] = "out.png",
        });
        var jid = accepted?["result"]?["job_id"]?.GetValue<string>();
        Check(jid is not null && accepted?["result"]?["state"]?.GetValue<string>() == "failed",
            "[N] a valid submission against an unverified model fails at once",
            accepted?.ToJsonString());
        var failedResult = jobs.Result(6, new JsonObject { ["job_id"] = jid });
        Check(failedResult?["result"]?["error"]?["code"]?.GetValue<int>() == -32011,
            "[N] the failed job carries -32011", failedResult?.ToJsonString());
        Check(jid is not null && jobs.Contains(jid) && !jobs.Contains("nope"),
            "[N] the store recognises only its own job ids");
    }
    finally
    {
        jobs.CancelAll();
        InpaintModel.Configure(null, null);
    }
    try
    {
        Directory.Delete(ndir, recursive: true);
    }
    catch (Exception)
    {
        Console.WriteLine($"  [N] scratch left for inspection: {ndir}");
    }
}

Console.WriteLine("[J] the real inpaint.spot inference path (opt-in)");
{
    // Test-only opt-in names (mirroring RETOUCH_AI_INFERENCE_* for upscale):
    // these are deliberately NOT the worker's own RETOUCH_AI_INPAINT_MODEL env,
    // so setting them here can never leak into the ambient workers that [C]/[F]
    // launch to assert a clean "no artifact" state. [J] passes the artifact to
    // its own workers as explicit --inpaint-model arguments instead.
    var jModel = Environment.GetEnvironmentVariable("RETOUCH_AI_INPAINT_INFERENCE_MODEL");
    var jSha = Environment.GetEnvironmentVariable("RETOUCH_AI_INPAINT_INFERENCE_MODEL_SHA256");
    var jInput = Environment.GetEnvironmentVariable("RETOUCH_AI_INPAINT_INFERENCE_INPUT");
    var jMaskEnv = Environment.GetEnvironmentVariable("RETOUCH_AI_INPAINT_INFERENCE_MASK");
    if (string.IsNullOrWhiteSpace(jModel) || string.IsNullOrWhiteSpace(jInput)
        || string.IsNullOrWhiteSpace(jMaskEnv))
    {
        Console.WriteLine("  SKIP [J] real inpaint inference is opt-in: set "
            + "RETOUCH_AI_INPAINT_INFERENCE_MODEL, RETOUCH_AI_INPAINT_INFERENCE_INPUT "
            + "and RETOUCH_AI_INPAINT_INFERENCE_MASK to run it");
        Console.WriteLine("  SKIP [J] RETOUCH_AI_INPAINT_INFERENCE_MODEL_SHA256 is "
            + "required: the opt-in run fails its own check when the digest is blank");
    }
    else
    {
        var jArtifact = Path.GetFullPath(jModel!);
        Check(File.Exists(jArtifact), "[J] the MI-GAN artifact exists", jArtifact);
        var jExpected = InpaintModel.NormaliseSha(jSha);
        Check(jExpected is not null, "[J] the expected digest is 64 hex characters", jSha);
        string? jInputPath = Path.IsPathRooted(jInput!) ? jInput
            : FindRepoFile(jInput!) ?? Path.GetFullPath(jInput!);
        string? jMaskPath = Path.IsPathRooted(jMaskEnv!) ? jMaskEnv
            : FindRepoFile(jMaskEnv!) ?? Path.GetFullPath(jMaskEnv!);
        Check(jInputPath is not null && File.Exists(jInputPath),
            "[J] the input image is readable", jInputPath);
        Check(jMaskPath is not null && File.Exists(jMaskPath),
            "[J] the mask image is readable", jMaskPath);
        if (File.Exists(jArtifact) && jExpected is not null &&
            jInputPath is not null && File.Exists(jInputPath) &&
            jMaskPath is not null && File.Exists(jMaskPath))
        {
            var jActual = InpaintModel.Sha256File(jArtifact);
            Check(jActual == jExpected, "[J] the artifact bytes match the expected digest",
                jActual);
            // Recorded, not asserted: the ledger evidence string quotes the exact
            // bytes this run measured, so the log has to carry the artifact
            // identity alongside the result it describes.
            Console.WriteLine($"  [J] artifact {Path.GetFileName(jArtifact)} " +
                $"{new FileInfo(jArtifact).Length} B sha256 {jActual}");
            var jSource = PngCodec.DecodeFile(jInputPath!);
            Console.WriteLine($"  [J] fixture input {jSource.Width}x{jSource.Height} " +
                $"sha256 {InpaintModel.Sha256File(jInputPath!)}");
            var jdir = Path.Combine(Path.GetTempPath(),
                "rsai-inpaint-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(jdir);
            var jRun1 = Path.Combine(jdir, "run1.png");
            var jRun2 = Path.Combine(jdir, "run2.png");
            try
            {
                var jFirst = InpaintExecutor.Run(jArtifact, jExpected, jInputPath!,
                    jMaskPath!, jRun1, onProgress: (done, tiles) =>
                        Console.WriteLine($"  [J] progress {done}/{tiles}"));
                Check(jFirst.Width == jSource.Width && jFirst.Height == jSource.Height,
                    "[J] the output keeps the input frame size",
                    $"{jFirst.Width}x{jFirst.Height}");
                var jOutImg = PngCodec.DecodeFile(jRun1);
                Check(jOutImg.Width == jSource.Width && jOutImg.Height == jSource.Height,
                    "[J] the published PNG matches the reported size");
                byte jMin = 255, jMax = 0;
                foreach (var v in jOutImg.Rgb) { if (v < jMin) jMin = v; if (v > jMax) jMax = v; }
                Check(jMax > jMin, "[J] the output carries real structure",
                    $"min={jMin} max={jMax}");
                Check(jFirst.OutsidePixelsIdentical,
                    "[J] every pixel outside the mask region is byte-identical to the source");
                Check(jFirst.ChangedPixels > 0, "[J] the masked region actually changed",
                    jFirst.ChangedPixels.ToString());
                Check(jFirst.MaskFraction > 0 &&
                      jFirst.MaskFraction <= InpaintExecutor.MaxMaskFraction,
                    "[J] the mask fraction is inside the gate",
                    jFirst.MaskFraction.ToString("F4"));
                Check(jFirst.ProviderId == Providers.Id && jFirst.ModelSha256 == jExpected,
                    "[J] the result names the CPU provider and the verified bytes");
                Console.WriteLine($"  [J] timing init={jFirst.InitSeconds:F3}s "
                    + $"inference={jFirst.InferenceSeconds:F3}s total={jFirst.TotalSeconds:F3}s "
                    + $"threads={jFirst.IntraOpNumThreads} bbox=[{string.Join(",", jFirst.BBox)}] "
                    + $"box=[{string.Join(",", jFirst.Box)}] changed={jFirst.ChangedPixels} "
                    + $"mask={jFirst.MaskFraction:F4}");

                _ = InpaintExecutor.Run(jArtifact, jExpected, jInputPath!, jMaskPath!, jRun2);
                var jHash1 = InpaintModel.Sha256File(jRun1);
                var jHash2 = InpaintModel.Sha256File(jRun2);
                Console.WriteLine($"  [J] run1 sha256 {jHash1}");
                Check(jHash1 == jHash2, "[J] repeat runs are byte-identical");

                var jCorrupt = Path.Combine(jdir, "corrupt.onnx");
                var jBytes = File.ReadAllBytes(jArtifact);
                jBytes[^1] ^= 0xFF;
                File.WriteAllBytes(jCorrupt, jBytes);
                var jCorruptOut = Path.Combine(jdir, "corrupt-out.png");
                var jCorruptCode = 0;
                try
                {
                    InpaintExecutor.Run(jCorrupt, jExpected, jInputPath!, jMaskPath!,
                        jCorruptOut);
                }
                catch (InpaintJobException e) { jCorruptCode = e.Code; }
                Check(jCorruptCode == -32019 && !File.Exists(jCorruptOut),
                    "[J] a corrupted copy is refused by the integrity gate before load",
                    jCorruptCode.ToString());

                Console.WriteLine("[J] the worker runs inpaint.spot over its pipe");
                var jScratch = Path.Combine(jdir, "scratch");
                Directory.CreateDirectory(jScratch);
                File.Copy(jInputPath!, Path.Combine(jScratch, "in.png"));
                File.Copy(jMaskPath!, Path.Combine(jScratch, "mask.png"));
                var jWorkerDir = Path.Combine(jdir, "worker");
                Directory.CreateDirectory(jWorkerDir);
                var jPipe = $"retouch-ai-{Guid.NewGuid():N}";
                using var jWorker = ContainedWorker.Start(worker, new[]
                {
                    "--pipe", jPipe,
                    "--protocol-version", "2",
                    "--registry", Path.Combine(jWorkerDir, WorkerRegistry.FileName),
                    "--inpaint-model", jArtifact,
                    "--inpaint-model-sha256", jExpected,
                    "--scratch-root", jScratch,
                }, jWorkerDir, Path.Combine(jWorkerDir, "worker.log"));
                var jReport = await CapabilityAdapter.FetchAsync(jPipe,
                    TimeSpan.FromSeconds(60));
                var iRecord = jReport.Find("inpaint.spot");
                Check(iRecord?.State == Capabilities.Supported,
                    "[J] a verified MI-GAN artifact flips inpaint.spot to supported",
                    iRecord?.State);
                Check(iRecord?.ModelId == InpaintModel.ModelId &&
                      iRecord?.ModelVersion == InpaintModel.ModelVersion,
                    "[J] the supported record names the model identity");
                Check(iRecord?.Evidence == InpaintModel.Evidence &&
                      !string.IsNullOrWhiteSpace(iRecord?.Evidence),
                    "[J] the supported record carries the recorded evidence");
                var jLedger = FindRepoFile(
                    "Windows/RetouchStudio.AI/capability-evidence.windows.json");
                var jLedgerEvidence = jLedger is null ? null
                    : JsonNode.Parse(File.ReadAllText(jLedger))?.AsObject()?["entries"]
                        ?.AsArray()?.FirstOrDefault(node =>
                            node?.AsObject()?["capabilityId"]?.GetValue<string>()
                            == "inpaint.spot")?
                        .AsObject()?["evidence"]?.GetValue<string>();
                Check(!string.IsNullOrWhiteSpace(jLedgerEvidence) &&
                      iRecord?.Evidence == jLedgerEvidence,
                    "[J] the evidence equals the windows ledger inpaint.spot row", jLedger);
                Check(jReport.Find("upscale.4x")?.State == Capabilities.Blocked,
                    "[J] an inpaint-only worker leaves upscale.4x blocked (independent activation)");

                using var jClient = new PipeClient(jPipe);
                jClient.Connect(TimeSpan.FromSeconds(30));
                var jSubmit = jClient.Call("job.submit", null, new JsonObject
                {
                    ["capabilityId"] = "inpaint.spot",
                    ["image"] = "in.png",
                    ["mask"] = "mask.png",
                    ["output"] = "out.png",
                });
                var jJobId = jSubmit?["result"]?["job_id"]?.GetValue<string>();
                Check(jJobId is not null, "[J] the worker accepts the inpaint job",
                    jSubmit?.ToJsonString());
                var jState = "queued";
                var jPoll = DateTime.UtcNow + TimeSpan.FromSeconds(600);
                while (DateTime.UtcNow < jPoll)
                {
                    var st = jClient.Call("job.status", null,
                        new JsonObject { ["job_id"] = jJobId });
                    jState = st?["result"]?["state"]?.GetValue<string>() ?? "?";
                    if (jState is "succeeded" or "failed" or "cancelled") break;
                    Thread.Sleep(400);
                }
                Check(jState == "succeeded", "[J] the inpaint job reached succeeded", jState);
                var jResult = jClient.Call("job.result", null,
                    new JsonObject { ["job_id"] = jJobId });
                var jOutPath = jResult?["result"]?["result"]?["output"]?.GetValue<string>();
                Check(jOutPath is not null && File.Exists(jOutPath),
                    "[J] the result names the published artifact", jOutPath);
                if (jOutPath is not null && File.Exists(jOutPath))
                {
                    var jW = PngCodec.DecodeFile(jOutPath);
                    Check(jW.Width == jSource.Width && jW.Height == jSource.Height,
                        "[J] the artifact has the input frame size");
                    Check(InpaintModel.Sha256File(jOutPath) == jHash1,
                        "[J] the worker job output is byte-identical to the in-process run");
                }

                var jEscape = jClient.Call("job.submit", null, new JsonObject
                {
                    ["capabilityId"] = "inpaint.spot",
                    ["image"] = Path.Combine(jWorkerDir, "..", "..", "escape.png"),
                    ["mask"] = "mask.png",
                    ["output"] = "out-escape.png",
                });
                Check(jEscape?["error"]?["code"]?.GetValue<int>() == -32015,
                    "[J] a path outside the scratch root is refused", jEscape?.ToJsonString());

                var jCancelSub = jClient.Call("job.submit", null, new JsonObject
                {
                    ["capabilityId"] = "inpaint.spot",
                    ["image"] = "in.png",
                    ["mask"] = "mask.png",
                    ["output"] = "out2.png",
                });
                var jCancelId = jCancelSub?["result"]?["job_id"]?.GetValue<string>();
                var jCancelAck = jClient.Call("job.cancel", null,
                    new JsonObject { ["job_id"] = jCancelId });
                Check(jCancelAck?["result"]?["cancel_requested"]?.GetValue<bool>() == true ||
                      jCancelAck?["result"]?["state"]?.GetValue<string>() == "succeeded",
                    "[J] the cancel is acknowledged (a single whole-frame pass can "
                    + "finish first)", jCancelAck?.ToJsonString());
                var jCancelState = "queued";
                var jCancelPoll = DateTime.UtcNow + TimeSpan.FromSeconds(300);
                while (DateTime.UtcNow < jCancelPoll)
                {
                    var st = jClient.Call("job.status", null,
                        new JsonObject { ["job_id"] = jCancelId });
                    jCancelState = st?["result"]?["state"]?.GetValue<string>() ?? "?";
                    if (jCancelState is "succeeded" or "failed" or "cancelled") break;
                    Thread.Sleep(200);
                }
                Check(jCancelState is "cancelled" or "succeeded",
                    "[J] the job settles cleanly after cancellation", jCancelState);
                if (jCancelState == "cancelled")
                    Check(!File.Exists(Path.Combine(jScratch, "out2.png")),
                        "[J] a cancelled job leaves no artifact");

                var jStop = jClient.Call("shutdown");
                Check(jStop?["result"]?["stopping"]?.GetValue<bool>() == true,
                    "[J] the model worker answers shutdown");
                Check(jWorker.WaitForExit(TimeSpan.FromSeconds(15)), "[J] the model worker exits",
                    ReadTail(Path.Combine(jWorkerDir, "worker.log")));
            }
            catch (Exception error)
            {
                Check(false, "[J] the real inpaint run completed", error.ToString());
            }
            finally
            {
                try { Directory.Delete(jdir, recursive: true); }
                catch (Exception)
                {
                    Console.WriteLine($"  [J] scratch left for inspection: {jdir}");
                }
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
