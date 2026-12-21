using System.Threading.Channels;

namespace FesticalDoomsday.Server.Events;

/// <summary>One live subscriber of backend events.</summary>
public sealed class EventSubscription : IDisposable
{
    private readonly Action<EventSubscription> _unsubscribe;
    private int _disposed;

    internal EventSubscription(ChannelReader<string> reader, Action<EventSubscription> unsubscribe)
    {
        Reader = reader;
        _unsubscribe = unsubscribe;
    }

    public ChannelReader<string> Reader { get; }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _unsubscribe(this);
    }
}

/// <summary>
/// Fans every backend JSON event line out to live SSE subscribers and keeps a
/// small in-memory history for the logs/recent-events endpoint.
/// </summary>
public sealed class EventHub
{
    public const int MaxRecentEvents = 500;
    private const int SubscriberBuffer = 256;

    private readonly object _lock = new();
    private readonly List<Channel<string>> _subscribers = new();
    private readonly LinkedList<string> _recent = new();
    private long _eventCount;
    private long _lastEventTicks;

    public long EventCount => Interlocked.Read(ref _eventCount);

    public DateTimeOffset? LastEventAtUtc
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastEventTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public void Publish(string line)
    {
        if (string.IsNullOrEmpty(line))
            return;

        List<Channel<string>> subscribers;
        lock (_lock)
        {
            _recent.AddLast(line);
            while (_recent.Count > MaxRecentEvents)
                _recent.RemoveFirst();
            subscribers = _subscribers.ToList();
        }

        Interlocked.Increment(ref _eventCount);
        Interlocked.Exchange(ref _lastEventTicks, DateTimeOffset.UtcNow.UtcTicks);

        foreach (var channel in subscribers)
            channel.Writer.TryWrite(line);
    }

    public EventSubscription Subscribe()
    {
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(SubscriberBuffer)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        lock (_lock)
            _subscribers.Add(channel);

        return new EventSubscription(channel.Reader, Unsubscribe);
    }

    public IReadOnlyList<string> GetRecent(int limit, Func<string, bool>? filter = null)
    {
        if (limit <= 0)
            return [];

        List<string> snapshot;
        lock (_lock)
            snapshot = _recent.ToList();

        var result = new List<string>(Math.Min(limit, snapshot.Count));
        for (var index = snapshot.Count - 1; index >= 0 && result.Count < limit; index--)
        {
            var line = snapshot[index];
            if (filter is null || filter(line))
                result.Add(line);
        }

        result.Reverse();
        return result;
    }

    private void Unsubscribe(EventSubscription subscription)
    {
        lock (_lock)
        {
            for (var index = _subscribers.Count - 1; index >= 0; index--)
            {
                if (ReferenceEquals(_subscribers[index].Reader, subscription.Reader))
                {
                    var channel = _subscribers[index];
                    _subscribers.RemoveAt(index);
                    channel.Writer.TryComplete();
                    break;
                }
            }
        }
    }
}
