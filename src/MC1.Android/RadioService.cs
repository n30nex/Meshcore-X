using MC1.Core.Localization;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace Xcan.Mobile;

/// <summary>Keep the existing MeshApp session alive. Only MeshApp opens GATT or retries a link.</summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeConnectedDevice | ForegroundService.TypeLocation)]
public sealed class RadioService : Service
{
    private const int StatusId = 100;
    private const string Disconnect = "org.canadaverse.xcan.DISCONNECT";
    private const string Retry = "org.canadaverse.xcan.RETRY";
    private const string StopSurvey = "org.canadaverse.xcan.STOP_SURVEY";
    private static readonly Handler Main = new(Looper.MainLooper!);
    private static MeshApp? _core;
    private static RadioService? _running;
    private static bool _starting, _resumed, _startFailed;
    private static int _generation, _refreshQueued;
    private string? _displayed;
    private bool _postedWithPermission;
    private SurveyGps? _survey;
    private long _surveyId;

    // Called synchronously from the visible activity, after precise location
    // has been granted. Normal listening never runs with the location type.
    internal static bool StartSurvey(SurveyGps owner)
    {
        if (!_resumed || _running is not { } service || service._survey != null ||
            _core?.Status != LinkStatus.Ready || StatusText() is not { } text) return false;
        service._survey = owner;
        service._surveyId = SystemClock.ElapsedRealtimeNanos();
        service.Present(text);
        if (service._survey != owner) return false;
        service.CheckSurveyNotification(service._surveyId);
        return service._survey == owner;
    }

    internal static void EndSurvey(SurveyGps owner)
    {
        if (_running is not { } service || service._survey != owner) return;
        service._survey = null;
        Refresh();
    }

    private void CheckSurveyNotification(long id)
    {
        if (_running != this || _survey == null || _surveyId != id) return;
        if (!AndroidAlerts.RadioCardEnabled)
        {
            InterruptSurvey(L.T("Radio notifications disabled. GPS stopped."));
            Refresh();
            return;
        }
        Main.PostDelayed(() => CheckSurveyNotification(id), 10_000);
    }

    private void InterruptSurvey(string reason)
    {
        var owner = _survey;
        _survey = null;
        owner?.Interrupt(reason);
    }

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
        if (_core?.CurrentTarget?.Kind is not (ConnectionKind.Bluetooth or ConnectionKind.Tcp)) return null;
        return _core.Status switch
        {
            LinkStatus.Ready when _core.CurrentTarget.Kind == ConnectionKind.Tcp => L.T("Listening via TCP / Wi-Fi"),
            LinkStatus.Ready => L.T("Listening for messages"),
            LinkStatus.Syncing => L.T("Syncing radio"),
            LinkStatus.Reconnecting => L.T("Reconnecting to radio"),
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
        // A reconnect may still be waiting when the user returns. Re-establish
        // the card while visible, before Android restricts background starts.
        else if (_resumed && !_starting && !_startFailed)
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
        if (_resumed) AppHost.Main?.ShowToast(L.T("Keep XCAN open"), L.T("Android couldn't start background listening."));
    }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        _starting = false;
        if (intent?.Action == StopSurvey)
        {
            if (_running != this) StopSelf(startId);
            else if (_survey != null && intent?.GetLongExtra("survey_id", 0) == _surveyId)
            {
                InterruptSurvey(L.T("GPS survey stopped from notification."));
                Refresh();
            }
        }
        else if (intent?.Action == Retry)
        {
            // Never open GATT here. Wake just the delay represented by this
            // card. A new attempt, radio switch or disconnect invalidates it.
            if (_running != this) StopSelf(startId);
            else if (intent.GetIntExtra("retry_generation", -1) == Volatile.Read(ref _generation) &&
                     _core is { CanRetryNow: true, CurrentTarget.Kind: ConnectionKind.Bluetooth or ConnectionKind.Tcp } core)
                core.RetryConnectionNow();
        }
        else if (intent?.Action == Disconnect)
        {
            if (_running == this && StatusText() != null) _ = EndLinkAsync();
            else StopSelf(startId);
        }
        else
        {
            _running = this;
            // Always meet startForegroundService's deadline, even for a rapid connect/disconnect.
            var text = StatusText();
            Present(text ?? L.T("Disconnecting"));
            if (text == null) Finish();
        }
        return StartCommandResult.NotSticky;
    }

    private void Present(string status)
    {
        if (_survey != null && _core?.Status != LinkStatus.Ready)
            InterruptSurvey(L.T("Radio disconnected. GPS stopped."));
        if (_survey != null) status = L.T("Recording GPS survey · ") + status;
        var name = _core?.SelfName;
        var title = string.IsNullOrWhiteSpace(name) ? "MeshCore-XCAN" : name;
        var generation = Volatile.Read(ref _generation);
        var waiting = _core?.CanRetryNow == true;
        if (waiting) status = L.T("Waiting to reconnect");
        var display = waiting ? title + status + generation : title + status;
        if (_displayed == display) return;
        try
        {
            var stop = PendingIntent.GetService(this, 0,
                new Intent(this, typeof(RadioService)).SetAction(Disconnect), PendingIntentFlags.Immutable);
            var action = new Notification.Action.Builder(
                Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Drawable.ic_xcan_radio),
                L.T("Disconnect"), stop);
            if (OperatingSystem.IsAndroidVersionAtLeast(31)) action.SetAuthenticationRequired(true);
            var builder = AndroidAlerts.Card(AndroidAlerts.RadioChannel, Resource.Drawable.ic_xcan_radio, title, status)
                .SetOngoing(true)!.SetShowWhen(false)!.SetOnlyAlertOnce(true)!
                .SetCategory(Notification.CategoryService)!.SetContentIntent(AndroidAlerts.OpenApp())!
                .AddAction(action.Build())!;
            if (waiting)
            {
                var retry = PendingIntent.GetService(this, 0,
                    new Intent(this, typeof(RadioService)).SetAction(Retry)!.PutExtra("retry_generation", generation),
                    PendingIntentFlags.Immutable | PendingIntentFlags.CancelCurrent | PendingIntentFlags.OneShot);
                var retryAction = new Notification.Action.Builder(
                    Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Drawable.ic_xcan_radio),
                    L.T("Retry now"), retry);
                if (OperatingSystem.IsAndroidVersionAtLeast(31)) retryAction.SetAuthenticationRequired(true);
                builder.AddAction(retryAction.Build());
            }
            if (_survey != null)
            {
                // A stale card must not cancel a later survey. Dismissing a
                // dismissible service card also ends location access.
                var stopGps = PendingIntent.GetService(this, unchecked((int)_surveyId),
                    new Intent(this, typeof(RadioService)).SetAction(StopSurvey)!.PutExtra("survey_id", _surveyId),
                    PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent);
                builder.AddAction(new Notification.Action.Builder(
                    Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Drawable.ic_xcan_radio),
                    L.T("Stop survey"), stopGps).Build());
                builder.SetDeleteIntent(stopGps);
            }
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
                builder.SetForegroundServiceBehavior((int)NotificationForegroundService.Immediate);
            var card = builder.Build();
            _postedWithPermission = AndroidAlerts.Enabled;
            if (OperatingSystem.IsAndroidVersionAtLeast(29))
                StartForeground(StatusId, card, _survey == null ? ForegroundService.TypeConnectedDevice
                    : ForegroundService.TypeConnectedDevice | ForegroundService.TypeLocation);
            else StartForeground(StatusId, card);
            _displayed = display;
        }
        catch (Java.Lang.RuntimeException ex)
        {
            if (_survey != null)
            {
                InterruptSurvey(L.T("Android could not start GPS. Start again with XCAN open."));
                _displayed = null;
                Refresh();
                return;
            }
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
        InterruptSurvey(L.T("Radio stopped. GPS recording ended."));
        _running = null;
        _displayed = null;
        StopForeground(StopForegroundFlags.Remove);
        StopSelf();
    }

    public override void OnTaskRemoved(Intent? rootIntent)
    {
        InterruptSurvey(L.T("GPS survey stopped when XCAN closed."));
        // Removing the app from Recents is an explicit end to this listening session.
        if (_running == this && StatusText() != null) _ = EndLinkAsync();
        base.OnTaskRemoved(rootIntent);
    }

    public override void OnDestroy()
    {
        InterruptSurvey(L.T("Radio service stopped. GPS recording ended."));
        if (_running == this) _running = null;
        base.OnDestroy();
    }
}
