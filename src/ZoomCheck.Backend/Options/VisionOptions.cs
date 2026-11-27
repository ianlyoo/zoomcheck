using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Policy;

namespace ZoomCheck.Backend.Options;

/// <summary>
/// Optional vision module. Nothing here turns it on: a session starts only when the operator
/// opts in for a meeting from the dashboard. API keys are not read from this section.
/// </summary>
public sealed class VisionOptions
{
    public const string SectionName = "Vision";

    /// <summary>Screen frames are scaled down to at most this width before leaving the PC.</summary>
    public int MaxFrameWidth { get; set; } = 1280;

    public int MaxFolderImageBytes { get; set; } = 4_000_000;

    public int RequestTimeoutSeconds { get; set; } = 45;

    /// <summary>Send <c>response_format: json_object</c> to the reader. Turn off for endpoints that reject it.</summary>
    public bool ReaderJsonMode { get; set; } = true;

    /// <summary>Tiles per Jev request.</summary>
    public int ClassifierBatchSize { get; set; } = 24;

    public PolicyOptions Policy { get; set; } = new();

    /// <summary>Audit rows older than this many days are deleted at startup and once a day (1-3650).</summary>
    public int AuditRetentionDays { get; set; } = 30;

    public TimeSpan AuditRetention => TimeSpan.FromDays(Math.Clamp(AuditRetentionDays, 1, 3650));

    /// <summary>Empty means the shipped defaults (present, away, camera_off, unreadable).</summary>
    public List<VisionLabelOptions> Labels { get; set; } = new();

    public IReadOnlyList<VisionLabel> ResolveLabels()
        => VisionLabel.Validate(Labels
            .Select(label => new VisionLabel(
                label.Id.Trim(), label.Description.Trim(), label.Advisory,
                label.PrivateTemplate.Trim(), label.BroadcastTemplate.Trim()))
            .ToArray());
}

public sealed class VisionLabelOptions
{
    public string Id { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Advisory { get; set; }
    public string PrivateTemplate { get; set; } = string.Empty;
    public string BroadcastTemplate { get; set; } = string.Empty;
}
