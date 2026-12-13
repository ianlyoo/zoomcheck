using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using ZoomCheck.Infrastructure.Services;
using ZoomCheck.Relay.Contracts;

namespace ZoomCheck.Backend.Services;

public sealed record SharingStatus(string MeetingId, string Group, string Link);

public sealed record SharingState(SharingStatus? Share, string? Reason = null, DateTimeOffset? SnapshotAt = null);

public sealed partial class ZoomRelayService
{
    private sealed class Publication(AttendanceApplicationService attendance, string meetingId, string? uuid, string group)
    {
        public readonly AttendanceApplicationService Attendance = attendance;
        public readonly string MeetingId = meetingId;
        public readonly string? Uuid = uuid;
        public readonly string Group = group;
        public readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
        public string? Id;
        public SharingStatus? Status;
        public DateTimeOffset Until;
        public HashSet<string>? Members;
    }

    // Heartbeats can keep pairing alive. Only a verified participant snapshot can extend a link.
    private async Task RequestMissingSnapshotAsync(RelaySession session, CancellationToken ct)
    {
        var now = _timeProvider.GetUtcNow();
        if (session.Share is not { } share || share.Until <= now ||
            session.LastSeenAt is not { } seen || seen <= now.AddSeconds(-15) ||
            session.LastSyncRequest > now.AddSeconds(-8)) return;
        if (session.WaitingForOccurrence || session.LastSnapshotAt <= (now + session.RelayOffset).AddSeconds(-13))
            await RequestSnapshotAsync(session, ct);
    }

    private SharingState ReadSharing(string? meetingId, string? group)
    {
        var now = _timeProvider.GetUtcNow();
        if (_session is not { Keys: not null } session || session.ExpiresAt <= now ||
            session.SettingsVersion != Volatile.Read(ref _settingsVersion) || session.MeetingId is null)
            return new(null, "pair");
        if (meetingId is not null && session.MeetingId != meetingId) return new(null, "meeting");
        var captured = session.LastSnapshotAt;
        var relayNow = now + session.RelayOffset;
        var active = session.Share is { } current && current.Until > now ? current.Status : null;
        if (active is not null && group is not null && group != active.Group) return new(null, "group");
        var reason = session.LastSeenAt is null || session.LastSeenAt <= now.AddSeconds(-20) ? "offline"
            : session.WaitingForOccurrence || string.IsNullOrWhiteSpace(session.MeetingUuid) ? "occurrence"
            : captured is null || captured <= relayNow.AddSeconds(-25) ? "stale"
            : captured > relayNow.AddSeconds(30) ? "clock"
            : null;
        return new(active, reason, captured);
    }

    public async Task<SharingState> GetSharingAsync(CancellationToken ct)
    {
        await _sessionGate.WaitAsync(ct);
        try { return ReadSharing(null, null); }
        finally { _sessionGate.Release(); }
    }

    public async Task<SharingState> StartSharingAsync(AttendanceApplicationService attendance,
        string meetingId, string group, CancellationToken ct)
    {
        await _sessionGate.WaitAsync(ct);
        try
        {
            var state = ReadSharing(meetingId, group);
            if (state.Share is not null || state.Reason is not null)
            {
                if (state.Share is null && state.Reason is "stale" or "occurrence" &&
                    _session is { } pending && !(pending.LastSyncRequest > _timeProvider.GetUtcNow().AddSeconds(-5)))
                    await RequestSnapshotAsync(pending, ct);
                return state;
            }
            var session = _session!;
            var share = new Publication(attendance, meetingId, session.MeetingUuid, group);
            if (!await SendShareAsync(session, share, ct))
                return state with { Reason = share.Members is null ? "roster" : "stale" };
            session.Share = share;
            return state with { Share = share.Status };
        }
        finally { _sessionGate.Release(); }
    }

    public async Task<bool> StopSharingAsync(CancellationToken ct)
    {
        await _sessionGate.WaitAsync(ct);
        try { return _session is null || await RevokeAsync(_session); }
        finally { _sessionGate.Release(); }
    }

    private async Task<bool> RevokeAsync(RelaySession session)
    {
        var share = session.Share;
        session.Share = null;
        if (share?.Id is null) return true;
        CryptographicOperations.ZeroMemory(share.Key);
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _client.StopShareAsync(session.Id, session.Token, share.Id, timeout.Token);
            return true;
        }
        catch (Exception ex) when (ex is ZoomRelayException or HttpRequestException or OperationCanceledException or JsonException)
        {
            // Local publishing has stopped. The last frame still has its original hard deadline.
            return false;
        }
    }

    private async Task CheckMeetingAsync(RelaySession session, string? id, string? uuid)
    {
        if (session.MeetingId == id && session.MeetingUuid == uuid) return;
        session.LastSnapshotAt = null;
        await RevokeAsync(session);
    }

    private async Task SendLatestAsync(RelaySession session, CancellationToken ct)
    {
        if (session.Share is not { } share) return;
        if (share.Until <= _timeProvider.GetUtcNow() || !await SendShareAsync(session, share, ct))
            await RevokeAsync(session);
    }

    private async Task<bool> SendShareAsync(RelaySession session, Publication share, CancellationToken ct)
    {
        if (session.MeetingId != share.MeetingId || session.MeetingUuid != share.Uuid ||
            session.LastSnapshotAt is not { } captured || captured <= (_timeProvider.GetUtcNow() + session.RelayOffset).AddSeconds(-30))
            return false;
        var board = await share.Attendance.BuildBoardAsync(share.MeetingId, ct);
        var roster = await share.Attendance.GetRosterAsync(ct);
        var phones = roster.ToDictionary(p => p.Id, p => p.Phone);
        var scope = board.People.Where(p => share.Group.Length == 0 ||
            string.Equals(share.Group, p.Group.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        // A later import must never expand the original audience's roster.
        share.Members ??= scope.Select(p => p.RosterPersonId).ToHashSet();
        if (scope.Length == 0 || !share.Members.SetEquals(scope.Select(p => p.RosterPersonId))) return false;
        var data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            group = share.Group, at = session.LastSnapshotAt,
            excluded = scope.Count(p => p.IsExcluded),
            people = scope.Where(p => !p.IsExcluded).Select(p => new
            {
                number = p.Sequence, name = p.Name, group = p.Group,
                phone = phones.GetValueOrDefault(p.RosterPersonId, ""),
                state = p.AttendanceState.ToString(), connections = p.ActiveConnectionCount,
                joined = p.LastJoinedAt, left = p.LastLeftAt
            })
        });
        var nonce = RandomNumberGenerator.GetBytes(12);
        var encrypted = new byte[data.Length + 16];
        using (var cipher = new AesGcm(share.Key, 16))
            cipher.Encrypt(nonce, data, encrypted.AsSpan(0, data.Length), encrypted.AsSpan(data.Length));
        CryptographicOperations.ZeroMemory(data);
        var sent = _timeProvider.GetUtcNow();
        var response = await _client.WriteShareAsync(session.Id, session.Token,
            new(share.Id, Convert.ToBase64String(nonce), Convert.ToBase64String(encrypted), captured), ct);
        share.Until = sent.AddMilliseconds(response.RemainingMs);
        if (share.Id is null)
        {
            if (string.IsNullOrEmpty(response.Reader)) return false;
            share.Id = response.Id;
            var url = new Uri(_client.CompanionUrl()!, "../view/#" + response.Reader + "." +
                WebEncoders.Base64UrlEncode(share.Key));
            share.Status = new(share.MeetingId, share.Group, url.AbsoluteUri);
        }
        return share.Until > _timeProvider.GetUtcNow();
    }
}
