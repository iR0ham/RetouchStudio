using RetouchStudio.Core.IO;
using RetouchStudio.Core.Project;

namespace RetouchStudio.Core.Render;

/// <summary>
/// One export, end to end: render the document, ask StudioCore for the pass
/// contract, follow it and write the file. The order is fixed here so the
/// preview and the export cannot disagree about what a document looks like.
/// </summary>
public static class ExportRunner
{
    /// <summary>
    /// The document orientation, then the crop, then the global adjustments.
    /// This is the shared model's order: the orientation is baked in first, so
    /// the crop describes the upright frame the owner sees (macOS
    /// <c>ImageProcessor.load</c> does the same and states it).
    /// </summary>
    public static Imaging.PixelBuffer RenderDocument(Imaging.PixelBuffer source,
                                                     DocumentModel document)
    {
        var image = source;
        var orientation = document.Orientation;
        if (!orientation.IsIdentity)
        {
            image = image.ApplyOrientation(orientation);
        }
        if (document.Crop is { } crop)
        {
            image = image.Crop(crop);
        }
        return Imaging.AdjustmentPipeline.Apply(
            image, Imaging.GlobalAdjustments.FromDocument(document));
    }

    /// <summary>
    /// The same order on the 16-bit export buffer: orientation, then crop, then
    /// the global adjustments.
    /// </summary>
    public static Imaging.PixelBuffer16 RenderDocument16(Imaging.PixelBuffer16 source,
                                                         DocumentModel document)
    {
        var image = source;
        var orientation = document.Orientation;
        if (!orientation.IsIdentity)
        {
            image = image.ApplyOrientation(orientation);
        }
        if (document.Crop is { } crop)
        {
            image = image.Crop(crop);
        }
        return Imaging.AdjustmentPipeline16.Apply(
            image, Imaging.GlobalAdjustments.FromDocument(document));
    }

    public static async Task<ExportPlan> ExportAsync(ProjectSession session,
                                                     Imaging.IImageCodec codec,
                                                     string destination,
                                                     string format,
                                                     double quality,
                                                     int longEdge,
                                                     bool stripPrivacyMetadata = true,
                                                     bool aiUpscale = false,
                                                     IAiUpscaler? upscaler = null,
                                                     IProgress<AiUpscaleProgress>?
                                                         upscaleProgress = null,
                                                     CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var document = session.Document;
        var sourcePath = document.ImagePath;
        if (string.IsNullOrEmpty(sourcePath))
        {
            throw new InvalidOperationException("the document has no photo");
        }
        return await ExportSourceAsync(document, codec, sourcePath, destination,
                                       format, quality, longEdge, stripPrivacyMetadata,
                                       aiUpscale, upscaler, upscaleProgress,
                                       cancellationToken);
    }

    /// <summary>
    /// One export from an explicit source, for a document whose edits apply to a
    /// photo other than the opened one. A batch uses this so every file takes
    /// the same path as a single export.
    /// </summary>
    public static async Task<ExportPlan> ExportSourceAsync(DocumentModel document,
                                                           Imaging.IImageCodec codec,
                                                           string sourcePath,
                                                           string destination,
                                                           string format,
                                                           double quality,
                                                           int longEdge,
                                                           bool stripPrivacyMetadata = true,
                                                           bool aiUpscale = false,
                                                           IAiUpscaler? upscaler = null,
                                                           IProgress<AiUpscaleProgress>?
                                                               upscaleProgress = null,
                                                           CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (SameFile(sourcePath, destination))
        {
            throw new InvalidOperationException(
                "the export destination is the opened photo; refusing to overwrite it");
        }

        // A requested AI pass is never silently ignored when the runtime
        // cannot run it: the owner asked for the model's pixels, so a typed
        // refusal is the only honest answer — no non-AI fallback. When the
        // runtime is available but the shared size rules make a 4x pass
        // pointless (no larger edge asked, or the 40 MP ceiling exceeded), the
        // planner gate drops the flag exactly like the macOS
        // ExportPlanner.usesUpscale and the export proceeds at the planned
        // size; that is the shared rule, not a fallback.
        if (aiUpscale && (upscaler is null || !upscaler.IsAvailable))
        {
            throw new AiUpscaleUnavailableException(upscaler?.UnavailableReason
                ?? "no AI runtime is wired into this export");
        }

        // The size is read from the header so the plan — including its bit
        // depth — is known before a buffer is allocated. Decoding first would
        // mean either guessing the depth from the format or decoding twice.
        var size = await codec.ReadSizeAsync(sourcePath);
        var usesUpscale = aiUpscale &&
                          AiUpscaleRules.Available(size.Width, size.Height, longEdge);
        var plan = RenderRequests.Plan(document, size.Width, size.Height,
                                       format, quality, longEdge,
                                       stripsPrivacyMetadata: stripPrivacyMetadata,
                                       aiUpscale: usesUpscale);
        if (plan.Upscales != usesUpscale)
        {
            // The planner's answer must match what the host asked. A true
            // without a request means the contract changed under the host; a
            // false with a request would drop the pass the owner asked for.
            // Both are refusals, never a guess.
            throw new NotSupportedException("AI upscaling is not available in this version");
        }

        // The plan says whether this export is a photograph. The metadata is
        // read even when stripping is on, because the resolution travels with
        // the pixels either way; the codec copies the identity keys only when
        // stripping is off.
        var metadata = plan.CarriesSourceMetadata
            ? await codec.ReadMetadataAsync(sourcePath)
            : Imaging.ImageMetadata.Empty;
        cancellationToken.ThrowIfCancellationRequested();

        var fullDestination = Path.GetFullPath(destination);
        // A dot-prefixed sibling with a unique name: two exports into the same
        // folder cannot collide. A temp left behind by a crash is swept first,
        // so the folder does not grow one stale file per interrupted export.
        var temporary = TemporaryFiles.SiblingTempPath(fullDestination);
        TemporaryFiles.SweepStaleSiblings(fullDestination);
        var intermediates = new List<string>();
        try
        {
            // The AI pass replaces the direct resize: render, widen with the
            // local model, then fit and encode. The non-AI branches below are
            // the unchanged path when no upscale is in play.
            if (usesUpscale)
            {
                await RunUpscaledAsync(document, codec, sourcePath, temporary,
                                       plan, longEdge, quality, metadata,
                                       stripPrivacyMetadata, upscaler!,
                                       upscaleProgress, intermediates,
                                       cancellationToken);
            }
            // The plan decides the depth. PNG and TIFF are 16-bit containers in
            // the shared contract, so an export to either keeps 16-bit pixels
            // instead of reducing them to the preview's 8-bit buffer.
            else if (plan.BitsPerChannel >= 16)
            {
                var decoded = await codec.Decode16Async(sourcePath);
                cancellationToken.ThrowIfCancellationRequested();
                var rendered = RenderDocument16(decoded, document);
                var edge = FitLongEdge(document, plan, longEdge);
                if (edge > 0)
                {
                    rendered = rendered.ResizeLongEdge(edge);
                }
                if (plan.FlattensAlpha)
                {
                    rendered = rendered.FlattenOntoWhite();
                }
                cancellationToken.ThrowIfCancellationRequested();
                await codec.Encode16Async(rendered, temporary, plan.Format,
                                          metadata, stripPrivacyMetadata);
            }
            else
            {
                var decoded = await codec.DecodeAsync(sourcePath);
                cancellationToken.ThrowIfCancellationRequested();
                var rendered = RenderDocument(decoded, document);
                var edge = FitLongEdge(document, plan, longEdge);
                if (edge > 0)
                {
                    rendered = rendered.ResizeLongEdge(edge);
                }
                var output = plan.FlattensAlpha ? rendered.FlattenOntoWhite() : rendered;
                cancellationToken.ThrowIfCancellationRequested();
                await codec.EncodeAsync(output, temporary, plan.Format, quality,
                                        metadata, stripPrivacyMetadata);
            }

            // A cancel that arrives after the encode must not publish the file:
            // the check sits between the finished encode and the rename.
            cancellationToken.ThrowIfCancellationRequested();
            // Publish the temp by rename, so a codec failure, a full disk or a
            // crash cannot leave a partial destination.
            TemporaryFiles.Publish(temporary, fullDestination);
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            throw;
        }
        finally
        {
            // The AI intermediates belong to this export only; a cancelled or
            // failed pass leaves nothing behind next to the destination.
            foreach (var path in intermediates)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        return plan;
    }

    /// <summary>
    /// The shared AI export order (macOS <c>ExportService.renderFinal</c>):
    /// render the document at its own size, let the local model widen it, and
    /// only then fit to the planned edge and encode the destination. Nothing
    /// is drawn after the render on this host — the request keeps analysis and
    /// watermark off and the plan reports both false — so no overlay can be
    /// reinterpreted by the model.
    ///
    /// The pass runs on the 8-bit frame because the worker's PNG contract is
    /// 8-bit; a 16-bit destination widens the model's output (every byte
    /// scaled by 257) instead of carrying the source's 16-bit depth through
    /// the model. That is a documented Windows-stage limitation, not a
    /// silent downgrade: the file keeps its container and bit depth.
    /// </summary>
    private static async Task RunUpscaledAsync(DocumentModel document,
        Imaging.IImageCodec codec, string sourcePath, string temporary,
        ExportPlan plan, int longEdge, double quality,
        Imaging.ImageMetadata metadata, bool stripPrivacyMetadata,
        IAiUpscaler upscaler, IProgress<AiUpscaleProgress>? upscaleProgress,
        List<string> intermediates, CancellationToken cancellationToken)
    {
        var decoded = await codec.DecodeAsync(sourcePath);
        cancellationToken.ThrowIfCancellationRequested();
        var rendered = RenderDocument(decoded, document);

        // Sibling names of the export temp: same folder, same lifecycle, and
        // the temp naming rule keeps them invisible to other exports.
        var interIn = temporary + ".ai-in.png";
        var interOut = temporary + ".ai-out.png";
        intermediates.Add(interIn);
        intermediates.Add(interOut);
        // The worker takes an 8-bit PNG hand-off; no source metadata belongs
        // in a file that exists only to cross into the model.
        await codec.EncodeAsync(rendered, interIn, "png", 1.0, metadata: null,
                                stripPrivacyMetadata: true);
        cancellationToken.ThrowIfCancellationRequested();
        await upscaler.UpscaleAsync(interIn, interOut, upscaleProgress,
                                    cancellationToken);
        var upscaled = await codec.DecodeAsync(interOut);
        cancellationToken.ThrowIfCancellationRequested();

        var frame = upscaled;
        var edge = FitLongEdge(document, plan, longEdge);
        if (edge > 0)
        {
            frame = frame.ResizeLongEdge(edge);
        }
        if (plan.FlattensAlpha)
        {
            frame = frame.FlattenOntoWhite();
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (plan.BitsPerChannel >= 16)
        {
            await codec.Encode16Async(Widen16(frame), temporary, plan.Format,
                                      metadata, stripPrivacyMetadata);
        }
        else
        {
            await codec.EncodeAsync(frame, temporary, plan.Format, quality,
                                    metadata, stripPrivacyMetadata);
        }
    }

    /// <summary>
    /// 8-bit BGRA to 16-bit RGBA. <see cref="Imaging.PixelBuffer"/> is BGRA and
    /// <see cref="Imaging.PixelBuffer16"/> is RGBA (WIC's Rgba16 order), so red
    /// and blue swap places here; widening without the swap wrote a 16-bit AI
    /// export with its red and blue channels exchanged. Multiplying by 257 maps
    /// 0..255 onto the full 16-bit range with 255 → 65535 exactly, so a widened
    /// white stays white.
    /// </summary>
    private static Imaging.PixelBuffer16 Widen16(Imaging.PixelBuffer source)
    {
        var pixels = source.Pixels;
        var wide = new ushort[pixels.Length];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            wide[i] = (ushort)(pixels[i + 2] * 257);
            wide[i + 1] = (ushort)(pixels[i + 1] * 257);
            wide[i + 2] = (ushort)(pixels[i] * 257);
            wide[i + 3] = (ushort)(pixels[i + 3] * 257);
        }
        return new Imaging.PixelBuffer16(source.Width, source.Height, wide);
    }

    /// <summary>
    /// The long edge to resize to, or zero to keep the frame's own size.
    /// Without a crop or a turn the plan's pixel size is the photo scaled to
    /// the requested long edge, so it can be honoured exactly. A crop or a turn
    /// changes the frame's aspect, so the plan's size describes the whole photo
    /// and only the owner's long edge applies; the frame keeps its aspect.
    /// </summary>
    private static int FitLongEdge(DocumentModel document, ExportPlan plan, int longEdge)
    {
        if (document.Crop is null && document.Orientation.IsIdentity && plan.Width > 0)
        {
            return Math.Max(plan.Width, plan.Height);
        }
        return longEdge > 0 ? longEdge : 0;
    }

    private static bool SameFile(string first, string second)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(first), Path.GetFullPath(second),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
