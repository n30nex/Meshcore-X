using CommunityToolkit.Mvvm.Input;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

// The export renderer receives only ordinal numbers. -1 = uncertain, 0 = unique,
// a positive number is a shared relay's temporary alias in first-seen order.
public sealed record PathDiagram(int[] A, int[] B, int Shared, long? RoundedDeltaMs);

public sealed record ArrivalChoice(int Index, ReceptionRow Row, PropagationRoute Route)
{
    public string Caption => $"{Index + 1} · {Row.Receiver} · {Row.Clock}";
    public string Details => $"{Row.HopCount}  ·  {Row.Delay}  ·  " +
        (string.IsNullOrWhiteSpace(Row.Signal) ? "No signal data" : Row.Signal);
    public override string ToString() => Caption;
}

public sealed class PathComparison
{
    private const string Blue = "#2563EB", Orange = "#CC5800", Green = "#008660";
    public IReadOnlyList<MapMarker> Markers { get; }
    public IReadOnlyList<MapPolyline> Lines { get; }
    public bool HasMap => Markers.Count > 0;
    public string Summary { get; }
    public string Split { get; }
    public string PathA { get; }
    public string PathB { get; }
    public PathDiagram Diagram { get; }
    public IReadOnlyList<PropagationRoute> Routes { get; }

    public PathComparison(ArrivalChoice a, ArrivalChoice b)
    {
        Routes = [a.Route, b.Route];
        var keys = a.Row.Hops.Select(h => h.VerifiedKey).OfType<string>()
            .Intersect(b.Row.Hops.Select(h => h.VerifiedKey).OfType<string>())
            .Select((key, i) => (key, id: i + 1)).ToDictionary(x => x.key, x => x.id);
        int[] Alias(ArrivalChoice c) => c.Row.Hops.Select(h => h.VerifiedKey is { } key
            ? keys.GetValueOrDefault(key) : -1).ToArray();

        Diagram = new(Alias(a), Alias(b), keys.Count, null);
        Split = DescribeSplit(a.Row.Hops, b.Row.Hops, Diagram.A);
        PathA = Describe(a, Diagram.A);
        PathB = Describe(b, Diagram.B);
        var delta = b.Row.At - a.Row.At;
        var timing = delta == TimeSpan.Zero ? "Same recorded time" :
            $"{(delta > TimeSpan.Zero ? "A" : "B")} first by {Math.Abs(delta.TotalSeconds):0.###} s";
        var gaps = Routes.Sum(r => r.Points.Count(p => !p.Located));
        // In local-only logs short hashes may agree, even though no verified identities exist.
        // Show these as leads, without promoting them to shared nodes or links on the map.
        static IEnumerable<string> Unverified(ArrivalChoice arrival) =>
            arrival.Row.Hops.Where(h => h.VerifiedKey is null).Select(h => h.Point.Hash).OfType<string>();
        var possible = Unverified(a).Intersect(Unverified(b), StringComparer.OrdinalIgnoreCase).Count();
        Summary = $"{timing}    ·    {keys.Count} shared relay{(keys.Count == 1 ? "" : "s")}" +
            (possible == 0 ? "" : $"    ·    {possible} matching unverified prefix{(possible == 1 ? "" : "es")}") +
            (gaps == 0 ? "" : $"    ·    {gaps} unplaced steps");
        var markers = new List<MapMarker>();
        var lines = new List<MapPolyline>();
        var seen = new HashSet<(string, (double, double))>();
        var segments = new Dictionary<(string, string, (double, double), (double, double)), int>();
        Plot(a, "A", Blue, Diagram.A);
        Plot(b, "B", Orange, Diagram.B);
        Markers = markers;
        Lines = lines;

        void Plot(ArrivalChoice c, string side, string colour, int[] aliases)
        {
            var points = c.Route.Points;
            var firstNewSegment = lines.Count;
            string Identity(int i) => i == 0 ? "TX" : i == points.Count - 1 ? $"RX:{c.Row.ObserverId}"
                : c.Row.Hops[i - 1].VerifiedKey ?? $"{side}:{i}";
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                if (!p.Located) continue;
                bool tx = i == 0, rx = i == points.Count - 1;
                bool sameReceiver = rx && a.Row.ObserverId == b.Row.ObserverId;
                int shared = tx || rx ? 0 : aliases[i - 1];
                string badge = tx ? "TX" : sameReceiver ? "AB" : rx ? side :
                    shared > 0 ? $"S{shared}" : $"{side}{i}";
                if (seen.Add((Identity(i), p.Location)))
                    markers.Add(new MapMarker
                    {
                        Id = $"{side}-{i}", Latitude = p.Location.Lat, Longitude = p.Location.Lon,
                        Label = p.Name, Badge = badge, Color = shared > 0 || tx || sameReceiver ? Green : colour,
                        Kind = tx ? MapMarkerKind.Chat : rx ? MapMarkerKind.Self : MapMarkerKind.Hop
                    });
                if (i == 0 || !points[i - 1].ConnectsTo(p)) continue;
                var prev = points[i - 1];
                // Require the same ordered identities AND coordinates. Never bridge missing steps.
                var edge = (Identity(i - 1), Identity(i), prev.Location, p.Location);
                var common = segments.TryGetValue(edge, out var index);
                // A loop can revisit an edge within this arrival. Only earlier arrivals count as shared.
                if (common && index >= firstNewSegment) continue;
                var line = new MapPolyline
                {
                    Points = [prev.Location, p.Location], Thickness = common ? 5 : 4,
                    Color = common ? Green : colour, Dashed = side == "B" && !common
                };
                if (common) lines[index] = line;
                else
                {
                    segments.Add(edge, lines.Count);
                    lines.Add(line);
                }
            }
        }
    }

    private static string DescribeSplit(IReadOnlyList<ReceptionHop> a, IReadOnlyList<ReceptionHop> b, int[] aliases)
    {
        if (a.Count == 0 && b.Count == 0) return "Both arrivals were direct.";
        int i = 0;
        while (i < Math.Min(a.Count, b.Count))
        {
            if (a[i].VerifiedKey is not { } left || b[i].VerifiedKey is not { } right)
                return i == 0 ? "An unverified relay prevents locating the first split."
                    : $"Together through S{aliases[i - 1]}. Hop {i + 1} is uncertain, so the first split is unknown.";
            if (left != right) return i == 0 ? "The routes diverge at the first relay."
                : $"Together through S{aliases[i - 1]}. First split at hop {i + 1}.";
            i++;
        }
        if (i == 0) return a.Count == 0 ? "A was direct. B used relays." : "B was direct. A used relays.";
        if (a.Count == b.Count) return "The verified relay sequences are identical.";
        return $"Together through S{aliases[i - 1]}. {(a.Count > b.Count ? "A" : "B")} continued via more relays.";
    }

    private static string Describe(ArrivalChoice choice, int[] aliases)
    {
        var points = choice.Route.Points;
        return string.Join("   ›   ", points.Select((p, i) =>
        {
            var label = i == 0 || i == points.Count - 1 ? p.Name :
                (aliases[i - 1] > 0 ? $"S{aliases[i - 1]} · " : "") + choice.Row.Hops[i - 1].Label;
            return p.Located ? label : $"{label} (?)";
        }));
    }
}

public sealed partial class PathComparisonViewModel : ViewModelBase
{
    public IReadOnlyList<ArrivalChoice> Choices { get; }
    public ArrivalChoice A => Choices[IndexA];
    public ArrivalChoice B => Choices[IndexB];
    private int _indexA, _indexB;
    public int IndexA { get => _indexA; set => Select(value, value == IndexB ? IndexA : IndexB); }
    public int IndexB { get => _indexB; set => Select(value == IndexA ? IndexB : IndexA, value); }
    public PathComparison Pair { get; private set; }
    public bool HasEstimates => Choices.Any(c => c.Row.Local && c.Row.Hops.Any(h => h.Candidate is not null));
    public bool ShowEstimates
    {
        get => _showEstimates;
        set
        {
            if (!SetProperty(ref _showEstimates, value)) return;
            Pair = BuildPair();
            OnPropertyChanged(nameof(Pair));
        }
    }
    private bool _showEstimates;

    private PathComparison BuildPair()
    {
        ArrivalChoice Project(ArrivalChoice choice)
        {
            if (!_showEstimates || !choice.Row.Local) return choice;
            var points = choice.Route.Points.ToArray();
            for (int i = 0; i < choice.Row.Hops.Count; i++)
                if (choice.Row.Hops[i].Candidate is { } estimate) points[i + 1] = estimate;
            return choice with { Route = choice.Route with { Points = points } };
        }
        return new(Project(A), Project(B));
    }

    public PathComparisonViewModel(IReadOnlyList<ReceptionRow> timeline, IReadOnlyList<PropagationRoute> routes)
    {
        if (timeline.Count < 2 || timeline.Count != routes.Count)
            throw new ArgumentException("Comparison requires two or more arrivals with corresponding routes.");
        Choices = timeline.Select((r, i) => new ArrivalChoice(i, r, routes[i])).ToArray();
        _indexA = Choices.FirstOrDefault(c => c.Row.Local)?.Index ?? 0;
        _indexB = (Choices.FirstOrDefault(c => c.Row.ObserverId != A.Row.ObserverId)
            ?? Choices.First(c => c.Index != IndexA)).Index;
        Pair = BuildPair();
    }

    private void Select(int a, int b)
    {
        // A combo box can briefly clear selection when it detaches from its source.
        if ((uint)a >= Choices.Count || (uint)b >= Choices.Count || (a == IndexA && b == IndexB)) return;
        (_indexA, _indexB) = (a, b);
        Pair = BuildPair();
        OnPropertyChanged(nameof(IndexA));
        OnPropertyChanged(nameof(IndexB));
        OnPropertyChanged(nameof(A));
        OnPropertyChanged(nameof(B));
        OnPropertyChanged(nameof(Pair));
    }

    public PathDiagram Export(bool includeDelay) => Pair.Diagram with
    {
        RoundedDeltaMs = includeDelay ? (long)Math.Round((B.Row.At - A.Row.At).TotalMilliseconds / 100) * 100 : null
    };

    [RelayCommand]
    private Task Inspect() => Guard(() => MapLabTools.InspectAsync(Pair.Routes), "Could not inspect paths");
}
