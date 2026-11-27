namespace ZoomCheck.Vision.Dispatch;

public enum DispatchMode
{
    /// <summary>Default: record what would have been sent; nothing leaves ZoomCheck.</summary>
    DryRun,
    /// <summary>Per-participant drafts wait for the operator to copy into Zoom.</summary>
    Queue,
    /// <summary>A non-naming broadcast goes to the meeting chat through the Zoom App companion.</summary>
    Live,
}

/// <summary>Sends a meeting-chat broadcast. Implemented by the Zoom App relay companion path.</summary>
public interface IBroadcastSender
{
    bool IsAvailable { get; }

    /// <returns>Null on success, otherwise a short failure reason.</returns>
    Task<string?> BroadcastAsync(string message, CancellationToken cancellationToken);
}
