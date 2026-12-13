using System.Security.Cryptography;
using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using ZoomCheck.Backend.Contracts;
using ZoomCheck.Backend.Options;
using ZoomCheck.Core.Services;
using ZoomCheck.Relay.Contracts;

namespace ZoomCheck.Backend.Services;

public sealed partial class ZoomRelayService : IDisposable
{
    private readonly object _gate = new();
    private readonly ZoomRelayClient _client;
    private readonly ZoomAppBridgeService _bridge;
    private readonly ZoomRelayOptions _options;
    private readonly ZoomRelaySettingsStore _settings;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<ZoomRelayCommandResultPayload>> _pendingCommands = new(StringComparer.Ordinal);
    private RelaySession? _session;
    private long _settingsVersion;

    public ZoomRelayService(
        ZoomRelayClient client,
        ZoomAppBridgeService bridge,
        IOptions<ZoomRelayOptions> options,
        ZoomRelaySettingsStore settings,
        TimeProvider timeProvider)
    {
        _client = client;
        _bridge = bridge;
        _options = options.Value;
        _settings = settings;
        _timeProvider = timeProvider;
        _settings.Changed += OnSettingsChanged;
    }

    public bool IsConfigured => _client.IsConfigured;

    public async Task<ZoomAppPairingCodeResponse> CreatePairingCodeAsync(
        CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
        {
            throw new ZoomRelayException("The ZoomCheck relay URL is not configured.");
        }

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var settingsVersion = Volatile.Read(ref _settingsVersion);
                var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
                var keyPair = ZoomRelayCryptography.CreateKeyPair();
                try
                {
                    var result = await _client.RegisterAsync(
                        new CreatePairingRequest(code, ZoomRelayCryptography.ExportPublicKey(keyPair)),
                        cancellationToken);
                    if (settingsVersion != Volatile.Read(ref _settingsVersion))
                    {
                        keyPair.Dispose();
                        continue;
                    }

                    var created = new RelaySession(
                        result.SessionId, result.DesktopToken, result.Salt, result.ExpiresAt, keyPair, settingsVersion);
                    if (_session is not null) await RevokeAsync(_session);
                    ReplaceSession(created);
                    return new ZoomAppPairingCodeResponse(
                        code, result.ExpiresAt, _client.CompanionUrl()?.AbsoluteUri);
                }
                catch (ZoomRelayException) when (attempt < 4)
                {
                    keyPair.Dispose();
                }
                catch
                {
                    keyPair.Dispose();
                    throw;
                }
            }

            throw new ZoomRelayException("Could not reserve a unique relay pairing code. Try again.");
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public async Task<long> RequestSyncAsync(CancellationToken cancellationToken = default)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            return await RequestSnapshotAsync(RequireConnectedSession(), cancellationToken);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    // All outbound commands, including a request for fresh sharing evidence, use the session gate.
    private async Task<long> RequestSnapshotAsync(RelaySession session, CancellationToken ct)
    {
        var sequence = ++session.SendSequence;
        session.LastSyncRequest = _timeProvider.GetUtcNow();
        var envelope = ZoomRelayCryptography.Encrypt(
            new { requestedAt = session.LastSyncRequest }, session.Keys!.DesktopToCompanion,
            session.Id, RelayDirection.DesktopToCompanion, sequence, "sync-request");
        await _client.SendDesktopAsync(session.Id, session.Token, envelope, ct);
        return sequence;
    }

    public Task<ZoomRelayCommandResultPayload> RenameParticipantAsync(
        string participantUuid,
        string screenName,
        CancellationToken cancellationToken = default)
        => SendCommandAsync(
            "rename-participant",
            "setParticipantScreenName",
            "The connected Zoom client does not support changing participant screen names.",
            commandId => new ZoomRelayRenameCommandPayload(commandId, participantUuid, screenName, _timeProvider.GetUtcNow()),
            "Zoom did not confirm the participant rename request in time.",
            cancellationToken);

    /// <summary>
    /// Asks the paired companion to post one message to the meeting chat (Zoom Apps
    /// <c>sendMessageToChat</c>). Used only by the vision module's live non-naming broadcast.
    /// </summary>
    public Task<ZoomRelayCommandResultPayload> BroadcastMessageAsync(
        string message,
        CancellationToken cancellationToken = default)
        => SendCommandAsync(
            "broadcast-message",
            "sendMessageToChat",
            "The connected Zoom client does not support sending chat messages.",
            commandId => new ZoomRelayBroadcastCommandPayload(commandId, message, _timeProvider.GetUtcNow()),
            "Zoom did not confirm the chat message in time.",
            cancellationToken);

    /// <summary>The companion is paired, online, and reports <c>sendMessageToChat</c>.</summary>
    public bool CanBroadcast
    {
        get
        {
            if (!GetStatus().Connected)
            {
                return false;
            }
            lock (_gate)
            {
                return _session?.SupportedApis.Contains("sendMessageToChat") == true;
            }
        }
    }

    private async Task<ZoomRelayCommandResultPayload> SendCommandAsync(
        string messageType,
        string requiredApi,
        string unsupportedMessage,
        Func<string, object> createPayload,
        string timeoutMessage,
        CancellationToken cancellationToken)
    {
        var commandId = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<ZoomRelayCommandResultPayload>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            RelaySession session;
            long sequence;
            lock (_gate)
            {
                session = RequireConnectedSession();
                if (!session.SupportedApis.Contains(requiredApi))
                {
                    throw new ZoomAppBridgeException(ZoomAppBridgeError.UnsupportedClient, unsupportedMessage);
                }
                sequence = ++session.SendSequence;
            }

            if (!_pendingCommands.TryAdd(commandId, completion))
            {
                throw new ZoomRelayCommandException("Could not create a unique relay command.");
            }

            var envelope = ZoomRelayCryptography.Encrypt(
                createPayload(commandId),
                session.Keys!.DesktopToCompanion,
                session.Id,
                RelayDirection.DesktopToCompanion,
                sequence,
                messageType);
            await _client.SendDesktopAsync(session.Id, session.Token, envelope, cancellationToken);
        }
        catch
        {
            _pendingCommands.TryRemove(commandId, out _);
            throw;
        }
        finally
        {
            _sessionGate.Release();
        }

        try
        {
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(12), cancellationToken);
        }
        catch (TimeoutException ex)
        {
            throw new ZoomRelayCommandException(timeoutMessage, ex);
        }
        finally
        {
            _pendingCommands.TryRemove(commandId, out _);
        }
    }

    public ZoomAppBridgeStatus GetStatus()
    {
        var currentVersion = Volatile.Read(ref _settingsVersion);
        lock (_gate)
        {
            if (_session is null
                || _session.SettingsVersion != currentVersion
                || _session.ExpiresAt <= _timeProvider.GetUtcNow())
            {
                return EmptyStatus();
            }

            var onlineWindow = TimeSpan.FromSeconds(Math.Clamp(_options.OfflineSeconds, 5, 120));
            return new ZoomAppBridgeStatus(
                _session.Keys is not null
                    && _session.LastSeenAt is not null
                    && _timeProvider.GetUtcNow() - _session.LastSeenAt <= onlineWindow,
                _session.MeetingId,
                _session.MeetingUuid,
                _session.Role,
                _session.ConnectedAt,
                _session.LastSeenAt,
                _session.LastSnapshotAt,
                _session.ActiveParticipants,
                _session.SendSequence,
                _client.CompanionUrl()?.AbsoluteUri,
                _session.Keys is null ? _session.ExpiresAt : null,
                "relay",
                _session.Keys is not null);
        }
    }

    public async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            RelaySession? session;
            var currentVersion = Volatile.Read(ref _settingsVersion);
            lock (_gate)
            {
                if (_session is not null && _session.SettingsVersion != currentVersion)
                {
                    _session.Dispose();
                    _session = null;
                }
                session = _session;
            }
            if (session is null || session.ExpiresAt <= _timeProvider.GetUtcNow())
            {
                return;
            }

            var response = await _client.PollDesktopAsync(
                session.Id, session.Token, session.LastReceivedSequence, cancellationToken);
            if (session.SettingsVersion != Volatile.Read(ref _settingsVersion))
            {
                return;
            }
            session.ExpiresAt = response.ExpiresAt;
            if (response.ServerTime is { } serverTime)
                session.RelayOffset = serverTime - _timeProvider.GetUtcNow();
            if (response.Connected && session.Keys is null && !string.IsNullOrWhiteSpace(response.PeerPublicKey))
            {
                session.Keys = ZoomRelayCryptography.DeriveKeys(
                    session.KeyPair, response.PeerPublicKey, session.Salt, session.Id);
                session.ConnectedAt = _timeProvider.GetUtcNow();
            }
            if (session.Keys is null)
            {
                return;
            }

            var updated = false;
            foreach (var envelope in response.Messages.OrderBy(item => item.Sequence))
            {
                if (envelope.Sequence <= session.LastReceivedSequence)
                {
                    continue;
                }

                if (string.Equals(envelope.MessageType, "participant-snapshot", StringComparison.Ordinal))
                {
                    var payload = ZoomRelayCryptography.Decrypt<ZoomRelaySnapshotPayload>(
                        envelope, session.Keys.CompanionToDesktop, session.Id, RelayDirection.CompanionToDesktop);
                    // Once AES-GCM authentication succeeds this sequence is consumed, even if the
                    // business payload is rejected. Otherwise one malformed/first-empty message can
                    // poison the queue and be replayed forever instead of waiting for a new snapshot.
                    session.LastReceivedSequence = envelope.Sequence;
                    // A v0.8 companion can send a null UUID after a transient SDK failure.
                    // Do not let that unverified list overwrite the last verified board.
                    if (MissingOccurrence(session, payload.MeetingId, payload.MeetingUuid))
                    {
                        session.WaitingForOccurrence = true;
                        continue;
                    }
                    var result = await _bridge.IngestRelaySnapshotAsync(payload, cancellationToken);
                    session.WaitingForOccurrence = false;
                    session.LastSeenAt = _timeProvider.GetUtcNow();
                    await CheckMeetingAsync(session, result.MeetingId, payload.MeetingUuid);
                    updated = true;
                    session.MeetingId = result.MeetingId;
                    session.MeetingUuid = payload.MeetingUuid;
                    session.Role = NormalizeRole(payload.Role);
                    session.SetSupportedApis(payload.SupportedApis);
                    session.LastSnapshotAt = payload.CapturedAt;
                    session.ActiveParticipants = result.PresentCount;
                }
                else if (string.Equals(envelope.MessageType, "heartbeat", StringComparison.Ordinal))
                {
                    var payload = ZoomRelayCryptography.Decrypt<ZoomRelayHeartbeatPayload>(
                        envelope, session.Keys.CompanionToDesktop, session.Id, RelayDirection.CompanionToDesktop);
                    session.LastReceivedSequence = envelope.Sequence;
                    var validated = _bridge.ValidateRelayHeartbeat(payload);
                    if (MissingOccurrence(session, validated.MeetingId, payload.MeetingUuid)) continue;
                    await CheckMeetingAsync(session, validated.MeetingId, payload.MeetingUuid);
                    session.MeetingId = validated.MeetingId;
                    session.MeetingUuid = payload.MeetingUuid;
                    if (payload.WaitingForOccurrence) session.WaitingForOccurrence = true;
                    session.Role = validated.Role;
                    session.SetSupportedApis(payload.SupportedApis);
                    session.LastSeenAt = _timeProvider.GetUtcNow();
                }
                else if (string.Equals(envelope.MessageType, "rename-participant-result", StringComparison.Ordinal)
                    || string.Equals(envelope.MessageType, "broadcast-message-result", StringComparison.Ordinal))
                {
                    var payload = ZoomRelayCryptography.Decrypt<ZoomRelayCommandResultPayload>(
                        envelope, session.Keys.CompanionToDesktop, session.Id, RelayDirection.CompanionToDesktop);
                    session.LastReceivedSequence = envelope.Sequence;
                    session.LastSeenAt = _timeProvider.GetUtcNow();
                    if (!string.IsNullOrWhiteSpace(payload.CommandId)
                        && _pendingCommands.TryGetValue(payload.CommandId, out var pending))
                    {
                        pending.TrySetResult(payload);
                    }
                }
                else
                {
                    // Authenticate and acknowledge forward-compatible messages, but they do not
                    // establish participant-source liveness on their own.
                    _ = ZoomRelayCryptography.Decrypt<System.Text.Json.JsonElement>(
                        envelope, session.Keys.CompanionToDesktop, session.Id, RelayDirection.CompanionToDesktop);
                    session.LastReceivedSequence = envelope.Sequence;
                    if (envelope.MessageType == "companion-disconnect")
                    {
                        session.Share = null;
                        session.MeetingUuid = null;
                        session.MeetingId = null;
                        session.LastSeenAt = null;
                        session.LastSnapshotAt = null;
                    }
                }
            }
            if (session.SettingsVersion == Volatile.Read(ref _settingsVersion) && session.Share is not null)
            {
                if (updated) await SendLatestAsync(session, cancellationToken);
                await RequestMissingSnapshotAsync(session, cancellationToken);
            }
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private static bool MissingOccurrence(RelaySession session, string? id, string? uuid)
        => !string.IsNullOrWhiteSpace(session.MeetingUuid) && string.IsNullOrWhiteSpace(uuid)
            && MeetingIdNormalizer.TryNormalize(id, out var normalized) && normalized == session.MeetingId;

    private RelaySession RequireConnectedSession()
    {
        if (_session is null
            || _session.SettingsVersion != Volatile.Read(ref _settingsVersion)
            || _session.ExpiresAt <= _timeProvider.GetUtcNow()
            || _session.Keys is null)
        {
            throw new ZoomAppBridgeException(
                ZoomAppBridgeError.NotConnected,
                "Open ZoomCheck inside the current Zoom meeting and enter a new pairing code.");
        }
        return _session;
    }

    private ZoomAppBridgeStatus EmptyStatus()
        => new(false, null, null, null, null, null, null, 0, 0,
            _client.CompanionUrl()?.AbsoluteUri, null, "relay");

    private static string? NormalizeRole(string? role)
        => string.Equals(role, "host", StringComparison.OrdinalIgnoreCase) ? "host"
            : string.Equals(role, "cohost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(role, "co-host", StringComparison.OrdinalIgnoreCase) ? "coHost"
            : role;

    private void OnSettingsChanged()
    {
        Interlocked.Increment(ref _settingsVersion);
        FailPendingCommands("The ZoomCheck relay URL changed before Zoom confirmed the command.");
    }

    private void ReplaceSession(RelaySession session)
    {
        FailPendingCommands("The Zoom relay session changed before Zoom confirmed the command.");
        lock (_gate)
        {
            _session?.Dispose();
            _session = session;
        }
    }

    public void Dispose()
    {
        _settings.Changed -= OnSettingsChanged;
        FailPendingCommands("The Zoom relay service stopped before Zoom confirmed the command.");
        lock (_gate)
        {
            _session?.Dispose();
            _session = null;
        }
        _sessionGate.Dispose();
    }

    private void FailPendingCommands(string message)
    {
        foreach (var pending in _pendingCommands.Values)
        {
            pending.TrySetException(new ZoomRelayCommandException(message));
        }
        _pendingCommands.Clear();
    }

    private sealed class RelaySession : IDisposable
    {
        public RelaySession(
            string id, string token, string salt, DateTimeOffset expiresAt, ECDiffieHellman keyPair, long settingsVersion)
        {
            Id = id; Token = token; Salt = salt; ExpiresAt = expiresAt; KeyPair = keyPair; SettingsVersion = settingsVersion;
        }

        public string Id { get; }
        public string Token { get; }
        public string Salt { get; }
        public DateTimeOffset ExpiresAt { get; set; }
        public ECDiffieHellman KeyPair { get; }
        public long SettingsVersion { get; }
        public RelayKeys? Keys { get; set; }
        public Publication? Share { get; set; }
        public long LastReceivedSequence { get; set; }
        public long SendSequence { get; set; }
        public DateTimeOffset? ConnectedAt { get; set; }
        public DateTimeOffset? LastSeenAt { get; set; }
        public DateTimeOffset? LastSnapshotAt { get; set; }
        public TimeSpan RelayOffset { get; set; }
        public DateTimeOffset? LastSyncRequest { get; set; }
        public bool WaitingForOccurrence { get; set; }
        public string? MeetingId { get; set; }
        public string? MeetingUuid { get; set; }
        public string? Role { get; set; }
        public int ActiveParticipants { get; set; }
        public HashSet<string> SupportedApis { get; } = new(StringComparer.Ordinal);

        public void SetSupportedApis(IReadOnlyList<string>? supportedApis)
        {
            SupportedApis.Clear();
            foreach (var api in supportedApis ?? Array.Empty<string>())
            {
                if (!string.IsNullOrWhiteSpace(api))
                {
                    SupportedApis.Add(api.Trim());
                }
            }
        }

        public void Dispose()
        {
            Keys?.Dispose();
            KeyPair.Dispose();
        }
    }
}

public sealed class ZoomRelayCommandException : Exception
{
    public ZoomRelayCommandException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
