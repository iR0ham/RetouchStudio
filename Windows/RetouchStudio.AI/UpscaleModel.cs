using System.Security.Cryptography;

namespace RetouchStudio.AI;

/// <summary>
/// Model provisioning for the one Windows capability that can actually run.
///
/// The worker learns about an upscale model only from its launch configuration
/// (an explicit artifact path plus the expected SHA-256 digest, given as
/// arguments or environment variables). Nothing here downloads, installs or
/// searches for weights: with no configuration the model is absent,
/// `upscale.4x` stays `blocked` and job submissions keep their typed refusal.
/// A configured path whose bytes do not match the recorded digest is equally
/// unusable — an unverifiable artifact is not a supportable one (DR-5).
/// </summary>
public static class UpscaleModel
{
    public const string CapabilityId = "upscale.4x";
    public const string ModelId = "swin2sr-x4";
    public const string ModelVersion = "onnx-1.0.0";

    /// <summary>
    /// The artifact adopted in Cycle 3 Stage A (proven numerically equivalent
    /// to the pinned official torch checkpoint at 137.1 dB PSNR / 1.31e-6 max
    /// abs diff on CPU). It records provenance; the launch contract still
    /// requires the caller to state the expected digest explicitly.
    /// </summary>
    public const string AdoptedArtifactSha256 =
        "987d88b356554161cbb8f67b7a8f4162cad6dc147839c344e3d5142140f25d6f";

    /// <summary>
    /// The support claim's recorded run, mirroring the macOS ledger entry in
    /// worker/retouch_ai_worker/capability-evidence.json. The full entry lives
    /// in Windows/RetouchStudio.AI/capability-evidence.windows.json; this
    /// string is what capability.list carries.
    /// </summary>
    public const string Evidence =
        "Cycle 3 stage B1 run 2026-12-17: the production Windows executor "
        + "upscaled Tests/Corpus/Fixtures/F01_portrait_srgb_8.png (512x512 RGB) to a "
        + "2048x2048 RGB PNG with ONNX Runtime 1.32.0 CPUExecutionProvider "
        + "(windows-onnxruntime), 9 tiles at tile=256 overlap 16, SHA-256 of the "
        + "swin2sr-realworld-sr-x4-64-bsrgan-psnr fp32 ONNX artifact " +
        "987d88b356554161cbb8f67b7a8f4162cad6dc147839c344e3d5142140f25d6f "
        + "verified before load, repeat runs byte-identical; measurements in "
        + "evidence-windows/fse-c3-b1-runtime-inference-20261217.log";

    public sealed record ModelStatus(bool Verified, string? Path, string? Sha256,
        string? Reason);

    private static readonly object Gate = new();
    private static string? _path;
    private static string? _expectedSha;
    private static ModelStatus? _cached;

    /// <summary>
    /// Sets the launch configuration. Called once by the worker host before it
    /// serves; passing null clears the configuration (no model).
    /// </summary>
    public static void Configure(string? path, string? sha256)
    {
        lock (Gate)
        {
            _path = string.IsNullOrWhiteSpace(path) ? null : path.Trim();
            _expectedSha = NormaliseSha(sha256);
            _cached = null;
        }
    }

    /// <summary>
    /// The honest answer to "is a verified artifact actually available". The
    /// digest pass runs once per configuration, not once per request.
    /// </summary>
    public static ModelStatus Probe()
    {
        lock (Gate)
        {
            return _cached ??= Verify(_path, _expectedSha);
        }
    }

    public static string? NormaliseSha(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value.Trim();
        if (text.Length != 64) return null;
        foreach (var c in text)
            if (!Uri.IsHexDigit(c)) return null;
        return text.ToLowerInvariant();
    }

    /// <summary>Lowercase hex SHA-256 of a file, streamed.</summary>
    internal static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    private static ModelStatus Verify(string? path, string? expectedSha)
    {
        if (path is null)
            return new ModelStatus(false, null, null,
                "no Windows upscale model is configured");
        if (!File.Exists(path))
            return new ModelStatus(false, path, null,
                "the configured upscale model file is missing");
        if (expectedSha is null)
            return new ModelStatus(false, path, null,
                "the configured upscale model has no expected SHA-256");
        string actual;
        try
        {
            actual = Sha256File(path);
        }
        catch (IOException)
        {
            return new ModelStatus(false, path, null,
                "the configured upscale model file could not be read");
        }
        if (!string.Equals(actual, expectedSha, StringComparison.Ordinal))
            return new ModelStatus(false, path, actual,
                "the upscale model bytes do not match the recorded SHA-256");
        return new ModelStatus(true, path, actual, null);
    }
}
