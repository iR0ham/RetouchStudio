using System;
using System.IO;
using RetouchStudio.AI.Models;

namespace RetouchStudio.App;

/// <summary>
/// The integrity dimension the model manager's status must carry (W3 F-2).
///
/// <see cref="ModelStore.Records"/> is deliberately passive: it reads pointers
/// and manifests, never the model bytes, so a tampered artifact still reports
/// an active version there. That passivity is correct for the store (a snapshot
/// must not hash gigabytes) but wrong as the whole UI story — the manager used
/// to render "Installed · Active" from it alone, while the export gate
/// (<see cref="UpscaleProvisioning"/>, unchanged, and the launch-time re-hash in
/// <see cref="AiRuntimeService"/>) refused the very same bytes. This file closes
/// that gap on the display side only: an installed, active version is shown as
/// ready only after a full SHA-256 re-verification says so, off the UI thread,
/// re-evaluated on every refresh so a repair or a removal recovers honestly.
/// Nothing here weakens a guard: the probe reuses the store's own full verify,
/// and the inference gate stays the single authority for whether a job runs.
/// </summary>
public enum ModelIntegrityState
{
    /// <summary>A verification for this row is running; no readiness may be shown.</summary>
    Checking,

    /// <summary>Full re-hash passed: every file matches the catalog digests.</summary>
    Verified,

    /// <summary>Full re-hash completed and at least one file did not match.</summary>
    Failed,

    /// <summary>Verification could not run to completion (store error); treat as unready.</summary>
    Unreadable,
}

/// <summary>One row's verification outcome, with the honest detail for the UI.</summary>
public sealed record ModelIntegrity(ModelIntegrityState State, string? Detail = null);

/// <summary>
/// The read behind the manager's integrity chip: one full verify of the active
/// version through the same <see cref="ModelStore.Verify"/> the manual
/// "Verify" chip uses. Synchronous by design — the caller runs it on a pool
/// thread — and it never throws: a store error is a state, not an exception,
/// so a refresh can never fault the window.
/// </summary>
public static class ModelIntegrityProbe
{
    public static ModelIntegrity Evaluate(ModelStore store, ModelRecord record)
    {
        var active = record.ActiveVersion;
        if (string.IsNullOrEmpty(active))
        {
            // Nothing is active, so there is nothing to verify; the presenter
            // shows the plain availability ladder for this row.
            return new ModelIntegrity(ModelIntegrityState.Unreadable, null);
        }
        try
        {
            var report = store.Verify(record.Entry, active, full: true);
            if (report.Ok)
            {
                return new ModelIntegrity(ModelIntegrityState.Verified);
            }
            var problem = report.Problems.Count > 0 ? report.Problems[0] : null;
            var detail = problem is null
                ? "the installed bytes do not match the recorded checksums"
                : $"{problem.File}: {problem.Reason}";
            return new ModelIntegrity(ModelIntegrityState.Failed, detail);
        }
        catch (ModelStoreError model)
        {
            // Leased by a running job, damaged pointer, unreadable tree — the
            // row cannot claim readiness until the next honest refresh.
            return new ModelIntegrity(ModelIntegrityState.Unreadable, model.Message);
        }
        catch (Exception error)
        {
            return new ModelIntegrity(ModelIntegrityState.Unreadable, error.Message);
        }
    }
}

/// <summary>
/// The pure status decisions the model manager renders — no WPF types, so the
/// suite pins them headlessly. The invariant (W3 F-2): a model whose bytes fail
/// the full re-hash, or whose re-hash cannot complete, is never shown as ready:
/// not an accent "Installed" chip, not an "Active" badge, on any row.
/// </summary>
public static class ModelStatusPresenter
{
    /// <summary>
    /// The header chip text. Without an active version this is exactly the old
    /// passive ladder; with one it reflects the integrity state instead of the
    /// pointer alone.
    /// </summary>
    public static string HeaderChipText(ModelRecord record, ModelIntegrity? integrity)
    {
        if (record.ActiveVersion is null)
        {
            return record.Availability == ModelAvailability.Unverifiable
                ? "Unverifiable"
                : record.Availability == ModelAvailability.UnsupportedPlatform
                    ? "Unavailable" : "Not installed";
        }
        return integrity?.State switch
        {
            ModelIntegrityState.Verified => "Installed",
            ModelIntegrityState.Failed => "Needs repair",
            ModelIntegrityState.Unreadable => "Unverified",
            _ => "Checking…",
        };
    }

    /// <summary>Accent only for a byte-verified active install; muted otherwise.</summary>
    public static bool HeaderAccent(ModelRecord record, ModelIntegrity? integrity) =>
        record.ActiveVersion is not null &&
        integrity?.State == ModelIntegrityState.Verified;

    /// <summary>
    /// The per-version "Active" badge: only while the record's active version
    /// is byte-verified. A failed or unreadable verification suppresses it even
    /// though the pointer still names that version (the pointer is truthful;
    /// readiness is not).
    /// </summary>
    public static bool ShowsActiveBadge(ModelVersionState version, ModelIntegrity? integrity) =>
        version.Active && integrity?.State == ModelIntegrityState.Verified;

    /// <summary>
    /// One honest line under the header explaining a non-ready active install,
    /// or null when nothing needs saying.
    /// </summary>
    public static string? IntegrityNote(ModelRecord record, ModelIntegrity? integrity)
    {
        if (record.ActiveVersion is null) return null;
        return integrity?.State switch
        {
            ModelIntegrityState.Checking or null =>
                "Checking the installed bytes against the catalog…",
            ModelIntegrityState.Failed =>
                $"Checksum mismatch — exports refuse this model until it is removed " +
                $"and installed again ({integrity.Detail}).",
            ModelIntegrityState.Unreadable =>
                "The installed bytes could not be verified right now" +
                (string.IsNullOrEmpty(integrity.Detail) ? "."
                    : $": {integrity.Detail}. Exports stay blocked for this model " +
                      "until a refresh verifies it."),
            _ => null,
        };
    }
}
