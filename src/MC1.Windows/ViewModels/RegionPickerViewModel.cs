using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

/// <summary>The directory and the optional IP suggestion are separate operations. Only Save changes the selected region.</summary>
public sealed partial class RegionPickerViewModel : ViewModelBase, IDisposable
{
    private readonly BeaconService _service;
    private readonly BeaconGeoIp _geoIp;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly bool _firstRun;
    private IReadOnlyList<BeaconRegion> _directory = BeaconRegion.Offline;
    private int _revision;
    private static bool _showing;

    public RegionPickerViewModel(bool firstRun = false, BeaconService? service = null, BeaconGeoIp? geoIp = null)
    {
        _firstRun = firstRun;
        _service = service ?? new BeaconService();
        _geoIp = geoIp ?? new BeaconGeoIp();
        RefreshList(BeaconViewModel.CurrentRegion);
    }

    public static string CurrentLabel => BeaconViewModel.CurrentRegion is { Length: > 0 } code
        ? $"Beacon  ·  {code}" : L.T("Choose region");

    public static async Task<bool> ChooseAsync(bool firstRun = false)
    {
        if (_showing) return false;
        _showing = true;
        try
        {
            using var vm = new RegionPickerViewModel(firstRun);
            var load = vm.LoadAsync();
            try
            {
                if (firstRun && AppHost.ShowOverlay is { } show) await show(vm, 660);
                else await AppHost.Dialogs.ShowDialog(vm, L.T("Beacon region"), 660, 682);
            }
            finally
            {
                vm._lifetime.Cancel();
                await load;
            }
            return vm.Saved;
        }
        finally { _showing = false; }
    }

    public Action? Close { get; set; }
    public bool Saved { get; private set; }
    public string CancelLabel => _firstRun ? L.T("Skip for now") : L.T("Cancel");
    public bool CanDisable => !_firstRun && BeaconViewModel.CurrentRegion.Length != 0;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private IReadOnlyList<BeaconRegion> _regions = [];
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _source = L.T("Built-in regions");
    [ObservableProperty] private bool _locating;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(SaveLabel)), NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private BeaconRegion? _selected;
    public string SaveLabel => Selected is { } r ? L.F("Use {0}", r.Code) : L.T("Use region");
    public bool NoMatches => Regions.Count == 0;

    public async Task LoadAsync()
    {
        var token = _lifetime.Token;
        try
        {
            var live = await _service.GetRegionsAsync(token);
            if (token.IsCancellationRequested) return;
            var selected = Selected?.Code;
            _directory = live;
            RefreshList(selected);
            Source = L.F("{0} regions", live.Count);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { Source = L.T("Offline list"); }
    }

    partial void OnSearchChanged(string value)
    {
        _revision++;
        Notice = "";
        RefreshList(Selected?.Code);
    }

    private void RefreshList(string? preferred)
    {
        var compare = CultureInfo.InvariantCulture.CompareInfo;
        var search = Search.Trim();
        Regions = _directory.Where(r => compare.IndexOf(r.Label, search,
                CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0)
            .OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        Selected = Regions.FirstOrDefault(r => r.Code == preferred);
        OnPropertyChanged(nameof(NoMatches));
    }

    [RelayCommand]
    private async Task Suggest()
    {
        var token = _lifetime.Token;
        var revision = _revision;
        var previous = Selected?.Code;
        Locating = true;
        Notice = L.T("Checking your approximate location…");
        try
        {
            var suggested = await _geoIp.SuggestAsync(_directory, token);
            if (token.IsCancellationRequested || _revision != revision || previous != Selected?.Code) return;
            var found = _directory.FirstOrDefault(r => r.Code == suggested?.Code);
            if (found is null)
            {
                Notice = L.T("No nearby region found. Choose one from the list.");
                return;
            }
            Search = "";
            Selected = found;
            Notice = L.F("Suggested {0}. Check the region before saving.", found.Code);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { Notice = L.T("Location unavailable. Choose a region manually."); }
        finally { Locating = false; }
    }

    private bool HasSelection() => Selected is not null;
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void Save()
    {
        if (Selected is { } row && Regions.Contains(row)) Commit(row.Code);
    }

    [RelayCommand] private void Disable() => Commit(null);
    [RelayCommand] private void Cancel()
    {
        if (_firstRun) Commit(null);
        else Close?.Invoke();
    }

    private void Commit(string? code)
    {
        var old = Core.Settings.Current.BeaconRegion;
        var prompted = Core.Settings.Current.BeaconRegionPrompted;
        try
        {
            Core.Settings.Update(s =>
            {
                s.BeaconRegion = code;
                s.BeaconRegionPrompted = true;
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Core.Settings.Current.BeaconRegion = old;
            Core.Settings.Current.BeaconRegionPrompted = prompted;
            Notice = L.T("Could not save the region. Check the profile folder.");
            return;
        }
        Saved = code != null;
        Close?.Invoke();
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
