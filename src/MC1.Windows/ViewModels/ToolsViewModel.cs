using CommunityToolkit.Mvvm.ComponentModel;
using MC1.Core.Models;

namespace MC1.Windows.ViewModels;

public sealed record ToolItem(string Id, string Title, string Subtitle, string IconKey, bool RequiresRadio);

public sealed partial class ToolsViewModel : ViewModelBase
{
    private readonly MainWindowViewModel _main;

    public ToolsViewModel(MainWindowViewModel main)
    {
        _main = main;
        TracePath = new TracePathViewModel(main);
        LineOfSight = new LineOfSightViewModel(main);
        RxLog = new RxLogViewModel(main);
        Noise = new NoiseFloorViewModel(main);
        Discovery = new NodeDiscoveryViewModel(main);
        Cli = new CliViewModel(main);
        Items =
        [
            new("network", "Network explorer", "Stations, coverage, health and routes", "Icon.XcanExplore", false),
            new("sstv", "SSTV", L.T("Public #sstv and encrypted one-to-one pictures"), "Icon.ImageOutline", false),
            new("trace", L.T("Trace Path"), L.T("Measure SNR hop by hop through repeaters"), "Icon.TransitConnectionVariant", true),
            new("los", L.T("Line of Sight"), L.T("Terrain profile, Fresnel zone and path loss"), "Icon.Terrain", false),
            new("rxlog", L.T("RX Log"), L.T("Every packet your radio hears, decoded"), "Icon.FormatListBulleted", true),
            new("noise", L.T("Noise Floor"), L.T("Live noise floor, RSSI and SNR"), "Icon.Waveform", true),
            new("discover", L.T("Node Discovery"), L.T("Find repeaters and rooms in direct range"), "Icon.Radar", true),
            new("repeaters", L.T("Repeater Studio"), L.T("Manage repeaters, settings and maintenance notes"), "Icon.RadioTower", false),
            new("cli", L.T("CLI Terminal"), L.T("Command line for your radio and remote nodes"), "Icon.Console", true),
        ];
        _selected = Items.Single(i => i.Id == "trace");
        _current = TracePath;
    }

    public IReadOnlyList<ToolItem> Items { get; }
    public SstvViewModel Sstv { get; } = new();
    public TracePathViewModel TracePath { get; }
    public LineOfSightViewModel LineOfSight { get; }
    public RxLogViewModel RxLog { get; }
    public NoiseFloorViewModel Noise { get; }
    public NodeDiscoveryViewModel Discovery { get; }
    public CliViewModel Cli { get; }
    public NetworkExplorerViewModel Network { get; } = new();
    public RepeaterStudioViewModel Repeaters { get; } = new();

    [ObservableProperty] private ToolItem _selected;
    [ObservableProperty] private ViewModelBase _current;

    private bool _opening;
    internal void SelectOnOpen(ToolItem tool)
    {
        _opening = true;
        try { Selected = tool; }
        finally { _opening = false; }
    }

    partial void OnSelectedChanged(ToolItem value)
    {
        Current = value.Id switch
        {
            "network" => Network,
            "sstv" => Sstv,
            "trace" => TracePath,
            "los" => LineOfSight,
            "rxlog" => RxLog,
            "noise" => Noise,
            "discover" => Discovery,
            "repeaters" => Repeaters,
            _ => Cli,
        };
        if (!_opening && Current is ToolPage page) page.OnShown();
    }

    private void Show(string id) => Selected = Items.First(i => i.Id == id);
    public void OpenSstv()
    {
        var tool = Items.Single(t => t.Id == "sstv");
        if (_main.SelectedNav.Page == Page.Tools) Selected = tool;
        else { SelectOnOpen(tool); _main.Navigate(Page.Tools); }
    }

    public void OpenNetwork(string section, string? keyOrName = null)
    {
        var tool = Items.Single(t => t.Id == "network");
        if (_main.SelectedNav.Page == Page.Tools) Selected = tool;
        else
        {
            SelectOnOpen(tool);
            _main.Navigate(Page.Tools);
        }
        if (keyOrName != null) Network.FocusStation(keyOrName);
        else Network.OpenSection(section);
    }

    public void OpenRxLog() => Show("rxlog");
    public void OpenRepeaterStudio() => Show("repeaters");

    public void OpenLineOfSight((double Lat, double Lon)? from, (double Lat, double Lon) to, string toLabel)
    {
        Show("los");
        LineOfSight.SetPoints(from, to, toLabel);
    }

    public void OpenTraceFor(ContactRecord contact)
    {
        Show("trace");
        TracePath.StartWith(contact);
    }

    public void OpenCliFor(ContactRecord contact)
    {
        Show("cli");
        Cli.SelectTarget(contact);
    }
}

/// <summary>Base for tool pages that want to know when they become visible.</summary>
public abstract class ToolPage : ViewModelBase
{
    public virtual void OnShown() { }
}
