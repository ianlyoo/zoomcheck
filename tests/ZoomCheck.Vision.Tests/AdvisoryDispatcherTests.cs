using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Policy;

namespace ZoomCheck.Vision.Tests;

public sealed class AdvisoryDispatcherTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 27, 5, 0, 0, TimeSpan.Zero);
    private static readonly AuditContext Context = new("s-1", "123", "stub", VisionPrompts.Version);
    private static readonly VisionLabel CameraOff = VisionLabel.Defaults.Single(label => label.Id == VisionLabel.CameraOff);
    private static readonly VisionLabel Away = VisionLabel.Defaults.Single(label => label.Id == VisionLabel.Away);

    private static (AdvisoryDispatcher Dispatcher, MemoryAuditStore Audit, AdvisoryQueue Queue, FakeBroadcast Broadcast) Create(
        DispatchMode mode, FakeBroadcast? broadcast = null)
    {
        var audit = new MemoryAuditStore();
        var queue = new AdvisoryQueue();
        broadcast ??= new FakeBroadcast();
        return (new AdvisoryDispatcher(audit, queue, broadcast, new PolicyOptions()) { Mode = mode }, audit, queue, broadcast);
    }

    private static Advisory[] TwoCameraOffOneAway() =>
    [
        new("p-1", "윤태오", CameraOff, 0.9),
        new("p-2", "장보미", CameraOff, 0.8),
        new("p-3", "조서하", Away, 0.85),
    ];

    [Fact]
    public async Task Dry_run_records_what_would_be_sent_and_sends_nothing()
    {
        var (dispatcher, audit, queue, broadcast) = Create(DispatchMode.DryRun);
        await dispatcher.DispatchAsync(Context, TwoCameraOffOneAway(), T0, default);

        Assert.Empty(broadcast.Messages);
        Assert.Empty(queue.List());
        Assert.Equal(3, dispatcher.Counts.WouldSend);
        Assert.All(audit.Rows, row => Assert.Equal(("dryRun", "would_send", PolicyRules.Advisory), (row.Mode, row.Detail, row.Rule)));
        Assert.Equal("윤태오님, 카메라가 꺼져 있어요. 출석 확인을 위해 카메라를 켜 주세요.", audit.Rows[0].Message);
    }

    [Fact]
    public async Task Queue_mode_creates_named_drafts_for_the_operator()
    {
        var (dispatcher, audit, queue, broadcast) = Create(DispatchMode.Queue);
        await dispatcher.DispatchAsync(Context, TwoCameraOffOneAway(), T0, default);

        Assert.Empty(broadcast.Messages);
        var drafts = queue.List();
        Assert.Equal(3, drafts.Count);
        Assert.All(drafts, draft => Assert.Equal(QueueStatus.Pending, draft.Status));
        Assert.Contains(drafts, draft => draft.Message.StartsWith("장보미님", StringComparison.Ordinal));
        Assert.All(audit.Rows, row => Assert.Equal("queued", row.Detail));
        Assert.Equal(3, dispatcher.Counts.Queued);
    }

    [Fact]
    public async Task Live_mode_sends_one_non_naming_broadcast_per_reason()
    {
        var (dispatcher, audit, queue, broadcast) = Create(DispatchMode.Live);
        await dispatcher.DispatchAsync(Context, TwoCameraOffOneAway(), T0, default);

        Assert.Equal(2, broadcast.Messages.Count);
        Assert.Contains(CameraOff.BroadcastTemplate, broadcast.Messages);
        Assert.Contains(Away.BroadcastTemplate, broadcast.Messages);
        Assert.All(broadcast.Messages, message =>
            Assert.DoesNotContain(new[] { "윤태오", "장보미", "조서하" }, name => message.Contains(name, StringComparison.Ordinal)));
        Assert.Empty(queue.List());
        Assert.Equal(3, audit.Rows.Count);
        Assert.All(audit.Rows, row => Assert.Equal(("live", "broadcast_sent"), (row.Mode, row.Detail)));
        Assert.Equal(3, dispatcher.Counts.Sent);
    }

    [Fact]
    public async Task Live_broadcasts_for_the_same_reason_respect_the_broadcast_cooldown()
    {
        var (dispatcher, audit, _, broadcast) = Create(DispatchMode.Live);
        await dispatcher.DispatchAsync(Context, [new("p-1", "A", CameraOff, 0.9)], T0, default);
        await dispatcher.DispatchAsync(Context, [new("p-2", "B", CameraOff, 0.9)], T0.AddMinutes(2), default);
        await dispatcher.DispatchAsync(Context, [new("p-3", "C", CameraOff, 0.9)], T0.AddMinutes(5), default);

        Assert.Equal(2, broadcast.Messages.Count);
        Assert.Equal(["broadcast_sent", "broadcast_cooldown", "broadcast_sent"], audit.Rows.Select(row => row.Detail!).ToArray());
    }

    [Fact]
    public async Task Live_without_a_connected_companion_is_audited_as_failed()
    {
        var (dispatcher, audit, _, broadcast) = Create(DispatchMode.Live, new FakeBroadcast(available: false));
        await dispatcher.DispatchAsync(Context, [new("p-1", "A", CameraOff, 0.9)], T0, default);

        Assert.Empty(broadcast.Messages);
        Assert.StartsWith("broadcast_failed:", audit.Rows.Single().Detail);
        Assert.Equal(0, dispatcher.Counts.Sent);
        Assert.NotNull(dispatcher.LastBroadcastError);
    }

    [Fact]
    public async Task A_refused_broadcast_is_audited_with_the_reason_and_can_retry()
    {
        var (dispatcher, audit, _, _) = Create(DispatchMode.Live, new FakeBroadcast(failure: "Zoom refused the chat message (denied)"));
        await dispatcher.DispatchAsync(Context, [new("p-1", "A", CameraOff, 0.9)], T0, default);
        await dispatcher.DispatchAsync(Context, [new("p-2", "B", CameraOff, 0.9)], T0.AddSeconds(30), default);

        Assert.All(audit.Rows, row => Assert.Equal("broadcast_failed: Zoom refused the chat message (denied)", row.Detail));
    }
}
