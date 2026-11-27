namespace ZoomCheck.Vision.Policy;

public sealed class PolicyOptions
{
    /// <summary>Consecutive samples a state must persist before any advisory (one misread never messages anyone).</summary>
    public int DebounceSamples { get; set; } = 2;

    /// <summary>Minimum gap between advisories to one participant for the same reason.</summary>
    public int CooldownMinutes { get; set; } = 10;

    /// <summary>Advisories per participant per session; after that the participant is flagged for a human.</summary>
    public int MaxPerParticipant { get; set; } = 3;

    /// <summary>Advisories across everyone in any rolling minute.</summary>
    public int GlobalPerMinute { get; set; } = 6;

    /// <summary>No advisory during the first seconds after a participant is first seen.</summary>
    public int JoinGraceSeconds { get; set; } = 120;

    /// <summary>Model answers below this probability count as unreadable.</summary>
    public double MinConfidence { get; set; } = 0.7;

    /// <summary>Live mode: minimum gap between two meeting-chat broadcasts for the same reason.</summary>
    public int BroadcastCooldownMinutes { get; set; } = 5;

    public PolicyOptions Validated()
    {
        DebounceSamples = Math.Clamp(DebounceSamples, 1, 20);
        CooldownMinutes = Math.Clamp(CooldownMinutes, 1, 240);
        MaxPerParticipant = Math.Clamp(MaxPerParticipant, 1, 20);
        GlobalPerMinute = Math.Clamp(GlobalPerMinute, 1, 120);
        JoinGraceSeconds = Math.Clamp(JoinGraceSeconds, 0, 3600);
        MinConfidence = Math.Clamp(MinConfidence, 0.5, 0.99);
        BroadcastCooldownMinutes = Math.Clamp(BroadcastCooldownMinutes, 1, 240);
        return this;
    }
}
