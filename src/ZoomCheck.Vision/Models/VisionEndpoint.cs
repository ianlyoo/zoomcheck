using System.Net;

namespace ZoomCheck.Vision.Models;

/// <summary>One model endpoint. The key is never part of settings; see <see cref="VisionApiKeys"/>.</summary>
public sealed record VisionEndpoint(Uri BaseUrl, string Model)
{
    public string Host => BaseUrl.Host;

    public bool IsLoopback => IsLoopbackHost(BaseUrl.Host);

    public static bool IsLoopbackHost(string host)
        => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    /// <summary>
    /// Accepts https anywhere and plain http only on loopback, so frames never cross a network
    /// unencrypted.
    /// </summary>
    public static bool TryCreate(string? baseUrl, string? model, out VisionEndpoint? endpoint, out string error)
    {
        endpoint = null;
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(uri.UserInfo))
        {
            error = "Enter the model's base URL, for example https://host/v1.";
            return false;
        }
        if (uri.Scheme == Uri.UriSchemeHttp && !IsLoopbackHost(uri.Host))
        {
            error = "Plain http is allowed only for a model on this PC (localhost); use https.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(model) || model.Trim().Length > 128)
        {
            error = "Enter the model id.";
            return false;
        }

        var normalized = new Uri(uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/");
        endpoint = new VisionEndpoint(normalized, model.Trim());
        error = string.Empty;
        return true;
    }
}
