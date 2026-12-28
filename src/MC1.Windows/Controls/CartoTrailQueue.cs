using static MC1.Windows.Services.CartoFeed;

namespace MC1.Windows.Controls;

// Bounded, transient display state only. Never collapse RX log or Beacon observations.
internal sealed class CartoTrailQueue
{
    // Let the shortest (1 s) trails fade after arrival. Each child starts exactly
    // when its parent reaches the repeater, independent of the animation frame rate.
    internal const int FlightMs = 700;
    internal readonly record struct Trail(Hop Hop, long Start, long Ticket, long Parent);
    internal readonly List<Trail> Active = [];
    private long _ticket;

    internal void Append(Hop hop, long now, bool local, ref Trail? previous)
    {
        var link = hop.Link;
        bool pulse = link.From == link.To;
        bool continues = !pulse && previous is { } p && p.Hop.Link.From != p.Hop.Link.To &&
            p.Hop.Link.To == link.From && p.Hop.Link.Step + 1 == link.Step &&
            p.Hop.Link.Heard == link.Heard && p.Hop.Link.Kind == link.Kind &&
            p.Hop.Link.PacketHash == link.PacketHash && p.Hop.Link.Channel == link.Channel;
        long parent = continues ? previous!.Value.Ticket : link.Step == 0 ? 0 : -1;

        // A public event ID identifies one observation, not a packet. Synchronise
        // visually similar bursts only when type AND the entire directed prefix
        // agree. A missing, filtered or unlocated hop breaks the chain (parent -1).
        // Private traffic additionally needs an exact local packet fingerprint.
        if (!pulse && parent >= 0 && (!local || !string.IsNullOrEmpty(link.PacketHash)))
        {
            int window = local ? 2500 : 1000;
            for (int i = Active.Count - 1; i >= 0; --i)
            {
                var candidate = Active[i];
                if (candidate.Parent != parent || now - candidate.Start > window) continue;
                var other = candidate.Hop.Link;
                var delta = link.Heard - other.Heard;
                if (link.From != other.From || link.To != other.To || link.Kind != other.Kind ||
                    link.PacketHash != other.PacketHash || link.Channel != other.Channel ||
                    delta < -window || delta > window) continue;
                // Follow this observation's timestamp for its next segment while
                // retaining the original animation start and shared parent key.
                previous = candidate with { Hop = hop };
                return;
            }
        }

        long start = continues ? Math.Max(now, previous!.Value.Start + FlightMs) : now;
        var trail = new Trail(hop, start, ++_ticket, parent);
        Active.Add(trail);
        previous = trail;
    }

    internal void Trim(int capacity)
    {
        if (Active.Count > capacity) Active.RemoveRange(0, Active.Count - capacity);
    }

    internal void Expire(long now, int life)
    {
        for (int i = Active.Count - 1; i >= 0; i--)
            if (now - Active[i].Start >= life) Active.RemoveAt(i);
    }
}
