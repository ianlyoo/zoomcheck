using ZoomCheck.Vision.Frames;

namespace ZoomCheck.Vision.Models;

/// <summary>Reads tiles (name label OCR, and a state when the reader also classifies).</summary>
public interface ITileReader
{
    string Model { get; }

    /// <summary>Never throws for model or network failures; returns <see cref="FrameReading.Failed"/>.</summary>
    Task<FrameReading> ReadAsync(VisionFrame frame, IReadOnlyList<VisionLabel> labels, CancellationToken cancellationToken);
}

/// <summary>Assigns a state to tiles that a reader already found.</summary>
public interface ITileClassifier
{
    string Model { get; }

    /// <summary>Never throws for model or network failures; returns <see cref="FrameReading.Failed"/>.</summary>
    Task<FrameReading> ClassifyAsync(VisionFrame frame, IReadOnlyList<TileObservation> tiles, IReadOnlyList<VisionLabel> labels, CancellationToken cancellationToken);
}
