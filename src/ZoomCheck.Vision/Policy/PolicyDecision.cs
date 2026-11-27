namespace ZoomCheck.Vision.Policy;

/// <summary>Audit rule names; also the reason a would-be advisory was held back.</summary>
public static class PolicyRules
{
    public const string Advisory = "advisory";
    public const string Debounce = "debounce";
    public const string Cooldown = "cooldown";
    public const string ParticipantCap = "participant_cap";
    public const string NeedsHuman = "needs_human";
    public const string GlobalCap = "global_cap";
    public const string JoinGrace = "join_grace";
    public const string LowConfidence = "low_confidence";
    public const string Unmatched = "unmatched";
    public const string Paused = "paused";
}

public enum PolicyOutcome
{
    /// <summary>Nothing to decide (a non-advisory state such as present).</summary>
    None,
    /// <summary>An advisory-eligible state was held back; <see cref="PolicyDecision.Rule"/> says why.</summary>
    Suppressed,
    /// <summary>Send (or, in dry-run, record) an advisory.</summary>
    Advisory,
    /// <summary>The participant reached the per-session cap; hand over to a person.</summary>
    NeedsHuman,
}

public sealed record PolicyDecision(PolicyOutcome Outcome, string Label, double Confidence, string? Rule, int Streak)
{
    /// <summary>Whether the audit log should hold this decision (everything except plain non-advisory states).</summary>
    public bool IsAuditable => Outcome != PolicyOutcome.None || Rule is not null;
}
