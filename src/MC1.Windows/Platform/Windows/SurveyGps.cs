using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Core.Models;
using MC1.Windows.Services;
using Windows.Devices.Geolocation;

namespace MC1.Windows.Platform.Windows;

// Request tracking only after a user starts a moving survey. A pending access
// request must never restart tracking after Stop or a change of radio.
internal sealed class SurveyGps : ISurveyGps
{
    private int _generation;
    private Geolocator? _locator;
    private Action<SurveyPosition, long, double>? _fix;
    private Action<string>? _error;

    public async void Start(Action<SurveyPosition, long, double> fix, Action<string> interrupted, bool screenOff = false)
    {
        Stop();
        int request = _generation;
        try
        {
            var access = await Geolocator.RequestAccessAsync();
            if (_generation != request) return;
            if (access != GeolocationAccessStatus.Allowed)
            {
                interrupted("Location is off. Choose a stationary position or allow location in Windows.");
                return;
            }
            _fix = fix;
            _error = interrupted;
            _locator = new Geolocator { DesiredAccuracy = PositionAccuracy.High, ReportInterval = 2000 };
            _locator.PositionChanged += Position;
            _locator.StatusChanged += Status;
        }
        catch (Exception)
        {
            if (_generation != request) return;
            Stop();
            interrupted("Location unavailable. Choose a stationary position.");
        }
    }

    private void Position(Geolocator sender, PositionChangedEventArgs args)
    {
        var sample = args.Position.Coordinate;
        var point = sample.Point.Position;
        var at = sample.Timestamp.ToUnixTimeMilliseconds();
        var accuracy = sample.Accuracy;
        Dispatcher.UIThread.Post(() =>
        {
            if (sender == _locator && Time.Now() - at is >= 0 and <= 15_000)
                _fix?.Invoke(new(point.Latitude, point.Longitude), at, accuracy);
        });
    }

    private void Status(Geolocator sender, StatusChangedEventArgs args)
    {
        if (args.Status is not (PositionStatus.Disabled or PositionStatus.NotAvailable)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (sender == _locator) _error?.Invoke("Windows location is unavailable. Recording stopped.");
        });
    }

    public void Stop()
    {
        _generation++;
        _fix = null;
        _error = null;
        if (_locator is not { } locator) return;
        _locator = null;
        try
        {
            locator.PositionChanged -= Position;
            locator.StatusChanged -= Status;
        }
        catch (Exception) { /* Location permissions may already be revoked. */ }
    }
}
