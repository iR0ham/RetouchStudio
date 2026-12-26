using RetouchStudio.Core.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace RetouchStudio.Imaging;

/// <summary>
/// Decode and encode through the Windows Imaging Component. Decoding always
/// produces upright, sRGB, straight-alpha BGRA8: the decoder applies the file's
/// EXIF orientation and converts to sRGB, so the document's own orientation is
/// the only rotation the pipeline adds.
///
/// Encoding writes 8-bit JPEG/PNG/TIFF, and 16-bit PNG/TIFF when the export
/// plan asks for that depth. With stripping off it carries the source EXIF
/// block, XMP packet and IPTC resource into JPEG and PNG at the container level
/// (<see cref="MetadataCarry"/>), because the WinRT metadata writer drops most
/// EXIF keys; a source with no block to splice — a TIFF or HEIC photo, or a
/// broken segment — gets one composed from the decoded properties
/// (<see cref="ExifComposer"/>), and TIFF keeps the measured WinRT allowlist.
/// With stripping on, only the resolution the pixels were written with travels.
/// Every export declares sRGB whatever the stripping mode: the three formats
/// carry the same generated profile, JPEG and PNG spliced at the container
/// level and a finished TIFF as an ICC Profile tag appended after its image
/// data, because WinRT writes the pixels but never the profile.
/// </summary>
public sealed class WindowsImageCodec : IImageCodec
{
    // Only keys the headless probe on windows-2025 proved a JPEG and a TIFF
    // actually keep. The WinRT metadata writer silently drops several EXIF
    // keys (Make, exposure time, aperture) and throws on DateTaken, so a wider
    // list would promise a round trip that does not happen. Each new key is
    // added only after the probe prints "kept" for it.
    private static readonly string[] CarriedProperties =
    {
        "System.Photo.CameraModel",
        "System.Photo.IsoSpeed",
    };

    // The wider set the decoder is asked for. These values are not written
    // through the WinRT writer; they feed <see cref="ExifComposer"/> when the
    // source has no EXIF block to splice (a TIFF or HEIC photo), so the tags
    // WIC drops on the way out are rebuilt from what WIC itself decoded.
    private static readonly string[] ReadProperties =
    {
        "System.Photo.CameraManufacturer",
        "System.Photo.CameraModel",
        "System.Photo.DateTaken",
        "System.Photo.ExposureTime",
        "System.Photo.FNumber",
        "System.Photo.IsoSpeed",
        "System.Photo.Flash",
        "System.Photo.WhiteBalance",
        "System.Photo.FocalLength",
        "System.Photo.LensModel",
        "System.GPS.Latitude",
        "System.GPS.LatitudeRef",
        "System.GPS.Longitude",
        "System.GPS.LongitudeRef",
        "System.GPS.Altitude",
        "System.GPS.AltitudeRef",
    };

    public async Task<ImageSize> ReadSizeAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return new ImageSize(checked((int)decoder.OrientedPixelWidth),
                             checked((int)decoder.OrientedPixelHeight));
    }

    /// <summary>
    /// Reads the depth from the container header — PNG's IHDR bit depth and
    /// TIFF's BitsPerSample — so the preview can keep 16 bits for a file that
    /// stores them. Anything else, including BigTIFF, reports 8 rather than
    /// guessing: a missed 16-bit preview is a lost refinement, a wrong 16-bit
    /// claim is not.
    /// </summary>
    public Task<int> ReadBitDepthAsync(string path) =>
        Task.FromResult(ProbeDepth(Path.GetFullPath(path)));

    private static int ProbeDepth(string path)
    {
        using var stream = File.OpenRead(path);
        var head = new byte[26];
        if (stream.Read(head, 0, head.Length) < head.Length)
        {
            return 8;
        }
        if (head[0] == 0x89 && head[1] == (byte)'P' && head[2] == (byte)'N'
            && head[3] == (byte)'G')
        {
            // Signature (8), chunk length (4), "IHDR" (4), width (4),
            // height (4), then the bit depth.
            return head[12] == (byte)'I' && head[13] == (byte)'H'
                   && head[14] == (byte)'D' && head[15] == (byte)'R'
                ? head[24]
                : 8;
        }
        if (head[0] == (byte)'I' && head[1] == (byte)'I'
            && head[2] == 42 && head[3] == 0)
        {
            return TiffDepth(stream, littleEndian: true);
        }
        if (head[0] == (byte)'M' && head[1] == (byte)'M'
            && head[2] == 0 && head[3] == 42)
        {
            return TiffDepth(stream, littleEndian: false);
        }
        return 8;
    }

    private static int TiffDepth(FileStream stream, bool littleEndian)
    {
        var dictionary = new byte[4];
        stream.Seek(4, SeekOrigin.Begin);
        if (stream.Read(dictionary, 0, 4) < 4)
        {
            return 8;
        }
        var ifd = ReadUInt32(dictionary, littleEndian);
        if (ifd == 0 || ifd + 2 > stream.Length)
        {
            return 8;
        }
        stream.Seek(ifd, SeekOrigin.Begin);
        var countBytes = new byte[2];
        if (stream.Read(countBytes, 0, 2) < 2)
        {
            return 8;
        }
        var count = ReadUInt16(countBytes, littleEndian);
        var entry = new byte[12];
        for (var index = 0; index < count; index++)
        {
            if (stream.Read(entry, 0, entry.Length) < entry.Length)
            {
                return 8;
            }
            if (ReadUInt16(entry.AsSpan(0, 2), littleEndian) != 258)
            {
                continue;
            }
            // BitsPerSample: a SHORT array. Up to two samples fit in the
            // entry itself; three or more (RGB/RGBA) point at the array.
            if (ReadUInt16(entry.AsSpan(2, 2), littleEndian) != 3)
            {
                return 8;
            }
            var samples = ReadUInt32(entry.AsSpan(4, 4), littleEndian);
            if (samples == 0 || samples > 16)
            {
                return 8;
            }
            if (samples * 2 <= 4)
            {
                return ReadUInt16(entry.AsSpan(8, 2), littleEndian);
            }
            var offset = ReadUInt32(entry.AsSpan(8, 4), littleEndian);
            if (offset + 2 > stream.Length)
            {
                return 8;
            }
            var here = stream.Position;
            stream.Seek(offset, SeekOrigin.Begin);
            var first = new byte[2];
            var read = stream.Read(first, 0, 2);
            stream.Seek(here, SeekOrigin.Begin);
            return read == 2 ? ReadUInt16(first, littleEndian) : 8;
        }
        return 8;
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian
            ? (ushort)(bytes[0] | (bytes[1] << 8))
            : (ushort)((bytes[0] << 8) | bytes[1]);

    private static uint ReadUInt32(ReadOnlySpan<byte> bytes, bool littleEndian) =>
        littleEndian
            ? (uint)bytes[0] | ((uint)bytes[1] << 8) | ((uint)bytes[2] << 16) | ((uint)bytes[3] << 24)
            : ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | (uint)bytes[3];

    /// <summary>
    /// WIC converts from the file's embedded profile to sRGB. A file this host
    /// wrote already holds sRGB pixels, and converting them again would only add
    /// rounding, so its own profile is recognised and the conversion skipped.
    /// Any other profile, or none, still converts.
    /// </summary>
    private static ColorManagementMode ColourModeFor(string path) =>
        MetadataCarry.TryReadIcc(Path.GetFullPath(path), out var declared)
        && declared.AsSpan().SequenceEqual(SrgbProfile.Bytes)
            ? ColorManagementMode.DoNotColorManage
            : ColorManagementMode.ColorManageToSRgb;

    public async Task<PixelBuffer> DecodeAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);

        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Straight,
            new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation,
            ColourModeFor(path));
        var pixels = data.DetachPixelData();

        // OrientedPixelWidth/Height are the size after EXIF orientation, which
        // is the size GetPixelDataAsync returned. PixelWidth/Height are the
        // stored size and would be swapped for a turned photo.
        var width = checked((int)decoder.OrientedPixelWidth);
        var height = checked((int)decoder.OrientedPixelHeight);
        if ((long)width * height * 4 != pixels.Length)
        {
            throw new InvalidOperationException(
                $"the decoder returned {pixels.Length} bytes for an oriented " +
                $"{width}x{height} image");
        }
        return new PixelBuffer(width, height, pixels);
    }

    public async Task<PixelBuffer16> Decode16Async(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);

        var data = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Rgba16,
            BitmapAlphaMode.Straight,
            new BitmapTransform(),
            ExifOrientationMode.RespectExifOrientation,
            ColourModeFor(path));
        var pixels = data.DetachPixelData();

        var width = checked((int)decoder.OrientedPixelWidth);
        var height = checked((int)decoder.OrientedPixelHeight);
        if ((long)width * height * 8 != pixels.Length)
        {
            throw new InvalidOperationException(
                $"the decoder returned {pixels.Length} bytes for an oriented " +
                $"{width}x{height} 16-bit image");
        }
        var samples = new ushort[width * height * 4];
        System.Buffer.BlockCopy(pixels, 0, samples, 0, pixels.Length);
        return new PixelBuffer16(width, height, samples);
    }

    public async Task<ImageMetadata> ReadMetadataAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(path));
        using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.Read);
        var decoder = await BitmapDecoder.CreateAsync(stream);

        var found = await decoder.BitmapProperties.GetPropertiesAsync(ReadProperties);

        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var key in CarriedProperties)
        {
            if (found.TryGetValue(key, out var typed) && typed.Value is not null)
            {
                values[key] = typed.Value;
            }
        }
        // The decoder reports the resolution as a first-class property; the
        // metadata graph does not always expose it under a property key.
        var exif = MetadataCarry.ReadExif(Path.GetFullPath(path));
        if (exif is null)
        {
            var decoded = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var key in ReadProperties)
            {
                if (found.TryGetValue(key, out var typed) && typed.Value is not null)
                {
                    decoded[key] = typed.Value;
                }
            }
            exif = ExifComposer.Build(decoded, decoder.DpiX >= 1 ? decoder.DpiX : 96,
                                      decoder.DpiY >= 1 ? decoder.DpiY : 96);
        }
        var xmp = MetadataCarry.ReadXmp(Path.GetFullPath(path));
        var iptc = MetadataCarry.ReadIptc(Path.GetFullPath(path));
        return new ImageMetadata(values, decoder.DpiX, decoder.DpiY, exif, xmp, iptc);
    }

    public async Task EncodeAsync(PixelBuffer image, string path, string format, double quality,
                                  ImageMetadata? metadata = null, bool stripPrivacyMetadata = true)
    {
        var lower = format.ToLowerInvariant();
        var container = lower switch
        {
            "jpeg" or "jpg" => BitmapEncoder.JpegEncoderId,
            "png" => BitmapEncoder.PngEncoderId,
            "tiff" or "tif" => BitmapEncoder.TiffEncoderId,
            // Both sentences reach a person: an export that refuses shows this as the reason on the
            // error card. They name the limit and the cause in plain words, with no internal term in
            // the place where someone reads what to do next.
            "heic" => throw new NotSupportedException(
                "HEIC cannot be saved by this version - Windows reads HEIC photos, but the encoder is "
                + "an optional system component that is not part of this version."),
            _ => throw new NotSupportedException(
                $"'{format}' is not a format this version can save."),
        };
        var carriesExif = lower is "jpeg" or "jpg" or "tiff" or "tif";

        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new InvalidOperationException("the destination has no directory");
        var folder = await StorageFolder.GetFolderFromPathAsync(directory);
        var file = await folder.CreateFileAsync(Path.GetFileName(full),
                                                CreationCollisionOption.ReplaceExisting);
        {
            // The stream must be closed before the container writer reopens the
            // file to splice in the metadata block.
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.ReadWrite);

            var encoder = await BitmapEncoder.CreateAsync(container, stream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                lower is "jpeg" or "jpg" ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Straight,
                (uint)image.Width,
                (uint)image.Height,
                DpiOr96(metadata?.DpiX),
                DpiOr96(metadata?.DpiY),
                image.Pixels);

            var properties = new BitmapPropertySet();
            if (lower is "jpeg" or "jpg")
            {
                properties["ImageQuality"] = new BitmapTypedValue(
                    (float)Math.Clamp(quality, 0.0, 1.0), PropertyType.Single);
            }
            if (!stripPrivacyMetadata && carriesExif && metadata is not null)
            {
                foreach (var (key, value) in metadata.Properties)
                {
                    if (ToTypedValue(value) is { } typed)
                    {
                        properties[key] = typed;
                    }
                }
            }
            if (properties.Count > 0)
            {
                // One call, not one per key: a second call replaces the values of
                // the same metadata schema, which would silently drop the keys set
                // by the first. The allowlist is exactly the set the headless test
                // proves a JPEG and a TIFF keep.
                await encoder.BitmapProperties.SetPropertiesAsync(properties);
            }

            await encoder.FlushAsync();
        }

        CarryBlocks(full, lower, metadata, stripPrivacyMetadata,
                    image.Width, image.Height);
    }

    /// <summary>
    /// Splices the colour profile and, unless the source is being stripped, the
    /// source EXIF block, XMP packet and IPTC resource into a finished file. The
    /// EXIF block is described with the exported frame's size, so the carried
    /// tags name the pixels that were actually written. The profile is not
    /// privacy metadata: the pixels are sRGB whether or not the source's
    /// identity is kept, so the file always declares the space it was written
    /// in. IPTC has a container only in JPEG, so a PNG export drops it. A TIFF
    /// carries only the profile: its kept source keys already travelled through
    /// the WinRT property writer, so the finished file just gains the ICC tag.
    /// </summary>
    private static void CarryBlocks(string path, string format, ImageMetadata? metadata,
                                    bool stripPrivacyMetadata, int width, int height)
    {
        if (format is "tiff" or "tif")
        {
            MetadataCarry.WriteTiffIcc(path, SrgbProfile.Bytes);
            return;
        }
        if (format is not ("png" or "jpeg" or "jpg"))
        {
            return;
        }
        var carries = !stripPrivacyMetadata && metadata is not null;
        var exif = carries && metadata!.ExifTiff is { } tiff
            ? MetadataCarry.NormalizeExif(tiff, width, height)
            : null;
        var xmp = carries && metadata!.Xmp is { } packet ? MetadataCarry.NormalizeXmp(packet) : null;
        var iptc = carries && metadata!.Iptc is { Length: > 0 } resource ? resource : null;
        if (format == "png")
        {
            MetadataCarry.WritePng(path, exif, xmp, SrgbProfile.Bytes);
        }
        else
        {
            MetadataCarry.WriteJpeg(path, exif, xmp, SrgbProfile.Bytes, iptc);
        }
    }

    public async Task Encode16Async(PixelBuffer16 image, string path, string format,
                                    ImageMetadata? metadata = null,
                                    bool stripPrivacyMetadata = true)
    {
        var lower = format.ToLowerInvariant();
        var container = lower switch
        {
            "png" => BitmapEncoder.PngEncoderId,
            "tiff" or "tif" => BitmapEncoder.TiffEncoderId,
            _ => throw new NotSupportedException(
                $"a 16-bit export cannot be written as '{format}'"),
        };

        var full = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(full)
            ?? throw new InvalidOperationException("the destination has no directory");
        var folder = await StorageFolder.GetFolderFromPathAsync(directory);
        var file = await folder.CreateFileAsync(Path.GetFileName(full),
                                                CreationCollisionOption.ReplaceExisting);
        {
            using IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.ReadWrite);

            var encoder = await BitmapEncoder.CreateAsync(container, stream);
            var bytes = new byte[image.Pixels.Length * 2];
            System.Buffer.BlockCopy(image.Pixels, 0, bytes, 0, bytes.Length);
            encoder.SetPixelData(
                BitmapPixelFormat.Rgba16,
                BitmapAlphaMode.Straight,
                (uint)image.Width,
                (uint)image.Height,
                DpiOr96(metadata?.DpiX),
                DpiOr96(metadata?.DpiY),
                bytes);

            var properties = new BitmapPropertySet();
            if (!stripPrivacyMetadata && metadata is not null)
            {
                foreach (var (key, value) in metadata.Properties)
                {
                    if (ToTypedValue(value) is { } typed)
                    {
                        properties[key] = typed;
                    }
                }
            }
            if (properties.Count > 0)
            {
                await encoder.BitmapProperties.SetPropertiesAsync(properties);
            }

            await encoder.FlushAsync();
        }

        CarryBlocks(full, lower, metadata, stripPrivacyMetadata,
                    image.Width, image.Height);
    }

    private static double DpiOr96(double? value) =>
        value is { } dpi && dpi >= 1 && dpi <= 100000 ? dpi : 96;

    /// <summary>
    /// The WinRT encoder takes a typed value, and the source only hands back the
    /// boxed CLR value, so the property type is inferred from the type the
    /// decoder produced.
    /// </summary>
    private static BitmapTypedValue? ToTypedValue(object value) => value switch
    {
        string text => new BitmapTypedValue(text, PropertyType.String),
        double number => new BitmapTypedValue(number, PropertyType.Double),
        float number => new BitmapTypedValue(number, PropertyType.Single),
        ushort number => new BitmapTypedValue(number, PropertyType.UInt16),
        uint number => new BitmapTypedValue(number, PropertyType.UInt32),
        byte number => new BitmapTypedValue(number, PropertyType.UInt8),
        bool flag => new BitmapTypedValue(flag, PropertyType.Boolean),
        DateTime date => new BitmapTypedValue(date, PropertyType.DateTime),
        double[] numbers => new BitmapTypedValue(numbers, PropertyType.DoubleArray),
        string[] texts => new BitmapTypedValue(texts, PropertyType.StringArray),
        _ => null,
    };
}
