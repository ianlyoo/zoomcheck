using System.Diagnostics;
using ZoomCheck.Core.Enums;
using ZoomCheck.Core.Models;
using ZoomCheck.Core.Services;
using ZoomCheck.Vision.Audit;
using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Frames;
using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Policy;

namespace ZoomCheck.Vision.Sessions;

/// <summary>Read-only access to the current roster; the vision module never writes attendance.</summary>
public interface IVisionRoster
{
    Task<AttendanceMatchIndex> GetMatchIndexAsync(CancellationToken cancellationToken);
}

/// <summary>What the operator confirmed and chose when opting in for this meeting.</summary>
public sealed record VisionSessionSettings(
    string MeetingId,
    string Preset,
    VisionEndpoint Reader,
    VisionEndpoint? Classifier,
    bool RemoteEndpointAcknowledged,
    DispatchMode Mode,
    TimeSpan SampleInterval);

public sealed record SampleSummary(
    DateTimeOffset At, int Tiles, int Matched, int Unmatched, int Unreadable, long LatencyMs, string? Error);

public sealed record ParticipantView(
    string PersonId, string Name, string Label, double Confidence, int Streak, int Advisories,
    DateTimeOffset? LastAdvisoryAt, bool NeedsHuman);

/// <summary>
/// One opted-in meeting. Each sample: capture → read tiles → classify → discard the frame →
/// match names to the roster → policy → dispatch → audit.
/// </summary>
public sealed class VisionSession
{
    private readonly IFrameSource _source;
    private readonly ITileReader _reader;
    private readonly ITileClassifier? _classifier;
    private readonly IVisionRoster _roster;
    private readonly IVisionAuditStore _audit;
    private readonly IReadOnlyList<VisionLabel> _labels;
    private readonly double _minConfidence;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _sampleGate = new(1, 1);
    private readonly AuditContext _context;
    private ParticipantView[] _participants = [];

    public VisionSession(
        VisionSessionSettings settings,
        IFrameSource source,
        ITileReader reader,
        ITileClassifier? classifier,
        IVisionRoster roster,
        IVisionAuditStore audit,
        IBroadcastSender broadcast,
        PolicyOptions policyOptions,
        IReadOnlyList<VisionLabel> labels,
        TimeProvider clock)
    {
        Settings = settings;
        _source = source;
        _reader = reader;
        _classifier = classifier;
        _roster = roster;
        _audit = audit;
        _labels = labels;
        _minConfidence = policyOptions.MinConfidence;
        _clock = clock;
        Id = Guid.NewGuid().ToString("N");
        StartedAt = clock.GetUtcNow();
        Policy = new AdvisoryPolicy(policyOptions, labels);
        Queue = new AdvisoryQueue();
        Dispatcher = new AdvisoryDispatcher(audit, Queue, broadcast, policyOptions) { Mode = settings.Mode };
        ModelName = classifier is null ? reader.Model : $"{reader.Model} + {classifier.Model}";
        _context = new AuditContext(Id, settings.MeetingId, ModelName, VisionPrompts.Version);
    }

    public string Id { get; }
    public DateTimeOffset StartedAt { get; }
    public VisionSessionSettings Settings { get; }
    public AdvisoryPolicy Policy { get; }
    public AdvisoryQueue Queue { get; }
    public AdvisoryDispatcher Dispatcher { get; }
    public string ModelName { get; }
    public string SourceKind => _source.Kind;
    public string SourceLabel => _source.Label;
    public SampleSummary? LastSample { get; private set; }
    public DateTimeOffset? NextSampleAt { get; private set; }
    public IReadOnlyList<ParticipantView> Participants => Volatile.Read(ref _participants);

    public Task StartAsync(CancellationToken cancellationToken)
    {
        // "key=value; …" tokens: readable in the database, localized by the dashboard.
        var classifier = Settings.Classifier is { } c ? $"{c.Host} {c.Model}" : "reader";
        return Write(AuditEvents.SessionStarted, Dispatcher.Mode,
            $"notice=confirmed; remote_ack={(Settings.RemoteEndpointAcknowledged ? "yes" : "not_needed")}; " +
            $"source_kind={_source.Kind}; source={_source.Label}; reader={Settings.Reader.Host} {Settings.Reader.Model}; " +
            $"classifier={classifier}; interval_s={Settings.SampleInterval.TotalSeconds:0}", cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
        => Write(AuditEvents.SessionStopped, Dispatcher.Mode, null, cancellationToken);

    public async Task SetModeAsync(DispatchMode mode, CancellationToken cancellationToken)
    {
        if (Dispatcher.Mode == mode)
        {
            return;
        }
        var previous = Dispatcher.Mode;
        Dispatcher.Mode = mode;
        await Write(AuditEvents.ModeChanged, mode, $"from={AdvisoryDispatcher.ModeName(previous)}", cancellationToken);
    }

    public async Task SetPausedAsync(bool paused, CancellationToken cancellationToken)
    {
        if (Policy.Paused == paused)
        {
            return;
        }
        Policy.Paused = paused;
        await Write(paused ? AuditEvents.Paused : AuditEvents.Resumed, Dispatcher.Mode, null, cancellationToken);
    }

    public async Task<QueueItem?> ResolveQueueItemAsync(string id, string status, CancellationToken cancellationToken)
    {
        var item = Queue.Resolve(id, status);
        if (item is not null)
        {
            await _audit.AppendAsync(new VisionAuditEntry(_clock.GetUtcNow(), Id, Settings.MeetingId, AuditEvents.OperatorAction,
                PersonId: item.PersonId, Name: item.Name, Label: item.Label, Mode: "queue", Message: item.Message,
                OperatorAction: item.Status, Detail: item.Id), cancellationToken);
        }
        return item;
    }

    /// <summary>Samples on the interval until cancelled. Pausing skips capture entirely.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            NextSampleAt = _clock.GetUtcNow() + Settings.SampleInterval;
            await Task.Delay(Settings.SampleInterval, _clock, cancellationToken);
            if (Policy.Paused)
            {
                continue;
            }

            try
            {
                await SampleAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                await Write(AuditEvents.Error, Dispatcher.Mode, ex.Message, CancellationToken.None);
            }
        }
    }

    public async Task<SampleSummary> SampleAsync(CancellationToken cancellationToken)
    {
        if (Policy.Paused)
        {
            throw new InvalidOperationException("The vision session is paused.");
        }

        await _sampleGate.WaitAsync(cancellationToken);
        try
        {
            var now = _clock.GetUtcNow();
            var stopwatch = Stopwatch.StartNew();
            FrameReading reading;
            VisionFrame? frame = null;
            try
            {
                frame = await _source.CaptureAsync(cancellationToken);
                reading = await _reader.ReadAsync(frame, _labels, cancellationToken);
                if (reading.Error is null && _classifier is not null && reading.Tiles.Count > 0)
                {
                    reading = await _classifier.ClassifyAsync(frame, reading.Tiles, _labels, cancellationToken);
                }
            }
            catch (FrameSourceException ex)
            {
                reading = FrameReading.Failed(ex.Message);
            }
            finally
            {
                frame?.Discard();
            }
            stopwatch.Stop();

            if (reading.Error is not null)
            {
                Policy.ObserveFailure(now);
                return await Finish(new SampleSummary(now, 0, 0, 0, 0, stopwatch.ElapsedMilliseconds, reading.Error), cancellationToken);
            }

            var index = await _roster.GetMatchIndexAsync(cancellationToken);
            var matched = new Dictionary<string, (RosterPerson Person, TileObservation Tile)>(StringComparer.Ordinal);
            var unmatched = 0;
            foreach (var tile in reading.Tiles)
            {
                var person = Identify(index, tile.NameText);
                if (person is null)
                {
                    unmatched++;
                    if (IsAdvisory(tile.Label))
                    {
                        // Name is the label text as read; no roster person is attached.
                        await _audit.AppendAsync(new VisionAuditEntry(now, Id, Settings.MeetingId, AuditEvents.Decision,
                            Name: tile.NameText, Label: tile.Label, Confidence: tile.Confidence, Rule: PolicyRules.Unmatched,
                            Mode: AdvisoryDispatcher.ModeName(Dispatcher.Mode), Model: ModelName, PromptVersion: VisionPrompts.Version), cancellationToken);
                    }
                    continue;
                }

                // One person in several tiles (duplicate connections): any confident "present"
                // wins, otherwise the most confident reading. Never two decisions per sample.
                if (!matched.TryGetValue(person.Id, out var existing) || Prefer(tile, existing.Tile))
                {
                    matched[person.Id] = (person, tile);
                }
            }

            var advisories = new List<Advisory>();
            foreach (var (person, tile) in matched.Values)
            {
                var decision = Policy.Observe(person.Id, person.Name, tile.Label, tile.Confidence, now);
                if (decision.Outcome == PolicyOutcome.Advisory)
                {
                    advisories.Add(new Advisory(person.Id, person.Name, _labels.Single(label => label.Id == decision.Label), tile.Confidence));
                    continue;
                }
                if (decision.Outcome == PolicyOutcome.Suppressed)
                {
                    Dispatcher.Counts.Suppressed++;
                }
                if (decision.IsAuditable)
                {
                    await _audit.AppendAsync(new VisionAuditEntry(now, Id, Settings.MeetingId, AuditEvents.Decision,
                        PersonId: person.Id, Name: person.Name, Label: tile.Label, Confidence: tile.Confidence, Rule: decision.Rule,
                        Mode: AdvisoryDispatcher.ModeName(Dispatcher.Mode), Model: ModelName, PromptVersion: VisionPrompts.Version,
                        Detail: $"streak={decision.Streak}"), cancellationToken);
                }
            }

            await Dispatcher.DispatchAsync(_context, advisories, now, cancellationToken);
            var unreadable = reading.Tiles.Count(tile => tile.Label == VisionLabel.Unreadable || tile.Confidence < _minConfidence);
            return await Finish(new SampleSummary(now, reading.Tiles.Count, matched.Count, unmatched, unreadable,
                stopwatch.ElapsedMilliseconds, Dispatcher.LastBroadcastError is { } failure ? $"broadcast failed: {failure}" : null), cancellationToken);
        }
        finally
        {
            _sampleGate.Release();
        }
    }

    private async Task<SampleSummary> Finish(SampleSummary summary, CancellationToken cancellationToken)
    {
        LastSample = summary;
        Volatile.Write(ref _participants, Policy.Participants
            .Select(track => new ParticipantView(track.PersonId, track.Name, track.Label, track.Confidence, track.Streak,
                track.Advisories, track.LatestAdvisoryAt, track.NeedsHuman))
            .OrderBy(view => view.Name, StringComparer.CurrentCulture)
            .ToArray());
        await _audit.AppendAsync(new VisionAuditEntry(summary.At, Id, Settings.MeetingId, AuditEvents.Sample,
            Mode: AdvisoryDispatcher.ModeName(Dispatcher.Mode), Model: ModelName, PromptVersion: VisionPrompts.Version,
            Detail: summary.Error is { } error && summary.Tiles == 0
                ? $"error: {error}"
                : $"tiles={summary.Tiles} matched={summary.Matched} unmatched={summary.Unmatched} unreadable={summary.Unreadable} latency_ms={summary.LatencyMs}"),
            cancellationToken);
        return summary;
    }

    private bool IsAdvisory(string label) => _labels.Any(item => item.Id == label && item.Advisory);

    private bool Prefer(TileObservation candidate, TileObservation current)
    {
        var candidatePresent = candidate.Label == VisionLabel.Present && candidate.Confidence >= _minConfidence;
        var currentPresent = current.Label == VisionLabel.Present && current.Confidence >= _minConfidence;
        return candidatePresent != currentPresent ? candidatePresent : candidate.Confidence > current.Confidence;
    }

    /// <summary>
    /// Identity comes only from the tile's name label through the roster matcher (exact,
    /// saved alias, or safe Korean canonicalisation). Ambiguous or fuzzy matches are refused.
    /// </summary>
    internal static RosterPerson? Identify(AttendanceMatchIndex index, string nameText)
    {
        if (string.IsNullOrWhiteSpace(nameText))
        {
            return null;
        }

        var candidate = index.Match(nameText, null);
        if (!Accepted(candidate) && index.ResolveCanonicalName(nameText, null) is { } canonical)
        {
            candidate = index.Match(canonical, null);
        }
        return Accepted(candidate) ? candidate.Person : null;

        static bool Accepted(MatchCandidate candidate)
            => candidate.Person is not null
                && !candidate.NeedsReview
                && candidate.Confidence is MatchConfidence.Verified or MatchConfidence.AliasVerified or MatchConfidence.NameOnly;
    }

    private Task Write(string auditEvent, DispatchMode mode, string? detail, CancellationToken cancellationToken)
        => _audit.AppendAsync(new VisionAuditEntry(_clock.GetUtcNow(), Id, Settings.MeetingId, auditEvent,
            Mode: AdvisoryDispatcher.ModeName(mode), Model: ModelName, PromptVersion: VisionPrompts.Version, Detail: detail), cancellationToken);
}
