namespace RetouchStudio.Core.Render;

/// <summary>
/// One tile-progress tick from the AI upscaler: <paramref name="Done"/> of
/// <paramref name="Tiles"/> worker tiles are finished. The numbers come from
/// the worker's own job status, not from an estimate.
/// </summary>
public readonly record struct AiUpscaleProgress(int Done, int Tiles);

/// <summary>
/// The narrow contract the export path needs from the local AI upscaler.
///
/// The export runner never talks to the AI runtime assembly itself; the app
/// wires an implementation (the runtime service) in here. That keeps Core free
/// of the ONNX worker dependency and keeps the export path honest: it can only
/// ask "are you available" and "run this file through".
/// </summary>
public interface IAiUpscaler
{
    /// <summary>
    /// True only when the verified model exists and the live capability report
    /// says <c>upscale.4x</c> is supported. Checked without starting anything.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// The honest one-line reason when <see cref="IsAvailable"/> is false, in
    /// the same words the capability report gives; null when available.
    /// </summary>
    string? UnavailableReason { get; }

    /// <summary>
    /// Upscales one PNG file 4x. Both paths are files the export path owns;
    /// the implementation moves them through its own scratch area. Throws
    /// <see cref="OperationCanceledException"/> on cancellation and
    /// <see cref="AiUpscaleUnavailableException"/> when the run cannot start or
    /// stops because the model or runtime left the available state.
    /// </summary>
    Task UpscaleAsync(string inputPath, string outputPath,
                      IProgress<AiUpscaleProgress>? progress = null,
                      CancellationToken cancellationToken = default);
}

/// <summary>
/// Typed refusal: AI upscaling was requested but cannot run on this machine
/// right now. The export never silently downgrades to a non-AI pass, and never
/// falls back to anything that would mislabel the file it writes.
/// </summary>
public sealed class AiUpscaleUnavailableException : InvalidOperationException
{
    public AiUpscaleUnavailableException(string reason)
        : base($"AI upscaling was requested but is not available: {reason}")
    {
        Reason = reason;
    }

    /// <summary>The service-level reason, safe to show in the UI status.</summary>
    public string Reason { get; }
}

/// <summary>
/// The shared upscale eligibility rules, mirrored from the macOS
/// <c>RenderPolicy.upscaleAvailable</c> and <c>RenderUpscale.canHandle</c>
/// (<c>Sources/StudioCore/RenderPolicy.swift</c>): the upscaler only runs when
/// the owner asked for a larger long edge than the photo already has and the
/// fixed 4x pass stays inside the 40 MP output ceiling.
/// </summary>
public static class AiUpscaleRules
{
    public const int Factor = 4;
    public const long MaxOutputPixels = 40_000_000;

    public static bool CanHandle(int width, int height) =>
        width >= 1 && height >= 1 &&
        (long)(width * Factor) * (height * Factor) <= MaxOutputPixels;

    public static bool Available(int width, int height, int longEdge) =>
        longEdge > 0 && width > 0 && height > 0 &&
        Math.Max(width, height) < longEdge && CanHandle(width, height);
}
