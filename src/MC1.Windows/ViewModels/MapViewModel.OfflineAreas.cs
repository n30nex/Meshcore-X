using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Maps;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class MapViewModel
{
    [ObservableProperty] private bool _areaBusy;
    [ObservableProperty] private string _areaName = "";
    [ObservableProperty] private string _areaStatus = "";
    [ObservableProperty] private OfflineArea? _selectedArea;
    [ObservableProperty] private IReadOnlyList<OfflineArea> _areas = [];
    [ObservableProperty] private bool _hasAreas;

    partial void OnAreaBusyChanged(bool value) => UpdateEstimate();

    private async Task ReloadAreasAsync()
    {
        if (AreaBusy) return;
        AreaBusy = true;
        try { await ReadAreasAsync(SelectedArea?.Id); }
        finally { AreaBusy = false; }
    }

    private async Task ReadAreasAsync(Guid? selected = null)
    {
        try
        {
            Areas = await Task.Run(OfflineAreaStore.Default.List);
            HasAreas = Areas.Count != 0;
            SelectedArea = Areas.FirstOrDefault(a => a.Id == selected) ?? Areas.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AreaStatus = "Cannot read saved areas.";
        }
    }

    [RelayCommand]
    private async Task SaveCachedArea()
    {
        if (AreaBusy || IsDownloading || !LayerAllowsDownload || SelectionArea == null) return;
        var label = AreaName?.Trim();
        if (string.IsNullOrEmpty(label)) { AreaStatus = "Name this area first."; return; }
        if (Areas.Any(a => string.Equals(a.Name, label, StringComparison.OrdinalIgnoreCase)))
        {
            AreaStatus = "Choose a different name.";
            return;
        }
        var bounds = SelectionArea();
        var layer = LayerId;
        var detail = DownloadMaxZoom;
        var zoom = Zoom;
        AreaBusy = true;
        AreaStatus = "Saving cached tiles…";
        try
        {
            var area = await Task.Run(() => OfflineAreaStore.Default.Save(label, layer, bounds, detail, zoom));
            await ReadAreasAsync(area.Id);
            AreaName = "";
            AreaStatus = area.Total == area.Tiles ? "Saved separately from the map cache."
                : "Partial coverage. Only tiles already on this device were saved.";
        }
        catch (InvalidDataException ex) { AreaStatus = ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AreaStatus = "Could not save tiles. Check available storage.";
        }
        finally { AreaBusy = false; }
    }

    [RelayCommand]
    private async Task OpenSavedArea()
    {
        if (AreaBusy || IsDownloading || SelectedArea is not { } area) return;
        AreaBusy = true;
        AreaStatus = "Opening area…";
        try
        {
            await Task.Run(() => OfflineAreaStore.Default.Restore(area));
            TileService.Instance.RetryRestoredTiles();
            AreaStatus = "";
            if (!IsDownloadPanelOpen || !_active) return;
            IsDownloadPanelOpen = false;
            var extent = area.Bounds;
            var north = MapMath.ToPixel(extent.North, extent.West, 1);
            var south = MapMath.ToPixel(extent.South, extent.West, 1);
            LayerId = area.Layer;
            CenterLatitude = MapMath.FromPixel(0, (north.Y + south.Y) / 2, 1).Lat;
            CenterLongitude = GeoBounds.NormalizeLongitude(extent.West + extent.LongitudeSpan / 2);
            Zoom = area.Zoom;
            Reload();
            _main.ShowToast(area.Name, area.Tiles == area.Total ? area.Description : "Partial coverage · " + area.Description);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
        {
            AreaStatus = "Could not open this area. Check storage or save it again.";
        }
        finally { AreaBusy = false; }
    }

    [RelayCommand]
    private async Task RemoveSavedArea()
    {
        if (AreaBusy || SelectedArea is not { } area ||
            !await AppHost.Dialogs.Confirm("Remove saved area?", $"Remove {area.Name}? Cached tiles stay on this device.", "Remove", true)) return;
        AreaBusy = true;
        try
        {
            await Task.Run(() => OfflineAreaStore.Default.Remove(area));
            await ReadAreasAsync();
            AreaStatus = "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AreaStatus = "Could not remove this area.";
        }
        finally { AreaBusy = false; }
    }
}
