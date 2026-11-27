using System.Security.Cryptography;

namespace ZoomCheck.Vision.Frames;

/// <summary>
/// One captured image, held in memory only. The session calls <see cref="Discard"/> as soon
/// as the model has answered, which zeroes the pixels; no frame is ever written to disk.
/// </summary>
public sealed class VisionFrame
{
    private readonly byte[] _data;

    public VisionFrame(byte[] data, string mediaType, int width, int height, DateTimeOffset capturedAt)
    {
        _data = data;
        MediaType = mediaType;
        Width = width;
        Height = height;
        CapturedAt = capturedAt;
    }

    public string MediaType { get; }
    public int Width { get; }
    public int Height { get; }
    public DateTimeOffset CapturedAt { get; }
    public bool IsDiscarded { get; private set; }

    public ReadOnlySpan<byte> Data => IsDiscarded
        ? throw new ObjectDisposedException(nameof(VisionFrame), "The frame was discarded after classification.")
        : _data;

    public string ToDataUri() => $"data:{MediaType};base64,{Convert.ToBase64String(Data)}";

    public void Discard()
    {
        CryptographicOperations.ZeroMemory(_data);
        IsDiscarded = true;
    }
}
