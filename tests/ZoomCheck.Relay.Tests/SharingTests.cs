using Microsoft.Extensions.Options;
using ZoomCheck.Relay.Contracts;
using ZoomCheck.Relay.Services;
using ZoomCheck.Relay.Tests.Support;

namespace ZoomCheck.Relay.Tests;

public class SharingTests
{
    private readonly TestClock clock = new();

    [Fact]
    public void Only_desktop_publishes_and_multiple_readers_cannot_keep_an_ended_share_alive()
    {
        var store = new RelaySessionStore(Microsoft.Extensions.Options.Options.Create(new ZoomCheck.Relay.Options.RelayOptions()), clock);
        var desktop = store.CreatePairing(new CreatePairingRequest("987654", RelayTestFixtures.PublicKey())).Value!;
        var host = store.RedeemPairing(new RedeemPairingRequest("987654", RelayTestFixtures.PublicKey())).Value!;
        var id = desktop.SessionId;
        var frame = new ShareWrite(null, RelayTestFixtures.Nonce(), RelayTestFixtures.Ciphertext(), clock.GetUtcNow());
        Assert.False(store.WriteShare(id, desktop.DesktopToken, frame).IsOk);
        void Push(long n, string kind) => Assert.True(store.Publish(id, RelayParticipant.Companion, host.CompanionToken,
            RelayTestFixtures.Envelope(n, kind)).IsOk);
        Push(1, "participant-snapshot");
        Assert.False(store.WriteShare(id, host.CompanionToken, frame).IsOk);
        var created = store.WriteShare(id, desktop.DesktopToken, frame).Value!;
        var read = created.Reader!;
        Assert.NotEmpty(read);
        Assert.False(store.WriteShare(id, read, frame).IsOk);
        Assert.False(store.StopShare(id, read, created.Id).IsOk);
        Assert.False(store.ReadShare(host.CompanionToken).IsOk);
        Assert.Equal(frame.Ciphertext, store.ReadShare(read).Value!.Ciphertext);
        var next = frame with { Id = created.Id, Ciphertext = RelayTestFixtures.Ciphertext() };
        Assert.True(store.WriteShare(id, desktop.DesktopToken, next).IsOk);
        Assert.Equal(next.Ciphertext, store.ReadShare(read).Value!.Ciphertext);
        clock.Advance(TimeSpan.FromSeconds(20));
        Push(2, "heartbeat");
        Assert.True(store.ReadShare(read).IsOk);
        clock.Advance(TimeSpan.FromSeconds(11));
        Assert.False(store.ReadShare(read).IsOk);
        Push(3, "participant-snapshot");
        Assert.False(store.WriteShare(id, desktop.DesktopToken, next).IsOk);
        // A fresh host message cannot make a delayed desktop frame current.
        Assert.False(store.WriteShare(id, desktop.DesktopToken, frame).IsOk);
        frame = frame with { CapturedAt = clock.GetUtcNow() };
        var reopened = store.WriteShare(id, desktop.DesktopToken, frame).Value!;
        Assert.False(store.ReadShare(read).IsOk);
        Assert.True(store.StopShare(id, desktop.DesktopToken, reopened.Id).IsOk);
        Assert.False(store.ReadShare(reopened.Reader).IsOk);
        var live = store.WriteShare(id, desktop.DesktopToken, frame).Value!;
        Push(4, "companion-disconnect");
        Assert.False(store.ReadShare(live.Reader).IsOk);
        Assert.False(store.WriteShare(id, desktop.DesktopToken, frame).IsOk);
    }
}
