namespace MC1.Core.Services;

public sealed record MeshFinding(string Title, string Evidence, ActivityStation? Station = null);

public static class MeshInsights
{
    public static IReadOnlyList<MeshFinding> Summarize(MapActivityReport report)
    {
        var findings = new List<MeshFinding>();
        var now = report.A;
        var rows = report.Rows.Where(x => x.Station.IsRepeater).ToArray();
        var best = rows.Where(x => x.A is { MedianSnr: not null, Total: >= 3 })
                       .OrderByDescending(x => x.A!.MedianSnr).ThenByDescending(x => x.A!.Total).FirstOrDefault();
        if (best?.A is { } signal)
            findings.Add(new($"Strongest · {best.Station.Name}  {signal.MedianSnr:+0.#;-0.#;0} dB",
                $"Local median SNR across {signal.Total:N0} receptions in 24 h. Ranked repeaters need at least three receptions. Relayed signals measure the final hop.", best.Station));

        var top = rows.Where(r => r.A?.Distinct > 0).OrderByDescending(r => r.A!.Distinct).FirstOrDefault();
        if (top?.A is { } relay && now.Counts.Distinct > 0)
            findings.Add(new($"Most heard · {top.Station.Name}  {(double)relay.Distinct / now.Counts.Distinct:P0}",
                $"{relay.Distinct:N0} of {now.Counts.Distinct:N0} distinct local packets in 24 h. More than one relay can carry a packet. Unresolved relays are not ranked.", top.Station));

        if (now.HourlyPackets.Count > 0 && now.HourlyPackets.Max() > 0)
        {
            int peak = now.HourlyPackets.Max();
            int index = Array.IndexOf(now.HourlyPackets.ToArray(),peak);
            var start = DateTimeOffset.FromUnixTimeMilliseconds(now.Window.StartMs + index * 3600000L).ToLocalTime();
            findings.Add(new($"Busiest hour · {start:t} – {start.AddHours(1):t}",
                $"{peak:N0} receptions including repeats during the busiest of 24 one-hour intervals ending at {DateTimeOffset.FromUnixTimeMilliseconds(now.Window.EndMs-1).LocalDateTime:t}."));
        }
        if (report.B is not { Counts.Total: > 0 } || now.Counts.Total == 0) return findings;
        var pairs = rows.Where(r => r.A?.Total >= 3 && r.B?.Total >= 3 && r.SnrDelta != null).ToArray();
        if (pairs.Length > 0)
        {
            double? diff = MapActivity.Median(pairs.Select(r => -r.SnrDelta!.Value).ToList());
            findings.Add(new($"SNR change · {diff:+0.#;-0.#;0} dB",
                $"Median change in final-hop SNR across {pairs.Length} matched repeaters, latest 24 h versus previous 24 h. Each has at least three receptions in each period."));
        }
        void Changes(string label, ActivityRow[] subset)
        {
            if (subset.Length == 0) return;
            findings.Add(new($"{label} · {subset.Length}",string.Join(", ",subset.Take(12).Select(s=>s.Station.Name)) +
                (subset.Length>12 ? $" and {subset.Length-12} more" : "") +
                "\n\nRepeaters heard locally in only one of the last two 24 h windows. Radio downtime, logging gaps and movement affect this count."));
        }
        Changes("New in last 24 h",rows.Where(r=>r.A!=null && r.B==null).ToArray());
        Changes("Quiet for 24 h",rows.Where(r=>r.A==null && r.B!=null).ToArray());
        return findings;
    }
}

public sealed class BatteryTrend
{
    private (string Radio, long Start, int Percent)? _first;
    private int _last;
    public string Observe(string? radio, int? percent, long now)
    {
        if (radio == null || percent is not (>= 0 and <= 100)) { _first=null; return ""; }
        var value = percent.Value;
        if (_first is not { } start || start.Radio != radio || now < start.Start || value > _last)
        {
            _first = (radio, now, value);
            _last = value;
            return "";
        }
        _last = value;
        var hours = (now - start.Start)/3600000d;
        int drop = start.Percent-value;
        if (hours < .5 || drop < 3) return "";
        var left = value * hours/drop;
        return left > 0 && left <= 168 ? $"About {left:0.#} h left at this drain rate" : "";
    }
}
