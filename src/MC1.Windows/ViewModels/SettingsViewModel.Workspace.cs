using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Windows.Services;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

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
        CheckForUpdates = s.CheckForUpdates;
        if (s.LatestReleaseTag is { } tag && ParseTag(tag) != null) ApplyRelease(tag, false);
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

    // Never download or execute a package. Send no radio, region or profile parameters.
    private static readonly HttpClient ReleaseClient = new() { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 512 * 1024 };
    private const string Releases = "https://github.com/n30nex/Meshcore-X/releases";
    private string _notesPage = Releases + "/latest";
    [ObservableProperty] private bool _checkForUpdates = true;
    [ObservableProperty] private bool _checkingRelease;
    [ObservableProperty] private bool _hasUpdate;
    [ObservableProperty] private string _releaseStatus = "Check for public releases on GitHub.";

    internal static Version? ParseTag(string tag)
    {
        var m = Regex.Match(tag, @"^v?([0-9]{1,4})\.([0-9]{1,4})(?:\.([0-9]{1,4}))?(?:-xcan\.\d+)?\z", RegexOptions.CultureInvariant);
        return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0) : null;
    }

    internal static bool NewerThanBuild(string tag)
    {
        var current = typeof(SettingsViewModel).Assembly.GetName().Version!;
        var version = ParseTag(tag);
        var build = new Version(current.Major, current.Minor, current.Build);
#if XCAN_111_PREVIEW || XCAN_UI_PREVIEW
        // Offer the stable release when it replaces this preview.
        return version != null && version >= build;
#else
        return version != null && version > build;
#endif
    }

    private void ApplyRelease(string tag, bool alert)
    {
        _notesPage = Releases + "/tag/" + Uri.EscapeDataString(tag);
        HasUpdate = NewerThanBuild(tag);
        ReleaseStatus = HasUpdate ? $"XCAN {tag} is available." : $"Latest public release · {tag}";
        if (alert && HasUpdate && _main.WorkspaceVisible)
            _main.ShowToast(ReleaseStatus, "View release notes", ReleaseNotes);
    }

    [RelayCommand] private Task ShowTour() => _main.ShowTourAsync();
    [RelayCommand] private void ReleaseNotes() => AppHost.Dialogs.OpenUrl(_notesPage);
    [RelayCommand] private Task CheckRelease() => RefreshReleaseAsync(false);

    internal async Task RefreshReleaseAsync(bool automatic)
    {
        if (CheckingRelease) return;
        var now = DateTimeOffset.UtcNow;
        var state = Core.Settings.Current;
        if (automatic && (!state.CheckForUpdates ||
            (state.LastUpdateCheck is { } last && now >= last && now - last < TimeSpan.FromDays(1)))) return;
        CheckingRelease = true;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/repos/n30nex/Meshcore-X/releases/latest");
            request.Headers.UserAgent.ParseAdd($"MeshCore-XCAN/{AppHost.BuildVersion}");
            using var response = await ReleaseClient.SendAsync(request);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync());
            var tag = json.RootElement.GetProperty("tag_name").GetString();
            if (tag == null || ParseTag(tag) == null) throw new JsonException();
            if (_main != AppHost.Main || automatic && !CheckForUpdates) return;
            ApplyRelease(tag, automatic && tag != state.LatestReleaseTag);
            Core.Settings.Update(s => { s.LatestReleaseTag = tag; s.LastUpdateCheck = now; });
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            ReleaseStatus = "Couldn’t check GitHub. Try again later.";
        }
        finally { CheckingRelease = false; }
    }
}
