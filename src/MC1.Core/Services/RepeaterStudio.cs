using System.Globalization;
using System.Text.Json;
using MC1.Core.Utilities;

namespace MC1.Core.Services;

// Only known read commands can be persisted as favourites. An arbitrary CLI line might carry a secret.
public static class RepeaterCommands
{
    private static readonly HashSet<string> Queries = new(StringComparer.OrdinalIgnoreCase)
    {
        "ver", "board", "clock", "neighbors", "stats-core", "stats-radio", "stats-packets",
        "get name", "get radio", "get freq", "get tx", "get repeat", "get advert.interval",
        "get flood.advert.interval", "get flood.max", "get lat", "get lon", "get owner.info",
        "get af", "get rxdelay", "get txdelay", "get direct.txdelay", "get allow.read.only",
        "get multi.acks", "get bridge.enabled", "get agc.reset.interval", "get int.thresh",
        "get path.hash.mode", "region list"
    };

    public static bool IsQuery(string command) => Queries.Contains(command.Trim());

    public static bool ValidValue(string field, string value)
    {
        if (value.Any(char.IsControl) || value.StartsWith('⚠')) return false;
        static bool Number(string s, double min, double max) =>
            double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var n) && n >= min && n <= max;
        static bool Integer(string s, int min, int max) => int.TryParse(s, NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var n) && n >= min && n <= max;
        return field switch
        {
            "name" => !string.IsNullOrWhiteSpace(value),
            "lat" => Number(value, -90, 90),
            "lon" => Number(value, -180, 180),
            "tx" => Integer(value, sbyte.MinValue, sbyte.MaxValue),
            "repeat" => value is "on" or "off",
            "advert.interval" or "flood.advert.interval" or "flood.max" => Integer(value, 0, int.MaxValue),
            "radio" => value.Split(',') is [var freq, var bw, var sf, var cr]
                && Number(freq, 0.001, 10000) && Number(bw, 0.001, 10000) && Integer(sf, 5, 12) && Integer(cr, 5, 8),
            _ => true,
        };
    }

    public static string? TelemetrySummary(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            var labels = new List<string>();
            foreach (var point in doc.RootElement.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Object || !point.TryGetProperty("name", out var name) ||
                    !point.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String) continue;
                labels.Add($"{name} {text}");
            }
            return labels.Count == 0 ? null : string.Join(" · ", labels);
        }
        catch (JsonException) { return null; }
    }
}

public sealed record RepeaterSnapshot(long CapturedAt, Dictionary<string, string> Values)
{
    // Only structured, successfully read settings. Never include owner text, passwords, raw errors or CLI input.
    public static RepeaterSnapshot Capture(long time, IReadOnlyDictionary<string, CliResponse> readings)
    {
        var fields = new Dictionary<string, string>();
        foreach (var (key, response) in readings)
        {
            var value = FieldValue(key, response);
            if (value != null && RepeaterCommands.ValidValue(key[4..], value)) fields[key[4..]] = value;
        }
        return new(time, fields);
    }

    public static string? FieldValue(string key, CliResponse response) => (key, response) switch
    {
        ("get name", CliResponse.Name n) => n.Value,
        ("get radio", CliResponse.Radio r) => FormattableString.Invariant($"{r.Frequency:0.######},{r.Bandwidth:0.######},{r.SpreadingFactor},{r.CodingRate}"),
        ("get tx", CliResponse.TxPower t) => t.Value.ToString(CultureInfo.InvariantCulture),
        ("get repeat", CliResponse.RepeatMode m) => m.On ? "on" : "off",
        ("get advert.interval", CliResponse.AdvertInterval a) => a.Minutes.ToString(CultureInfo.InvariantCulture),
        ("get flood.advert.interval", CliResponse.FloodAdvertInterval f) => f.Hours.ToString(CultureInfo.InvariantCulture),
        ("get flood.max", CliResponse.FloodMax m) => m.Hops.ToString(CultureInfo.InvariantCulture),
        ("get lat", CliResponse.Latitude lat) => lat.Value.ToString("0.000000", CultureInfo.InvariantCulture),
        ("get lon", CliResponse.Longitude lon) => lon.Value.ToString("0.000000", CultureInfo.InvariantCulture),
        _ => null
    };

    public IEnumerable<(string Key, string? Before, string? After)> CompareTo(RepeaterSnapshot after)
    {
        foreach (var key in Values.Keys.Union(after.Values.Keys))
        {
            var old = Values.GetValueOrDefault(key);
            var current = after.Values.GetValueOrDefault(key);
            if (current != old) yield return (key, old, current);
        }
    }
}
