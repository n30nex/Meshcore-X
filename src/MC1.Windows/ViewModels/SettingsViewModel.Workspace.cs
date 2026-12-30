using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ToolShortcut(ToolItem tool, Action<ToolItem> open, Action pin, bool pinned) : ObservableObject
{
    public string Title => tool.Title;
    public string IconKey => tool.IconKey;
    [ObservableProperty] private bool _isPinned = pinned;
    partial void OnIsPinnedChanged(bool value) => pin();
    [RelayCommand] private void Open() => open(tool);
}

public sealed partial class SettingsViewModel
{
    public string[] DensityOptions { get; } = ["Comfortable", "Compact"];
    public int DensityIndex
    {
        get => CompactLayout ? 1 : 0;
        set { if (value is 0 or 1) CompactLayout = value == 1; }
    }

    public IReadOnlyList<ToolShortcut> ToolShortcuts { get; private set; } = [];
    public IReadOnlyList<ToolShortcut> Pins => ToolShortcuts.Where(p => p.IsPinned).ToArray();
    public bool HasPins => ToolShortcuts.Any(p => p.IsPinned);

    private void LoadWorkspace()
    {
        var s = Core.Settings.Current;
        ToolShortcuts = _main.Tools.Items.Select(t => new ToolShortcut(t, OpenTool, PinTool, s.PinnedTools?.Contains(t.Id) == true)).ToList();
        OnPropertyChanged(nameof(ToolShortcuts));
        RefreshPins();
#if !XCAN_FDROID
        CheckForUpdates = s.CheckForUpdates;
        DownloadUpdatesAutomatically = s.DownloadUpdatesAutomatically;
        if (!UpdateBusy && s.LatestReleaseTag is { } tag && ParseTag(tag) != null)
            ShowRelease(tag, null);
#endif
    }

    private void OpenTool(ToolItem tool)
    {
        _main.CloseConnection();
        if (_main.SelectedNav.Page != Page.Tools)
        {
            _main.Tools.SelectOnOpen(tool);
            _main.Navigate(Page.Tools);
        }
        else _main.Tools.Selected = tool;
    }

    private void PinTool()
    {
        Core.Settings.Update(s => s.PinnedTools = _main.Tools.Items.Where((_, i) => ToolShortcuts[i].IsPinned)
            .Select(t => t.Id).ToList());
        RefreshPins();
    }

    private void RefreshPins()
    {
        OnPropertyChanged(nameof(Pins));
        OnPropertyChanged(nameof(HasPins));
    }

    [RelayCommand] private Task ShowTour() => _main.ShowTourAsync();
}
