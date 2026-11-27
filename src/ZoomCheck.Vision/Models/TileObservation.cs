namespace ZoomCheck.Vision.Models;

/// <summary>What the model reported for one gallery tile.</summary>
/// <param name="NameText">The tile's name label as read (OCR); empty when unreadable.</param>
public sealed record TileObservation(int Index, int? Row, int? Column, string NameText, string Label, double Confidence);

/// <summary>The outcome of reading one frame. <see cref="Error"/> set means nothing in it may be trusted.</summary>
public sealed record FrameReading(IReadOnlyList<TileObservation> Tiles, string? Error)
{
    public static FrameReading Failed(string error) => new([], error);
}
