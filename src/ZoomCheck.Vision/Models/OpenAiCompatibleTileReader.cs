using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using ZoomCheck.Vision.Frames;

namespace ZoomCheck.Vision.Models;

/// <summary>
/// Calls <c>{base}/chat/completions</c> on any OpenAI-compatible vision endpoint with the frame
/// as a data URI and parses the JSON reply strictly.
/// </summary>
public sealed class OpenAiCompatibleTileReader(HttpClient http, VisionEndpoint endpoint, string? apiKey, bool jsonMode) : ITileReader
{
    public string Model => endpoint.Model;

    public async Task<FrameReading> ReadAsync(VisionFrame frame, IReadOnlyList<VisionLabel> labels, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["model"] = endpoint.Model,
            ["temperature"] = 0,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = VisionPrompts.ReaderSystem(labels) },
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = VisionPrompts.ReaderUser },
                        new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = frame.ToDataUri() } },
                    },
                },
            },
        };
        if (jsonMode)
        {
            body["response_format"] = new JsonObject { ["type"] = "json_object" };
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(endpoint.BaseUrl, "chat/completions"))
        {
            Content = JsonContent.Create(body),
        };
        if (apiKey is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        string content;
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return FrameReading.Failed($"reader returned HTTP {(int)response.StatusCode}");
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
            content = json.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? string.Empty;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return FrameReading.Failed("reader timed out");
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or KeyNotFoundException
                                       or InvalidOperationException or IndexOutOfRangeException)
        {
            return FrameReading.Failed(ex is HttpRequestException ? "reader unreachable" : "malformed reader response");
        }

        return VisionReplyParser.Parse(content, labels);
    }
}
