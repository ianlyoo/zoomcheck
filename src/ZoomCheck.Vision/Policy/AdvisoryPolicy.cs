using ZoomCheck.Vision.Models;

namespace ZoomCheck.Vision.Policy;

/// <summary>
/// Decides, per participant and per sample, whether an observed state may produce an advisory.
/// Pure and clock-free: every call carries <c>now</c>, so tests drive time explicitly.
/// Order: low confidence → non-advisory state → pause → join grace → debounce → cap → cooldown → global cap.
/// </summary>
public sealed class AdvisoryPolicy
{
    private readonly PolicyOptions _options;
    private readonly Dictionary<string, VisionLabel> _labels;
    private readonly Dictionary<string, ParticipantTrack> _tracks = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _recentAdvisories = new();

    public AdvisoryPolicy(PolicyOptions options, IReadOnlyList<VisionLabel> labels)
    {
        _options = options;
        _labels = labels.ToDictionary(label => label.Id, StringComparer.Ordinal);
    }

    /// <summary>Operator pause. While paused the session takes no samples; any stray observation is suppressed.</summary>
    public bool Paused { get; set; }

    public IReadOnlyCollection<ParticipantTrack> Participants => _tracks.Values;

    public PolicyDecision Observe(string personId, string name, string label, double confidence, DateTimeOffset now)
    {
        if (!_tracks.TryGetValue(personId, out var track))
        {
            track = new ParticipantTrack(personId, name, now);
            _tracks[personId] = track;
        }

        track.Name = name;
        var lowConfidence = label != VisionLabel.Unreadable && confidence < _options.MinConfidence;
        var effective = lowConfidence || !_labels.ContainsKey(label) ? VisionLabel.Unreadable : label;
        if (effective == track.Label)
        {
            track.Streak++;
        }
        else
        {
            track.Label = effective;
            track.Streak = 1;
        }
        track.Confidence = confidence;
        track.LastSeenAt = now;

        var original = _labels.GetValueOrDefault(label);
        if (lowConfidence)
        {
            // Only worth recording when the model hinted at an advisory state.
            return Decide(PolicyOutcome.None, original?.Advisory == true ? PolicyRules.LowConfidence : null);
        }
        if (!_labels[effective].Advisory)
        {
            return Decide(PolicyOutcome.None, null);
        }
        if (Paused)
        {
            return Decide(PolicyOutcome.Suppressed, PolicyRules.Paused);
        }
        if (now - track.FirstSeenAt < TimeSpan.FromSeconds(_options.JoinGraceSeconds))
        {
            return Decide(PolicyOutcome.Suppressed, PolicyRules.JoinGrace);
        }
        if (track.Streak < _options.DebounceSamples)
        {
            return Decide(PolicyOutcome.Suppressed, PolicyRules.Debounce);
        }
        if (track.Advisories >= _options.MaxPerParticipant)
        {
            if (track.NeedsHuman)
            {
                return Decide(PolicyOutcome.Suppressed, PolicyRules.ParticipantCap);
            }
            track.NeedsHuman = true;
            return Decide(PolicyOutcome.NeedsHuman, PolicyRules.NeedsHuman);
        }
        if (track.LastAdvisoryAt.TryGetValue(effective, out var last) && now - last < TimeSpan.FromMinutes(_options.CooldownMinutes))
        {
            return Decide(PolicyOutcome.Suppressed, PolicyRules.Cooldown);
        }

        while (_recentAdvisories.Count > 0 && now - _recentAdvisories.Peek() >= TimeSpan.FromMinutes(1))
        {
            _recentAdvisories.Dequeue();
        }
        if (_recentAdvisories.Count >= _options.GlobalPerMinute)
        {
            return Decide(PolicyOutcome.Suppressed, PolicyRules.GlobalCap);
        }

        _recentAdvisories.Enqueue(now);
        track.Advisories++;
        track.LastAdvisoryAt[effective] = now;
        return Decide(PolicyOutcome.Advisory, PolicyRules.Advisory);

        PolicyDecision Decide(PolicyOutcome outcome, string? rule)
            => new(outcome, effective, confidence, rule, track.Streak);
    }

    /// <summary>
    /// The model failed for this frame: every tracked participant is treated as unreadable,
    /// which breaks any streak so a failure can never complete a debounce.
    /// </summary>
    public void ObserveFailure(DateTimeOffset now)
    {
        foreach (var track in _tracks.Values)
        {
            track.Label = VisionLabel.Unreadable;
            track.Streak = 0;
            track.Confidence = 0;
            track.LastSeenAt = now;
        }
    }
}

public sealed class ParticipantTrack(string personId, string name, DateTimeOffset firstSeenAt)
{
    public string PersonId { get; } = personId;
    public string Name { get; set; } = name;
    public DateTimeOffset FirstSeenAt { get; } = firstSeenAt;
    public DateTimeOffset LastSeenAt { get; set; } = firstSeenAt;
    public string Label { get; set; } = string.Empty;
    public double Confidence { get; set; }
    public int Streak { get; set; }
    public int Advisories { get; set; }
    public bool NeedsHuman { get; set; }
    public Dictionary<string, DateTimeOffset> LastAdvisoryAt { get; } = new(StringComparer.Ordinal);
    public DateTimeOffset? LatestAdvisoryAt => LastAdvisoryAt.Count == 0 ? null : LastAdvisoryAt.Values.Max();
}
