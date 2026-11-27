using System.Net;
using System.Text.Json;
using ZoomCheck.Vision.Models;

namespace ZoomCheck.Vision.Tests;

public sealed class ModelAdapterTests
{
    private static VisionEndpoint Endpoint(string url, string model)
    {
        Assert.True(VisionEndpoint.TryCreate(url, model, out var endpoint, out _));
        return endpoint!;
    }

    private static string ChatReply(string content)
        => JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content } } } });

    [Fact]
    public async Task Reader_posts_the_frame_as_a_data_uri_to_chat_completions_and_parses_the_reply()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(ChatReply(
            """{"tiles":[{"row":1,"column":1,"name":"윤태오","state":"camera_off","confidence":0.9}]}""")));
        var reader = new OpenAiCompatibleTileReader(new HttpClient(handler), Endpoint("https://models.example/v1", "vision-x"), "test-key-1", jsonMode: true);

        var reading = await reader.ReadAsync(TestImages.Frame(), VisionLabel.Defaults, default);

        Assert.Null(reading.Error);
        Assert.Equal("윤태오", reading.Tiles.Single().NameText);
        var (request, body) = handler.Calls.Single();
        Assert.Equal("https://models.example/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer test-key-1", request.Headers.Authorization!.ToString());
        using var json = JsonDocument.Parse(body);
        Assert.Equal("vision-x", json.RootElement.GetProperty("model").GetString());
        Assert.Equal("json_object", json.RootElement.GetProperty("response_format").GetProperty("type").GetString());
        var parts = json.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.StartsWith("data:image/png;base64,", parts[1].GetProperty("image_url").GetProperty("url").GetString());
        var system = json.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("Never identify", system);
        Assert.Contains("camera_off", system);
    }

    [Fact]
    public async Task Reader_sends_no_authorization_without_a_key_and_can_skip_json_mode()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json(ChatReply("{\"tiles\":[]}")));
        var reader = new OpenAiCompatibleTileReader(new HttpClient(handler), Endpoint("http://127.0.0.1:11434/v1", "qwen-vl"), null, jsonMode: false);

        await reader.ReadAsync(TestImages.Frame(), VisionLabel.Defaults, default);

        Assert.Null(handler.Calls.Single().Request.Headers.Authorization);
        Assert.DoesNotContain("response_format", handler.Calls.Single().Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}", "reader returned HTTP 500")]
    [InlineData(HttpStatusCode.TooManyRequests, "{}", "reader returned HTTP 429")]
    [InlineData(HttpStatusCode.OK, "not json", "malformed reader response")]
    [InlineData(HttpStatusCode.OK, "{\"choices\":[]}", "malformed reader response")]
    public async Task Reader_failures_become_a_failed_frame_not_an_exception(HttpStatusCode status, string body, string error)
    {
        var reader = new OpenAiCompatibleTileReader(new HttpClient(new StubHandler((_, _) => StubHandler.Json(body, status))),
            Endpoint("https://models.example/v1", "m"), null, true);
        var reading = await reader.ReadAsync(TestImages.Frame(), VisionLabel.Defaults, default);
        Assert.Equal(error, reading.Error);
        Assert.Empty(reading.Tiles);
    }

    [Fact]
    public async Task Reader_timeout_and_network_errors_become_failed_frames()
    {
        var slow = new OpenAiCompatibleTileReader(
            new HttpClient(new StubHandler((_, _) => throw new TaskCanceledException("timeout"))), Endpoint("https://m.example/v1", "m"), null, true);
        var down = new OpenAiCompatibleTileReader(
            new HttpClient(new StubHandler((_, _) => throw new HttpRequestException("refused"))), Endpoint("https://m.example/v1", "m"), null, true);

        Assert.Equal("reader timed out", (await slow.ReadAsync(TestImages.Frame(), VisionLabel.Defaults, default)).Error);
        Assert.Equal("reader unreachable", (await down.ReadAsync(TestImages.Frame(), VisionLabel.Defaults, default)).Error);
    }

    [Fact]
    public async Task Jev_asks_one_typed_choice_question_per_tile_and_maps_answers()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("""
            {"model":"jev-1.13-free","answers":{
              "tile_1":{"type":"choice","choice":"camera_off","confidence":0.93,"probabilities":{"present":0.05,"away":0.02,"camera_off":0.93}},
              "tile_2":{"type":"choice","choice":"present","confidence":0.99}}}
            """));
        var classifier = new JevDecisionClassifier(new HttpClient(handler), Endpoint("https://opencode.ai/inference/systemone/v1", "jev-1.13-free"), null, 24);
        var tiles = new[] { Tiles.Of("윤태오", VisionLabel.Unreadable, 0, 0), Tiles.Of("Alex Kim", VisionLabel.Unreadable, 0, 1), Tiles.Of("", VisionLabel.Unreadable, 0, 2) };

        var reading = await classifier.ClassifyAsync(TestImages.Frame(), tiles, VisionLabel.Defaults, default);

        Assert.Null(reading.Error);
        Assert.Equal(("camera_off", 0.93), (reading.Tiles[0].Label, reading.Tiles[0].Confidence));
        Assert.Equal("present", reading.Tiles[1].Label);
        Assert.Equal((VisionLabel.Unreadable, 0.0), (reading.Tiles[2].Label, reading.Tiles[2].Confidence));
        var (request, body) = handler.Calls.Single();
        Assert.Equal("https://opencode.ai/inference/systemone/v1/systemone", request.RequestUri!.ToString());
        using var json = JsonDocument.Parse(body);
        Assert.StartsWith("data:image/png;base64,", json.RootElement.GetProperty("state")[1].GetProperty("image_url").GetProperty("url").GetString());
        var question = json.RootElement.GetProperty("questions").GetProperty("tile_1");
        Assert.Equal("choice", question.GetProperty("type").GetString());
        Assert.Contains("윤태오", question.GetProperty("instructions").GetString());
        var criteria = question.GetProperty("criteria").EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(["present", "away", "camera_off"], criteria);
    }

    [Fact]
    public async Task Jev_splits_large_galleries_into_batches()
    {
        var handler = new StubHandler((_, body) =>
        {
            using var json = JsonDocument.Parse(body);
            var answers = json.RootElement.GetProperty("questions").EnumerateObject()
                .ToDictionary(p => p.Name, _ => new { type = "choice", choice = "present", confidence = 0.9 });
            return StubHandler.Json(JsonSerializer.Serialize(new { answers }));
        });
        var classifier = new JevDecisionClassifier(new HttpClient(handler), Endpoint("https://opencode.ai/inference/systemone/v1", "jev"), null, 10);
        var tiles = Enumerable.Range(0, 25).Select(i => Tiles.Of($"P{i}", VisionLabel.Unreadable, 0, i)).ToArray();

        var reading = await classifier.ClassifyAsync(TestImages.Frame(), tiles, VisionLabel.Defaults, default);

        Assert.Equal(3, handler.Calls.Count);
        Assert.Equal(25, reading.Tiles.Count(tile => tile.Label == "present"));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, "{}", "classifier returned HTTP 502")]
    [InlineData(HttpStatusCode.OK, "{\"detail\":\"Invalid image dimensions.\"}", "malformed classifier response")]
    [InlineData(HttpStatusCode.OK, "<html>", "malformed classifier response")]
    public async Task Jev_failures_fail_the_frame(HttpStatusCode status, string body, string error)
    {
        var classifier = new JevDecisionClassifier(new HttpClient(new StubHandler((_, _) => StubHandler.Json(body, status))),
            Endpoint("https://opencode.ai/inference/systemone/v1", "jev"), null, 24);
        var reading = await classifier.ClassifyAsync(TestImages.Frame(), [Tiles.Of("A", "present")], VisionLabel.Defaults, default);
        Assert.Equal(error, reading.Error);
    }

    [Fact]
    public async Task Jev_answers_outside_the_labels_or_range_become_unreadable()
    {
        var handler = new StubHandler((_, _) => StubHandler.Json("""
            {"answers":{"tile_1":{"choice":"sleeping","confidence":0.99},"tile_2":{"choice":"away","confidence":7}}}
            """));
        var classifier = new JevDecisionClassifier(new HttpClient(handler), Endpoint("https://x.example/v1", "jev"), null, 24);
        var reading = await classifier.ClassifyAsync(TestImages.Frame(), [Tiles.Of("A", "present", 0, 0), Tiles.Of("B", "present", 0, 1)], VisionLabel.Defaults, default);
        Assert.All(reading.Tiles, tile => Assert.Equal(VisionLabel.Unreadable, tile.Label));
    }
}
