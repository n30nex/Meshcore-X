using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ChatsViewModel
{
    // Switching chats shares only the public regional index. The selected radio,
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

    internal async Task RefreshAsync(bool force, CancellationToken ct)
    {
        // Use the start of the query. Receptions during a slow fetch still need a follow-up.
        var started = DateTimeOffset.UtcNow;
        try
        {
            var summaries = await Service.GetChannelIndexAsync(ct, incremental: !force);
            ct.ThrowIfCancellationRequested();
            _reports = summaries;
            Fetched = started;
            Error = null;
        }
        catch (BeaconException e)
        {
            ct.ThrowIfCancellationRequested();
            Error = e.Message;
        }
        _lastAttempt = DateTimeOffset.UtcNow;
    }

    // Never request a packet from an unverified local ID or just a similar time.
    internal BeaconChannelSummary? FindSummary(BeaconChatLocal local)
    {
        if (!_reports.TryGetValue(local.PacketHash, out var s)) return null;
        return local.Receptions.Any(r => Math.Abs((r.ReceivedAt - s.FirstHeard).TotalSeconds) <= 120) ? s : null;
    }

    // RX rows are ordered by arrival. Repeats must not restart the retry window.
    // Recheck early matches once for late observers. Only misses get the last two probes.
    private DateTimeOffset? NextProbe(BeaconChatLocal packet, DateTimeOffset now)
    {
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
        if (Service.Region.Length == 0) return "Choose a Beacon region";
        if (Error != null) return matched ? "Cached Beacon reports" : "Beacon unavailable";
        if (matched) return now - Fetched >= Normal ? "Cached Beacon reports" : "";
        return Fetched == default || now - Fetched >= Normal || NextProbe(packet, now) != null
            ? "Checking Beacon…" : $"No match in {Service.Region}";
    }
}
