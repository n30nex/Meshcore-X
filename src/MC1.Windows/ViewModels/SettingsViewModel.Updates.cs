using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Services;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MC1.Windows.ViewModels;

public sealed partial class SettingsViewModel
{
    private const string Releases = "https://github.com/n30nex/Meshcore-X/releases";
    private static readonly ReleaseUpdates Feed = new(AppHost.BuildVersion);
    private readonly UpdateTarget _target = CurrentTarget();
    private CancellationTokenSource? _transfer;
    private bool _automatic;
    internal string UpdateDirectory { get; set; } = Path.Combine(AppPaths.LocalRoot, "Updates");
    private string _notesPage = Releases + "/latest";
    private (ReleasePackage Package, string Path)? _verified;

    [ObservableProperty] private bool _checkForUpdates = true;
    [ObservableProperty] private bool _downloadUpdatesAutomatically;
    [ObservableProperty] private bool _updateBusy;
    [ObservableProperty] private bool _downloadingUpdate;
    [ObservableProperty] private int _updateProgress;
    [ObservableProperty] private bool _canDownloadUpdate;
    [ObservableProperty] private bool _updateReady;
    [ObservableProperty] private string _downloadLabel = "Download";
    [ObservableProperty] private string _releaseStatus = "Check GitHub for a newer release.";
    [ObservableProperty] private string _updateHint = "";

    public bool SupportsDownloads => _target != UpdateTarget.Unsupported;
    public bool IsUpdatePreview => AppPaths.ProfileName != "MeshCore-XCAN" ||
        (OperatingSystem.IsAndroid() && !AppHost.PublicAndroidPackage);
    private bool CanReplaceWindows => !IsUpdatePreview && WindowsPackageUpdate.IsSupported &&
        !Environment.GetCommandLineArgs().Contains("--allow-multiple");
    public string OpenPackageLabel => CanReplaceWindows ? "Install and restart" :
        OperatingSystem.IsAndroid() ? "Save APK" : "Show download";
    public string AutoDownloadHint => IsUpdatePreview ? "Test the public download. This preview stays separate." :
        "Save verified updates on this device. You choose when to install.";

    internal static UpdateTarget CurrentTarget()
    {
        if (OperatingSystem.IsAndroid()) return UpdateTarget.Android;
        var arch = RuntimeInformation.ProcessArchitecture;
        if (arch is not (Architecture.X64 or Architecture.Arm64)) return UpdateTarget.Unsupported;
        bool arm = arch == Architecture.Arm64;
        if (OperatingSystem.IsWindows() && !arm) return UpdateTarget.WindowsX64;
        if (OperatingSystem.IsMacOS()) return arm ? UpdateTarget.MacArm64 : UpdateTarget.MacX64;
        if (!OperatingSystem.IsLinux()) return UpdateTarget.Unsupported;
        if (Environment.ProcessPath is "/opt/meshcore-xcan/MeshCore-XCAN" or "/usr/bin/meshcore-xcan")
            return arm ? UpdateTarget.DebianArm64 : UpdateTarget.DebianX64;
        return arm ? UpdateTarget.LinuxArm64 : UpdateTarget.LinuxX64;
    }

    internal static Version? ParseTag(string tag) => ReleaseUpdates.ParseTag(tag);

    internal static bool NewerThanBuild(string tag)
    {
        var build = ParseTag(AppHost.MobileVersion ?? AppHost.BuildVersion) ?? System.Version.Parse(AppHost.BuildVersion);
        return ParseTag(tag) is { } version && version > build;
    }

    internal static bool CheckDue(DateTimeOffset now, DateTimeOffset? last) =>
        last == null || last > now || now - last >= TimeSpan.FromDays(1);

    partial void OnCheckForUpdatesChanged(bool value)
    {
        if (!_loading && !value && _automatic) CancelUpdate();
    }

    partial void OnDownloadUpdatesAutomaticallyChanged(bool value)
    {
        if (_loading) return;
        if (!value && _automatic && DownloadingUpdate) CancelUpdate();
        if (value && CheckForUpdates && _main == AppHost.Main && !UpdateReady)
            _ = RefreshReleaseAsync(automatic: true, force: true);
    }

    private void ShowRelease(string tag, ReleasePackage? package)
    {
        _notesPage = Releases + "/tag/" + tag;
        var newer = NewerThanBuild(tag);
        ReleaseStatus = newer ? $"XCAN {tag} is available." :
            IsUpdatePreview ? $"Public release · {tag}" : $"You're up to date · {AppHost.BuildVersion}";
        CanDownloadUpdate = SupportsDownloads && (newer || IsUpdatePreview);
        DownloadLabel = IsUpdatePreview ? "Test download" : "Download";
        if (package != null) DownloadLabel += $" · {package.Size / 1_000_000d:0.#} MB";
        UpdateHint = "";
    }

    private void ViewUpdate()
    {
        _main.Navigate(Page.Settings);
        ShowSetting("Updates");
    }

    [RelayCommand] private void ReleaseNotes() => AppHost.Dialogs.OpenUrl(_notesPage);
    [RelayCommand] private Task CheckRelease() => RefreshReleaseAsync(automatic: false);
    [RelayCommand] private Task DownloadUpdate() => RefreshReleaseAsync(automatic: false, download: true);
    [RelayCommand] internal void CancelUpdate() => _transfer?.Cancel();

    internal async Task RefreshReleaseAsync(bool automatic, bool download = false, bool force = false)
    {
        if (UpdateBusy || AppHost.Main != _main) return;
        var now = DateTimeOffset.UtcNow;
        var settings = Core.Settings.Current;
        if (automatic && (!CheckForUpdates || (!force && !CheckDue(now, settings.LastUpdateCheck)))) return;

        using var job = new CancellationTokenSource();
        _transfer = job;
        _automatic = automatic;
        UpdateBusy = true;
        ReleaseStatus = "Checking GitHub…";
        try
        {
            var release = await Feed.LatestAsync(_target, job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (AppHost.Main != _main || (automatic && !CheckForUpdates)) return;
            var tag = release.Tag;
            bool notify = automatic && NewerThanBuild(tag) && settings.LatestReleaseTag != tag;
            ShowRelease(tag, release.Package);
            Core.Settings.Update(s => { s.LatestReleaseTag = tag; s.LastUpdateCheck = now; });
            if (!CanDownloadUpdate || release.Package is not { } package)
            {
                _verified = null;
                UpdateReady = false;
                if (CanDownloadUpdate || NewerThanBuild(tag))
                    UpdateHint = "No verified package for this device. See release notes.";
                CanDownloadUpdate = false;
            }
            else if (_verified is { } ready && ready.Package == package &&
                     await ReleaseUpdates.MatchesAsync(package, ready.Path, job.Token))
            {
                ShowReady(package, ready.Path);
            }
            else
            {
                _verified = null;
                UpdateReady = false;
                if (download || (automatic && DownloadUpdatesAutomatically))
                {
                    UpdateProgress = 0;
                    DownloadingUpdate = true;
                    ReleaseStatus = $"Downloading XCAN {tag}…";
                    var progress = new Progress<int>(value =>
                    {
                        if (_transfer == job && DownloadingUpdate) UpdateProgress = value;
                    });
                    var file = await Feed.DownloadAsync(package, UpdateDirectory, progress, job.Token);
                    job.Token.ThrowIfCancellationRequested();
                    if (_main != AppHost.Main) return;
                    ShowReady(package, file);
                    notify = automatic;
                }
            }
            if (notify && _main.WorkspaceVisible && AppHost.Main == _main && _main.CurrentPage != this) _main.ShowToast(ReleaseStatus, "View update", ViewUpdate);
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            ReleaseStatus = DownloadingUpdate ? "Download cancelled." : "Check cancelled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Http.HttpRequestException
            or OperationCanceledException or System.Text.Json.JsonException or InvalidDataException or InvalidOperationException)
        {
            ReleaseStatus = ex switch
            {
                InvalidDataException => "Verification failed. Check again later.",
                UnauthorizedAccessException or IOException => "Couldn’t save the update. Check disk space and permissions.",
                _ => DownloadingUpdate ? "Download interrupted. Try again." : "Couldn’t check GitHub. Try again later."
            };
        }
        finally
        {
            _transfer = null;
            _automatic = false;
            DownloadingUpdate = false;
            UpdateBusy = false;
        }
    }

    private void ShowReady(ReleasePackage package, string path)
    {
        _verified = (package, path);
        UpdateReady = true;
        CanDownloadUpdate = false;
        ReleaseStatus = $"XCAN {package.Tag} downloaded and verified.";
        UpdateHint = IsUpdatePreview ? "Test complete. Your preview and public app are unchanged." :
            CanReplaceWindows ? "Restart when you’re ready to disconnect your radio." : _target switch
            {
                UpdateTarget.Android => "Save the APK, then open it to confirm the update in Android.",
                UpdateTarget.MacArm64 or UpdateTarget.MacX64 => "Quit XCAN, unzip the download and replace XCAN in Applications.",
                UpdateTarget.DebianArm64 or UpdateTarget.DebianX64 => "Quit XCAN and open the .deb in your package installer.",
                _ => "Quit XCAN, then extract the download into a new folder."
            };
    }

    [RelayCommand]
    private async Task OpenUpdate()
    {
        if (UpdateBusy || _verified is not { } ready || _main != AppHost.Main) return;
        UpdateBusy = true;
        try
        {
            if (!await ReleaseUpdates.MatchesAsync(ready.Package, ready.Path, CancellationToken.None))
            {
                _verified = null;
                UpdateReady = false;
                CanDownloadUpdate = true;
                ReleaseStatus = "The download is missing or changed. Download it again.";
                UpdateHint = "";
                return;
            }
            if (AppHost.Main != _main) return;
            if (CanReplaceWindows && NewerThanBuild(ready.Package.Tag) && Avalonia.Application.Current is App app)
            {
                if (await AppHost.Dialogs.Confirm($"Install XCAN {ready.Package.Tag}?",
                    "XCAN will disconnect your radio and restart. Your current executable will be kept as a backup. This Windows build is unsigned.",
                    "Install and restart") && AppHost.Main == _main)
                    await app.RestartForUpdateAsync(ready.Path, ready.Package);
            }
            else if (AppHost.Dialogs is MobileDialogs mobile)
            {
                if (await mobile.SaveUpdateAsync(ready.Path))
                    UpdateHint = "Open the saved APK to finish in Android.";
            }
            else
            {
                using var folder = Process.Start(new ProcessStartInfo(Path.GetDirectoryName(ready.Path)!) { UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or NotSupportedException or OperationCanceledException)
        {
            if (!File.Exists(ready.Path))
            {
                UpdateReady = false;
                _verified = null;
                CanDownloadUpdate = true;
                ReleaseStatus = "The download was removed. Download it again.";
                UpdateHint = "";
            }
            else UpdateHint = "Couldn’t open the download. Try again or use release notes.";
        }
        finally { UpdateBusy = false; }
    }
}
