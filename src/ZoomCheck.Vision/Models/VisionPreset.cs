namespace ZoomCheck.Vision.Models;

/// <summary>
/// Starting points for the setup form. None is applied automatically: the module has no
/// default endpoint and stays inert until the operator picks one.
/// </summary>
public sealed record VisionPreset(
    string Id,
    string ReaderBaseUrl,
    string ReaderModel,
    string Classifier,
    string ClassifierBaseUrl,
    string ClassifierModel)
{
    public const string ClassifierReader = "reader";
    public const string ClassifierJev = "jev";

    public static IReadOnlyList<VisionPreset> All { get; } =
    [
        // OpenCode Zen: a vision chat model reads the name labels, Jev (System One decision
        // model) classifies each tile and returns probabilities.
        new("opencode-zen-jev",
            "https://opencode.ai/inference/openai/v1", "mimo-v2.6-flash-free",
            ClassifierJev, "https://opencode.ai/inference/systemone/v1", "jev-1.13-free"),
        // Any OpenAI-compatible vision endpoint doing both steps in one call.
        new("openai-compatible", "", "", ClassifierReader, "", ""),
        // A model on this PC (Ollama / LM Studio): frames never leave the machine.
        new("ollama-local", "http://127.0.0.1:11434/v1", "", ClassifierReader, "", ""),
    ];
}
