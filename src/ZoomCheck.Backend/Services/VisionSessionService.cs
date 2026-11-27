using Microsoft.Extensions.Options;
using ZoomCheck.Backend.Contracts;
using ZoomCheck.Backend.Options;
using ZoomCheck.Vision.Audit;
using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Frames;
using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Sessions;

namespace ZoomCheck.Backend.Services;

/// <summary>A request the operator must fix; <see cref="Code"/> is the contract's error code.</summary>
public sealed class VisionRequestException(string code, string message, int statusCode = StatusCodes.Status400BadRequest)
    : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}

/// <summary>
/// Holds at most one opted-in vision session for this ZoomCheck instance. Nothing starts at
/// boot: the module is off until <see cref="StartAsync"/> passes every consent check.
/// </summary>
public sealed class VisionSessionService : IAsyncDisposable
{
    public const string HttpClientName = "ZoomCheck.Vision";
    private readonly VisionOptions _options;
    private readonly IReadOnlyList<VisionLabel> _labels;
    private readonly IHttpClientFactory _httpClients;
    private readonly IVisionAuditStore _audit;
    private readonly IVisionRoster _roster;
    private readonly IBroadcastSender _broadcast;
    private readonly VisionApiKeys _keys;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private VisionSession? _session;
    private CancellationTokenSource? _loop;
    private Task _loopTask = Task.CompletedTask;

    public VisionSessionService(
        IOptions<VisionOptions> options,
        IHttpClientFactory httpClients,
        IVisionAuditStore audit,
        IVisionRoster roster,
        IBroadcastSender broadcast,
        VisionApiKeys keys,
        VisionSettingsFileStatus settingsFile,
        TimeProvider clock)
    {
        _options = options.Value;
        _options.Policy.Validated();
        SettingsError = settingsFile.Problem;
        try
        {
            _labels = _options.ResolveLabels();
        }
        catch (ArgumentException ex)
        {
            // Shown in the panel and refused at start; the defaults only fill the status view meanwhile.
            _labels = VisionLabel.Defaults;
            SettingsError ??= $"{settingsFile.Path}: {ex.Message}";
        }
        _httpClients = httpClients;
        _audit = audit;
        _roster = roster;
        _broadcast = broadcast;
        _keys = keys;
        _clock = clock;
    }

    public VisionSession? Current => Volatile.Read(ref _session);

    /// <summary>A problem in vision.json or the configured labels; while set, no session starts.</summary>
    public string? SettingsError { get; }
    public IReadOnlyList<VisionLabel> Labels => _labels;
    public VisionOptions Options => _options;
    public bool ApiKeyConfigured => _keys.ReaderKeyConfigured;
    public bool LiveAvailable => _broadcast.IsAvailable;
    public IVisionAuditStore Audit => _audit;

    public async Task<VisionSession> StartAsync(VisionStartRequest request, CancellationToken cancellationToken)
    {
        if (SettingsError is not null)
        {
            throw new VisionRequestException("invalid_settings", SettingsError);
        }

        if (!request.ParticipantsNotified)
        {
            throw new VisionRequestException("notice_required", "Confirm that participants were told about the AI camera check before starting.");
        }

        var (reader, classifier, preset) = ParseEndpoints(request.Endpoint);
        var remote = !reader.IsLoopback || classifier is { IsLoopback: false };
        if (remote && !request.RemoteEndpointAcknowledged)
        {
            throw new VisionRequestException("remote_ack_required", "Frames would go to an outside host; acknowledge this before starting.");
        }

        var mode = ParseMode(request.Mode);
        if (mode == DispatchMode.Live && !request.LiveBroadcastConfirmed)
        {
            throw new VisionRequestException("live_confirm_required", "Live mode posts to the whole meeting chat; turn on its confirmation first.");
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(request.SampleIntervalSeconds ?? 20, 5, 600));
        if ((await _roster.GetMatchIndexAsync(cancellationToken)).Roster.Count == 0)
        {
            throw new VisionRequestException("roster_required", "Upload the roster first; names on tiles are matched against it.");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_session is not null)
            {
                throw new VisionRequestException("already_running", "A vision session is already running.", StatusCodes.Status409Conflict);
            }

            var source = CreateSource(request.Source);
            var http = _httpClients.CreateClient(HttpClientName);
            http.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 5, 180));
            var tileReader = new OpenAiCompatibleTileReader(http, reader, _keys.ForReader(), _options.ReaderJsonMode);
            ITileClassifier? tileClassifier = classifier is null
                ? null
                : new JevDecisionClassifier(http, classifier, _keys.ForClassifier(reader, classifier), _options.ClassifierBatchSize);
            var meetingId = string.IsNullOrWhiteSpace(request.MeetingId) ? "unspecified" : request.MeetingId.Trim()[..Math.Min(64, request.MeetingId.Trim().Length)];
            var session = new VisionSession(
                new VisionSessionSettings(meetingId, preset, reader, classifier, request.RemoteEndpointAcknowledged && remote, mode, interval),
                source, tileReader, tileClassifier, _roster, _audit, _broadcast, _options.Policy, _labels, _clock);
            await session.StartAsync(cancellationToken);

            _loop = new CancellationTokenSource();
            var token = _loop.Token;
            _loopTask = Task.Run(() => session.RunAsync(token), CancellationToken.None);
            Volatile.Write(ref _session, session);
            return session;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<VisionSession> UpdateAsync(VisionUpdateRequest request, CancellationToken cancellationToken)
    {
        var session = Current ?? throw NotRunning();
        if (request.Mode is not null)
        {
            var mode = ParseMode(request.Mode);
            if (mode == DispatchMode.Live && request.LiveBroadcastConfirmed != true)
            {
                throw new VisionRequestException("live_confirm_required", "Live mode posts to the whole meeting chat; turn on its confirmation first.");
            }
            await session.SetModeAsync(mode, cancellationToken);
        }
        if (request.Paused is { } paused)
        {
            await session.SetPausedAsync(paused, cancellationToken);
        }
        return session;
    }

    public async Task<VisionSession> SampleNowAsync(CancellationToken cancellationToken)
    {
        var session = Current ?? throw NotRunning();
        if (session.Policy.Paused)
        {
            throw new VisionRequestException("paused", "Resume the session to take a sample.", StatusCodes.Status409Conflict);
        }
        await session.SampleAsync(cancellationToken);
        return session;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var session = _session;
            if (session is null)
            {
                return;
            }

            _loop?.Cancel();
            try
            {
                await _loopTask;
            }
            catch (OperationCanceledException)
            {
            }
            _loop?.Dispose();
            _loop = null;
            Volatile.Write(ref _session, null);
            await session.StopAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>One downscaled frame for the operator to check the source; never stored.</summary>
    public async Task<VisionPreviewResponse> PreviewAsync(VisionSourceRequest? request, CancellationToken cancellationToken)
    {
        var source = CreateSource(request);
        VisionFrame frame;
        try
        {
            frame = await source.CaptureAsync(cancellationToken);
        }
        catch (FrameSourceException ex)
        {
            throw new VisionRequestException("invalid_source", ex.Message);
        }

        try
        {
            return new VisionPreviewResponse(frame.ToDataUri(), frame.Width, frame.Height, source.Label);
        }
        finally
        {
            frame.Discard();
        }
    }

    private IFrameSource CreateSource(VisionSourceRequest? request)
    {
        try
        {
            switch (request?.Kind?.Trim().ToLowerInvariant())
            {
                case "folder":
                    return new ImageFolderFrameSource(request.FolderPath?.Trim() ?? string.Empty, _options.MaxFolderImageBytes, _clock);
                case "screen":
                    if (!OperatingSystem.IsWindows())
                    {
                        throw new VisionRequestException("screen_unsupported", "Screen capture is available only on Windows; use an image folder.");
                    }
                    var region = request.Width is null || request.Height is null
                        ? WindowsScreenRegionFrameSource.PrimaryScreen()
                        : new ScreenRegion(request.X ?? 0, request.Y ?? 0, request.Width.Value, request.Height.Value);
                    return new WindowsScreenRegionFrameSource(region, _options.MaxFrameWidth, _clock);
                default:
                    throw new VisionRequestException("invalid_source", "Choose an image folder or a screen region.");
            }
        }
        catch (FrameSourceException ex)
        {
            throw new VisionRequestException("invalid_source", ex.Message);
        }
    }

    private static (VisionEndpoint Reader, VisionEndpoint? Classifier, string Preset) ParseEndpoints(VisionEndpointRequest? request)
    {
        if (request is null)
        {
            throw new VisionRequestException("invalid_endpoint", "Choose a model endpoint.");
        }
        if (!VisionEndpoint.TryCreate(request.ReaderBaseUrl, request.ReaderModel, out var reader, out var error))
        {
            throw new VisionRequestException("invalid_endpoint", $"Reader: {error}");
        }

        var preset = VisionPreset.All.Any(item => item.Id == request.Preset) ? request.Preset! : "custom";
        switch (request.Classifier?.Trim().ToLowerInvariant())
        {
            case null or "" or VisionPreset.ClassifierReader:
                return (reader!, null, preset);
            case VisionPreset.ClassifierJev:
                if (!VisionEndpoint.TryCreate(request.ClassifierBaseUrl, request.ClassifierModel, out var classifier, out error))
                {
                    throw new VisionRequestException("invalid_endpoint", $"Classifier: {error}");
                }
                return (reader!, classifier, preset);
            default:
                throw new VisionRequestException("invalid_endpoint", "Classifier must be 'reader' or 'jev'.");
        }
    }

    private static DispatchMode ParseMode(string? mode) => mode?.Trim().ToLowerInvariant() switch
    {
        null or "" or "dryrun" or "dry-run" => DispatchMode.DryRun,
        "queue" => DispatchMode.Queue,
        "live" => DispatchMode.Live,
        _ => throw new VisionRequestException("invalid_mode", "Mode must be dryRun, queue or live."),
    };

    private static VisionRequestException NotRunning()
        => new("not_running", "No vision session is running.", StatusCodes.Status409Conflict);

    public async ValueTask DisposeAsync()
    {
        if (Current is not null)
        {
            await StopAsync(CancellationToken.None);
        }
        _gate.Dispose();
    }
}
