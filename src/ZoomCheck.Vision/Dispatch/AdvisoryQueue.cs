namespace ZoomCheck.Vision.Dispatch;

public static class QueueStatus
{
    public const string Pending = "pending";
    public const string Sent = "sent";
    public const string Dismissed = "dismissed";
}

public sealed record QueueItem(
    string Id, DateTimeOffset CreatedAt, string PersonId, string Name, string Label, string Message, string Status);

/// <summary>Operator-approved drafts for one session, in memory only.</summary>
public sealed class AdvisoryQueue
{
    private readonly object _gate = new();
    private readonly List<QueueItem> _items = new();
    private int _sequence;

    public QueueItem Add(DateTimeOffset at, string personId, string name, string label, string message)
    {
        lock (_gate)
        {
            var item = new QueueItem($"q-{++_sequence}", at, personId, name, label, message, QueueStatus.Pending);
            _items.Add(item);
            return item;
        }
    }

    /// <summary>Pending first, then newest first.</summary>
    public IReadOnlyList<QueueItem> List()
    {
        lock (_gate)
        {
            return _items
                .OrderBy(item => item.Status == QueueStatus.Pending ? 0 : 1)
                .ThenByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.Id, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public QueueItem? Resolve(string id, string status)
    {
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                return null;
            }
            _items[index] = _items[index] with { Status = status };
            return _items[index];
        }
    }
}
