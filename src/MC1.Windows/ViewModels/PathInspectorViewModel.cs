using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MC1.Windows.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record HopEvidence(string Heading, string Detail, bool Unplaced, ContactRecord? Repeater)
{
    public bool CanInspect => Repeater != null;
}

public sealed record TerrainLink(int Index, PropagationPoint A, PropagationPoint B, double Meters)
{
    public override string ToString() => $"{Index} → {Index + 1}     {A.Name} → {B.Name}    ·    {Formatters.Distance(Meters)}";
}

public sealed partial class PathInspectorViewModel : ViewModelBase
{
    private readonly IReadOnlyList<PropagationRoute> _routes;
    private readonly LocalRelay[] _nodes;
    public LineOfSightViewModel Terrain { get; }
    public IReadOnlyList<string> Choices { get; }
    public bool HasRoutes => Choices.Count > 0;

    [ObservableProperty] private int _routeIndex = -1;
    [ObservableProperty] private IReadOnlyList<HopEvidence> _hops = [];
    [ObservableProperty] private IReadOnlyList<TerrainLink> _links = [];
    [ObservableProperty] private TerrainLink? _selectedLink;
    [ObservableProperty] private bool _hasLinks;
    [ObservableProperty] private string _summary = "";

    public PathInspectorViewModel(MainWindowViewModel main, IReadOnlyList<PropagationRoute> routes)
    {
        Terrain = new(main);
        _routes = routes;
        _nodes = LocalRelay.Snapshot(Core.Contacts.GetAll(), Core.Contacts.GetDiscovered());
        Choices = routes.Select((r, i) => r.HeardAt == default ? r.Receiver :
            $"{i + 1:00}     {r.HeardAt.LocalDateTime:MMM d, HH:mm:ss.fff}     {LinkCount(AdjacentLinks(r.Points).Count)}     {r.Receiver}").ToArray();
        if (HasRoutes) RouteIndex = 0;
    }

    partial void OnRouteIndexChanged(int value)
    {
        SelectedLink = null;
        if ((uint)value >= _routes.Count)
        {
            Hops = [];
            Links = [];
            Summary = "";
            HasLinks = false;
            return;
        }
        var points = _routes[value].Points;
        Hops = points.Select((p, i) => Describe(p, i + 1, _nodes)).ToArray();
        Links = AdjacentLinks(points);
        HasLinks = Links.Count > 0;
        SelectedLink = Links.FirstOrDefault();
        Summary = $"{points.Count} points   ·   {Hops.Count(h => h.Unplaced)} unplaced   ·   {LinkCount(Links.Count)}";
    }

    private static string LinkCount(int count) => count == 1 ? "1 terrain link" : $"{count} terrain links";

    internal static IReadOnlyList<TerrainLink> AdjacentLinks(IReadOnlyList<PropagationPoint> points)
    {
        var result = new List<TerrainLink>();
        for (int i = 1; i < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            if (!a.ConnectsTo(b)) continue;
            var distance = RfCalculator.Distance(a.Location.Lat, a.Location.Lon, b.Location.Lat, b.Location.Lon);
            if (distance >= 10) result.Add(new(i, a, b, distance));
        }
        return result;
    }

    internal static HopEvidence Describe(PropagationPoint point, int index, IEnumerable<LocalRelay> nodes)
    {
        var heading = $"{index:00}    {point.Name}";
        var location = point.Located ? "Position available" : "Unplaced";
        if (point.Hash is not { Length: 2 or 4 or 6 or 8 } hash || !hash.All(Uri.IsHexDigit))
            return new(heading, location, !point.Located, null);
        var names = nodes.Where(c => (point.Trace || c.Type == ContactType.Repeater) &&
            c.Key.StartsWith(hash, StringComparison.OrdinalIgnoreCase)).ToArray();
        var match = names.Length switch
        {
            0 => "No matching local node",
            1 => "One local candidate",
            _ => $"{names.Length} local candidates share this prefix"
        };
        var detail = $"{location}   ·   {match}";
        foreach (var c in names.Take(6))
            detail += c.Blocked ? "\nUnavailable" : $"\n{c.Name}   ·   {c.Key[..8]}" + (c.Located ? "" : "   ·   no GPS");
        if (names.Length > 6) detail += $"\n+ {names.Length - 6} more candidates";
        var contact = names is [{ Blocked: false, Contact: { ContactType: ContactType.Repeater } matchContact }] ? matchContact : null;
        return new($"{heading}    [{hash}]", detail, !point.Located, contact);
    }

    partial void OnSelectedLinkChanged(TerrainLink? value)
    {
        if (value is null) Terrain.CancelAnalysis();
        else Terrain.SelectLink(value.A, value.B);
    }

    [RelayCommand]
    private Task Inspect(ContactRecord? contact) => contact is null
        ? Task.CompletedTask : Guard(() => RegionalMapTools.InspectAsync(contact));
}
