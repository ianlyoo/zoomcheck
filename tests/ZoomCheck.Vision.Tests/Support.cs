global using Xunit;
using System.Net;
using System.Text;
using ZoomCheck.Core.Models;
using ZoomCheck.Core.Services;
using ZoomCheck.Vision.Audit;
using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Frames;
using ZoomCheck.Vision.Models;
using ZoomCheck.Vision.Sessions;

namespace ZoomCheck.Vision.Tests;

internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

internal sealed class MemoryAuditStore : IVisionAuditStore
{
    public List<VisionAuditEntry> Rows { get; } = new();

    public Task AppendAsync(VisionAuditEntry entry, CancellationToken cancellationToken = default)
    {
        Rows.Add(entry with { Id = Rows.Count + 1 });
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<VisionAuditEntry>> ListAsync(int limit, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<VisionAuditEntry>>(Rows.AsEnumerable().Reverse().Take(limit).ToArray());

    public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff, CancellationToken cancellationToken = default)
        => Task.FromResult(Rows.RemoveAll(row => row.At < cutoff));
}

internal sealed class FakeBroadcast(bool available = true, string? failure = null) : IBroadcastSender
{
    public List<string> Messages { get; } = new();
    public bool IsAvailable { get; set; } = available;

    public Task<string?> BroadcastAsync(string message, CancellationToken cancellationToken)
    {
        Messages.Add(message);
        return Task.FromResult(failure);
    }
}

/// <summary>Returns scripted readings; remembers the frames it was given.</summary>
internal sealed class ScriptedReader(params FrameReading[] script) : ITileReader
{
    private int _next;
    public List<VisionFrame> Frames { get; } = new();
    public string Model => "stub-reader";

    public Task<FrameReading> ReadAsync(VisionFrame frame, IReadOnlyList<VisionLabel> labels, CancellationToken cancellationToken)
    {
        Frames.Add(frame);
        Assert.False(frame.IsDiscarded);
        return Task.FromResult(script[Math.Min(_next++, script.Length - 1)]);
    }
}

internal sealed class FixedSource(TimeProvider clock) : IFrameSource
{
    public List<byte[]> Buffers { get; } = new();
    public string Kind => "folder";
    public string Label => "test frames";

    public Task<VisionFrame> CaptureAsync(CancellationToken cancellationToken)
    {
        var data = TestImages.Png(320, 180);
        Buffers.Add(data);
        return Task.FromResult(new VisionFrame(data, "image/png", 320, 180, clock.GetUtcNow()));
    }
}

internal sealed class FixedRoster(params string[] names) : IVisionRoster
{
    public AttendanceMatchIndex Index { get; } = new(
        names.Select((name, i) => new RosterPerson($"p-{i + 1}", (i + 1).ToString(), name, NameNormalizer.Normalize(name),
            string.Empty, string.Empty, string.Empty, Array.Empty<string>())).ToArray(),
        new Dictionary<string, string>());

    public Task<AttendanceMatchIndex> GetMatchIndexAsync(CancellationToken cancellationToken) => Task.FromResult(Index);
}

internal static class TestImages
{
    public static byte[] Png(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(i % 251); pixels[i + 1] = 80; pixels[i + 2] = 160; pixels[i + 3] = 255;
        }
        return PngEncoder.EncodeBgra(width, height, pixels, width * 4);
    }

    public static VisionFrame Frame() => new(Png(320, 180), "image/png", 320, 180, DateTimeOffset.UnixEpoch);
}

internal static class Tiles
{
    public static TileObservation Of(string name, string label, double confidence = 0.95, int index = 0)
        => new(index, 1, index + 1, name, label, confidence);

    public static FrameReading Reading(params TileObservation[] tiles)
        => new(tiles.Select((tile, i) => tile with { Index = i }).ToArray(), null);
}

/// <summary>Records requests and answers with a scripted response.</summary>
internal sealed class StubHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<(HttpRequestMessage Request, string Body)> Calls { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
        Calls.Add((request, body));
        return respond(request, body);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
