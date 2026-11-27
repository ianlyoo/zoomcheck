using System.Buffers.Binary;

namespace ZoomCheck.Vision.Frames;

/// <summary>Reads the media type and pixel size from a PNG or JPEG header without decoding pixels.</summary>
public static class ImageHeader
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static bool TryRead(ReadOnlySpan<byte> data, out string mediaType, out int width, out int height)
    {
        mediaType = string.Empty;
        width = height = 0;
        if (data.Length >= 24 && data[..8].SequenceEqual(PngSignature) && data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            width = BinaryPrimitives.ReadInt32BigEndian(data.Slice(16, 4));
            height = BinaryPrimitives.ReadInt32BigEndian(data.Slice(20, 4));
            mediaType = "image/png";
            return width > 0 && height > 0;
        }

        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            var offset = 2;
            while (offset + 9 < data.Length)
            {
                if (data[offset] != 0xFF)
                {
                    return false;
                }

                var marker = data[offset + 1];
                var length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 2, 2));
                var isStartOfFrame = marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;
                if (isStartOfFrame)
                {
                    height = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 5, 2));
                    width = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 7, 2));
                    mediaType = "image/jpeg";
                    return width > 0 && height > 0;
                }

                offset += 2 + length;
            }
        }

        return false;
    }
}
