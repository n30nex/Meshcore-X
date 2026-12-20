using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace Xcan.Mobile;

/// <summary>Keep the existing MeshApp session alive. Only MeshApp opens GATT or retries a link.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice)]
public sealed class RadioService : Service
{
    private const int StatusId = 100;
    private const string Disconnect = "org.canadaverse.xcan.DISCONNECT";
    private static readonly Handler Main = new(Looper.MainLooper!);
    private static MeshApp? _core;
    private static RadioService? _running;
    private static bool _starting, _resumed, _startFailed;
    private static int _generation, _refreshQueued;
    private string? _displayed;
    private bool _postedWithPermission;

    internal static void Attach(MeshApp core)
    {
        if (_core != null) _core.StatusChanged -= StatusChanged;
        _core = core;
        core.StatusChanged += StatusChanged;
    }

    internal static void OnVisibilityChanged(bool resumed)
    {
        _resumed = resumed;
        if (!resumed) return;
        _startFailed = false;
        // Android can suppress the initial service card while its permission
        // prompt is open. Granting permission does not replay that card.
        if (_running is { _postedWithPermission: false } active && AndroidAlerts.Enabled)
            active._displayed = null;
        Refresh();
    }

    // Sync progress also fires StatusChanged, often on worker threads. Read the latest
    // state on Android's main thread. A dropped link briefly reports Disconnected or
    // Failed between attempts, so let the reconnect loop take ownership before stopping.
    private static void StatusChanged()
    {
        var generation = Interlocked.Increment(ref _generation);
        if (_core?.Status is LinkStatus.Disconnected or LinkStatus.Failed)
        {
            Main.PostDelayed(() =>
            {
                if (generation == Volatile.Read(ref _generation)) Refresh();
            }, 700);
            return;
        }
        // Hundreds of contact progress events can arrive before a single frame.
        if (Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        Main.Post(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (_core?.Status is not (LinkStatus.Disconnected or LinkStatus.Failed)) Refresh();
        });
    }

    private static string? StatusText()
    {
        if (_core?.CurrentTarget?.Kind != ConnectionKind.Bluetooth) return null;
        return _core.Status switch
        {
            LinkStatus.Ready => "Listening for messages",
            LinkStatus.Syncing => "Syncing radio",
            LinkStatus.Reconnecting => "Reconnecting to radio",
            _ => null
        };
    }

    private static void Refresh()
    {
        var text = StatusText();
        if (text == null)
        {
            _startFailed = false;
            _running?.Finish();
            return;
        }
        if (_running is { } service) service.Present(text);
        else if (_resumed && !_starting && !_startFailed && _core!.Status != LinkStatus.Reconnecting)
        {
            try
            {
                _starting = true;
                var context = Application.Context;
                context.StartForegroundService(new Intent(context, typeof(RadioService)));
            }
            catch (Java.Lang.RuntimeException ex) { StartFailed(ex); }
        }
        if (_resumed && _core!.Status == LinkStatus.Ready)
            MainActivity.OfferNotifications();
    }

    private static void StartFailed(Exception error)
    {
        _starting = false;
        _startFailed = true;
        _core?.Log.Warn("Android", "Background service unavailable: " + error.GetType().Name);
        if (_resumed) AppHost.Main?.ShowToast("Keep XCAN open", "Android couldn't start background listening.");
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        _starting = false;
        if (intent?.Action == Disconnect)
        {
            if (_running == this && StatusText() != null) _ = EndLinkAsync();
            else StopSelf(startId);
        }
        else
        {
            _running = this;
            // Always meet startForegroundService's deadline, even for a rapid connect/disconnect.
            var text = StatusText();
            Present(text ?? "Disconnecting");
            if (text == null) Finish();
        }
        return StartCommandResult.NotSticky;
    }

    private void Present(string status)
    {
        var name = _core?.SelfName;
        var title = string.IsNullOrWhiteSpace(name) ? "MeshCore-XCAN" : name;
        if (_displayed == title + status) return;
        try
        {
            var stop = PendingIntent.GetService(this, 0,
                new Intent(this, typeof(RadioService)).SetAction(Disconnect), PendingIntentFlags.Immutable);
            var action = new Notification.Action.Builder(
                Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Drawable.ic_xcan_radio),
                "Disconnect", stop);
            if (OperatingSystem.IsAndroidVersionAtLeast(31)) action.SetAuthenticationRequired(true);
            var builder = AndroidAlerts.Card(AndroidAlerts.RadioChannel, Resource.Drawable.ic_xcan_radio, title, status)
                .SetOngoing(true)!.SetShowWhen(false)!.SetOnlyAlertOnce(true)!
                .SetCategory(Notification.CategoryService)!.SetContentIntent(AndroidAlerts.OpenApp())!
                .AddAction(action.Build())!;
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
                builder.SetForegroundServiceBehavior((int)NotificationForegroundService.Immediate);
            var card = builder.Build();
            _postedWithPermission = AndroidAlerts.Enabled;
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
                StartForeground(StatusId, card, ForegroundService.TypeConnectedDevice);
            else StartForeground(StatusId, card);
            _displayed = title + status;
        }
        catch (Java.Lang.RuntimeException ex)
        {
            StartFailed(ex);
            Finish();
        }
    }

    private async Task EndLinkAsync()
    {
        if (_core is not { } core) return;
        try { await core.DisconnectAsync(); }
        catch (Exception ex) { core.Log.Warn("Android", "Disconnect failed: " + ex.GetType().Name); }
        finally { Main.Post(Refresh); }
    }

    private void Finish()
    {
        if (_running != this) return;
        _running = null;
        _displayed = null;
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        // Removing the app from Recents is an explicit end to this listening session.
        if (_running == this && StatusText() != null) _ = EndLinkAsync();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        if (_running == this) _running = null;
        base.OnDestroy();
    }
}
