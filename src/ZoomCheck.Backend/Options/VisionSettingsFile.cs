using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using ZoomCheck.Backend.Services;

namespace ZoomCheck.Backend.Options;

/// <summary>
/// The operator's own vision settings: <c>vision.json</c> next to this PC's ZoomCheck settings
/// (Windows: <c>%LOCALAPPDATA%\ZoomCheck\config\vision.json</c>). It holds the contents of the
/// <c>Vision</c> section only, survives updates, and wins over environment variables. API keys are
/// never read from it.
/// </summary>
public static class VisionSettingsFile
{
    public const string FileName = "vision.json";

    public static string PathFor(IHostEnvironment environment)
        => Path.Combine(Path.GetDirectoryName(ZoomRelaySettingsStore.UserSettingsPath(environment))!, FileName);

    /// <summary>Adds the file under the Vision section; returns the problem to show the operator, or null.</summary>
    public static VisionSettingsFileStatus AddTo(IConfigurationBuilder configuration, string path)
    {
        if (!File.Exists(path))
        {
            return new VisionSettingsFileStatus(path, Loaded: false, Problem: null);
        }

        IConfigurationRoot file;
        try
        {
            file = new ConfigurationBuilder().AddJsonFile(path, optional: false, reloadOnChange: false).Build();
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or IOException or UnauthorizedAccessException)
        {
            return new VisionSettingsFileStatus(path, Loaded: false, Problem: $"{path}: {(ex.InnerException ?? ex).Message}");
        }

        configuration.AddInMemoryCollection(file.AsEnumerable()
            .Where(pair => pair.Value is not null)
            .Select(pair => new KeyValuePair<string, string?>($"{VisionOptions.SectionName}:{pair.Key}", pair.Value)));
        return new VisionSettingsFileStatus(path, Loaded: true, Problem: null);
    }
}

public sealed record VisionSettingsFileStatus(string Path, bool Loaded, string? Problem);
