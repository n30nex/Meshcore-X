using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ChatsViewModel
{
    // Only public reports and the regional index can be shared. The selected radio,
    // message, RX evidence and packet inspector stay with their conversation.
    private BeaconChatFeed? _regionalFeed;
    internal BeaconChatFeed FeedFor(string region)
    {
        if (_regionalFeed == null || _regionalFeed.Service.Region != region)
            _regionalFeed = new(new BeaconService(region));
        return _regionalFeed;
    }
}

internal sealed class BeaconChatFeed(BeaconService service)
{
    internal BeaconService Service { get; } = service;
    private IReadOnlyDictionary<string, BeaconChannelSummary> _reports = new Dictionary<string, BeaconChannelSummary>();
    private DateTimeOffset _lastAttempt;
    internal DateTimeOffset Fetched { get; private set; }
    internal string? Error { get; private set; }
    private static readonly TimeSpan Normal = TimeSpan.FromSeconds(90);
    private DateTimeOffset _oldestIndexed;
    private sealed record History(long Loaded, IReadOnlyDictionary<string, BeaconChannelSummary> Reports)
    {
        // Only mark a public hash usable for a channel after checking the packet detail.
        internal readonly HashSet<(string, byte)> Confirmed = [];
    }
    private readonly Dictionary<long, History> _history = [];

    // An explicit refresh evicts these details. Clicks and restored panels must
    // still verify the channel, current summary and local RX evidence first.
    private readonly Dictionary<(string, byte), (BeaconChannelSummary Summary, BeaconPacket Packet, long At)> _recent = [];

    internal BeaconPacket? RecentPacket(BeaconChannelSummary summary, byte channel) =>
        _recent.TryGetValue((summary.PacketHash, channel), out var hit) && hit.Summary == summary &&
        Environment.TickCount64 - hit.At < 30_000 ? hit.Packet : null;

    internal void RememberPacket(BeaconChannelSummary summary, byte channel, BeaconPacket packet)
    {
        if (packet.Receptions.Count == 0 || !summary.PacketHash.Equals(packet.PacketHash, StringComparison.OrdinalIgnoreCase)) return;
        var key = (summary.PacketHash, channel);
        if (_recent.Count >= 8 && !_recent.ContainsKey(key))
            _recent.Remove(_recent.MinBy(pair => pair.Value.At).Key);
        _recent[key] = (summary, packet, Environment.TickCount64);
    }

    // The service produces immutable page batches off-thread. Only the current
    // foreground scan may use them. Never commit a partial snapshot or its cursor.
    private Dictionary<string, BeaconChannelSummary>? _incoming;
    private long _refreshVersion;

    internal async Task RefreshAsync(bool force, CancellationToken ct, Action? pageChanged = null)
    {
        var version = ++_refreshVersion;
        var incoming = _incoming = !force && pageChanged != null
            ? new Dictionary<string, BeaconChannelSummary>(StringComparer.OrdinalIgnoreCase) : null;
        void OnPage(IReadOnlyList<BeaconChannelSummary> page)
        {
            if (ct.IsCancellationRequested || page.Count == 0) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (ct.IsCancellationRequested || incoming == null || _incoming != incoming) return;
                foreach (var report in page) incoming[report.PacketHash] = report;
                pageChanged!();
            });
        }
        if (incoming != null) Service.ChannelPageReady += OnPage;
        if (force) _recent.Clear();
        // Use the start of the query. Receptions during a slow fetch still need a follow-up.
        var started = DateTimeOffset.UtcNow;
        try
        {
            var summaries = await Service.GetChannelIndexAsync(ct, incremental: !force);
            ct.ThrowIfCancellationRequested();
            if (version != _refreshVersion) return;
            _reports = summaries;
            _oldestIndexed = summaries.Count >= 1600 ? summaries.Values.Min(r => r.FirstHeard) : default;
            if (force) _history.Clear();
            Fetched = started;
            Error = null;
        }
        catch (BeaconException e)
        {
            ct.ThrowIfCancellationRequested();
            if (version != _refreshVersion) return;
            Error = e.Message;
        }
        finally
        {
            if (incoming != null) Service.ChannelPageReady -= OnPage;
            if (_incoming == incoming) _incoming = null;
        }
        _lastAttempt = DateTimeOffset.UtcNow;
    }

    // Check the completed public index only. A second candidate may still be on
    // a later page. The detail endpoint always receives the published ID.
    internal BeaconChatLocal? ResolveQueued(BeaconQueuedMessage? queued) =>
        queued?.Match(_reports) is { } report
            ? new BeaconChatLocal(report.PacketHash, [], queued.ChannelHash) { Queued = queued }
            : null;

    // Never request a packet from an unverified local ID or just a similar time.
    internal BeaconChannelSummary? FindSummary(BeaconChatLocal local)
    {
        if (local.Queued is { } queued)
            return queued.Match(_reports) is { } report && report.PacketHash == local.PacketHash ? report : null;
        if (_incoming != null && Match(_incoming, local) is { } early) return early;
        if (Match(_reports, local) is { } live) return live;
        return local.Receptions.Count != 0 && _history.TryGetValue(Block(local), out var history) &&
            Environment.TickCount64 - history.Loaded <= 300_000 &&
            history.Confirmed.Contains((local.PacketHash, local.ChannelHash)) ? Match(history.Reports, local) : null;
    }

    private static BeaconChannelSummary? Match(IReadOnlyDictionary<string, BeaconChannelSummary> reports,
        BeaconChatLocal local) =>
        reports.TryGetValue(local.PacketHash, out var s) &&
        local.Receptions.Any(r => Math.Abs((r.ReceivedAt - s.FirstHeard).TotalSeconds) <= 120) ? s : null;

    private static long Block(BeaconChatLocal local) => local.Receptions[0].ReceivedAt.ToUnixTimeSeconds() / 300;

    internal bool OutsideRecentIndex(BeaconChatLocal local, DateTimeOffset now)
    {
        if (local.Receptions.Count == 0) return false;
        var earliest = local.Receptions[0].ReceivedAt - TimeSpan.FromMinutes(2);
        return earliest < now.AddHours(-48) || earliest < _oldestIndexed;
    }

    // Only called for a selected packet with verified RX evidence. Never request
    // history while scanning chat badges, or send the local hash to search for it.
    internal async Task<(BeaconChannelSummary? Summary, BeaconPacket? Packet)> LookupHistoryAsync(
        BeaconChatLocal local, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Service.Region.Length == 0 || !OutsideRecentIndex(local, DateTimeOffset.UtcNow)) return default;
        var key = Block(local);
        if (!_history.TryGetValue(key, out var history) || Environment.TickCount64 - history.Loaded > 300_000)
        {
            var reports = await Service.GetChannelHistoryAsync(local.Receptions[0].ReceivedAt, ct);
            ct.ThrowIfCancellationRequested();
            if (_history.Count >= 4 && !_history.ContainsKey(key))
                _history.Remove(_history.MinBy(h => h.Value.Loaded).Key);
            _history[key] = history = new(Environment.TickCount64, reports);
        }
        if (Match(history.Reports, local) is not { } summary) return default;
        var packet = await Service.GetChannelPacketAsync(summary.PacketHash, local.ChannelHash, ct);
        ct.ThrowIfCancellationRequested();
        if (packet?.Receptions is not { Count: > 0 }) return default;
        history.Confirmed.Add((summary.PacketHash, local.ChannelHash));
        RememberPacket(summary, local.ChannelHash, packet);
        return (summary, packet);
    }

    // RX rows are ordered by arrival. Repeats must not restart the retry window.
    // Recheck early matches once for late observers. Only misses get the last two probes.
    private DateTimeOffset? NextProbe(BeaconChatLocal packet, DateTimeOffset now)
    {
        if (packet.Receptions.Count == 0) return null;
        var first = packet.Receptions[0].ReceivedAt;
        if (first > now || now - first > Normal) return null;
        if (Fetched < first.AddSeconds(3)) return first.AddSeconds(3);
        if (Fetched < first.AddSeconds(13)) return first.AddSeconds(13);
        if (FindSummary(packet) != null) return null;
        if (Fetched < first.AddSeconds(30)) return first.AddSeconds(30);
        if (Fetched < first.AddSeconds(58)) return first.AddSeconds(58);
        return null;
    }

    internal TimeSpan Delay(IEnumerable<BeaconChatLocal> packets, DateTimeOffset now)
    {
        if (_lastAttempt == default || _lastAttempt > now) return TimeSpan.Zero;
        var next = _lastAttempt + Normal;
        // Back off on service errors, including HTTP 429. A manual refresh is still available.
        if (Error == null)
            foreach (var packet in packets)
                if (NextProbe(packet, now) is { } probe && probe < next) next = probe;
        // One incremental query covers all arrivals. Bound traffic on busy channels.
        var earliest = _lastAttempt.AddSeconds(6);
        return (next < earliest ? earliest : next) - now;
    }

    internal string Notice(BeaconChatLocal packet, bool matched, DateTimeOffset now)
    {
        if (Service.Region.Length == 0) return L.T("Choose a Beacon region");
        if (Error != null) return matched ? L.T("Cached Beacon reports") : L.T("Beacon unavailable");
        if (matched) return now - Fetched >= Normal ? L.T("Cached Beacon reports") : "";
        if (OutsideRecentIndex(packet, now)) return L.T("Outside the recent Beacon window");
        return Fetched == default || now - Fetched >= Normal || NextProbe(packet, now) != null
            ? L.T("Checking Beacon…") : L.F("No match in {0}", Service.Region);
    }
}
