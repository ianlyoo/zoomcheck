namespace ZoomCheck.Backend.Contracts;

public sealed record VisionSourceRequest(
    string? Kind,
    string? FolderPath,
    int? X,
    int? Y,
    int? Width,
    int? Height);

public sealed record VisionEndpointRequest(
    string? Preset,
    string? ReaderBaseUrl,
    string? ReaderModel,
    string? Classifier,
    string? ClassifierBaseUrl,
    string? ClassifierModel);

public sealed record VisionStartRequest(
    string? MeetingId,
    bool ParticipantsNotified,
    VisionSourceRequest? Source,
    VisionEndpointRequest? Endpoint,
    bool RemoteEndpointAcknowledged,
    string? Mode,
    bool LiveBroadcastConfirmed,
    int? SampleIntervalSeconds);

public sealed record VisionUpdateRequest(string? Mode, bool? LiveBroadcastConfirmed, bool? Paused);

public sealed record VisionLabelView(string Id, bool Advisory);

public sealed record VisionPolicyView(
    int DebounceSamples, int CooldownMinutes, int MaxPerParticipant, int GlobalPerMinute, int JoinGraceSeconds, double MinConfidence);

public sealed record VisionSourceView(string Kind, string Label);

public sealed record VisionEndpointView(
    string Preset, string ReaderHost, string ReaderModel, string Classifier, string? ClassifierHost, string? ClassifierModel, bool Remote);

public sealed record VisionSampleView(
    DateTimeOffset At, int Tiles, int Matched, int Unmatched, int Unreadable, long LatencyMs, string? Error);

public sealed record VisionCountsView(int WouldSend, int Queued, int Sent, int Suppressed);

public sealed record VisionParticipantView(
    string PersonId, string Name, string Label, double Confidence, int Streak, int Advisories,
    DateTimeOffset? LastAdvisoryAt, bool NeedsHuman);

public sealed record VisionSessionView(
    string Id,
    string MeetingId,
    DateTimeOffset StartedAt,
    string Mode,
    bool Paused,
    VisionSourceView Source,
    VisionEndpointView Endpoint,
    int SampleIntervalSeconds,
    DateTimeOffset? NextSampleAt,
    VisionSampleView? LastSample,
    VisionCountsView Counts,
    bool LiveAvailable,
    IReadOnlyList<VisionParticipantView> Participants);

public sealed record VisionPresetView(
    string Id, string ReaderBaseUrl, string ReaderModel, string Classifier, string ClassifierBaseUrl, string ClassifierModel);

public sealed record VisionStatusResponse(
    bool Running,
    VisionSessionView? Session,
    IReadOnlyList<VisionLabelView> Labels,
    IReadOnlyList<VisionPresetView> Presets,
    bool ApiKeyConfigured,
    bool ScreenCaptureSupported,
    VisionPolicyView Policy,
    string? SettingsError);

public sealed record VisionPreviewResponse(string ImageDataUrl, int Width, int Height, string Label);

public sealed record VisionQueueItemView(
    string Id, DateTimeOffset CreatedAt, string PersonId, string Name, string Label, string Message, string Status);

public sealed record VisionQueueResponse(IReadOnlyList<VisionQueueItemView> Items);

public sealed record VisionAuditItemView(
    long Id, DateTimeOffset At, string SessionId, string Event, string? PersonId, string? Name, string? Label,
    double? Confidence, string? Rule, string? Mode, string? Message, string? OperatorAction, string? Model,
    string? PromptVersion, string? Detail);

public sealed record VisionAuditResponse(IReadOnlyList<VisionAuditItemView> Items);
