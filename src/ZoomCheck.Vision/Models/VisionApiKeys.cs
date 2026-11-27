namespace ZoomCheck.Vision.Models;

/// <summary>
/// The only place API keys are read: process environment variables. Keys are never accepted
/// from settings files, requests or the dashboard, and are never logged or audited.
/// A key is sent only to the host it belongs to.
/// </summary>
public sealed class VisionApiKeys(Func<string, string?> readEnvironment)
{
    public const string ReaderVariable = "ZOOMCHECK_Vision__ApiKey";
    public const string ClassifierVariable = "ZOOMCHECK_Vision__ClassifierApiKey";

    public static VisionApiKeys FromEnvironment() => new(Environment.GetEnvironmentVariable);

    public bool ReaderKeyConfigured => !string.IsNullOrWhiteSpace(readEnvironment(ReaderVariable));

    public string? ForReader() => Clean(readEnvironment(ReaderVariable));

    /// <summary>
    /// The classifier's own key, or the reader key when both endpoints share one host.
    /// A key for one provider is never sent to another.
    /// </summary>
    public string? ForClassifier(VisionEndpoint reader, VisionEndpoint classifier)
        => Clean(readEnvironment(ClassifierVariable))
            ?? (string.Equals(reader.Host, classifier.Host, StringComparison.OrdinalIgnoreCase) ? ForReader() : null);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
