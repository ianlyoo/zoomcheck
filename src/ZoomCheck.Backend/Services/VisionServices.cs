using ZoomCheck.Core.Services;
using ZoomCheck.Infrastructure.Persistence;
using ZoomCheck.Vision.Dispatch;
using ZoomCheck.Vision.Sessions;

namespace ZoomCheck.Backend.Services;

/// <summary>Read-only roster view for the vision module (roster and saved aliases).</summary>
public sealed class VisionRosterAdapter(SqliteAttendanceRepository repository) : IVisionRoster
{
    public async Task<AttendanceMatchIndex> GetMatchIndexAsync(CancellationToken cancellationToken)
        => new(await repository.GetRosterPeopleAsync(cancellationToken), await repository.GetAliasMapAsync(cancellationToken));
}

/// <summary>Live mode's only exit: one chat message through the paired Zoom App companion.</summary>
public sealed class RelayBroadcastSender(ZoomRelayService relay) : IBroadcastSender
{
    public bool IsAvailable => relay.CanBroadcast;

    public async Task<string?> BroadcastAsync(string message, CancellationToken cancellationToken)
    {
        try
        {
            var result = await relay.BroadcastMessageAsync(message, cancellationToken);
            return result.Success ? null : $"Zoom refused the chat message ({result.ErrorCode ?? "unknown"})";
        }
        catch (Exception ex) when (ex is ZoomRelayCommandException or ZoomAppBridgeException or ZoomRelayException or HttpRequestException)
        {
            return ex.Message;
        }
    }
}
