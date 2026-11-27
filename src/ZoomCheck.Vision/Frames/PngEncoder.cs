using System.Buffers.Binary;
using System.IO.Compression;

namespace ZoomCheck.Vision.Frames;

/// <summary>
/// Minimal PNG writer for captured screen pixels (8-bit RGB, Sub filter, zlib). It keeps the
/// screen source free of imaging dependencies and never touches the file system.
/// </summary>
public static class PngEncoder
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    /// <param name="bgra">Top-down rows of 32-bit BGRA pixels.</param>
    public static byte[] EncodeBgra(int width, int height, ReadOnlySpan<byte> bgra, int stride)
    {
        if (width <= 0 || height <= 0 || stride < width * 4 || bgra.Length < stride * (height - 1) + width * 4)
        {
            throw new ArgumentException("Pixel buffer does not match the requested size.");
        }

        var rowBytes = width * 3;
        var raw = new byte[(rowBytes + 1) * height];
        for (var y = 0; y < height; y++)
        {
            var source = bgra.Slice(y * stride, width * 4);
            var target = raw.AsSpan(y * (rowBytes + 1), rowBytes + 1);
            target[0] = 1; // Sub filter: each byte minus the same channel of the pixel to its left.
            for (var x = 0; x < width; x++)
            {
                var r = source[x * 4 + 2];
                var g = source[x * 4 + 1];
                var b = source[x * 4];
                var o = 1 + x * 3;
                if (x == 0)
                {
                    target[o] = r; target[o + 1] = g; target[o + 2] = b;
                }
                else
                {
                    target[o] = (byte)(r - source[(x - 1) * 4 + 2]);
                    target[o + 1] = (byte)(g - source[(x - 1) * 4 + 1]);
                    target[o + 2] = (byte)(b - source[(x - 1) * 4]);
                }
            }
        }

        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(raw);
        }

        using var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;  // bit depth
        header[9] = 2;  // colour type: truecolour RGB
        header[10] = 0; // deflate
        header[11] = 0; // adaptive filtering
        header[12] = 0; // no interlace
        WriteChunk(png, "IHDR"u8, header);
        WriteChunk(png, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        WriteChunk(png, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return png.ToArray();
    }

    internal static uint Crc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in type) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    private static void WriteChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        stream.Write(number);
        stream.Write(type);
        stream.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc32(type, data));
        stream.Write(number);
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (var n = 0u; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }
            table[n] = c;
        }
        return table;
    }
}
