using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.OS;
using MC1.Core.Services;
using MC1.Windows.Services;
using Permissions = Android.Manifest.Permission;

namespace Xcan.Mobile;

// Separate from radio permissions. Never request background access or use a cached position.
internal sealed class SurveyGps(Activity activity) : Java.Lang.Object, ILocationListener, ISurveyGps
{
    internal const int Request = 704;
    private LocationManager? _manager;
    private Action<SurveyPosition, long, double>? _fix;
    private Action<string>? _interrupted;
    private bool _requesting;
    private bool _foreground;
    private bool _screenOff;
    private bool _serviceActive;

    public void Start(Action<SurveyPosition, long, double> fix, Action<string> interrupted, bool screenOff = false)
    {
        if (!_foreground || activity.IsFinishing || activity.IsDestroyed || _requesting)
        {
            interrupted("Return to XCAN before starting GPS.");
            return;
        }
        _fix = fix;
        _interrupted = interrupted;
        _screenOff = screenOff;
        if (Granted) Subscribe();
        else
        {
            try
            {
                _requesting = true;
                activity.RequestPermissions([Permissions.AccessCoarseLocation, Permissions.AccessFineLocation], Request);
            }
            catch (Java.Lang.Exception)
            {
                _requesting = false;
                Fail("Location unavailable. Choose a stationary point.");
            }
        }
    }

    private bool Granted => activity.CheckSelfPermission(Permissions.AccessFineLocation) == Permission.Granted;

    public void PermissionResult()
    {
        _requesting = false;
        if (_fix == null) return;
        if (!Granted) Fail("Precise location is off. Choose a stationary point or allow precise location in Settings.");
        else Subscribe();
    }

    public void Visibility(bool foreground)
    {
        _foreground = foreground;
        if (foreground) Subscribe();
        else if (!_requesting && !_serviceActive && _fix != null) Fail("GPS stopped when XCAN left the foreground.");
    }

    private void Subscribe()
    {
        if (_fix == null || !_foreground || _requesting || _manager != null) return;
        try
        {
            if (activity.GetSystemService(Context.LocationService) is not LocationManager manager ||
                !manager.IsProviderEnabled(LocationManager.GpsProvider!))
            {
                Fail("GPS is off. Enable location or choose a stationary point.");
                return;
            }
            // Android requires promotion while the Activity is visible and
            // location permission is already granted. Never retry in the background.
            if (_screenOff)
            {
                if (!AndroidAlerts.RadioCardEnabled)
                {
                    Fail("Enable Bluetooth connection notifications to record with the screen off.");
                    return;
                }
                if (!RadioService.StartSurvey(this))
                {
                    Fail("Connect over Bluetooth and start GPS with XCAN open.");
                    return;
                }
                _serviceActive = true;
            }
            _manager = manager;
            manager.RequestLocationUpdates(LocationManager.GpsProvider!, 2000L, 0f, this, Looper.MainLooper);
        }
        catch (Java.Lang.Exception) { Fail("GPS unavailable. Choose a stationary point."); }
    }

    public void OnLocationChanged(Location location)
    {
        if ((!_foreground && !_serviceActive) || _manager == null || !location.HasAccuracy) return;
        var age = (SystemClock.ElapsedRealtimeNanos() - location.ElapsedRealtimeNanos) / 1_000_000;
        if (age is < 0 or > 15_000) return;
        _fix?.Invoke(new(location.Latitude, location.Longitude),
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - age, location.Accuracy);
    }

    public void OnProviderDisabled(string provider) => Fail("GPS disabled. Recording stopped.");
    public void OnProviderEnabled(string provider) { }
    public void OnStatusChanged(string? provider, Availability status, Bundle? extras) { }

    internal void Interrupt(string reason) => Fail(reason);

    private void Fail(string reason)
    {
        var interrupted = _interrupted;
        Stop();
        interrupted?.Invoke(reason);
    }

    public void Stop()
    {
        _fix = null;
        _interrupted = null;
        _screenOff = false;
        var manager = _manager;
        _manager = null;
        try { manager?.RemoveUpdates(this); }
        catch (Java.Lang.Exception) { /* Permission may already be revoked. */ }
        if (_serviceActive)
        {
            _serviceActive = false;
            RadioService.EndSurvey(this);
        }
    }
}
