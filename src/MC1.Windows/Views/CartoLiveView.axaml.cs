using Avalonia.Controls;
using MC1.Core.Services;
using MC1.Windows.ViewModels;
#if WINDOWS
using Avalonia.Threading;
using MC1.Windows.Platform.Windows;
using Microsoft.Web.WebView2.Core;
#endif

namespace MC1.Windows.Views;

/// <summary>Full CartoLite runs in its own browser controller while the map is open.</summary>
public partial class CartoLiveView : UserControl
{
    private const string Site = "https://carto.canadaverse.org/";
    private readonly Button[] _choices;
    private int _routeIndex;
#if WINDOWS
    private bool _routeReady;
    private WebView2Host? _host;
    private Window? _owner;
    private double _latitude;
    private double _longitude;
#endif

    public event Action? BackRequested;
    public event Action? FullscreenRequested;

    public CartoLiveView()
    {
        InitializeComponent();
        BackButton.Click += (_, _) => BackRequested?.Invoke();
        FullscreenButton.Click += (_, _) => FullscreenRequested?.Invoke();
        RetryButton.Click += (_, _) => Start();
        RefreshButton.Click += (_, _) => Start();
        BrowserButton.Click += (_, _) => AppHost.Dialogs.OpenUrl(Site);
        DetachedFromVisualTree += (_, _) => Close();
#if WINDOWS
        RegionButton.Click += (_, _) => _ = RunAsync("window.dispatchEvent(new Event('xcan-region'))");
#endif
        _choices = Routes.Children.OfType<Button>().ToArray();
        foreach (var button in _choices)
            button.Click += (_, _) => ChooseRoute(Array.IndexOf(_choices, button));
        SizeChanged += (_, _) => RouteLabel.IsVisible = Bounds.Width >= 660;
    }

    internal int RouteIndex => _routeIndex;

    private void SelectRoute(int index)
    {
        _routeIndex = index;
        for (int i = 0; i < _choices.Length; i++)
            _choices[i].Classes.Set("selected", i == index);
    }

    private void ChooseRoute(int index)
    {
        if (!Routes.IsEnabled || index < 0 || index >= _choices.Length || index == _routeIndex) return;
        SelectRoute(index);
#if WINDOWS
        _ = RunAsync($"window.dispatchEvent(new CustomEvent('xcan-routes', {{detail: {index}}}))");
#endif
    }

    /// <summary>Coordinates must be the public Beacon directory centre, never a radio or device location.</summary>
    public void Open(string region, double latitude, double longitude, int hours)
    {
        string code = BeaconRegion.NormalizeCode(region);
        RegionLabel.Text = code;
        RegionButton.IsVisible = code.Length == 3 && latitude is >= 41 and <= 84 && longitude is >= -142 and <= -52;
#if WINDOWS
        _latitude = latitude;
        _longitude = longitude;
#endif
        _routeIndex = hours switch { 1 => 3, 6 => 4, 24 => 5, _ => 0 };
        Start();
    }

    public void Close()
    {
        SetLoading(false);
        RegionButton.IsEnabled = Routes.IsEnabled = false;
        Fallback.IsVisible = false;
#if WINDOWS
        var host = _host;
        _host = null;
        if (_owner != null) _owner.PropertyChanged -= WindowChanged;
        _owner = null;
        if (host is null) return;
        host.SetBrowserVisible(false);
        try
        {
            if (host.WebView is { } web)
            {
                web.IsMuted = true;
                web.Stop();
            }
        }
        catch (Exception) { /* A failed renderer may already be disconnected. */ }
        // Removing the NativeControlHost closes the controller. It is never reused.
        BrowserArea.Children.Remove(host);
#endif
    }

    private void Start()
    {
        Close();
        SelectRoute(_routeIndex);
#if WINDOWS
        SetLoading(true);
        _owner = TopLevel.GetTopLevel(this) as Window;
        if (_owner != null) _owner.PropertyChanged += WindowChanged;
        var host = _host = new WebView2Host();
        host.Ready += web => _ = AttachAsync(host, web);
        host.Failed += _ => Fail(host, L.T("Check that the Microsoft Edge WebView2 Runtime is installed."));
        BrowserArea.Children.Add(host);
#else
        FailureReason.Text = L.T("Open CartoLite in your web browser on this device.");
        Fallback.IsVisible = true;
        RetryButton.IsVisible = RefreshButton.IsVisible = false;
#endif
    }

    private void SetLoading(bool value) => Loading.IsIndeterminate = Loading.IsVisible = value;

#if WINDOWS
    private void WindowChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty || e.Property == IsVisibleProperty)
            UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        if (_host?.WebView is not { } web) return;
        bool show = _owner is { IsVisible: true, WindowState: not WindowState.Minimized };
        _host.SetBrowserVisible(show);
        try { web.IsMuted = !show; }
        catch (Exception) { /* Renderer shutdown may race minimizing to tray. */ }
    }

    private static bool IsCarto(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.Host == "carto.canadaverse.org" && uri.UserInfo.Length == 0;

    private static void OpenExternal(string address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0)
            AppHost.Dialogs.OpenUrl(uri.AbsoluteUri);
    }

    private async Task AttachAsync(WebView2Host host, CoreWebView2 web)
    {
        if (_host != host) return;
        try
        {
            web.Settings.AreHostObjectsAllowed = false;
            UpdateVisibility();
            // Only accept CartoLite's six display states. No host APIs or data are exposed.
            web.Settings.IsWebMessageEnabled = true;
            web.WebMessageReceived += (_, e) =>
            {
                if (_host != host || !IsMap(e.Source) || !IsMap(web.Source)) return;
                if (!int.TryParse(e.WebMessageAsJson, out var index) || index is < 0 or > 5) return;
                _routeReady = true;
                SelectRoute(index);
                SyncToolbar(web.Source);
            };
            web.Settings.IsBuiltInErrorPageEnabled = false;
            web.Settings.AreDefaultContextMenusEnabled = false;
            web.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (_host == host && e.IsUserInitiated) OpenExternal(e.Uri);
            };
            web.NavigationStarting += (_, e) =>
            {
                if (_host != host || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || !IsCarto(uri))
                {
                    e.Cancel = true;
                    if (_host == host && e.IsUserInitiated && !e.IsRedirected) OpenExternal(e.Uri);
                    return;
                }
                _routeReady = false;
                RegionButton.IsEnabled = Routes.IsEnabled = false;
                SetLoading(true);
            };
            web.SourceChanged += (_, _) =>
            {
                if (_host == host && !Loading.IsVisible) SyncToolbar(web.Source);
            };
            web.NavigationCompleted += (_, e) =>
            {
                if (_host != host || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                if (!e.IsSuccess || e.HttpStatusCode >= 400)
                {
                    Fail(host);
                    return;
                }
                SetLoading(false);
                SyncToolbar(web.Source);
            };
            web.ProcessFailed += (_, e) =>
            {
                if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                    or CoreWebView2ProcessFailedKind.RenderProcessExited)
                    Fail(host);
            };
            // CartoLite owns the UI, canvas, animation and Sound gesture. No
            // credentials, radio objects or user messages are injected.
            await web.AddScriptToExecuteOnDocumentCreatedAsync(MapScript());
            if (_host == host) web.Navigate(Site);
        }
        catch (Exception) { Fail(host); }
    }

    // The site's first snapshot restores its own camera *after* map-ready.
    // Centre once after that restore, then leave all pan/zoom decisions to the user.
    private string MapScript()
    {
        var centre = RegionButton.IsVisible
            ? FormattableString.Invariant($"[{_longitude:F2}, {_latitude:F2}]")
            : "null";
        return $$"""
            (() => {
              if (window !== top || location.origin !== 'https://carto.canadaverse.org' || location.pathname !== '/') return;
              window.addEventListener('cartolite-map-ready', event => {
                const map = event.detail?.view?.map, node = document.getElementById('map');
                if (!node || !map?.jumpTo) return;
                const region = {{centre}};
                const centre = () => { if (region) map.jumpTo({center: region, zoom: 8}); };
                window.addEventListener('xcan-region', centre);
                const start = () => {
                  centre();
                  // Update only Links heard within. The scope evidence window, live
                  // animation and user-activated Sound stay under CartoLite's control.
                  const toggle = document.getElementById('routes-button');
                  const age = document.getElementById('route-window');
                  if (!toggle || !age) return;
                  const values = ['', 'auto', '15m', '1h', '6h', '24h'];
                  const visible = () => toggle.getAttribute('aria-pressed') === 'true';
                  const send = () => window.chrome?.webview?.postMessage(visible() ? values.indexOf(age.value) : 0);
                  const apply = index => {
                    if (!Number.isInteger(index) || index < 0 || index >= values.length) return;
                    if (index && age.value !== values[index]) {
                      age.value = values[index];
                      age.dispatchEvent(new Event('change', {bubbles: true}));
                    }
                    if (visible() !== Boolean(index)) toggle.click();
                    send();
                  };
                  window.addEventListener('xcan-routes', e => apply(e.detail));
                  age.addEventListener('change', send);
                  new MutationObserver(send).observe(toggle, {attributes:true, attributeFilter:['aria-pressed']});
                  apply({{_routeIndex}});
                };
                if (node.dataset.viewSource) return start();
                const ready = new MutationObserver(() => { ready.disconnect(); start(); });
                ready.observe(node, {attributes: true, attributeFilter: ['data-view-source']});
              }, {once: true});
            })();
            """;
    }

    private static bool IsMap(string source) => Uri.TryCreate(source, UriKind.Absolute, out var uri) &&
        IsCarto(uri) && uri.AbsolutePath == "/";

    private void SyncToolbar(string source)
    {
        RegionButton.IsEnabled = IsMap(source);
        Routes.IsEnabled = _routeReady && RegionButton.IsEnabled;
    }

    private async Task RunAsync(string script)
    {
        if (_host is not { } host) return;
        try
        {
            if (host.WebView is { } web && Uri.TryCreate(web.Source, UriKind.Absolute, out var uri)
                && IsCarto(uri) && uri.AbsolutePath == "/")
                await web.ExecuteScriptAsync(script);
        }
        catch (Exception) { Fail(host); }
    }

    private void Fail(WebView2Host host, string? reason = null)
    {
        // Never tear down the controller from inside its own browser callback.
        Dispatcher.UIThread.Post(() =>
        {
            if (_host != host) return;
            Close();
            FailureReason.Text = reason ?? L.T("Check your internet connection and try again.");
            Fallback.IsVisible = true;
        });
    }
#endif
}
