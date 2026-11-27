using ZoomCheck.Vision.Audit;
using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Policy;
using ZoomCheck.Vision.Sessions;

namespace ZoomCheck.Vision.Tests;

public sealed class VisionSessionTests
{
    private readonly TestClock _clock = new(new DateTimeOffset(2026, 11, 27, 5, 0, 0, TimeSpan.Zero));
    private readonly MemoryAuditStore _audit = new();
    private readonly FakeBroadcast _broadcast = new();
    private readonly FixedRoster _roster = new("윤태오", "장보미", "유영인", "Alex Kim");

    private (VisionSession Session, FixedSource Source) Create(ITileReader reader, DispatchMode mode = DispatchMode.DryRun)
    {
        VisionEndpoint.TryCreate("https://models.example/v1", "stub-reader", out var endpoint, out _);
        var source = new FixedSource(_clock);
        var session = new VisionSession(
            new VisionSessionSettings("123 456 7890", "openai-compatible", endpoint!, null, true, mode, TimeSpan.FromSeconds(20)),
            source, reader, null, _roster, _audit, _broadcast, new PolicyOptions { JoinGraceSeconds = 0 }, VisionLabel.Defaults, _clock);
        return (session, source);
    }

    private async Task<SampleSummary> Sample(VisionSession session)
    {
        var summary = await session.SampleAsync(default);
        _clock.Advance(TimeSpan.FromSeconds(20));
        return summary;
    }

    [Fact]
    public async Task Frames_are_zeroed_after_each_sample()
    {
        var reader = new ScriptedReader(Tiles.Reading(Tiles.Of("윤태오", "present")));
        var (session, source) = Create(reader);
        await Sample(session);
        await Sample(session);

        Assert.Equal(2, source.Buffers.Count);
        Assert.All(reader.Frames, frame => Assert.True(frame.IsDiscarded));
        Assert.All(source.Buffers, buffer => Assert.All(buffer, value => Assert.Equal(0, value)));
    }

    [Fact]
    public async Task Two_consecutive_camera_off_readings_produce_one_dry_run_advisory()
    {
        var reading = Tiles.Reading(Tiles.Of("윤태오", "camera_off", 0.92), Tiles.Of("장보미", "present"));
        var (session, _) = Create(new ScriptedReader(reading));
        await session.StartAsync(default);

        var first = await Sample(session);
        var second = await Sample(session);

        Assert.Equal((2, 2, 0, 0, null), (first.Tiles, first.Matched, first.Unmatched, first.Unreadable, first.Error));
        var decisions = _audit.Rows.Where(row => row.Event == AuditEvents.Decision).ToArray();
        Assert.Equal([PolicyRules.Debounce, PolicyRules.Advisory], decisions.Select(row => row.Rule!).ToArray());
        Assert.Equal(("윤태오", "would_send", "dryRun"), (decisions[1].Name, decisions[1].Detail, decisions[1].Mode));
        Assert.Equal(1, session.Dispatcher.Counts.WouldSend);
        Assert.Empty(_broadcast.Messages);
        Assert.Contains("participants notified: confirmed", _audit.Rows[0].Detail);
        Assert.Equal(2, _audit.Rows.Count(row => row.Event == AuditEvents.Sample));
        Assert.All(_audit.Rows, row => Assert.Equal(VisionPrompts.Version, row.PromptVersion));
        Assert.Equal("camera_off", session.Participants.Single(p => p.Name == "윤태오").Label);
        Assert.Equal(2, second.Matched);
    }

    [Fact]
    public async Task A_model_failure_marks_everyone_unreadable_and_never_advises()
    {
        var reader = new ScriptedReader(
            Tiles.Reading(Tiles.Of("윤태오", "camera_off")),
            FrameReading.Failed("reader returned HTTP 500"),
            Tiles.Reading(Tiles.Of("윤태오", "camera_off")));
        var (session, _) = Create(reader);

        await Sample(session);
        var failed = await Sample(session);
        await Sample(session);

        Assert.Equal("reader returned HTTP 500", failed.Error);
        Assert.Equal(0, session.Dispatcher.Counts.WouldSend);
        Assert.Contains(_audit.Rows, row => row.Event == AuditEvents.Sample && row.Detail == "error: reader returned HTTP 500");
        Assert.All(_audit.Rows.Where(row => row.Event == AuditEvents.Decision), row => Assert.Equal(PolicyRules.Debounce, row.Rule));
    }

    [Fact]
    public async Task Unmatched_names_are_audited_but_never_advised()
    {
        var (session, _) = Create(new ScriptedReader(Tiles.Reading(Tiles.Of("iPad (2)", "camera_off"), Tiles.Of("", "away"))));
        await Sample(session);
        await Sample(session);

        Assert.Equal(0, session.Dispatcher.Counts.WouldSend);
        Assert.Empty(session.Participants);
        var unmatched = _audit.Rows.Where(row => row.Rule == PolicyRules.Unmatched).ToArray();
        Assert.Equal(4, unmatched.Length);
        Assert.Contains(unmatched, row => row.Detail == "name label read as \"iPad (2)\"");
        Assert.All(unmatched, row => Assert.Null(row.PersonId));
    }

    [Fact]
    public async Task Name_labels_match_through_the_roster_matcher_including_safe_korean_reordering()
    {
        var (session, _) = Create(new ScriptedReader(Tiles.Reading(Tiles.Of("영인 유", "present"), Tiles.Of("alex kim", "present"))));
        var summary = await Sample(session);
        Assert.Equal(2, summary.Matched);
        Assert.Equal(["Alex Kim", "유영인"], session.Participants.Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public async Task One_person_in_two_tiles_is_decided_once_and_any_confident_present_wins()
    {
        var (session, _) = Create(new ScriptedReader(Tiles.Reading(Tiles.Of("윤태오", "camera_off", 0.95), Tiles.Of("윤태오", "present", 0.9))));
        await Sample(session);
        await Sample(session);

        Assert.Equal("present", session.Participants.Single().Label);
        Assert.Equal(0, session.Dispatcher.Counts.WouldSend);
        Assert.DoesNotContain(_audit.Rows, row => row.Event == AuditEvents.Decision);
    }

    [Fact]
    public async Task Queue_and_operator_actions_are_audited()
    {
        var (session, _) = Create(new ScriptedReader(Tiles.Reading(Tiles.Of("장보미", "away"))), DispatchMode.Queue);
        await Sample(session);
        await Sample(session);

        var draft = session.Queue.List().Single();
        Assert.StartsWith("장보미님", draft.Message);
        var resolved = await session.ResolveQueueItemAsync(draft.Id, QueueStatus.Sent, default);
        Assert.Equal(QueueStatus.Sent, resolved!.Status);
        Assert.Null(await session.ResolveQueueItemAsync("q-999", QueueStatus.Dismissed, default));
        Assert.Contains(_audit.Rows, row => row.Event == AuditEvents.OperatorAction && row.OperatorAction == QueueStatus.Sent && row.Name == "장보미");
    }

    [Fact]
    public async Task Pause_stops_sampling_and_mode_changes_are_audited()
    {
        var (session, source) = Create(new ScriptedReader(Tiles.Reading(Tiles.Of("윤태오", "camera_off"))));
        await session.SetPausedAsync(true, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SampleAsync(default));
        Assert.Empty(source.Buffers);
        await session.SetPausedAsync(false, default);
        await session.SetModeAsync(DispatchMode.Live, default);
        await session.StopAsync(default);

        Assert.Equal([AuditEvents.Paused, AuditEvents.Resumed, AuditEvents.ModeChanged, AuditEvents.SessionStopped],
            _audit.Rows.Select(row => row.Event).ToArray());
        Assert.Equal(("live", "from dryRun"), (_audit.Rows[2].Mode, _audit.Rows[2].Detail));
    }

    [Fact]
    public async Task Live_mode_broadcasts_without_names_and_reports_failures_in_the_sample()
    {
        _broadcast.IsAvailable = false;
        var (session, _) = Create(new ScriptedReader(Tiles.Reading(Tiles.Of("윤태오", "camera_off"))), DispatchMode.Live);
        await Sample(session);
        var summary = await Sample(session);

        Assert.StartsWith("broadcast failed:", summary.Error);
        Assert.Contains(_audit.Rows, row => row.Detail?.StartsWith("broadcast_failed", StringComparison.Ordinal) == true);
    }
}
