using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using MC1.Core.Data;

namespace MC1.Core.Services;

/// <summary>Match a timestamped GPX track to local receptions without sending or storing the track.</summary>
public static class CoverageTrack
{
    public static SurveyReading[] Match(AppDatabase db, string radio, Stream stream)
    {
        var fixes = ReadFixes(stream);
        if (fixes.Count == 0) throw new InvalidDataException("Choose a GPX track with dated positions.");
        var first = fixes.Keys[0];
        var last = fixes.Keys[^1];
        if (last - first > TimeSpan.FromDays(3).TotalMilliseconds)
            throw new InvalidDataException("Choose a track covering three days or less.");
        var index = RepeaterIndex.Load(db, radio);
        var points = new Queue<SurveyReading>();
        int cursor = 0;
        foreach (var rx in db.ActivityReceptions(radio, new(first, last + 15_001), chronological: true))
        {
            if (!RepeaterIndex.TryPath(rx.RouteType, rx.PathLength, rx.PathNodes, out var width)) continue;
            var key = rx.PathNodes is { Length: > 0 } path
                ? index.Resolve(path, path.Length - width, width) : rx.AdvertKey;
            if (key == null || index.Find(key) is not { } station) continue;

            // Match only a preceding fix as fresh as a live GPS sample.
            while (cursor + 1 < fixes.Count && fixes.Keys[cursor + 1] <= rx.ReceivedAt) cursor++;
            if (rx.ReceivedAt - fixes.Keys[cursor] > 15_000) continue;
            if (points.Count == SignalSurvey.Capacity) points.Dequeue();
            points.Enqueue(new(fixes.Values[cursor], station, SurveyResult.Heard, rx.ReceivedAt, rx.Snr));
        }
        return points.ToArray();
    }

    private static SortedList<long, SurveyPosition> ReadFixes(Stream stream)
    {
        var fixes = new SortedList<long, SurveyPosition>();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 12_000_000
        });
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "gpx")
            throw new InvalidDataException("Choose a GPX track.");
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "trkpt") continue;
            if (fixes.Count >= 100_000) throw new InvalidDataException("Choose a shorter track.");
            var position = SurveyPosition.Parse($"{reader.GetAttribute("lat")},{reader.GetAttribute("lon")}");
            if (position == null) continue;
            using var point = reader.ReadSubtree();
            var element = XElement.Load(point);
            var timestamp = element.Element(element.Name.Namespace + "time")?.Value.Trim();
            if (timestamp is not { Length: >= 20 } ||
                !(timestamp.EndsWith('Z') || timestamp[^6] is '+' or '-' && timestamp[^3] == ':') ||
                !DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ||
                time.ToUnixTimeMilliseconds() < 1) continue;
            fixes[time.ToUnixTimeMilliseconds()] = position.Value;
        }
        return fixes;
    }
}
