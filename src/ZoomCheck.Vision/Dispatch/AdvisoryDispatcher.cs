using ZoomCheck.Vision.Audit;
using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Policy;

namespace ZoomCheck.Vision.Dispatch;

public sealed record Advisory(string PersonId, string Name, VisionLabel Label, double Confidence);

/// <summary>Identifies the session in every audit row the dispatcher writes.</summary>
public sealed record AuditContext(string SessionId, string MeetingId, string Model, string PromptVersion);

public sealed class DispatchCounts
{
    public int WouldSend { get; set; }
    public int Queued { get; set; }
    public int Sent { get; set; }
    public int Suppressed { get; set; }
}

/// <summary>
/// Turns policy advisories into dry-run records, operator queue drafts, or one non-naming
/// meeting-chat broadcast per reason. Every outcome is audited; attendance is never touched.
/// </summary>
public sealed class AdvisoryDispatcher(
    IVisionAuditStore audit,
    AdvisoryQueue queue,
    IBroadcastSender broadcast,
    PolicyOptions options)
{
    private readonly Dictionary<string, DateTimeOffset> _lastBroadcast = new(StringComparer.Ordinal);

    public DispatchMode Mode { get; set; } = DispatchMode.DryRun;
    public DispatchCounts Counts { get; } = new();

    /// <summary>Last live-broadcast failure reason, cleared by the next success.</summary>
    public string? LastBroadcastError { get; private set; }

    public async Task DispatchAsync(AuditContext context, IReadOnlyList<Advisory> advisories, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var mode = Mode;
        if (mode != DispatchMode.Live)
        {
            foreach (var advisory in advisories)
            {
                var message = advisory.Label.PrivateTemplate.Replace("{name}", advisory.Name, StringComparison.Ordinal);
                string detail;
                if (mode == DispatchMode.Queue)
                {
                    queue.Add(now, advisory.PersonId, advisory.Name, advisory.Label.Id, message);
                    Counts.Queued++;
                    detail = "queued";
                }
                else
                {
                    Counts.WouldSend++;
                    detail = "would_send";
                }
                await audit.AppendAsync(Row(context, advisory, now, ModeName(mode), message, detail), cancellationToken);
            }
            return;
        }

        foreach (var group in advisories.GroupBy(advisory => advisory.Label.Id, StringComparer.Ordinal))
        {
            var label = group.First().Label;
            string detail;
            string? message = string.IsNullOrWhiteSpace(label.BroadcastTemplate) ? null : label.BroadcastTemplate;
            if (message is null)
            {
                Counts.Suppressed += group.Count();
                detail = "no_broadcast_template";
            }
            else if (_lastBroadcast.TryGetValue(label.Id, out var last) && now - last < TimeSpan.FromMinutes(options.BroadcastCooldownMinutes))
            {
                Counts.Suppressed += group.Count();
                detail = "broadcast_cooldown";
            }
            else
            {
                var failure = broadcast.IsAvailable
                    ? await broadcast.BroadcastAsync(message, cancellationToken)
                    : "Zoom App companion is not connected or cannot send chat messages";
                if (failure is null)
                {
                    _lastBroadcast[label.Id] = now;
                    Counts.Sent += group.Count();
                    LastBroadcastError = null;
                    detail = "broadcast_sent";
                }
                else
                {
                    LastBroadcastError = failure;
                    detail = $"broadcast_failed: {failure}";
                }
            }

            foreach (var advisory in group)
            {
                await audit.AppendAsync(Row(context, advisory, now, ModeName(mode), message, detail), cancellationToken);
            }
        }
    }

    public static string ModeName(DispatchMode mode) => mode switch
    {
        DispatchMode.Queue => "queue",
        DispatchMode.Live => "live",
        _ => "dryRun",
    };

    private static VisionAuditEntry Row(AuditContext context, Advisory advisory, DateTimeOffset now, string mode, string? message, string detail)
        => new(now, context.SessionId, context.MeetingId, AuditEvents.Decision,
            PersonId: advisory.PersonId, Name: advisory.Name, Label: advisory.Label.Id, Confidence: advisory.Confidence,
            Rule: PolicyRules.Advisory, Mode: mode, Message: message, Model: context.Model,
            PromptVersion: context.PromptVersion, Detail: detail);
}
