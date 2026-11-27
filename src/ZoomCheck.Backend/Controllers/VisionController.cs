using Microsoft.AspNetCore.Mvc;
using ZoomCheck.Backend.Contracts;
using ZoomCheck.Backend.Services;
using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Sessions;

namespace ZoomCheck.Backend.Controllers;

/// <summary>Optional vision module: per-meeting opt-in, queue and audit. Local origin only.</summary>
[ApiController]
[Route("api/vision")]
public sealed class VisionController(VisionSessionService vision) : ControllerBase
{
    [HttpGet("status")]
    public IActionResult Status() => Ok(BuildStatus());

    [HttpPost("session")]
    public Task<IActionResult> Start([FromBody] VisionStartRequest? request, CancellationToken cancellationToken)
        => Run(async () =>
        {
            await vision.StartAsync(request ?? throw new VisionRequestException("invalid_request", "Missing request body."), cancellationToken);
            return BuildStatus();
        });

    [HttpPatch("session")]
    public Task<IActionResult> Update([FromBody] VisionUpdateRequest? request, CancellationToken cancellationToken)
        => Run(async () =>
        {
            await vision.UpdateAsync(request ?? new VisionUpdateRequest(null, null, null), cancellationToken);
            return BuildStatus();
        });

    [HttpDelete("session")]
    public async Task<IActionResult> Stop(CancellationToken cancellationToken)
    {
        await vision.StopAsync(cancellationToken);
        return Ok(BuildStatus());
    }

    [HttpPost("session/sample")]
    public Task<IActionResult> Sample(CancellationToken cancellationToken)
        => Run(async () =>
        {
            await vision.SampleNowAsync(cancellationToken);
            return BuildStatus();
        });

    [HttpPost("preview")]
    public Task<IActionResult> Preview([FromBody] VisionSourceRequest? request, CancellationToken cancellationToken)
        => Run(async () => await vision.PreviewAsync(request, cancellationToken));

    [HttpGet("queue")]
    public IActionResult Queue()
        => Ok(new VisionQueueResponse((vision.Current?.Queue.List() ?? [])
            .Select(item => new VisionQueueItemView(item.Id, item.CreatedAt, item.PersonId, item.Name, item.Label, item.Message, item.Status))
            .ToArray()));

    [HttpPost("queue/{id}/sent")]
    public Task<IActionResult> MarkSent(string id, CancellationToken cancellationToken)
        => Resolve(id, QueueStatus.Sent, cancellationToken);

    [HttpPost("queue/{id}/dismiss")]
    public Task<IActionResult> Dismiss(string id, CancellationToken cancellationToken)
        => Resolve(id, QueueStatus.Dismissed, cancellationToken);

    [HttpGet("audit")]
    public async Task<IActionResult> Audit([FromQuery] int limit = 100, CancellationToken cancellationToken = default)
    {
        var rows = await vision.Audit.ListAsync(limit, cancellationToken);
        return Ok(new VisionAuditResponse(rows
            .Select(row => new VisionAuditItemView(row.Id, row.At, row.SessionId, row.Event, row.PersonId, row.Name, row.Label,
                row.Confidence, row.Rule, row.Mode, row.Message, row.OperatorAction, row.Model, row.PromptVersion, row.Detail))
            .ToArray()));
    }

    private Task<IActionResult> Resolve(string id, string status, CancellationToken cancellationToken)
        => Run(async () =>
        {
            var session = vision.Current ?? throw new VisionRequestException("not_found", "No vision session is running.", StatusCodes.Status404NotFound);
            var item = await session.ResolveQueueItemAsync(id, status, cancellationToken)
                ?? throw new VisionRequestException("not_found", "That draft no longer exists.", StatusCodes.Status404NotFound);
            return new VisionQueueItemView(item.Id, item.CreatedAt, item.PersonId, item.Name, item.Label, item.Message, item.Status);
        });

    private async Task<IActionResult> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action());
        }
        catch (VisionRequestException ex)
        {
            var problem = new ProblemDetails { Status = ex.StatusCode, Title = ex.Message };
            problem.Extensions["code"] = ex.Code;
            return new ObjectResult(problem) { StatusCode = ex.StatusCode };
        }
    }

    private VisionStatusResponse BuildStatus()
    {
        var policy = vision.Options.Policy;
        return new VisionStatusResponse(
            vision.Current is not null,
            vision.Current is { } session ? BuildSession(session) : null,
            vision.Labels.Select(label => new VisionLabelView(label.Id, label.Advisory)).ToArray(),
            VisionPreset.All.Select(preset => new VisionPresetView(
                preset.Id, preset.ReaderBaseUrl, preset.ReaderModel, preset.Classifier, preset.ClassifierBaseUrl, preset.ClassifierModel)).ToArray(),
            vision.ApiKeyConfigured,
            OperatingSystem.IsWindows(),
            new VisionPolicyView(policy.DebounceSamples, policy.CooldownMinutes, policy.MaxPerParticipant, policy.GlobalPerMinute,
                policy.JoinGraceSeconds, policy.MinConfidence),
            vision.SettingsError);
    }

    private VisionSessionView BuildSession(VisionSession session)
    {
        var settings = session.Settings;
        var counts = session.Dispatcher.Counts;
        return new VisionSessionView(
            session.Id,
            settings.MeetingId,
            session.StartedAt,
            AdvisoryDispatcher.ModeName(session.Dispatcher.Mode),
            session.Policy.Paused,
            new VisionSourceView(session.SourceKind, session.SourceLabel),
            new VisionEndpointView(
                settings.Preset,
                settings.Reader.Host,
                settings.Reader.Model,
                settings.Classifier is null ? VisionPreset.ClassifierReader : VisionPreset.ClassifierJev,
                settings.Classifier?.Host,
                settings.Classifier?.Model,
                !settings.Reader.IsLoopback || settings.Classifier is { IsLoopback: false }),
            (int)settings.SampleInterval.TotalSeconds,
            session.Policy.Paused ? null : session.NextSampleAt,
            session.LastSample is { } sample
                ? new VisionSampleView(sample.At, sample.Tiles, sample.Matched, sample.Unmatched, sample.Unreadable, sample.LatencyMs, sample.Error)
                : null,
            new VisionCountsView(counts.WouldSend, counts.Queued, counts.Sent, counts.Suppressed),
            vision.LiveAvailable,
            session.Participants
                .Select(view => new VisionParticipantView(view.PersonId, view.Name, view.Label, view.Confidence, view.Streak,
                    view.Advisories, view.LastAdvisoryAt, view.NeedsHuman))
                .ToArray());
    }
}
