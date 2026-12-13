using ZoomCheck.Relay.Contracts;

namespace ZoomCheck.Relay.Services;

internal sealed record SharedFrame(string Id, byte[] ReaderHash, string Nonce, string Ciphertext, DateTimeOffset Until);

public sealed partial class RelaySessionStore
{
    // Three missed 10-second participant updates end sharing even while the relay
    // connection, reader polls or companion heartbeats are still active.
    private static readonly TimeSpan ShareLifetime = TimeSpan.FromSeconds(30);

    public RelayResult<ShareReceipt> WriteShare(string id, string? token, ShareWrite frame)
    {
        if (!RelayValidation.IsNonce(frame.Nonce) || !RelayValidation.IsCiphertext(frame.Ciphertext))
            return RelayResult<ShareReceipt>.Fail(RelayStatus.Invalid, "invalid_frame");
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            var auth = Authenticate(id, RelayParticipant.Desktop, token, now);
            if (!auth.IsOk) return RelayResult<ShareReceipt>.Fail(auth.Status, auth.Reason);
            var session = auth.Value!;
            if (!session.Connected || session.ShareUntil <= now ||
                frame.CapturedAt <= now - ShareLifetime || frame.CapturedAt > now + ShareLifetime)
                return RelayResult<ShareReceipt>.Fail(RelayStatus.PeerAbsent, "missing_snapshot");
            var previous = session.Share;
            if (frame.Id is not null && (previous is null || frame.Id != previous.Id))
                return RelayResult<ShareReceipt>.Fail(RelayStatus.NotFound, "share_ended");

            string? reader = frame.Id is null ? RelaySecrets.CreateToken() : null;
            var expires = frame.CapturedAt + ShareLifetime;
            var next = new SharedFrame(frame.Id ?? RelaySecrets.CreateSessionId(),
                reader is null ? previous!.ReaderHash : RelaySecrets.HashToken(reader),
                frame.Nonce, frame.Ciphertext, expires < session.ShareUntil ? expires : session.ShareUntil);
            session.Share = next;
            return RelayResult<ShareReceipt>.Ok(new(next.Id, reader, (int)(next.Until - now).TotalMilliseconds));
        }
    }

    public RelayResult<ShareReceipt> StopShare(string id, string? token, string generation)
    {
        lock (_gate)
        {
            var auth = Authenticate(id, RelayParticipant.Desktop, token, _timeProvider.GetUtcNow());
            if (!auth.IsOk) return RelayResult<ShareReceipt>.Fail(auth.Status, auth.Reason);
            var session = auth.Value!;
            if (session.Share?.Id == generation) session.Share = null;
            return RelayResult<ShareReceipt>.Ok(new(generation, null, 0));
        }
    }

    public RelayResult<ShareView> ReadShare(string? reader)
    {
        if (reader is { Length: 43 })
        {
            var hash = RelaySecrets.HashToken(reader);
            lock (_gate)
            {
                var now = _timeProvider.GetUtcNow();
                PurgeExpired(now);
                foreach (var session in _sessionsById.Values)
                {
                    if (session.Share is { } frame &&
                        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(frame.ReaderHash, hash))
                        return RelayResult<ShareView>.Ok(new(frame.Nonce, frame.Ciphertext, (int)(frame.Until - now).TotalMilliseconds));
                }
            }
        }
        return RelayResult<ShareView>.Fail(RelayStatus.NotFound, "share_ended");
    }
}
