using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZoomCheck.Vision.Models;

/// <summary>
/// Strict parser for the reader model's reply. Anything malformed fails the whole frame, so a
/// garbled reply can never produce an advisory; unknown states become <c>unreadable</c>.
/// </summary>
public static class VisionReplyParser
{
    public const int MaxTiles = 100;
    public const int MaxNameLength = 128;
    private static readonly Regex Fence = new(@"^```(?:json)?\s*(?<body>[\s\S]*?)\s*```$", RegexOptions.CultureInvariant);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.CultureInvariant);

    public static FrameReading Parse(string? content, IReadOnlyList<VisionLabel> labels)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return FrameReading.Failed("empty model reply");
        }

        var text = content.Trim();
        var fenced = Fence.Match(text);
        if (fenced.Success)
        {
            text = fenced.Groups["body"].Value;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return FrameReading.Failed("malformed model reply");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("tiles", out var tiles)
                || tiles.ValueKind != JsonValueKind.Array)
            {
                return FrameReading.Failed("malformed model reply");
            }
            if (tiles.GetArrayLength() > MaxTiles)
            {
                return FrameReading.Failed($"model reported more than {MaxTiles} tiles");
            }

            var known = labels.Select(label => label.Id).ToHashSet(StringComparer.Ordinal);
            var result = new List<TileObservation>(tiles.GetArrayLength());
            foreach (var tile in tiles.EnumerateArray())
            {
                if (tile.ValueKind != JsonValueKind.Object)
                {
                    return FrameReading.Failed("malformed model reply");
                }

                var name = ReadString(tile, "name");
                name = Whitespace.Replace(name, " ").Trim();
                if (name.Length > MaxNameLength)
                {
                    name = name[..MaxNameLength];
                }

                var state = ReadString(tile, "state").Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
                var hasConfidence = tile.TryGetProperty("confidence", out var value) && value.ValueKind == JsonValueKind.Number;
                var confidence = hasConfidence ? value.GetDouble() : 0;
                if (!known.Contains(state) || !hasConfidence || confidence < 0 || confidence > 1)
                {
                    state = VisionLabel.Unreadable;
                    confidence = 0;
                }

                result.Add(new TileObservation(result.Count, ReadInt(tile, "row"), ReadInt(tile, "column"), name, state, confidence));
            }

            return new FrameReading(result, null);
        }
    }

    private static string ReadString(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static int? ReadInt(JsonElement element, string property)
        => element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number) && number is > 0 and < 100
            ? number
            : null;
}
