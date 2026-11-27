using ZoomCheck.Vision.Models;

namespace ZoomCheck.Vision.Tests;

public sealed class SettingsTests
{
    [Theory]
    [InlineData("https://opencode.ai/inference/openai/v1", true, false)]
    [InlineData("http://127.0.0.1:11434/v1", true, true)]
    [InlineData("http://localhost:1234/v1/", true, true)]
    [InlineData("http://[::1]:8080/v1", true, true)]
    [InlineData("http://192.168.0.10:11434/v1", false, false)]
    [InlineData("http://models.example/v1", false, false)]
    [InlineData("https://user:pass@models.example/v1", false, false)]
    [InlineData("ftp://models.example/v1", false, false)]
    [InlineData("models.example/v1", false, false)]
    public void Endpoints_require_https_unless_on_this_pc(string url, bool valid, bool loopback)
    {
        Assert.Equal(valid, VisionEndpoint.TryCreate(url, "m", out var endpoint, out _));
        if (valid)
        {
            Assert.Equal(loopback, endpoint!.IsLoopback);
            Assert.EndsWith("/", endpoint.BaseUrl.AbsoluteUri);
        }
    }

    [Fact]
    public void Endpoint_needs_a_model()
        => Assert.False(VisionEndpoint.TryCreate("https://m.example/v1", " ", out _, out _));

    [Fact]
    public void Keys_come_only_from_the_environment_and_never_cross_hosts()
    {
        var environment = new Dictionary<string, string?> { [VisionApiKeys.ReaderVariable] = "reader-key" };
        var keys = new VisionApiKeys(name => environment.GetValueOrDefault(name));
        VisionEndpoint.TryCreate("https://generativelanguage.googleapis.com/v1beta/openai", "g", out var gemini, out _);
        VisionEndpoint.TryCreate("https://opencode.ai/inference/systemone/v1", "jev", out var jev, out _);
        VisionEndpoint.TryCreate("https://opencode.ai/inference/openai/v1", "mimo", out var zenReader, out _);

        Assert.True(keys.ReaderKeyConfigured);
        Assert.Equal("reader-key", keys.ForReader());
        Assert.Null(keys.ForClassifier(gemini!, jev!));
        Assert.Equal("reader-key", keys.ForClassifier(zenReader!, jev!));

        environment[VisionApiKeys.ClassifierVariable] = "zen-key";
        Assert.Equal("zen-key", keys.ForClassifier(gemini!, jev!));
    }

    [Fact]
    public void Default_labels_are_observable_states_only()
    {
        Assert.Equal(["present", "away", "camera_off", "unreadable"], VisionLabel.Defaults.Select(label => label.Id).ToArray());
        var forbidden = new[] { "emotion", "drows", "sleep", "attention", "gaze", "engage", "bored" };
        Assert.DoesNotContain(VisionLabel.Defaults, label =>
            forbidden.Any(word => (label.Id + label.Description).Contains(word, StringComparison.OrdinalIgnoreCase)));
        Assert.All(VisionLabel.Defaults.Where(label => label.Advisory), label => Assert.DoesNotContain("{name}", label.BroadcastTemplate));
    }

    [Fact]
    public void Configured_labels_are_validated()
    {
        Assert.Throws<ArgumentException>(() => VisionLabel.Validate([new VisionLabel("Bad Id", "d", false)]));
        Assert.Throws<ArgumentException>(() => VisionLabel.Validate([new VisionLabel("a", "d", false), new VisionLabel("a", "d", false)]));
        Assert.Throws<ArgumentException>(() => VisionLabel.Validate([new VisionLabel("a", " ", false)]));
        Assert.Throws<ArgumentException>(() => VisionLabel.Validate([new VisionLabel("a", "d", true, "{name}님", BroadcastTemplate: "{name}님 켜 주세요")]));
        Assert.Throws<ArgumentException>(() => VisionLabel.Validate([new VisionLabel("a", "d", true)]));
        Assert.Throws<ArgumentException>(() => VisionLabel.Validate([new VisionLabel("unreadable", "d", true, "x")]));

        var labels = VisionLabel.Validate([new VisionLabel("present", "visible", false)]);
        Assert.Equal(["present", "unreadable"], labels.Select(label => label.Id).ToArray());
        Assert.Same(VisionLabel.Defaults, VisionLabel.Validate([]));
    }

    [Fact]
    public void Presets_have_no_default_and_the_jev_preset_uses_the_decision_api()
    {
        var jev = VisionPreset.All.Single(preset => preset.Id == "opencode-zen-jev");
        Assert.Equal((VisionPreset.ClassifierJev, "jev-1.13-free"), (jev.Classifier, jev.ClassifierModel));
        Assert.EndsWith("/systemone/v1", jev.ClassifierBaseUrl);
        Assert.Equal(string.Empty, VisionPreset.All.Single(preset => preset.Id == "openai-compatible").ReaderBaseUrl);
    }
}
