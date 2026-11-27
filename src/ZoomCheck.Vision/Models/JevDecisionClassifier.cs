using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZoomCheck.Vision.Frames;

namespace ZoomCheck.Vision.Models;

/// <summary>
/// Classifies tiles with a System One decision model such as Jev on OpenCode Zen
/// (<c>{base}/systemone</c>): the frame is the state and each tile is one typed
/// <c>choice</c> question whose answer carries a probability. <c>unreadable</c> is never offered
/// as a choice; a missing or failed answer becomes <c>unreadable</c>.
/// </summary>
public sealed class JevDecisionClassifier(HttpClient http, VisionEndpoint endpoint, string? apiKey, int batchSize) : ITileClassifier
{
    public string Model => endpoint.Model;

    public async Task<FrameReading> ClassifyAsync(
        VisionFrame frame,
        IReadOnlyList<TileObservation> tiles,
        IReadOnlyList<VisionLabel> labels,
        CancellationToken cancellationToken)
    {
        var choices = labels.Where(label => label.Id != VisionLabel.Unreadable).ToArray();
        var classified = new List<TileObservation>(tiles.Count);
        foreach (var batch in tiles.Chunk(Math.Clamp(batchSize, 1, 50)))
        {
            var questions = new JsonObject();
            foreach (var tile in batch)
            {
                var criteria = new JsonObject();
                foreach (var label in choices)
                {
                    criteria[label.Id] = label.Description;
                }
                questions[QuestionId(tile)] = new JsonObject
                {
                    ["type"] = "choice",
                    ["instructions"] = VisionPrompts.ClassifierQuestion(tile),
                    ["criteria"] = criteria,
                };
            }

            var body = new JsonObject
            {
                ["model"] = endpoint.Model,
                ["state"] = new JsonArray
                {
                    new JsonObject { ["type"] = "text", ["text"] = VisionPrompts.ClassifierState },
                    new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = frame.ToDataUri() } },
                },
                ["questions"] = questions,
            };

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUrl, "systemone"))
            {
                Content = JsonContent.Create(body),
            };
            if (apiKey is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
            }

            try
            {
                using var response = await http.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    return FrameReading.Failed($"classifier returned HTTP {(int)response.StatusCode}");
                }

                using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
                if (!json.RootElement.TryGetProperty("answers", out var answers) || answers.ValueKind != JsonValueKind.Object)
                {
                    return FrameReading.Failed("malformed classifier response");
                }

                foreach (var tile in batch)
                {
                    classified.Add(ReadAnswer(tile, answers, choices));
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return FrameReading.Failed("classifier timed out");
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or InvalidOperationException)
            {
                return FrameReading.Failed(ex is HttpRequestException ? "classifier unreachable" : "malformed classifier response");
            }
        }

        return new FrameReading(classified, null);
    }

    private static string QuestionId(TileObservation tile) => $"tile_{tile.Index + 1}";

    private static TileObservation ReadAnswer(TileObservation tile, JsonElement answers, IReadOnlyList<VisionLabel> choices)
    {
        if (answers.TryGetProperty(QuestionId(tile), out var answer)
            && answer.ValueKind == JsonValueKind.Object
            && answer.TryGetProperty("choice", out var choice) && choice.ValueKind == JsonValueKind.String
            && answer.TryGetProperty("confidence", out var confidence) && confidence.ValueKind == JsonValueKind.Number
            && choices.Any(label => label.Id == choice.GetString()))
        {
            var probability = confidence.GetDouble();
            if (probability is >= 0 and <= 1)
            {
                return tile with { Label = choice.GetString()!, Confidence = probability };
            }
        }

        return tile with { Label = VisionLabel.Unreadable, Confidence = 0 };
    }
}
