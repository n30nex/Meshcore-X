namespace MC1.Core.Services;

/// <summary>Stable IDs make saved layouts forward-compatible when new widgets arrive.</summary>
public static class HomeDashboard
{
    public static IReadOnlyList<string> Defaults { get; } =
        ["overview", "chats", "map", "routes", "watch", "health", "stations", "beacon"];

    public static string[] Order(IEnumerable<string>? saved) =>
        (saved ?? []).Where(Defaults.Contains).Concat(Defaults).Distinct().ToArray();

    public static string[] Move(IEnumerable<string>? saved, string item, int destination)
    {
        var list = Order(saved).ToList();
        if (destination >= 0 && destination < list.Count && list.Remove(item))
            list.Insert(destination, item);
        return list.ToArray();
    }

    public static string Traffic(IReadOnlyList<int> hourly)
    {
        if (hourly.Count < 2) return "Waiting for local traffic";
        int latest = hourly[^1], previous = hourly[^2];
        if (latest == 0 && previous == 0) return "No packets in the last 2 h";
        var diff = latest - previous;
        return $"{latest:N0} {(latest == 1 ? "packet" : "packets")} last hour · " +
            (diff == 0 ? "same as prior hour" : $"{diff:+#,0;-#,0} vs prior hour");
    }
}

/// <summary>Compare consecutive five-packet median SNRs at this receiver. A different mix of
/// transmitters can change the result, so never infer an outage or transmitter power from it.</summary>
public sealed class CoverageMonitor
{
    private readonly double[] _samples = new double[5];
    private int _count;
    private string? _radio;
    private long _lastMs, _alertMs;
    private double? _prior;

    public void Reset()
    {
        _radio = null;
        _prior = null;
        _count = 0;
        _lastMs = _alertMs = 0;
    }

    public double? Push(string radio, long at, double? snr)
    {
        if (at <= 0 || snr is not double value || !double.IsFinite(value)) return null;
        if (_radio != radio || at - _lastMs > 15 * 60_000) Reset();
        if (at < _lastMs) return null;
        _lastMs = at;
        _radio = radio;
        _samples[_count++] = value;
        if (_count < _samples.Length) return null;
        _count = 0;
        Array.Sort(_samples);
        var median = _samples[2];
        var change = median - _prior;
        _prior = median;
        if (change is not double delta || Math.Abs(delta) < 6 ||
            _alertMs != 0 && at - _alertMs < 15 * 60_000) return null;
        _alertMs = at;
        return delta;
    }
}
