using System.Diagnostics;
using System.Text.Json.Nodes;

namespace RetouchStudio.AI;

/// <summary>
/// The job lifecycle for the Windows `inpaint.spot` capability, shaped after
/// <see cref="UpscaleJobs"/> and the macOS manager: submit answers immediately
/// with a job id, status carries progress, result only answers for finished
/// jobs, and cancel is acknowledged at once and lands at the next safe point.
///
/// MI-GAN renders the full frame in a single pass, so progress is a coarse
/// {tile, tiles} of {0, 1} until completion rather than a tile count; the shape
/// stays identical to upscale so the host's poll loop is unchanged. Pixels
/// travel as paths contained inside the worker's scratch root (image and mask),
/// never as frame payloads. One job runs at a time; a second submission while
/// busy is refused.
/// </summary>
public sealed class InpaintJobs
{
    private readonly object _gate = new();
    private readonly string? _scratchRoot;
    private readonly Dictionary<string, Job> _jobs = new(StringComparer.Ordinal);
    private readonly List<string> _order = new();
    private const int KeepJobs = 10;

    public InpaintJobs(string? scratchRoot)
    {
        _scratchRoot = scratchRoot is null ? null : Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(scratchRoot));
    }

    private sealed class Job
    {
        public required string Id;
        public string State = "queued";
        public int Tile;
        public int Tiles;
        public JsonObject? Result;
        public (int Code, string Message, JsonObject? Data)? Error;
        public readonly CancellationTokenSource Cancel = new();
        public double? CancelRequestedAt;
        public double? CancelLatencyMs;
        public Stopwatch Watch = new();
    }

    /// <summary>True when a job id belongs to this store, for cross-store routing.</summary>
    public bool Contains(string jobId)
    {
        lock (_gate) return _jobs.ContainsKey(jobId);
    }

    public JsonObject Submit(JsonNode? id, JsonObject? parameters)
    {
        var capabilityId = String(parameters?["capabilityId"]);
        if (capabilityId != InpaintModel.CapabilityId)
            return Protocol.Failure(id, Protocol.InvalidParams,
                "this store only runs inpaint.spot");
        if (_scratchRoot is null)
            return Protocol.Failure(id, Protocol.InvalidParams,
                "the worker was started without a scratch root for jobs",
                new JsonObject { ["reason"] = "no-scratch-root" });
        var image = Contained(parameters?["image"], "image");
        var mask = Contained(parameters?["mask"], "mask");
        var output = Contained(parameters?["output"], "output");
        if (image.Path is null || mask.Path is null || output.Path is null)
        {
            var field = image.Path is null ? "image" : mask.Path is null ? "mask" : "output";
            return Protocol.Failure(id, Protocol.PathDenied, Bad(field),
                new JsonObject { ["reason"] = "path-denied" });
        }
        if (!File.Exists(image.Path))
            return Protocol.Failure(id, Protocol.PathDenied,
                "the input file does not exist inside the scratch root",
                new JsonObject { ["reason"] = "missing-input" });
        if (!File.Exists(mask.Path))
            return Protocol.Failure(id, Protocol.PathDenied,
                "the mask file does not exist inside the scratch root",
                new JsonObject { ["reason"] = "missing-input" });
        if (!TryInt(parameters, "dilate", InpaintExecutor.DefaultDilate, out var dilate) ||
            !TryInt(parameters, "feather", InpaintExecutor.DefaultFeather, out var feather))
            return Protocol.Failure(id, Protocol.InvalidParams,
                "dilate and feather must be integers");
        // The radii bound the whole morphology stage, so the range is refused here —
        // before a job is registered, before the model probe, and long before any
        // decode, kernel or padded-plane allocation. An out-of-range radius is a
        // rejected request shape (-32602), not an internal failure (-32603), and the
        // job never exists, so nothing is written and nothing is cancellable.
        // InpaintExecutor.Run applies the same bound for in-process callers.
        if (dilate < 0 || dilate > InpaintExecutor.MaxDilate ||
            feather < 0 || feather > InpaintExecutor.MaxFeather)
            return Protocol.Failure(id, Protocol.InvalidParams,
                $"dilate must be an integer in [0, {InpaintExecutor.MaxDilate}] and " +
                $"feather in [0, {InpaintExecutor.MaxFeather}]",
                new JsonObject
                {
                    ["reason"] = "parameter-out-of-range",
                    ["dilate"] = dilate,
                    ["feather"] = feather,
                    ["maxDilate"] = InpaintExecutor.MaxDilate,
                    ["maxFeather"] = InpaintExecutor.MaxFeather,
                });

        Job job;
        lock (_gate)
        {
            if (_order.Any(live => _jobs[live].State is "queued" or "running"
                or "cancelling"))
                return Protocol.Failure(id, Protocol.InvalidParams,
                    "another job is already running",
                    new JsonObject { ["reason"] = "busy" });
            job = new Job
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Watch = Stopwatch.StartNew(),
            };
            _jobs[job.Id] = job;
            _order.Add(job.Id);
            while (_order.Count > KeepJobs)
            {
                var oldest = _order[0];
                _order.RemoveAt(0);
                if (_jobs[oldest].State is not ("queued" or "running" or "cancelling"))
                    _jobs.Remove(oldest);
            }
        }

        // A model that vanished between capability.list and submission fails
        // the job visibly, so status and result tell the truth about it.
        TryStart(job, image.Path!, mask.Path!, output.Path!, dilate, feather);
        return Protocol.Success(id, new JsonObject
        {
            ["job_id"] = job.Id,
            ["state"] = VolatileState(job),
        });
    }

    public JsonObject Status(JsonNode? id, JsonObject? parameters) =>
        WithJob(id, parameters, job => Protocol.Success(id, Public(job)));

    public JsonObject Result(JsonNode? id, JsonObject? parameters) => WithJob(id,
        parameters, job =>
        {
            lock (_gate)
            {
                if (job.State is not ("succeeded" or "failed" or "cancelled"))
                    return Protocol.Failure(id, Protocol.InvalidParams,
                        "job has not finished",
                        new JsonObject
                        {
                            ["job_id"] = job.Id,
                            ["state"] = job.State,
                        });
                var result = new JsonObject
                {
                    ["job_id"] = job.Id,
                    ["state"] = job.State,
                    ["seconds"] = Math.Round(job.Watch.Elapsed.TotalSeconds, 2),
                };
                if (job.Result is not null) result["result"] = job.Result.DeepClone();
                if (job.Error is not null)
                {
                    var errorNode = new JsonObject
                    {
                        ["code"] = job.Error.Value.Code,
                        ["message"] = job.Error.Value.Message,
                    };
                    if (job.Error.Value.Data is not null)
                        errorNode["data"] = job.Error.Value.Data.DeepClone();
                    result["error"] = errorNode;
                }
                if (job.CancelLatencyMs is not null)
                    result["cancelLatencyMs"] = job.CancelLatencyMs;
                return Protocol.Success(id, result);
            }
        });

    public JsonObject Cancel(JsonNode? id, JsonObject? parameters) => WithJob(id,
        parameters, job =>
        {
            lock (_gate)
            {
                var requested = job.State is not ("succeeded" or "failed"
                    or "cancelled");
                if (requested)
                {
                    // The acknowledgement is immediate; the safe point is the
                    // next inference boundary (or the pre-load check while
                    // queued).
                    job.CancelRequestedAt ??= job.Watch.Elapsed.TotalMilliseconds;
                    if (job.State == "running") job.State = "cancelling";
                }
                var response = new JsonObject
                {
                    ["job_id"] = job.Id,
                    ["state"] = job.State,
                    ["cancel_requested"] = requested,
                };
                if (requested) job.Cancel.Cancel();
                return Protocol.Success(id, response);
            }
        });

    /// <summary>Shutdown asks every live job to stop at its next safe point.</summary>
    public void CancelAll()
    {
        lock (_gate)
        {
            foreach (var job in _jobs.Values)
                if (job.State is "queued" or "running" or "cancelling")
                    job.Cancel.Cancel();
        }
    }

    private JsonObject WithJob(JsonNode? id, JsonObject? parameters,
        Func<Job, JsonObject> read)
    {
        var jobId = String(parameters?["job_id"]);
        if (jobId is null)
            return Protocol.Failure(id, Protocol.InvalidParams,
                "job_id is required");
        lock (_gate)
        {
            if (!_jobs.TryGetValue(jobId, out var job))
                return Protocol.Failure(id, Protocol.InvalidParams, "unknown job",
                    new JsonObject { ["job_id"] = jobId });
            return read(job);
        }
    }

    private bool TryStart(Job job, string imagePath, string maskPath, string outputPath,
        int dilate, int feather)
    {
        var model = InpaintModel.Probe();
        if (!model.Verified)
        {
            Finish(job, "failed", null, (-32011,
                "the inpaint model is not verified on this worker",
                new JsonObject { ["reason"] = model.Reason }));
            return false;
        }
        ThreadPool.QueueUserWorkItem(_ =>
        {
            lock (_gate)
                if (job.State == "queued") job.State = "running";
            try
            {
                var outcome = InpaintExecutor.Run(model.Path!, model.Sha256,
                    imagePath, maskPath, outputPath, dilate, feather,
                    (done, total) =>
                    {
                        lock (_gate)
                        {
                            job.Tile = done;
                            job.Tiles = total;
                        }
                    }, job.Cancel.Token);
                Finish(job, "succeeded", outcome.ToJson(), null);
            }
            catch (InpaintJobException error)
            {
                Finish(job, error.Code == -32014 ? "cancelled" : "failed", null,
                    (error.Code, error.Message, error.Data));
            }
            catch (OperationCanceledException)
            {
                Finish(job, "cancelled", null,
                    (-32014, "the job was cancelled", null));
            }
            catch (Exception)
            {
                // A crash stays a typed failure; absolute paths never leave the
                // worker (the protocol requires it).
                Finish(job, "failed", null,
                    (Protocol.InternalError, "the inpaint job crashed", null));
            }
        });
        return true;
    }

    private void Finish(Job job, string state, JsonObject? result,
        (int Code, string Message, JsonObject? Data)? error)
    {
        lock (_gate)
        {
            job.State = state;
            job.Result = result;
            job.Error = error;
            if (job.CancelRequestedAt is not null)
                job.CancelLatencyMs = Math.Round(
                    job.Watch.Elapsed.TotalMilliseconds
                    - job.CancelRequestedAt.Value, 1);
        }
    }

    private string VolatileState(Job job)
    {
        lock (_gate) return job.State;
    }

    private JsonObject Public(Job job)
    {
        lock (_gate)
        {
            var record = new JsonObject
            {
                ["job_id"] = job.Id,
                ["kind"] = "inpaint",
                ["capability"] = InpaintModel.CapabilityId,
                ["state"] = job.State,
                ["progress"] = new JsonObject
                {
                    ["tile"] = job.Tile,
                    ["tiles"] = job.Tiles,
                },
            };
            if (job.Error is not null)
                record["error"] = new JsonObject
                {
                    ["code"] = job.Error.Value.Code,
                    ["message"] = job.Error.Value.Message,
                };
            return record;
        }
    }

    /// <summary>
    /// Resolves a submission path inside the scratch root only. Relative names
    /// anchor at the root; absolute paths must already live under it after
    /// normalisation, which is what strips `..` traversal attempts.
    /// </summary>
    private (string? Path, string? Error) Contained(JsonNode? node, string field)
    {
        var text = String(node);
        if (string.IsNullOrWhiteSpace(text)) return (null, $"the {field} is required");
        if (text.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            return (null, $"the {field} is not a valid path");
        string candidate;
        try
        {
            candidate = Path.GetFullPath(Path.IsPathRooted(text)
                ? text
                : Path.Combine(_scratchRoot!, text));
        }
        catch (Exception)
        {
            return (null, $"the {field} is not a valid path");
        }
        candidate = Path.TrimEndingDirectorySeparator(candidate);
        var root = _scratchRoot!;
        var inside = candidate.Length > root.Length &&
            candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
            (candidate[root.Length] == Path.DirectorySeparatorChar ||
             candidate[root.Length] == Path.AltDirectorySeparatorChar);
        if (!inside) return (null, $"the {field} is outside the scratch root");
        return (candidate, null);
    }

    private static bool TryInt(JsonObject? parameters, string key, int fallback,
        out int value)
    {
        value = fallback;
        if (parameters?[key] is not JsonNode node) return true;
        if (node is JsonValue jsonValue && jsonValue.TryGetValue<int>(out var parsed))
        {
            value = parsed;
            return true;
        }
        return false;
    }

    private static string Bad(string field) =>
        $"the {field} must be a path inside the worker scratch root";

    private static string? String(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
