using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace MeshCore;

/// <summary>A live subscription to session events. Dispose to unsubscribe.</summary>
public sealed class EventSubscription : IDisposable
{
    private readonly EventDispatcher _owner;
    internal readonly Channel<MeshEvent> Channel;
    internal readonly Func<MeshEvent, bool>? Filter;

    internal EventSubscription(EventDispatcher owner, Func<MeshEvent, bool>? filter, int capacity)
    {
        _owner = owner;
        Filter = filter;
        Id = Guid.NewGuid();
        Channel = System.Threading.Channels.Channel.CreateBounded<MeshEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        }, owner.OnDropped);
    }

    public Guid Id { get; }
    public ChannelReader<MeshEvent> Reader => Channel.Reader;

    public async IAsyncEnumerable<MeshEvent> ReadAllAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        while (await Channel.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
        {
            while (Channel.Reader.TryRead(out var e)) yield return e;
        }
    }

    public void Dispose() => _owner.Remove(this);
}

/// <summary>Fan-out of parsed radio events to any number of subscribers.</summary>
public sealed class EventDispatcher
{
    private readonly object _lock = new();
    private readonly List<EventSubscription> _subs = new();
    private EventSubscription[]? _snapshot;
    private int _droppedEventCount;

    /// <summary>Total queue entries evicted across subscribers that fell behind.</summary>
    public int DroppedEventCount => Volatile.Read(ref _droppedEventCount);
    internal void OnDropped(MeshEvent _) => Interlocked.Increment(ref _droppedEventCount);
    public int SubscriberCount { get { lock (_lock) return _subs.Count; } }

    public EventSubscription Subscribe(Func<MeshEvent, bool>? filter = null, int capacity = 2048)
    {
        var s = new EventSubscription(this, filter, capacity);
        lock (_lock) { _subs.Add(s); _snapshot = null; }
        return s;
    }

    public void Dispatch(MeshEvent e)
    {
        EventSubscription[] snapshot;
        // A burst of incoming frames typically shares one set of listeners.
        // Never hold the lock while invoking a filter, which may unsubscribe.
        lock (_lock) snapshot = _snapshot ??= _subs.ToArray();
        foreach (var s in snapshot)
        {
            if (s.Filter is not null && !s.Filter(e)) continue;
            s.Channel.Writer.TryWrite(e);
        }
    }

    internal void Remove(EventSubscription s)
    {
        lock (_lock) { _subs.Remove(s); _snapshot = null; }
        s.Channel.Writer.TryComplete();
    }

    public void FinishAll()
    {
        EventSubscription[] snapshot;
        lock (_lock) { snapshot = _snapshot ?? _subs.ToArray(); _subs.Clear(); _snapshot = null; }
        foreach (var s in snapshot) s.Channel.Writer.TryComplete();
    }
}
