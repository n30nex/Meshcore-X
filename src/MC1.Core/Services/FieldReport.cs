using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace MC1.Core.Services;

public static class FieldReport
{
    // Preserve Unicode (including supplementary characters) and remove only
    // code units that cannot appear in XML 1.0, before XElement serialization.
    private static string GpxName(string value)
    {
        StringBuilder? cleaned = null;
        int start = 0;
        for (int i = 0; i < value.Length; i++)
        {
            if (XmlConvert.IsXmlChar(value[i])) continue;
            if (char.IsSurrogatePair(value, i)) { i++; continue; }
            (cleaned ??= new StringBuilder(value.Length)).Append(value, start, i - start);
            start = i + 1;
        }
        return cleaned?.Append(value, start, value.Length - start).ToString() ?? value;
    }

    public static string Export(IEnumerable<SurveyReading> readings, bool gpx)
    {
        static string Safe(string s)
        {
            string line=string.Concat(s.Where(c=>!char.IsControl(c))).Trim();
            if(line.Length>0 && "=+-@".Contains(line[0])) line="'"+line;
            return "\"" + line.Replace("\"","\"\"") + "\"";
        }
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        var root=new XElement(ns+"gpx",new XAttribute("version","1.1"),new XAttribute("creator","MeshCore-XCAN"));
        var rows=new StringBuilder("UTC,Latitude,Longitude,Repeater,Result,SNR_dB\r\n");
        foreach(var r in readings.OrderBy(r=>r.AtMs))
        {
            if (!r.Position.Valid) throw new InvalidDataException("Invalid survey position.");
            string time=DateTimeOffset.FromUnixTimeMilliseconds(r.AtMs).UtcDateTime.ToString("O",CultureInfo.InvariantCulture);
            var snr=r.Snr?.ToString("0.##",CultureInfo.InvariantCulture)??"";
            if (gpx)
            {
                // Waypoints, not a fabricated continuous track across radio gaps.
                root.Add(new XElement(ns+"wpt",new XAttribute("lat",r.Position.Latitude),new XAttribute("lon",r.Position.Longitude),
                    new XElement(ns+"time",time), new XElement(ns+"name",GpxName(r.Station.Name)),
                    new XElement(ns+"desc",r.Result+(snr.Length>0?" · "+snr+" dB":""))));
            }
            else rows.Append(FormattableString.Invariant($"{time},{r.Position.Latitude},{r.Position.Longitude},{Safe(r.Station.Name)},{r.Result},{snr}\r\n"));
        }
        return gpx ? root.ToString() : rows.ToString();
    }

    public static string Compare(SurveyReading[] current, SurveyReading[] other)
    {
        static string Summary(SurveyReading[] rows) =>
            $"{rows.Length} readings · {rows.Select(r=>r.Station.Key).Distinct().Count()} stations · {rows.Count(r=>r.Result==SurveyResult.Reach)} confirmed replies";
        static Dictionary<string,double> Signals(SurveyReading[] rows) => rows
            .Where(r=>r.Result==SurveyResult.Heard && r.Snr.HasValue)
            .GroupBy(r=>r.Station.Key).ToDictionary(g=>g.Key,g=>MapActivity.Median(g.Select(r=>r.Snr!.Value).ToList())!.Value);
        var a=Signals(current);
        var b=Signals(other);
        var deltas=a.Keys.Intersect(b.Keys).Select(k=>a[k]-b[k]).ToList();
        string change=deltas.Count==0?"No common stations with received SNR.":
            $"Current minus saved · {MapActivity.Median(deltas):+0.#;-0.#;0} dB median change across {deltas.Count} matched stations.";
        return $"Current\n{Summary(current)}\n\nSaved\n{Summary(other)}\n\n{change}\nLocation and traffic can affect signal.";
    }
}
