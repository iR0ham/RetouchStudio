using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace RetouchStudio.AI;

/// <summary>
/// A minimal PNG reader and writer for 8-bit, non-interlaced images built from
/// the BCL alone (DeflateStream plus zlib/CRC wrappers).
///
/// This lives here rather than in RetouchStudio.Imaging because that codec is
/// WinRT-bound (net10.0-windows10.0.19041) and cannot be referenced from the
/// plain net10.0 AI library without changing target frameworks and adding new
/// members to the worker publish, which the payload rules forbid; the core
/// library ships no PNG implementation at all. No NuGet package is added.
/// Unsupported shapes (interlaced, 16-bit, palette) are rejected with
/// InvalidDataException instead of being decoded wrongly.
/// </summary>
public static class PngCodec
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private static readonly byte[] IhdrType = Encoding.ASCII.GetBytes("IHDR");
    private static readonly byte[] IdatType = Encoding.ASCII.GetBytes("IDAT");
    private static readonly byte[] IendType = Encoding.ASCII.GetBytes("IEND");
    private const long MaxChunkBytes = 128L * 1024 * 1024;

    /// <summary>
    /// The decoded ceiling the inflate is bounded by, mirroring
    /// <see cref="MaxChunkBytes"/> on the compressed side. Every legitimate
    /// input in this product is far below it: the F01 fixture decodes to
    /// 512x512 RGBA = 1,050,624 raw bytes, the worker's own output is at most
    /// 2048x2048 RGB ≈ 12.6 MB, and the largest upscale input the executor
    /// accepts (40M output pixels ÷ 16) is 2.5M px ≈ 10.5 MB raw. A stream
    /// that would decode past this ceiling is a bomb, not an image.
    /// </summary>
    private const long MaxDecodedBytes = 128L * 1024 * 1024;

    /// <summary>A decoded 8-bit image normalised to row-major RGB bytes.</summary>
    public readonly struct RgbImage
    {
        public RgbImage(int width, int height, byte[] rgb)
        {
            Width = width;
            Height = height;
            Rgb = rgb;
        }

        public int Width { get; }
        public int Height { get; }
        /// <summary>width*height*3 bytes; alpha channels are dropped.</summary>
        public byte[] Rgb { get; }
    }

    public static RgbImage DecodeFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Decode(stream);
    }

    public static RgbImage Decode(Stream stream)
    {
        var head = new byte[8];
        stream.ReadExactly(head);
        if (!head.AsSpan().SequenceEqual(Signature))
            throw new InvalidDataException("not a PNG file");

        var prefix = new byte[8];
        var crcBuffer = new byte[4];
        var compressed = new MemoryStream();
        int width = 0, height = 0, channels = 0, colorType = -1;
        var sawHeader = false;
        var ended = false;

        while (!ended)
        {
            stream.ReadExactly(prefix);
            var length = BinaryPrimitives.ReadUInt32BigEndian(prefix);
            if (length > MaxChunkBytes)
                throw new InvalidDataException("a PNG chunk is too large");
            var type = prefix.AsSpan(4, 8 - 4).ToArray();
            var data = new byte[length];
            stream.ReadExactly(data);
            stream.ReadExactly(crcBuffer);
            if (BinaryPrimitives.ReadUInt32BigEndian(crcBuffer) != Crc32(type, data))
                throw new InvalidDataException("a PNG chunk failed its CRC check");

            if (type.SequenceEqual(IhdrType))
            {
                if (sawHeader || length != 13 || data[10] != 0 || data[11] != 0)
                    throw new InvalidDataException("the PNG header is invalid");
                if (data[12] != 0)
                    throw new InvalidDataException("interlaced PNG files are not supported");
                if (data[8] != 8)
                    throw new InvalidDataException("only 8-bit PNG files are supported");
                colorType = data[9];
                channels = colorType switch
                {
                    0 => 1, 2 => 3, 4 => 2, 6 => 4,
                    3 => throw new InvalidDataException("palette PNG files are not supported"),
                    _ => throw new InvalidDataException("unknown PNG color type"),
                };
                width = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(0, 4));
                height = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4, 4));
                if (width <= 0 || height <= 0)
                    throw new InvalidDataException("the PNG size is invalid");
                sawHeader = true;
            }
            else if (type.SequenceEqual(IdatType))
            {
                if (!sawHeader) throw new InvalidDataException("IDAT before IHDR");
                compressed.Write(data);
            }
            else if (type.SequenceEqual(IendType))
            {
                ended = true;
            }
        }

        if (!sawHeader) throw new InvalidDataException("the PNG file has no header");
        return Unfilter(Inflate(compressed, width, height, channels), width, height,
            channels, colorType);
    }

    private static byte[] Inflate(MemoryStream compressed, int width, int height,
        int channels)
    {
        var bytes = compressed.ToArray();
        if (bytes.Length < 2 || (bytes[0] & 0x0F) != 8)
            throw new InvalidDataException("the PNG data stream is not zlib");
        // The decoded size is computed and bounded BEFORE a single byte is
        // inflated (MINOR-1). width*channels overflows int for hostile widths
        // (0x40000000 x 4), so stride and expected length are long
        // arithmetic; anything past the documented decoded ceiling is refused
        // as wrong-sized input instead of being expanded into memory.
        long stride = (long)width * channels;
        long expected = (long)height * (stride + 1L);
        if (stride > int.MaxValue || expected > MaxDecodedBytes)
            throw new InvalidDataException("the PNG data stream is the wrong size");
        var data = new byte[expected];
        var produced = 0L;
        var buffer = new byte[64 * 1024];
        using (var deflate = new DeflateStream(
                   new MemoryStream(bytes, 2, bytes.Length - 2, writable: false),
                   CompressionMode.Decompress))
        {
            // Stream-decompress through a fixed buffer into the pre-sized
            // output, counting every produced byte: an IDAT that inflates far
            // beyond the declared size throws mid-stream, long before the
            // expansion could finish (the old unbounded CopyTo expanded it).
            int read;
            while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0)
            {
                produced += read;
                if (produced > expected)
                    throw new InvalidDataException(
                        "the PNG data stream is the wrong size");
                buffer.AsSpan(0, read).CopyTo(data.AsSpan((int)(produced - read),
                    read));
            }
        }
        if (produced != expected)
            throw new InvalidDataException("the PNG data stream is the wrong size");
        return data;
    }

    private static RgbImage Unfilter(byte[] data, int width, int height, int channels,
        int colorType)
    {
        var stride = width * channels;
        var image = new byte[height * stride];
        for (var y = 0; y < height; y++)
        {
            var rowStart = y * (stride + 1);
            var filter = data[rowStart];
            var row = image.AsSpan(y * stride, stride);
            for (var x = 0; x < stride; x++)
            {
                var value = data[rowStart + 1 + x];
                int left = x >= channels ? row[x - channels] : 0;
                int up = y > 0 ? image[(y - 1) * stride + x] : 0;
                int upLeft = y > 0 && x >= channels
                    ? image[(y - 1) * stride + x - channels] : 0;
                row[x] = filter switch
                {
                    0 => value,
                    1 => (byte)(value + left),
                    2 => (byte)(value + up),
                    3 => (byte)(value + ((left + up) >> 1)),
                    4 => (byte)(value + Paeth(left, up, upLeft)),
                    _ => throw new InvalidDataException("an unknown PNG row filter"),
                };
            }
        }

        var rgb = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var from = (y * width + x) * channels;
                var to = (y * width + x) * 3;
                switch (colorType)
                {
                    case 2:
                        rgb[to] = image[from];
                        rgb[to + 1] = image[from + 1];
                        rgb[to + 2] = image[from + 2];
                        break;
                    case 6:
                        rgb[to] = image[from];
                        rgb[to + 1] = image[from + 1];
                        rgb[to + 2] = image[from + 2];
                        break;
                    case 0:
                        rgb[to] = rgb[to + 1] = rgb[to + 2] = image[from];
                        break;
                    case 4:
                        rgb[to] = rgb[to + 1] = rgb[to + 2] = image[from];
                        break;
                }
            }
        }
        return new RgbImage(width, height, rgb);
    }

    private static int Paeth(int left, int up, int upLeft)
    {
        var p = left + up - upLeft;
        var pa = Math.Abs(p - left);
        var pb = Math.Abs(p - up);
        var pc = Math.Abs(p - upLeft);
        return pa <= pb && pa <= pc ? left : pb <= pc ? up : upLeft;
    }

    /// <summary>
    /// Writes an 8-bit truecolor PNG with filter 0 on every row. The container
    /// is deterministic for the same pixels on the same .NET build.
    /// </summary>
    public static void EncodeRgbFile(string path, int width, int height, byte[] rgb)
    {
        if (rgb.LongLength != (long)width * height * 3L)
            throw new ArgumentException("the pixel buffer does not match the size",
                nameof(rgb));
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.None);
        file.Write(Signature);
        var header = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4, 4), (uint)height);
        header[8] = 8;   // bit depth
        header[9] = 2;   // color type: truecolor RGB
        WriteChunk(file, IhdrType, header);

        var stride = width * 3;
        var raw = new byte[height * (stride + 1L)];
        for (var y = 0; y < height; y++)
        {
            // raw[y * (stride+1)] stays 0: every row uses filter type None.
            System.Array.Copy(rgb, y * stride, raw, y * (stride + 1L) + 1, stride);
        }
        WriteChunk(file, IdatType, Zlib(raw));
        WriteChunk(file, IendType, System.Array.Empty<byte>());
        static void WriteChunk(Stream stream, byte[] type, byte[] payload)
        {
            Span<byte> length = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(length, (uint)payload.Length);
            stream.Write(length);
            stream.Write(type);
            stream.Write(payload);
            BinaryPrimitives.WriteUInt32BigEndian(length, Crc32(type, payload));
            stream.Write(length);
        }
    }

    private static byte[] Zlib(byte[] data)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(0x78);
        ms.WriteByte(0x9C);
        using (var deflate = new DeflateStream(ms, CompressionLevel.Optimal,
                   leaveOpen: true))
        {
            deflate.Write(data);
        }
        Span<byte> adler = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(adler, Adler32(data));
        ms.Write(adler);
        return ms.ToArray();
    }

    private static uint Adler32(byte[] data)
    {
        uint a = 1, b = 0;
        foreach (var value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }
        return (b << 16) | a;
    }

    private static readonly uint[] CrcTable = BuildCrcTable();

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) != 0 ? 0xEDB88320u ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }

    private static uint Crc32(byte[] type, byte[] data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in type) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}
