using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Policy;

namespace ZoomCheck.Vision.Tests;

public sealed class AdvisoryPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 27, 5, 0, 0, TimeSpan.Zero);

    private static AdvisoryPolicy Policy(Action<PolicyOptions>? configure = null)
    {
        var options = new PolicyOptions { JoinGraceSeconds = 0 };
        configure?.Invoke(options);
        return new AdvisoryPolicy(options.Validated(), VisionLabel.Defaults);
    }

    [Fact]
    public void A_single_sample_never_advises_the_second_consecutive_one_does()
    {
        var policy = Policy();
        var first = policy.Observe("p-1", "윤태오", "camera_off", 0.9, T0);
        var second = policy.Observe("p-1", "윤태오", "camera_off", 0.9, T0.AddSeconds(20));

        Assert.Equal((PolicyOutcome.Suppressed, PolicyRules.Debounce, 1), (first.Outcome, first.Rule, first.Streak));
        Assert.Equal((PolicyOutcome.Advisory, PolicyRules.Advisory, 2), (second.Outcome, second.Rule, second.Streak));
    }

    [Fact]
    public void A_state_change_restarts_the_streak()
    {
        var policy = Policy();
        policy.Observe("p-1", "A", "camera_off", 0.9, T0);
        policy.Observe("p-1", "A", "present", 0.9, T0.AddSeconds(20));
        var afterReturn = policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(40));
        var away = policy.Observe("p-1", "A", "away", 0.9, T0.AddSeconds(60));

        Assert.Equal(PolicyRules.Debounce, afterReturn.Rule);
        Assert.Equal((PolicyRules.Debounce, 1), (away.Rule, away.Streak));
    }

    [Fact]
    public void Present_and_unreadable_never_lead_to_anything_auditable()
    {
        var policy = Policy();
        for (var i = 0; i < 5; i++)
        {
            Assert.False(policy.Observe("p-1", "A", "present", 0.99, T0.AddSeconds(20 * i)).IsAuditable);
            Assert.False(policy.Observe("p-2", "B", "unreadable", 0, T0.AddSeconds(20 * i)).IsAuditable);
        }
    }

    [Fact]
    public void Cooldown_holds_a_repeat_for_ten_minutes_per_reason()
    {
        var policy = Policy();
        policy.Observe("p-1", "A", "camera_off", 0.9, T0);
        Assert.Equal(PolicyOutcome.Advisory, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(20)).Outcome);

        Assert.Equal(PolicyRules.Cooldown, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddMinutes(5)).Rule);
        Assert.Equal(PolicyRules.Cooldown, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(20).AddMinutes(10).AddSeconds(-1)).Rule);
        Assert.Equal(PolicyOutcome.Advisory, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(20).AddMinutes(10)).Outcome);
    }

    [Fact]
    public void Cooldown_is_per_reason()
    {
        var policy = Policy();
        policy.Observe("p-1", "A", "camera_off", 0.9, T0);
        policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(20));
        policy.Observe("p-1", "A", "away", 0.9, T0.AddSeconds(40));
        Assert.Equal(PolicyOutcome.Advisory, policy.Observe("p-1", "A", "away", 0.9, T0.AddSeconds(60)).Outcome);
    }

    [Fact]
    public void After_the_per_participant_cap_a_human_takes_over_once_then_silence()
    {
        var policy = Policy(options => { options.MaxPerParticipant = 3; options.CooldownMinutes = 1; });
        var at = T0;
        var outcomes = new List<PolicyDecision>();
        for (var i = 0; i < 16; i++, at = at.AddSeconds(30))
        {
            outcomes.Add(policy.Observe("p-1", "A", "camera_off", 0.9, at));
        }

        Assert.Equal(3, outcomes.Count(d => d.Outcome == PolicyOutcome.Advisory));
        Assert.Single(outcomes, d => d.Outcome == PolicyOutcome.NeedsHuman);
        Assert.Equal(PolicyRules.ParticipantCap, outcomes[^1].Rule);
        Assert.True(policy.Participants.Single().NeedsHuman);
    }

    [Fact]
    public void Global_cap_limits_advisories_across_everyone_per_minute()
    {
        var policy = Policy(options => options.GlobalPerMinute = 2);
        foreach (var id in new[] { "p-1", "p-2", "p-3" })
        {
            policy.Observe(id, id, "camera_off", 0.9, T0);
        }

        var decisions = new[] { "p-1", "p-2", "p-3" }.Select(id => policy.Observe(id, id, "camera_off", 0.9, T0.AddSeconds(20))).ToArray();
        Assert.Equal(2, decisions.Count(d => d.Outcome == PolicyOutcome.Advisory));
        Assert.Equal(PolicyRules.GlobalCap, decisions[2].Rule);

        // A minute after the first advisories the window has room again.
        Assert.Equal(PolicyOutcome.Advisory, policy.Observe("p-3", "p-3", "camera_off", 0.9, T0.AddSeconds(80)).Outcome);
    }

    [Fact]
    public void Join_grace_holds_advisories_for_new_participants()
    {
        var policy = Policy(options => options.JoinGraceSeconds = 120);
        policy.Observe("p-1", "A", "camera_off", 0.9, T0);
        Assert.Equal(PolicyRules.JoinGrace, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(60)).Rule);
        Assert.Equal(PolicyOutcome.Advisory, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(120)).Outcome);
    }

    [Fact]
    public void Low_confidence_counts_as_unreadable_and_breaks_the_streak()
    {
        var policy = Policy();
        policy.Observe("p-1", "A", "camera_off", 0.9, T0);
        var doubtful = policy.Observe("p-1", "A", "camera_off", 0.5, T0.AddSeconds(20));
        var next = policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(40));

        Assert.Equal((PolicyOutcome.None, PolicyRules.LowConfidence, VisionLabel.Unreadable), (doubtful.Outcome, doubtful.Rule, doubtful.Label));
        Assert.Equal(PolicyRules.Debounce, next.Rule);
    }

    [Fact]
    public void Pause_suppresses_any_observation()
    {
        var policy = Policy();
        policy.Observe("p-1", "A", "camera_off", 0.9, T0);
        policy.Paused = true;
        Assert.Equal(PolicyRules.Paused, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(20)).Rule);
        policy.Paused = false;
        Assert.Equal(PolicyOutcome.Advisory, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(40)).Outcome);
    }

    [Fact]
    public void A_model_failure_resets_every_streak()
    {
        var policy = Policy();
        policy.Observe("p-1", "A", "camera_off", 0.9, T0);
        policy.ObserveFailure(T0.AddSeconds(20));
        Assert.Equal(VisionLabel.Unreadable, policy.Participants.Single().Label);
        Assert.Equal(PolicyRules.Debounce, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(40)).Rule);
    }

    [Fact]
    public void Configured_labels_drive_advisory_eligibility()
    {
        var labels = VisionLabel.Validate([
            new VisionLabel("present", "A person is visible.", false),
            new VisionLabel("screen_dark", "The tile is completely black.", true, PrivateTemplate: "{name}님, 화면이 어두워요."),
        ]);
        var policy = new AdvisoryPolicy(new PolicyOptions { JoinGraceSeconds = 0 }, labels);
        policy.Observe("p-1", "A", "screen_dark", 0.9, T0);
        Assert.Equal(PolicyOutcome.Advisory, policy.Observe("p-1", "A", "screen_dark", 0.9, T0.AddSeconds(20)).Outcome);
        Assert.Equal(VisionLabel.Unreadable, policy.Observe("p-1", "A", "camera_off", 0.9, T0.AddSeconds(40)).Label);
    }
}
