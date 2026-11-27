namespace ZoomCheck.Vision.Audit;

public static class AuditEvents
{
    public const string SessionStarted = "session_started";
    public const string SessionStopped = "session_stopped";
    public const string ModeChanged = "mode_changed";
    public const string Paused = "paused";
    public const string Resumed = "resumed";
    public const string Sample = "sample";
    public const string Decision = "decision";
    public const string OperatorAction = "operator_action";
    public const string Error = "error";
}

/// <summary>One audit row. Holds no image data and no API key, ever.</summary>
public sealed record VisionAuditEntry(
    DateTimeOffset At,
    string SessionId,
    string MeetingId,
    string Event,
    string? PersonId = null,
    string? Name = null,
    string? Label = null,
    double? Confidence = null,
    string? Rule = null,
    string? Mode = null,
    string? Message = null,
    string? OperatorAction = null,
    string? Model = null,
    string? PromptVersion = null,
    string? Detail = null)
{
    public long Id { get; init; }
}

public interface IVisionAuditStore
{
    Task AppendAsync(VisionAuditEntry entry, CancellationToken cancellationToken = default);

    /// <summary>Newest first.</summary>
    Task<IReadOnlyList<VisionAuditEntry>> ListAsync(int limit, CancellationToken cancellationToken = default);

    /// <summary>The retention period's only deletion path: removes rows older than <paramref name="cutoff"/>; returns how many.</summary>
    Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default);
}
