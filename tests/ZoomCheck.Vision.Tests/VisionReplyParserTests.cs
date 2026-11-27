using ZoomCheck.Vision.Models;

namespace ZoomCheck.Vision.Tests;

public sealed class VisionReplyParserTests
{
    private static readonly IReadOnlyList<VisionLabel> Labels = VisionLabel.Defaults;

    [Fact]
    public void Parses_tiles_with_name_state_confidence_and_position()
    {
        var reading = VisionReplyParser.Parse(
            """{"tiles":[{"row":1,"column":2,"name":"윤태오","state":"camera_off","confidence":0.91},{"name":"Alex  Kim","state":"present","confidence":0.88}]}""",
            Labels);

        Assert.Null(reading.Error);
        Assert.Equal(2, reading.Tiles.Count);
        Assert.Equal(new TileObservation(0, 1, 2, "윤태오", "camera_off", 0.91), reading.Tiles[0]);
        Assert.Equal("Alex Kim", reading.Tiles[1].NameText);
        Assert.Null(reading.Tiles[1].Row);
    }

    [Fact]
    public void Accepts_a_single_json_code_fence()
    {
        var reading = VisionReplyParser.Parse("```json\n{\"tiles\":[{\"name\":\"A\",\"state\":\"away\",\"confidence\":0.8}]}\n```", Labels);
        Assert.Null(reading.Error);
        Assert.Equal("away", reading.Tiles.Single().Label);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Sure! Here are the tiles: 윤태오 is away.")]
    [InlineData("{\"tiles\": \"none\"}")]
    [InlineData("{\"people\": []}")]
    [InlineData("[{\"name\":\"A\"}]")]
    [InlineData("{\"tiles\":[\"A\"]}")]
    [InlineData("{\"tiles\":[{\"name\":\"A\",\"state\":\"away\"}")]
    public void Malformed_replies_fail_the_whole_frame(string content)
    {
        var reading = VisionReplyParser.Parse(content, Labels);
        Assert.NotNull(reading.Error);
        Assert.Empty(reading.Tiles);
    }

    [Theory]
    [InlineData("\"sleeping\"", "0.9")]
    [InlineData("\"distracted\"", "0.99")]
    [InlineData("\"away\"", "1.4")]
    [InlineData("\"away\"", "-0.1")]
    [InlineData("\"away\"", "\"high\"")]
    [InlineData("42", "0.9")]
    public void Unknown_states_or_invalid_confidence_become_unreadable(string state, string confidence)
    {
        var reading = VisionReplyParser.Parse($$"""{"tiles":[{"name":"A","state":{{state}},"confidence":{{confidence}}}]}""", Labels);
        Assert.Null(reading.Error);
        Assert.Equal(VisionLabel.Unreadable, reading.Tiles.Single().Label);
        Assert.Equal(0, reading.Tiles.Single().Confidence);
    }

    [Fact]
    public void Normalises_state_spelling_and_truncates_long_names()
    {
        var reading = VisionReplyParser.Parse(
            $$"""{"tiles":[{"name":"{{new string('가', 200)}}","state":"Camera Off","confidence":0.9}]}""", Labels);
        Assert.Equal("camera_off", reading.Tiles.Single().Label);
        Assert.Equal(VisionReplyParser.MaxNameLength, reading.Tiles.Single().NameText.Length);
    }

    [Fact]
    public void Rejects_more_tiles_than_a_gallery_can_show()
    {
        var tiles = string.Join(',', Enumerable.Range(0, VisionReplyParser.MaxTiles + 1).Select(i => $"{{\"name\":\"P{i}\",\"state\":\"present\",\"confidence\":0.9}}"));
        Assert.NotNull(VisionReplyParser.Parse($"{{\"tiles\":[{tiles}]}}", Labels).Error);
    }
}
