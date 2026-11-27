using System.Text;

namespace ZoomCheck.Vision.Models;

/// <summary>Prompt text sent to models; the version is written to every audit row.</summary>
public static class VisionPrompts
{
    public const string Version = "vision-v1";

    public static string ReaderSystem(IReadOnlyList<VisionLabel> labels)
    {
        var builder = new StringBuilder();
        builder.AppendLine("You read screenshots of a video-meeting gallery for a class attendance assistant.");
        builder.AppendLine("For every participant tile, report the text of the tile's name label exactly as printed, and the tile's visible state.");
        builder.AppendLine("Use only what is visible. Never identify or describe anyone from their face or appearance. Do not judge emotion, attention, engagement or tiredness.");
        builder.AppendLine("States:");
        foreach (var label in labels)
        {
            builder.Append("- ").Append(label.Id).Append(": ").AppendLine(label.Description);
        }
        builder.AppendLine("Reply with JSON only, no prose:");
        builder.Append("{\"tiles\":[{\"row\":1,\"column\":1,\"name\":\"<label text, empty if unreadable>\",\"state\":\"<")
            .Append(string.Join('|', labels.Select(label => label.Id)))
            .AppendLine(">\",\"confidence\":0.0}]}");
        builder.Append("Rows and columns start at 1 from the top-left. confidence is your probability (0 to 1) that the state is right.");
        return builder.ToString();
    }

    public const string ReaderUser = "Read every tile in this gallery screenshot.";

    public const string ClassifierState =
        "A screenshot of a video-meeting gallery. Each tile shows one participant's live video or a name card, with the participant's name label in a corner.";

    public static string ClassifierQuestion(TileObservation tile)
    {
        var position = tile.Row is { } row && tile.Column is { } column
            ? $"the gallery tile in row {row}, column {column}"
            : $"gallery tile number {tile.Index + 1} counting left to right, top to bottom";
        var name = string.IsNullOrWhiteSpace(tile.NameText) ? string.Empty : $" whose name label reads \"{tile.NameText}\"";
        return $"Look only at {position}{name}. Which state applies to that tile? Judge only what is visible.";
    }
}
