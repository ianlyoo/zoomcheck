using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using ZoomCheck.Backend.Options;
using ZoomCheck.Backend.Services;
using ZoomCheck.Relay.Contracts;

namespace ZoomCheck.Tests;

public sealed class SharingCompatibilityTests
{
    [Fact]
    public async Task MissingShareEndpointSignalsUpgradeWhileVersionOnePollingStillWorks()
    {
        using var http = new HttpClient(new VersionOneRelay());
        var client = new ZoomRelayClient(http, Options.Create(new ZoomRelayOptions()),
            new ZoomRelaySettingsStore("unused", "https://relay.example.invalid/"));
        var failure = await Assert.ThrowsAsync<ZoomRelayException>(() => client.WriteShareAsync(
            "session", "desktop", new(null, "nonce", "opaque", DateTimeOffset.UtcNow), default));
        Assert.True(failure.SharingUnavailable);
        var poll = await client.PollDesktopAsync("session", "desktop", 0, default);
        Assert.True(poll.Connected);
    }

    private sealed class VersionOneRelay : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("desktop", request.Headers.Authorization?.Parameter);
            if (request.Method == HttpMethod.Put)
            {
                Assert.Equal("/api/v1/sessions/session/desktop/share", request.RequestUri!.AbsolutePath);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            Assert.Equal("/api/v1/sessions/session/desktop/messages", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new RelayMessagesResponse(true, null, DateTimeOffset.UtcNow.AddHours(1), []))
            });
        }
    }
}
