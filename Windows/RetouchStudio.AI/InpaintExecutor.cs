using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace RetouchStudio.AI;

/// <summary>
/// A typed inpaint job failure carrying the shared JSON-RPC worker code. The job
/// surface turns these into protocol errors; messages never contain absolute
/// paths. Kept separate from <see cref="UpscaleJobException"/> so the two job
/// families own their own exception type (no rename churn on the shipped
/// upscale public surface).
/// </summary>
public sealed class InpaintJobException(int code, string message, JsonObject? data = null)
    : Exception(message)
{
    public int Code { get; } = code;

    /// <summary>
    /// Declared with `new` because Exception.Data is inherited with a different
    /// type; readers want the JSON payload (same precedent as
    /// UpscaleJobException).
    /// </summary>
    public new JsonObject? Data { get; } = data;
}

/// <summary>The measured outcome of one completed inpaint job.</summary>
public sealed record InpaintOutcome(
    string OutputPath,
    int Width, int Height,
    int Dilate, int Feather,
    double MaskFraction, double AuthorizedFraction,
    int[] BBox, int[] Box, bool OutsidePixelsIdentical, int ChangedPixels,
    double InitSeconds, double InferenceSeconds, double TotalSeconds,
    string ModelSha256, string ProviderId, int IntraOpNumThreads)
{
    public JsonObject ToJson() => new()
    {
        ["output"] = OutputPath,
        ["provider"] = ProviderId,
        ["execution_providers"] = new JsonArray("CPU"),
        ["model"] = new JsonObject
        {
            ["modelId"] = InpaintModel.ModelId,
            ["modelVersion"] = InpaintModel.ModelVersion,
            ["sha256"] = ModelSha256,
        },
        ["image_size"] = new JsonArray(Width, Height),
        ["output_size"] = new JsonArray(Width, Height),
        ["dilate"] = Dilate,
        ["feather"] = Feather,
        ["mask_fraction"] = Math.Round(MaskFraction, 4),
        ["authorized_fraction"] = Math.Round(AuthorizedFraction, 4),
        ["bbox"] = new JsonArray(BBox.Select(v => (JsonNode)v).ToArray()),
        ["box"] = new JsonArray(Box.Select(v => (JsonNode)v).ToArray()),
        ["outside_pixels_identical"] = OutsidePixelsIdentical,
        ["changed_pixels"] = ChangedPixels,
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
/// The `migan-512-rgb8` inpaint contract, ported from the macOS worker
/// (`worker/retouch_ai_worker/engine.py`, `_job_inpaint` / `_inpaint` /
/// `composite` / `region_alpha` and `morphology.py`).
///
/// image PNG + mask PNG (8-bit, alpha dropped) → mask converted to PIL-Rec.601
/// luma and NEAREST-resized to the frame if it differs → hole fraction gate
/// (empty / above 25 %) → known plane (255 = keep, 0 = hole) → uint8 NCHW
/// [1,3,H,W] image and [1,1,H,W] mask, no /255 scaling → ONNX Runtime CPU
/// `result` [1,3,H,W] → transpose to HWC → ellipse-dilate + Gaussian-feather
/// composite that leaves every pixel outside the dilated mask byte-identical to
/// the source → full-frame result PNG written temp-sibling-then-rename.
///
/// The graph measured (Phase 2) returns the exact input H/W at every shape
/// probed, so unlike macOS (which LANCZOS-resizes a mismatched output back) this
/// path refuses an unexpected frame size with -32603; the macOS safety net never
/// fires for these bytes, and a size change here means a different artifact.
///
/// Two limits here exist only on Windows and are deliberate divergences, not
/// parity gaps to "fix": the frame envelope <see cref="MaxImagePixels"/>
/// (40 M pixels, applied to the image and to the mask, refused with -32602
/// before any model work) and the morphology radius bounds
/// <see cref="MaxDilate"/> / <see cref="MaxFeather"/>. The macOS worker has no
/// inpaint pixel gate at all (its 40 M constant is the upscale output budget)
/// and no radius cap; it lets PIL and the runtime absorb both.
/// </summary>
public static class InpaintExecutor
{
    /// <summary>engine.py INPAINT_MAX_FRACTION: holes above this are refused.</summary>
    public const double MaxMaskFraction = 0.25;
    public const int DefaultDilate = 4;
    public const int DefaultFeather = 2;
    public const long MaxImagePixels = 40_000_000;

    /// <summary>
    /// Upper bounds for the two morphology radii, enforced where the request is
    /// read (<see cref="InpaintJobs.Submit"/>) and again at <see cref="Run"/>,
    /// always as a typed -32602 refusal: an out-of-range value is never silently
    /// clamped and a negative is never quietly treated as zero.
    ///
    /// The numbers come out of the worst case they allow. Only the composite
    /// stage scales with the radii: an ellipse dilation reads up to (2·d+1)²
    /// taps per support pixel and a separable Gaussian touches 2·(8·f+1) per
    /// support pixel, and the support is bounded by the frame envelope
    /// <see cref="MaxImagePixels"/> = 4×10⁷ pixels. Both bounds fit one budget
    /// of ~5×10¹⁰ array reads, which is the same order as the ONNX pass that
    /// envelope already permits, so post-processing can never be what turns a
    /// maximum-size job into an unbounded one:
    ///   dilate 16  → 33² × 4×10⁷ = 4.4×10¹⁰ reads
    ///   feather 32 → 2 × 257 × 4×10⁷ = 2.1×10¹⁰ reads
    /// The same bound keeps the extent arithmetic honest: the padded buffer
    /// <see cref="Morph.DilateBinary"/> allocates is (h + 2d)(w + 2d) ≤
    /// 4×10⁷ + 32·(4×10⁷ + 1) + 1024 < int.MaxValue for every allowed frame, so
    /// no size product can wrap into a bogus allocation length. A larger radius
    /// loses both properties: dilate 64 is 6.7×10¹¹ reads, and on a
    /// 1 × 40,000,000 frame it pads to 129 × 40,000,128 = 5.2×10⁹, past
    /// int.MaxValue — the wrapped length is exactly what used to reach the
    /// allocator as a giant kernel.
    ///
    /// macOS has no equivalent cap; `morphology.py` raises only on a negative
    /// radius, so a wide radius there is bounded by memory and patience alone.
    /// This is a deliberate, documented Windows-side safety divergence (the
    /// platform also owns the frame envelope; see the class remarks). The
    /// defaults 4 and 2 — what the reference run and any plausible spot brush
    /// use — sit an order of magnitude inside both bounds.
    /// </summary>
    public const int MaxDilate = 16;
    public const int MaxFeather = 32;

    /// <summary>
    /// ORT's auto setting would take every logical CPU; the worker keeps half
    /// for the UI thread and deterministic sizing. Recorded per outcome.
    /// The measured Windows runs report 12 threads here (24 logical CPUs →
    /// Clamp(24/2, 2, 16)), so the value is per-machine and is always recorded
    /// with the result rather than asserted; the macOS worker pins
    /// intra_op_num_threads = 4 (worker/retouch_ai_worker/engine.py:953), which
    /// is a different machine's setting and is not reproduced on Windows.
    /// </summary>
    public static int DefaultIntraOpThreads =>
        Math.Clamp(Environment.ProcessorCount / 2, 2, 16);

    /// <summary>
    /// Runs one whole-frame inpaint. Throws InpaintJobException with the shared
    /// typed worker codes: -32011 missing model, -32019 unverified bytes,
    /// -32015 unreadable input, -32602 rejected request shape (an out-of-range
    /// or oversized parameter, including dilate/feather outside
    /// [0, MaxDilate] / [0, MaxFeather]), -32014 cancelled, -32603 runtime
    /// failure. Every refusal lands before the session loads, so an
    /// unconfigured or corrupt artifact never reaches the runtime.
    /// </summary>
    public static InpaintOutcome Run(string modelPath, string? expectedSha256,
        string imagePath, string maskPath, string outputPath,
        int dilate = DefaultDilate, int feather = DefaultFeather,
        Action<int, int>? onProgress = null, CancellationToken cancel = default,
        int? intraOpThreads = null)
    {
        var total = Stopwatch.StartNew();
        Refuse(cancel);

        // The radii gate the whole morphology stage, so it is checked here —
        // before any digest pass, decode, allocation or model work — as a typed
        // refusal rather than a clamp. InpaintJobs.Submit applies the same bound
        // to pipe submissions; this copy also covers in-process callers, so a
        // direct Run with dilate 100000 is a -32602 refusal and never reaches
        // the kernel math below.
        if (dilate < 0 || dilate > MaxDilate || feather < 0 || feather > MaxFeather)
            throw new InpaintJobException(Protocol.InvalidParams,
                $"dilate must be an integer in [0, {MaxDilate}] and feather in " +
                $"[0, {MaxFeather}]",
                new JsonObject
                {
                    ["reason"] = "parameter-out-of-range",
                    ["dilate"] = dilate,
                    ["feather"] = feather,
                    ["maxDilate"] = MaxDilate,
                    ["maxFeather"] = MaxFeather,
                });

        var sha = InpaintModel.NormaliseSha(expectedSha256);
        if (sha is null)
            throw new InpaintJobException(-32019,
                "the inpaint model has no expected SHA-256 to verify against",
                new JsonObject { ["reason"] = "missing-digest" });
        if (!File.Exists(modelPath))
            throw new InpaintJobException(-32011, "the inpaint model file is missing",
                new JsonObject { ["reason"] = "missing-file" });
        if (File.Exists(outputPath))
            throw new InpaintJobException(Protocol.InvalidParams,
                "the output file already exists; it is never overwritten");

        var init = Stopwatch.StartNew();
        // Verify the bytes before a single weight reaches the runtime (DR-5).
        var actualSha = InpaintModel.Sha256File(modelPath);
        if (!string.Equals(actualSha, sha, StringComparison.Ordinal))
            throw new InpaintJobException(-32019,
                "the inpaint model bytes do not match the recorded SHA-256",
                new JsonObject { ["reason"] = "checksum-mismatch" });

        PngCodec.RgbImage source;
        try
        {
            source = PngCodec.DecodeFile(imagePath);
        }
        catch (InvalidDataException error)
        {
            throw new InpaintJobException(-32015,
                $"the input image is not a supported PNG: {error.Message}");
        }
        catch (Exception error)
            when (error is IOException or EndOfStreamException)
        {
            throw new InpaintJobException(-32015,
                "the input image file could not be read");
        }

        var width = source.Width;
        var height = source.Height;
        var pixels = (long)width * height;
        if (pixels > MaxImagePixels)
            throw new InpaintJobException(Protocol.InvalidParams,
                "the requested inpaint frame exceeds the pixel budget",
                new JsonObject { ["pixels"] = pixels, ["limit"] = MaxImagePixels });

        PngCodec.RgbImage maskImage;
        try
        {
            maskImage = PngCodec.DecodeFile(maskPath);
        }
        catch (InvalidDataException error)
        {
            throw new InpaintJobException(-32015,
                $"the mask image is not a supported PNG: {error.Message}");
        }
        catch (Exception error)
            when (error is IOException or EndOfStreamException)
        {
            throw new InpaintJobException(-32015,
                "the mask image file could not be read");
        }

        // F-3: the same envelope the image gets, applied to the mask before it
        // is expanded. PngCodec already refuses a mask past its own 128 MiB
        // decode cap, but a mask just inside that cap is still larger than the
        // frame budget this capability promises, and every step below (luma, the
        // NEAREST fit, the binary plane) allocates per mask pixel.
        var maskPixels = (long)maskImage.Width * maskImage.Height;
        if (maskPixels > MaxImagePixels)
            throw new InpaintJobException(Protocol.InvalidParams,
                "the requested inpaint mask exceeds the pixel budget",
                new JsonObject { ["maskPixels"] = maskPixels, ["limit"] = MaxImagePixels });

        // engine.py: mask.convert("L") then NEAREST-resize to (W,H) on mismatch.
        var mask = ToLuma(maskImage);
        if (maskImage.Width != width || maskImage.Height != height)
            mask = ResizeNearest(mask, maskImage.Width, maskImage.Height, width, height);

        double fraction = 0;
        var binary = new byte[width * height];
        var holeCount = 0;
        var minY = height; var maxY = -1; var minX = width; var maxX = -1;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] > 127)
            {
                binary[i] = 1;
                holeCount++;
                var y = i / width;
                var x = i - y * width;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
            }
        }
        if (holeCount == 0)
            throw new InpaintJobException(Protocol.InvalidParams, "mask is empty");
        fraction = (double)holeCount / mask.Length;
        if (fraction > MaxMaskFraction)
            throw new InpaintJobException(Protocol.InvalidParams,
                "mask is too large for the inpaint model",
                new JsonObject
                {
                    ["fraction"] = Math.Round(fraction, 3),
                    ["limit"] = MaxMaskFraction,
                });

        onProgress?.Invoke(0, 1);

        // All request validation is done; only now does a session load, so a
        // bad request never pays the runtime init cost.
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
            // fixed, path-free message may cross the protocol; stderr keeps the
            // full failure (pumped to worker.log).
            Console.Error.WriteLine($"inpaint model load failed: {error}");
            throw new InpaintJobException(-32603,
                "the inpaint model could not be loaded");
        }
        string imageName;
        string maskName;
        string outputName;
        try
        {
            var inputs = session.InputMetadata.Keys.ToArray();
            if (inputs.Length < 2)
                throw new InvalidOperationException("the graph has fewer than two inputs");
            imageName = inputs.Contains("image", StringComparer.Ordinal) ? "image" : inputs[0];
            maskName = inputs.Contains("mask", StringComparer.Ordinal) ? "mask" : inputs[1];
            outputName = session.OutputMetadata.Keys.Contains("result", StringComparer.Ordinal)
                ? "result"
                : session.OutputMetadata.Keys.FirstOrDefault() ?? throw new
                    InvalidOperationException("the graph has no output");
        }
        catch (Exception error)
        {
            session.Dispose();
            Console.Error.WriteLine($"inpaint graph metadata unusable: {error}");
            throw new InpaintJobException(-32603,
                "the inpaint graph metadata is unusable");
        }
        init.Stop();

        var generated = new byte[height * width * 3];
        var inference = Stopwatch.StartNew();
        try
        {
            // known plane: 255 for kept pixels, 0 for the hole (engine.py).
            var known = new byte[width * height];
            for (var i = 0; i < known.Length; i++) known[i] = binary[i] == 1 ? (byte)0 : (byte)255;

            var imageData = PackImage(source.Rgb, width, height);
            var imageTensor = new DenseTensor<byte>(imageData, new[] { 1, 3, height, width });
            var maskTensor = new DenseTensor<byte>(known, new[] { 1, 1, height, width });
            Refuse(cancel);
            using var values = session.Run(new[]
            {
                NamedOnnxValue.CreateFromTensor(imageName, imageTensor),
                NamedOnnxValue.CreateFromTensor(maskName, maskTensor),
            });
            var named = values.FirstOrDefault(value => value.Name == outputName)
                ?? values.First();
            var output = named.AsTensor<byte>();
            var dimensions = output.Dimensions;
            if (dimensions.Length != 4 || dimensions[0] != 1 || dimensions[1] != 3 ||
                dimensions[2] != height || dimensions[3] != width)
            {
                // Phase 2 measured output == input H/W for every shape; a
                // deviation is a different artifact, refused, not resampled.
                throw new InpaintJobException(-32603,
                    "the inpaint graph returned an unexpected frame size");
            }
            var span = output.ToArray();
            var plane = height * width;
            for (var channel = 0; channel < 3; channel++)
            {
                var source2 = channel * plane;
                for (var i = 0; i < plane; i++)
                    generated[i * 3 + channel] = span[source2 + i];
            }
        }
        finally
        {
            session.Dispose();
        }
        Refuse(cancel);

        // composite + a second region_alpha read for the box, exactly as
        // engine.py computes them; source RGB survives outside the region.
        var alpha = RegionAlpha(binary, width, height, dilate, feather);
        var outRgb = new byte[height * width * 3];
        Array.Copy(source.Rgb, outRgb, outRgb.Length);
        var regionCount = 0;
        var boxMinY = height; var boxMaxY = -1; var boxMinX = width; var boxMaxX = -1;
        for (var i = 0; i < alpha.Length; i++)
        {
            var a = alpha[i];
            if (a <= 0f) continue;
            regionCount++;
            var y = i / width;
            var x = i - y * width;
            if (y < boxMinY) boxMinY = y;
            if (y > boxMaxY) boxMaxY = y;
            if (x < boxMinX) boxMinX = x;
            if (x > boxMaxX) boxMaxX = x;
            var at = i * 3;
            for (var channel = 0; channel < 3; channel++)
            {
                var blended = source.Rgb[at + channel] * (1f - a) + generated[at + channel] * a;
                if (blended < 0f) blended = 0f;
                else if (blended > 255f) blended = 255f;
                // numpy .astype(uint8) truncates toward zero, not rounds.
                outRgb[at + channel] = (byte)(int)Math.Floor((double)blended);
            }
        }
        var outsideIdentical = true;
        var changedPixels = 0;
        for (var i = 0; i < width * height; i++)
        {
            var at = i * 3;
            var differs = outRgb[at] != source.Rgb[at] ||
                outRgb[at + 1] != source.Rgb[at + 1] ||
                outRgb[at + 2] != source.Rgb[at + 2];
            if (differs) changedPixels++;
            if (alpha[i] > 0f) continue;
            if (outRgb[at] != source.Rgb[at] || outRgb[at + 1] != source.Rgb[at + 1] ||
                outRgb[at + 2] != source.Rgb[at + 2])
                outsideIdentical = false;
        }

        var bbox = new[] { minX, minY, maxX + 1, maxY + 1 };
        var box = boxMinX <= boxMaxX
            ? new[] { boxMinX, boxMinY, boxMaxX + 1, boxMaxY + 1 }
            : new[] { 0, 0, 0, 0 };
        inference.Stop();
        Refuse(cancel);

        var staging = outputPath + ".tmp";
        TryDelete(staging);
        try
        {
            PngCodec.EncodeRgbFile(staging, width, height, outRgb);
            Refuse(cancel); // last safe point: publication itself is uninterrupted
            File.Move(staging, outputPath, overwrite: false);
        }
        catch (InpaintJobException)
        {
            TryDelete(staging);
            throw;
        }
        catch (IOException)
        {
            TryDelete(staging);
            throw new InpaintJobException(-32602,
                "the output path could not be published");
        }
        catch (Exception)
        {
            TryDelete(staging);
            throw;
        }
        total.Stop();
        onProgress?.Invoke(1, 1);

        return new InpaintOutcome(outputPath, width, height, dilate, feather,
            fraction, (double)regionCount / alpha.Length, bbox, box,
            outsideIdentical, changedPixels,
            init.Elapsed.TotalSeconds, inference.Elapsed.TotalSeconds,
            total.Elapsed.TotalSeconds, actualSha, Providers.Id, threads);
    }

    /// <summary>
    /// engine.py `Image.convert("L")`: Pillow's Rec.601 fixed-point luma. For a
    /// grayscale mask (R=G=B, which PngCodec produces by replicating the plane)
    /// this returns the gray value exactly; a colour mask follows the same
    /// integer rounding Pillow applies.
    /// </summary>
    internal static byte[] ToLuma(PngCodec.RgbImage image)
    {
        var count = image.Width * image.Height;
        var luma = new byte[count];
        var rgb = image.Rgb;
        for (var i = 0; i < count; i++)
        {
            var at = i * 3;
            var value = (19595 * rgb[at] + 38470 * rgb[at + 1] + 7471 * rgb[at + 2] + 32768) >> 16;
            luma[i] = (byte)(value < 0 ? 0 : value > 255 ? 255 : value);
        }
        return luma;
    }

    /// <summary>
    /// PIL `Image.resize(..., NEAREST)` sampling: destination pixel (x, y) reads
    /// source pixel floor((x + 0.5) * src / dst), clamped into range.
    /// </summary>
    internal static byte[] ResizeNearest(byte[] source, int srcWidth, int srcHeight,
        int dstWidth, int dstHeight)
    {
        var target = new byte[dstWidth * dstHeight];
        for (var y = 0; y < dstHeight; y++)
        {
            var sy = (int)Math.Floor((y + 0.5) * srcHeight / (double)dstHeight);
            if (sy < 0) sy = 0; else if (sy >= srcHeight) sy = srcHeight - 1;
            for (var x = 0; x < dstWidth; x++)
            {
                var sx = (int)Math.Floor((x + 0.5) * srcWidth / (double)dstWidth);
                if (sx < 0) sx = 0; else if (sx >= srcWidth) sx = srcWidth - 1;
                target[y * dstWidth + x] = source[sy * srcWidth + sx];
            }
        }
        return target;
    }

    /// <summary>source HWC uint8 → contiguous NCHW [1,3,H,W] byte, no scaling.</summary>
    internal static byte[] PackImage(byte[] rgb, int width, int height)
    {
        var plane = width * height;
        var data = new byte[3 * plane];
        for (var channel = 0; channel < 3; channel++)
        {
            var offset = channel * plane;
            for (var i = 0; i < plane; i++) data[offset + i] = rgb[i * 3 + channel];
        }
        return data;
    }

    /// <summary>
    /// engine.py `region_alpha`: the only pixels the edit may touch, as 0…1
    /// alpha, computed on a bbox+margin crop and written into a zero plane, so
    /// a feather can never bleed past the dilated mask.
    /// </summary>
    internal static float[] RegionAlpha(byte[] binary, int width, int height,
        int dilate, int feather)
    {
        var alpha = new float[Morph.Allocation((long)width * height, "alpha plane")];
        int minY = height, maxY = -1, minX = width, maxX = -1;
        var any = false;
        for (var y = 0; y < height; y++)
        {
            var row = y * width;
            for (var x = 0; x < width; x++)
                if (binary[row + x] == 1)
                {
                    any = true;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                }
        }
        if (!any) return alpha;

        byte[]? kernel = dilate > 0 ? Morph.EllipseKernel(dilate) : null;
        var reach = feather > 0 ? Morph.GaussianKernel(feather).Length / 2 : 0;
        // long: margin is added to and subtracted from pixel extents, and an
        // ungated dilate/feather pair could wrap that arithmetic (see the bounds
        // on MaxDilate/MaxFeather for why a real job cannot).
        var margin = Math.Max((long)dilate, 0L) + reach;
        var y0 = (int)Math.Max(0L, minY - margin);
        var y1 = (int)Math.Min((long)height, maxY + margin + 1);
        var x0 = (int)Math.Max(0L, minX - margin);
        var x1 = (int)Math.Min((long)width, maxX + margin + 1);
        var cropWidth = x1 - x0;
        var cropHeight = y1 - y0;

        var crop = new byte[Morph.Allocation((long)cropHeight * cropWidth, "mask crop")];
        for (var y = 0; y < cropHeight; y++)
            Array.Copy(binary, (y0 + y) * width + x0, crop, y * cropWidth, cropWidth);

        var dilated = kernel is not null ? Morph.DilateBinary(crop, cropWidth, cropHeight, kernel) : crop;
        var plane = new float[crop.Length];
        for (var i = 0; i < plane.Length; i++) plane[i] = dilated[i];
        if (feather > 0)
        {
            plane = Morph.GaussianBlur(plane, cropWidth, cropHeight, feather);
            for (var i = 0; i < plane.Length; i++)
                if (dilated[i] == 0) plane[i] = 0f;
        }
        for (var y = 0; y < cropHeight; y++)
            Array.Copy(plane, y * cropWidth, alpha, (y0 + y) * width + x0, cropWidth);
        return alpha;
    }

    private static void Refuse(CancellationToken cancel)
    {
        if (cancel.IsCancellationRequested)
            throw new InpaintJobException(-32014, "the job was cancelled");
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

    /// <summary>
    /// morphology.py, OpenCV-exact, in plain arrays: an elliptical structuring
    /// element, a zero-border binary dilation, and a separable float Gaussian
    /// with BORDER_REFLECT_101. The macOS worker dropped OpenCV (GPL FFmpeg in
    /// its wheel), so these definitions — not the library — are the contract.
    /// </summary>
    internal static class Morph
    {
        /// <summary>
        /// One place that turns an extent product into an array length, so no
        /// morphology allocation can wrap silently: as ints, 2 * r + 1, size * size
        /// and (h + 2d)(w + 2d) all roll over for a hostile argument, and a wrapped
        /// count buys a tiny kernel or a short row stride instead of an honest
        /// failure. Run() gates dilate and feather before any of this is reachable;
        /// these guards are the second line of defence for direct callers.
        /// </summary>
        internal static int Allocation(long cells, string what)
        {
            if (cells < 0 || cells > Array.MaxLength)
                throw new ArgumentException($"the {what} is too large to allocate");
            return (int)cells;
        }

        /// <summary>
        /// cv2.getStructuringElement(MORPH_ELLIPSE, (2r+1, 2r+1)): row y is
        /// filled r-half .. r+half with half = rint(r * sqrt((r²-y²)/r²)).
        /// r == 0 gives a single 1x1 cell. Kernel is (2r+1)x(2r+1) row-major 0/1.
        /// </summary>
        public static byte[] EllipseKernel(int radius)
        {
            if (radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
            var r = (long)radius;
            var kernel = new byte[Allocation((2 * r + 1) * (2 * r + 1),
                "dilation structuring element")];
            if (radius == 0)
            {
                kernel[0] = 1;
                return kernel;
            }
            // Double, not int: r * r as an int overflows once r passes ~46340, and
            // the value feeds a sqrt whose argument must stay non-negative.
            var rd = (double)radius;
            var rr = rd * rd;
            var size = radius * 2 + 1;
            for (var i = 0; i < size; i++)
            {
                var y = (double)(i - radius);
                var half = (int)RoundHalfToEven(rd * Math.Sqrt((rr - y * y) / rr));
                for (var x = radius - half; x <= radius + half; x++) kernel[i * size + x] = 1;
            }
            return kernel;
        }

        /// <summary>
        /// cv2.dilate on a 0/1 uint8 plane = a max filter with a zero border,
        /// cropped to the input's nonzero support (a zero border and a zero
        /// plane agree outside it). binary is (width x height) row-major 0/1.
        /// </summary>
        public static byte[] DilateBinary(byte[] binary, int width, int height, byte[] kernel)
        {
            var planeLength = Allocation((long)width * height, "binary plane");
            if (binary.Length != planeLength)
                throw new ArgumentException("the binary plane does not match its extent",
                    nameof(binary));
            var kSize = (int)Math.Sqrt(kernel.Length);
            if (kSize * kSize != kernel.Length)
                throw new ArgumentException("the structuring element is not square",
                    nameof(kernel));
            var ky = kSize / 2;
            var kx = kSize / 2;
            int minY = height, maxY = -1, minX = width, maxX = -1;
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    if (binary[y * width + x] != 0)
                    {
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                    }
            if (maxY < 0) return new byte[planeLength];
            var y0 = Math.Max(0, minY - ky);
            var y1 = Math.Min(height, maxY + ky + 1);
            var x0 = Math.Max(0, minX - kx);
            var x1 = Math.Min(width, maxX + kx + 1);
            var regionHeight = y1 - y0;
            var regionWidth = x1 - x0;
            var outBytes = new byte[Allocation((long)regionHeight * regionWidth,
                "dilation region")];

            // padded[regionHeight + 2*ky, regionWidth + 2*kx] of zeros.
            var padHeight = (long)regionHeight + 2L * ky;
            var padWidth = Allocation((long)regionWidth + 2L * kx, "padded dilation width");
            var padded = new byte[Allocation(padHeight * padWidth, "padded dilation plane")];
            for (var y = 0; y < regionHeight; y++)
                Array.Copy(binary, (y0 + y) * width + x0, padded, (y + ky) * padWidth + kx, regionWidth);

            for (var dy = 0; dy < kSize; dy++)
                for (var dx = 0; dx < kSize; dx++)
                {
                    if (kernel[dy * kSize + dx] == 0) continue;
                    var oy = dy - ky;
                    var ox = dx - kx;
                    for (var j = 0; j < regionHeight; j++)
                    {
                        var srcRow = (j + ky + oy) * padWidth + kx + ox;
                        var dstRow = j * regionWidth;
                        for (var i = 0; i < regionWidth; i++)
                        {
                            var value = padded[srcRow + i];
                            if (value > outBytes[dstRow + i]) outBytes[dstRow + i] = value;
                        }
                    }
                }

            var result = new byte[planeLength];
            for (var y = 0; y < regionHeight; y++)
                Array.Copy(outBytes, y * regionWidth, result, (y0 + y) * width + x0, regionWidth);
            return result;
        }

        /// <summary>
        /// cv2 1-D Gaussian kernel OpenCV builds for ksize (0, 0): size =
        /// int(rint(sigma*8+1)) | 1, weights exp(-0.5x²/σ²) normalised in
        /// float32.
        /// </summary>
        public static float[] GaussianKernel(double sigma)
        {
            if (!(sigma > 0)) throw new ArgumentOutOfRangeException(nameof(sigma));
            // long, and range-checked before it becomes an array length: an
            // unchecked (int) of a huge sigma rounds to an unspecified value and
            // `| 1` can even make it negative, which allocates a nonsense kernel
            // instead of failing. Run() caps feather at MaxFeather before this is
            // reached with a real job.
            var cells = (long)RoundHalfToEven(sigma * 8 + 1) | 1L;
            if (cells < 1 || cells > Array.MaxLength)
                throw new ArgumentOutOfRangeException(nameof(sigma),
                    "the requested feather radius is too large to allocate");
            var size = (int)cells;
            var half = (size - 1) / 2.0;
            var weights = new double[size];
            double sum = 0;
            for (var i = 0; i < size; i++)
            {
                var x = i - half;
                weights[i] = Math.Exp(-0.5 * x * x / (sigma * sigma));
                sum += weights[i];
            }
            var kernel = new float[size];
            for (var i = 0; i < size; i++) kernel[i] = (float)(weights[i] / sum);
            return kernel;
        }

        /// <summary>Separable float32 Gaussian blur, BORDER_REFLECT_101.</summary>
        public static float[] GaussianBlur(float[] plane, int width, int height, double sigma)
        {
            var kernel = GaussianKernel(sigma);
            return Blur1d(Blur1d(plane, width, height, kernel, 0), width, height, kernel, 1);
        }

        private static float[] Blur1d(float[] plane, int width, int height, float[] kernel,
            int axis)
        {
            var length = axis == 0 ? height : width;
            var pad = kernel.Length / 2;
            var index = Reflect101Index(length, pad);
            var outPlane = new float[Allocation((long)width * height, "blur plane")];
            var other = axis == 0 ? width : height;
            // padded position p corresponds to plane[index[p]] along `axis`.
            for (var t = 0; t < kernel.Length; t++)
            {
                var weight = kernel[t];
                for (var j = 0; j < length; j++)
                {
                    var srcPos = index[t + j];
                    for (var k = 0; k < other; k++)
                    {
                        // axis 0 (vertical): plane[y, x] at y*width + x.
                        // axis 1 (horizontal): plane[y, x] at y*width + x.
                        var src = axis == 0 ? srcPos * width + k : k * width + srcPos;
                        var dst = axis == 0 ? j * width + k : k * width + j;
                        outPlane[dst] += weight * plane[src];
                    }
                }
            }
            return outPlane;
        }

        /// <summary>
        /// numpy _reflect101_index: sample positions for BORDER_REFLECT_101,
        /// folded as often as needed. length 1 collapses to all zeros.
        /// </summary>
        private static int[] Reflect101Index(int length, int pad)
        {
            var size = Allocation((long)length + 2L * pad, "reflection index");
            var index = new int[size];
            if (length == 1) return index;
            for (var i = 0; i < size; i++)
            {
                var value = i - pad;
                while (value < 0 || value >= length)
                {
                    if (value < 0) value = -value;
                    else value = 2 * length - 2 - value;
                }
                index[i] = value;
            }
            return index;
        }

        /// <summary>numpy np.rint: round to nearest, halves to even.</summary>
        private static double RoundHalfToEven(double value) =>
            Math.Round(value, MidpointRounding.ToEven);
    }
}
