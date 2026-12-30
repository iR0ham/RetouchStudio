using System;
using System.IO;
using RetouchStudio.AI.Models;

namespace RetouchStudio.App;

/// <summary>
/// The app-side provisioning read for the Windows inpaint.spot (MI-GAN)
/// artifact: it asks the production model store whether the catalog's
/// windows-x64 ONNX entry is installed, active, and byte-for-byte what the
/// catalog pins, and hands the launch digest to <see cref="AiRuntimeService"/>
/// through explicit options.
///
/// This is the read-only twin of <see cref="UpscaleProvisioning"/> for the
/// second runnable capability. Nothing here downloads a model, installs one, or
/// writes to the store; installing and removing stay the Model Manager
/// window's job (the user's explicit consent action). Every negative outcome —
/// entry absent, platform unsupported, not installed, not active, any
/// verification problem, or an unreadable store root — resolves to null, which
/// keeps the runtime on its honest "not available" path for inpaint too. A
/// tampered file fails the full re-hash and likewise resolves to null; there is
/// no fallback to an unverified artifact.
/// </summary>
public static class InpaintProvisioning
{
    /// <summary>
    /// The catalog entry provisioned for the Windows ONNX runtime. Distinct
    /// from the macOS <c>migan</c> record on purpose: the same artifact bytes,
    /// but a separate entry whose platform list is windows-x64 only, so neither
    /// platform can install the other's copy and the macOS record's
    /// unsupported-on-Windows pins stay exactly as they were.
    /// </summary>
    public const string CatalogEntryId = "migan-onnx";

    /// <summary>
    /// A located, fully re-verified artifact: the exact file path and the
    /// file-level SHA-256 the catalog pins for it (the launch-time digest the
    /// worker re-checks, not the entry's aggregate manifest digest).
    /// </summary>
    public sealed record Located(string Path, string Sha256);

    /// <summary>
    /// Resolve against the production store (honours <c>RETOUCH_AI_MODELS</c>
    /// like every other store user, so tests and diagnostics isolate cleanly).
    /// </summary>
    public static Located? Resolve() => Resolve(ModelStore.CreateProduction());

    /// <summary>
    /// The read itself, against a caller-supplied store — the seam the unit
    /// tests drive with fixture roots. Never throws: a store that cannot be
    /// consulted is a store whose models are not available.
    /// </summary>
    public static Located? Resolve(ModelStore store)
    {
        try
        {
            var entry = store.Catalog.Entry(CatalogEntryId);
            if (entry is null)
            {
                return null;
            }
            if (!entry.Supports(store.Platform))
            {
                return null;
            }
            if (entry.VerificationProblem is not null)
            {
                return null;
            }
            // Installed is not enough: the artifact must be the activated
            // version and it must re-hash to the pinned digest, file for file,
            // before any worker is handed the path.
            var pointer = store.ActivePointer(entry.Id);
            if (pointer is null || pointer.Version != entry.Version)
            {
                return null;
            }
            var report = store.Verify(entry, entry.Version, full: true);
            if (!report.Ok || entry.Files.Count != 1)
            {
                return null;
            }
            var file = entry.Files[0];
            if (!ModelCatalogFile.IsSha256(file.Sha256))
            {
                return null;
            }
            var target = Path.Combine(
                store.Layout.VersionDirectory(entry.Id, entry.Version),
                file.Path.Replace('/', Path.DirectorySeparatorChar));
            return new Located(target, file.Sha256!);
        }
        catch (ModelStoreError)
        {
            // Not installed, leased by another window, or a broken pointer —
            // all mean "not available right now", never "use it anyway".
            return null;
        }
        catch (Exception)
        {
            // An unreadable store root must not reach the UI as an exception:
            // the capability line just stays honestly unavailable.
            return null;
        }
    }
}
