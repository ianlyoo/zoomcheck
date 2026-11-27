namespace ZoomCheck.Vision.Frames;

/// <summary>Where frames come from: an image folder or a region of the operator's own screen.</summary>
public interface IFrameSource
{
    /// <summary><c>folder</c> or <c>screen</c>.</summary>
    string Kind { get; }

    /// <summary>Short operator-facing description, e.g. <c>C:\frames · 6 images</c>.</summary>
    string Label { get; }

    /// <exception cref="FrameSourceException">The source cannot produce a frame.</exception>
    Task<VisionFrame> CaptureAsync(CancellationToken cancellationToken);
}

public sealed class FrameSourceException(string message, Exception? inner = null) : Exception(message, inner);
