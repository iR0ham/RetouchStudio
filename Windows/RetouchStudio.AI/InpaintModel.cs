using System.Security.Cryptography;

namespace RetouchStudio.AI;

/// <summary>
/// Model provisioning for the Windows `inpaint.spot` capability (MI-GAN).
///
/// The worker learns about an inpaint model only from its launch configuration
/// (an explicit artifact path plus the expected SHA-256 digest, given as
/// arguments or environment variables). Nothing here downloads, installs or
/// searches for weights: with no configuration the model is absent,
/// `inpaint.spot` stays `blocked` and job submissions keep their typed refusal.
/// A configured path whose bytes do not match the recorded digest is equally
/// unusable — an unverifiable artifact is not a supportable one (DR-5).
///
/// This mirrors <see cref="UpscaleModel"/> exactly: one capability, one adopted
/// ONNX artifact identified by its file-level digest, re-verified at submit.
/// </summary>
public static class InpaintModel
{
    public const string CapabilityId = "inpaint.spot";
    // The conceptual model name, as macOS records it (the `migan` catalogue
    // entry); the Windows provisioning row `migan-onnx` carries the same bytes.
    // UpscaleModel.ModelId follows the same rule ("swin2sr-x4", not the onnx
    // row id "swin2sr-x4-onnx").
    public const string ModelId = "migan";
    public const string ModelVersion = "1.0.0";

    /// <summary>
    /// The MI-GAN pipeline ONNX adopted for Windows. It records provenance;
    /// the launch contract still requires the caller to state the expected
    /// digest explicitly. This is the file-level SHA-256 the host passes at
    /// launch and the executor re-verifies before any weight reaches the
    /// runtime (not the manifest aggregate).
    /// </summary>
    public const string AdoptedArtifactSha256 =
        "6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b";

    /// <summary>
    /// The support claim's recorded run, mirrored into the Windows capability
    /// ledger in Windows/RetouchStudio.AI/capability-evidence.windows.json; this
    /// string is what capability.list carries. It is filled from the actual
    /// measured run (never asserted in advance — an unrun pipeline is not
    /// evidence, so until the real inference is recorded this capability reports
    /// `blocked`, not `supported`). The run quoted here is the PR #177 remediation
    /// capture: freshly downloaded, digest-verified weights against the synthetic
    /// fixture whose generator is committed beside the log. The original Phase-4
    /// numbers remain in fse-ai-inpaint/phase4-inpaint-run.log as the first
    /// measurement and are no longer cited by this row.
    /// </summary>
    public const string Evidence =
        "Windows x64 run 2026-12-30: the production Windows executor inpainted a "
        + "512x512 synthetic RGB fixture with a 0.0232 circular mask (disc r=44 at "
        + "(256,200)) through MI-GAN ONNX (migan_pipeline_v2.onnx, SHA-256 "
        + "6f1f3530a1a2324b19752018ce756088b07973cda8d7d890034ace5c8a48c40b) on ONNX "
        + "Runtime CPU (windows-onnxruntime); the result kept 512x512, every outside-mask "
        + "pixel byte-identical to the source, 6308 masked pixels changed, bbox "
        + "[212,156,301,245], init 0.218s inference 0.440s total 0.676s at 12 intra-op "
        + "threads, repeat runs byte-identical (result SHA-256 "
        + "c4c80a19c40dd3979b8be3c8b76661f922f2d33c69fe8ffc1517a5e0d07f8e76) and the "
        + "worker pipe job matched the in-process run byte-for-byte; a corrupted copy is "
        + "refused by the digest gate (-32019) before load; measurements in "
        + "evidence-windows/master-mission-logs/fse-pr177-remediation/ai-inpaint-run.log "
        + "(the [J] artifact, fixture and timing records; generator: scripts/make_fixture.py "
        + "beside it)";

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
                "no Windows inpaint model is configured");
        if (!File.Exists(path))
            return new ModelStatus(false, path, null,
                "the configured inpaint model file is missing");
        if (expectedSha is null)
            return new ModelStatus(false, path, null,
                "the configured inpaint model has no expected SHA-256");
        string actual;
        try
        {
            actual = Sha256File(path);
        }
        catch (IOException)
        {
            return new ModelStatus(false, path, null,
                "the configured inpaint model file could not be read");
        }
        if (!string.Equals(actual, expectedSha, StringComparison.Ordinal))
            return new ModelStatus(false, path, actual,
                "the inpaint model bytes do not match the recorded SHA-256");
        return new ModelStatus(true, path, actual, null);
    }
}
