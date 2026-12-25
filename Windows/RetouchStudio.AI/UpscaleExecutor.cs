using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace RetouchStudio.AI;

/// <summary>
/// A typed upscale job failure carrying the shared JSON-RPC worker code. The
/// job surface turns these into protocol errors; messages never contain
/// absolute paths.
/// </summary>
public sealed class UpscaleJobException(int code, string message, JsonObject? data = null)
    : Exception(message)
{
    public int Code { get; } = code;

    /// <summary>
    /// Declared with `new` because Exception.Data is inherited with a different
    /// type; readers want the JSON payload (same precedent as AIWorkerException).
    /// </summary>
    public new JsonObject? Data { get; } = data;
}

/// <summary>The measured outcome of one completed upscale job.</summary>
public sealed record UpscaleOutcome(
    string OutputPath,
    int InputWidth, int InputHeight,
    int OutputWidth, int OutputHeight,
    int Scale, int Tile, int Overlap, int Tiles,
    double InitSeconds, double InferenceSeconds, double TotalSeconds,
    string ModelSha256, string ProviderId, int IntraOpNumThreads)
{
    public JsonObject ToJson() => new()
    {
        ["output"] = OutputPath,
        ["scale"] = Scale,
        ["provider"] = ProviderId,
        ["execution_providers"] = new JsonArray("CPU"),
        ["model"] = new JsonObject
        {
            ["modelId"] = UpscaleModel.ModelId,
            ["modelVersion"] = UpscaleModel.ModelVersion,
            ["sha256"] = ModelSha256,
        },
        ["tile"] = Tile,
        ["overlap"] = Overlap,
        ["tiles"] = Tiles,
        ["image_size"] = new JsonArray(InputWidth, InputHeight),
        ["output_size"] = new JsonArray(OutputWidth, OutputHeight),
        ["seconds"] = new JsonObject
        {
            ["init"] = Math.Round(InitSeconds, 3),
            ["inference"] = Math.Round(InferenceSeconds, 3),
            ["total"] = Math.Round(TotalSeconds, 3),
        },
        ["intra_op_threads"] = IntraOpNumThreads,
    };
}

/// <summary>
/// The `swin2sr-tile-rgb8` upscale contract, ported tile-for-tile from the
/// macOS worker (`worker/retouch_ai_worker/engine.py`, `_axis_tiles`,
/// `_axis_plan`, `_pad_to_window`, `_quantise`, `_job_upscale`).
///
/// Input PNG (8-bit, alpha dropped) → per-tile float RGB /255 → reflect-pad
/// bottom/right to a multiple of the 8-px Swin window → NCHW [1,3,H,W] →
/// ONNX Runtime CPU → `reconstruction` cropped to 4× the unpadded tile →
/// clamped and feather-accumulated with the complementary axis ramps →
/// weight-normalised, rounded half-to-even and written as an 8-bit RGB PNG.
/// Publication is temp-sibling-then-rename, so a cancelled or failed job
/// leaves no artifact behind, and cancellation lands between tiles.
/// </summary>
public static class UpscaleExecutor
{
    public const int Scale = 4;
    public const int DefaultTile = 256;
    public const int MinTile = 64;
    public const int MaxTile = 512;
    public const int Window = 8;
    public const long MaxOutputPixels = 40_000_000;

    /// <summary>
    /// ORT's auto setting would take every logical CPU; the worker keeps half
    /// for the UI thread and deterministic sizing. Recorded per outcome.
    /// </summary>
    public static int DefaultIntraOpThreads =>
        Math.Clamp(Environment.ProcessorCount / 2, 2, 16);

    /// <summary>
    /// Runs one whole-image upscale. Throws UpscaleJobException with the
    /// shared typed worker codes: -32011 missing model, -32019 unverified
    /// bytes, -32015 unreadable input, -32602 rejected request shape,
    /// -32014 cancelled, -32603 runtime failure.
    /// </summary>
    public static UpscaleOutcome Run(string modelPath, string? expectedSha256,
        string inputPath, string outputPath, int tile = DefaultTile,
        Action<int, int>? onTileProgress = null, CancellationToken cancel = default,
        int? intraOpThreads = null)
    {
        var total = Stopwatch.StartNew();
        Refuse(cancel);

        var sha = UpscaleModel.NormaliseSha(expectedSha256);
        if (sha is null)
            throw new UpscaleJobException(-32019,
                "the upscale model has no expected SHA-256 to verify against",
                new JsonObject { ["reason"] = "missing-digest" });
        if (!File.Exists(modelPath))
            throw new UpscaleJobException(-32011, "the upscale model file is missing",
                new JsonObject { ["reason"] = "missing-file" });
        if (File.Exists(outputPath))
            throw new UpscaleJobException(Protocol.InvalidParams,
                "the output file already exists; it is never overwritten");

        var init = Stopwatch.StartNew();
        // Verify the bytes before a single weight reaches the runtime (DR-5).
        var actualSha = UpscaleModel.Sha256File(modelPath);
        if (!string.Equals(actualSha, sha, StringComparison.Ordinal))
            throw new UpscaleJobException(-32019,
                "the upscale model bytes do not match the recorded SHA-256",
                new JsonObject { ["reason"] = "checksum-mismatch" });

        PngCodec.RgbImage source;
        try
        {
            source = PngCodec.DecodeFile(inputPath);
        }
        catch (InvalidDataException error)
        {
            throw new UpscaleJobException(-32015,
                $"the input image is not a supported PNG: {error.Message}");
        }
        catch (Exception error)
            when (error is IOException or EndOfStreamException)
        {
            // A truncated PNG reaches ReadExactly as an EndOfStreamException,
            // which is not an IOException: both are a bad input file, answered
            // as -32015 rather than crashing the job loop.
            throw new UpscaleJobException(-32015,
                "the input image file could not be read");
        }

        var width = source.Width;
        var height = source.Height;
        if (width < 2 || height < 2)
            throw new UpscaleJobException(-32015,
                "the input image is too small to reflect-pad");
        var pixels = (long)width * height * Scale * Scale;
        if (pixels > MaxOutputPixels)
            throw new UpscaleJobException(Protocol.InvalidParams,
                "the requested upscale output exceeds the pixel budget",
                new JsonObject { ["pixels"] = pixels, ["limit"] = MaxOutputPixels });

        tile = Math.Clamp((int)tile, MinTile, MaxTile);
        var overlap = Math.Max(8, tile / 16);
        var threads = intraOpThreads ?? DefaultIntraOpThreads;

        using var options = new SessionOptions
        {
            IntraOpNumThreads = threads,
            InterOpNumThreads = 1,
        };
        options.AppendExecutionProvider_CPU(0);
        InferenceSession session;
        try
        {
            session = new InferenceSession(modelPath, options);
        }
        catch (Exception error)
        {
            // The raw runtime error text embeds the model path, so only a
            // fixed, path-free message may cross the protocol; the worker's
            // stderr (pumped to worker.log) keeps the full failure.
            Console.Error.WriteLine($"upscale model load failed: {error}");
            throw new UpscaleJobException(-32603,
                "the upscale model could not be loaded");
        }
        string inputName;
        string outputName;
        try
        {
            inputName = session.InputMetadata.Keys.FirstOrDefault() ?? throw
                new InvalidOperationException("the graph has no input");
            outputName = session.OutputMetadata.Keys.Contains("reconstruction",
                StringComparer.Ordinal)
                ? "reconstruction"
                : session.OutputMetadata.Keys.FirstOrDefault() ?? throw new
                    InvalidOperationException("the graph has no output");
        }
        catch (Exception error)
        {
            session.Dispose();
            // Same rule as the load failure: the ORT text can name the model
            // file, so it goes to stderr, not into the relayed message.
            Console.Error.WriteLine($"upscale graph metadata unusable: {error}");
            throw new UpscaleJobException(-32603,
                "the upscale graph metadata is unusable");
        }
        init.Stop();

        var outWidth = width * Scale;
        var outHeight = height * Scale;
        var accumulator = new float[outHeight * outWidth * 3];
        var weightMap = new float[outHeight * outWidth];
        var rows = AxisPlan(height, tile, overlap);
        var cols = AxisPlan(width, tile, overlap);
        var totalTiles = rows.Count * cols.Count;
        var done = 0;

        var inference = Stopwatch.StartNew();
        try
        {
            foreach (var (rowStart, rowEnd, rowWeights) in rows)
            {
                foreach (var (colStart, colEnd, colWeights) in cols)
                {
                    // Cancellation lands between tiles; a tile in flight runs
                    // to its end, exactly like the macOS engine's safe points.
                    Refuse(cancel);
                    var tileHeight = rowEnd - rowStart;
                    var tileWidth = colEnd - colStart;
                    var padY = PadToWindow(tileHeight);
                    var padX = PadToWindow(tileWidth);
                    var paddedHeight = tileHeight + padY;
                    var paddedWidth = tileWidth + padX;

                    var data = new float[3 * paddedHeight * paddedWidth];
                    for (var channel = 0; channel < 3; channel++)
                    {
                        for (var py = 0; py < paddedHeight; py++)
                        {
                            var sy = rowStart +
                                (py < tileHeight ? py : 2 * (tileHeight - 1) - py);
                            var sourceRow = sy * width * 3;
                            var targetRow = (channel * paddedHeight + py) * paddedWidth;
                            for (var px = 0; px < paddedWidth; px++)
                            {
                                var sx = colStart +
                                    (px < tileWidth ? px : 2 * (tileWidth - 1) - px);
                                data[targetRow + px] =
                                    source.Rgb[sourceRow + sx * 3 + channel] / 255f;
                            }
                        }
                    }

                    var tensor = new DenseTensor<float>(data,
                        new int[] { 1, 3, paddedHeight, paddedWidth });
                    using var values = session.Run(new[]
                    {
                        NamedOnnxValue.CreateFromTensor(inputName, tensor),
                    });
                    var named = values.FirstOrDefault(value =>
                            value.Name == outputName) ?? values.First();
                    var output = named.AsTensor<float>();
                    var dimensions = output.Dimensions;
                    if (dimensions.Length != 4 || dimensions[0] != 1 ||
                        dimensions[1] != 3)
                        throw new UpscaleJobException(-32603,
                            "the upscale graph returned an unexpected rank");
                    var generatedHeight = dimensions[2];
                    var generatedWidth = dimensions[3];
                    if (generatedHeight < tileHeight * Scale ||
                        generatedWidth < tileWidth * Scale)
                        throw new UpscaleJobException(-32603,
                            "the upscale graph returned a short tile");
                    // Dense linear read of the NCHW output; element order of
                    // Tensor<float> enumerates the contiguous [1,3,H,W] buffer.
                    var span = output.ToArray();

                    var generatedRows = tileHeight * Scale;
                    var generatedCols = tileWidth * Scale;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var plane = channel * generatedHeight * generatedWidth;
                        for (var gy = 0; gy < generatedRows; gy++)
                        {
                            var weightY = rowWeights[gy / Scale];
                            var targetY = (rowStart * Scale + gy) * outWidth;
                            var sourceRow = plane + gy * generatedWidth;
                            for (var gx = 0; gx < generatedCols; gx++)
                            {
                                var weight = weightY * colWeights[gx / Scale];
                                if (weight == 0f) continue;
                                var value = span[sourceRow + gx];
                                if (!float.IsFinite(value))
                                    throw new UpscaleJobException(-32603,
                                        "the upscale output was not finite");
                                var at = (targetY + colStart * Scale + gx) * 3 +
                                    channel;
                                accumulator[at] += value * weight;
                            }
                        }
                    }
                    for (var gy = 0; gy < generatedRows; gy++)
                    {
                        var weightY = rowWeights[gy / Scale];
                        var targetY = (rowStart * Scale + gy) * outWidth;
                        for (var gx = 0; gx < generatedCols; gx++)
                            weightMap[targetY + colStart * Scale + gx] +=
                                weightY * colWeights[gx / Scale];
                    }
                    done++;
                    onTileProgress?.Invoke(done, totalTiles);
                }
            }
        }
        finally
        {
            session.Dispose();
        }
        inference.Stop();
        Refuse(cancel);

        // _quantise: divide by the accumulated feather weight, clamp, then
        // round half-to-even to 8 bits (np.rint + cast, the macOS order).
        var rgb = new byte[accumulator.Length];
        for (var i = 0; i < accumulator.Length; i++)
        {
            var weight = weightMap[i / 3];
            if (weight == 0f) weight = 1f;
            var value = accumulator[i] / weight;
            if (!float.IsFinite(value))
                throw new UpscaleJobException(-32603, "the composite was not finite");
            value = Math.Clamp(value, 0f, 1f) * 255f;
            rgb[i] = (byte)(int)MathF.Round(value, MidpointRounding.ToEven);
        }
        Refuse(cancel);

        var staging = outputPath + ".tmp";
        TryDelete(staging); // a stale sibling from an interrupted run is ours to clear
        try
        {
            PngCodec.EncodeRgbFile(staging, outWidth, outHeight, rgb);
            Refuse(cancel); // last safe point: publication itself is uninterrupted
            File.Move(staging, outputPath, overwrite: false);
        }
        catch (UpscaleJobException)
        {
            TryDelete(staging);
            throw;
        }
        catch (IOException)
        {
            TryDelete(staging);
            throw new UpscaleJobException(-32602,
                "the output path could not be published");
        }
        catch (Exception)
        {
            TryDelete(staging);
            throw;
        }
        total.Stop();

        return new UpscaleOutcome(outputPath, width, height, outWidth, outHeight,
            Scale, tile, overlap, totalTiles,
            init.Elapsed.TotalSeconds, inference.Elapsed.TotalSeconds,
            total.Elapsed.TotalSeconds, actualSha, Providers.Id, threads);
    }

    /// <summary>
    /// engine.py's pad arithmetic: <c>(-span) % Window</c> under Python's
    /// floor remainder. C#'s <c>%</c> truncates toward zero and would return a
    /// negative pad (100 rows would shrink to 96 and the graph answer would
    /// miss the tile); this form always lands in 0..Window-1 and pads up.
    /// </summary>
    internal static int PadToWindow(int span)
    {
        var remainder = span % Window;
        return remainder == 0 ? 0 : Window - remainder;
    }

    /// <summary>
    /// engine.py `_axis_tiles`: one full span when the image fits, otherwise
    /// steps of (tile - overlap) with a final span flush to the edge.
    /// </summary>
    internal static List<(int Start, int End)> AxisTiles(int length, int tile,
        int overlap)
    {
        var spans = new List<(int, int)>();
        if (length <= tile)
        {
            spans.Add((0, length));
            return spans;
        }
        var step = Math.Max(1, tile - overlap);
        var lastStart = 0;
        for (var start = 0; start + tile <= length; start += step)
        {
            spans.Add((start, start + tile));
            lastStart = start;
        }
        if (spans.Count == 0) spans.Add((0, tile));
        else if (lastStart + tile < length) spans.Add((length - tile, length));
        return spans;
    }

    /// <summary>
    /// engine.py `_axis_plan`: every span carries a weight ramp that rises
    /// from the previous seam and falls to the next one; the ramps are
    /// complementary so the feather blend stays continuous.
    /// </summary>
    internal static List<(int Start, int End, float[] Weights)> AxisPlan(int length,
        int tile, int overlap)
    {
        var spans = AxisTiles(length, tile, overlap);
        var plan = new List<(int, int, float[])>(spans.Count);
        for (var index = 0; index < spans.Count; index++)
        {
            var (start, end) = spans[index];
            var spanLength = end - start;
            var weights = new float[spanLength];
            Array.Fill(weights, 1f);
            if (index > 0)
            {
                var ramp = Math.Min(spans[index - 1].End - start, spanLength);
                if (ramp > 0)
                    for (var j = 0; j < ramp; j++)
                        weights[j] = (float)j / ramp;
            }
            if (index + 1 < spans.Count)
            {
                var ramp = Math.Min(end - spans[index + 1].Start, spanLength);
                if (ramp > 0)
                    for (var j = 0; j < ramp; j++)
                    {
                        var falling = (float)(ramp - 1 - j) / ramp;
                        var at = spanLength - ramp + j;
                        weights[at] = Math.Min(weights[at], falling);
                    }
            }
            plan.Add((start, end, weights));
        }
        return plan;
    }

    private static void Refuse(CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested)
            throw new UpscaleJobException(-32014, "the job was cancelled");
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
    }
}
