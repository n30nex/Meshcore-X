using System.Globalization;
using MC1.Core.Models;

namespace MC1.Core.Services;

public enum SurveyResult { Heard, Reach, NoReply }

public readonly record struct SurveyPosition(double Latitude, double Longitude)
{
    public bool Valid => Latitude is >= -85.05112878 and <= 85.05112878 &&
        Longitude is >= -180 and <= 180 && (Latitude != 0 || Longitude != 0);

    public static SurveyPosition? Parse(string? text)
    {
        if (text?.Split(',') is [var lat, var lon] &&
            double.TryParse(lat, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
            double.TryParse(lon, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) &&
            new SurveyPosition(x, y) is { Valid: true } p) return p;
        return null;
    }

    public override string ToString() => FormattableString.Invariant($"{Latitude:0.00000}, {Longitude:0.00000}");
}

public sealed record SurveyReading(SurveyPosition Position, ActivityStation Station, SurveyResult Result,
    long AtMs, double? Snr);

/// <summary>Memory only. No location, signal or radio data leaves the active radio's survey.</summary>
public sealed class SignalSurvey
{
    public const int Capacity = 2000;
    private readonly Queue<SurveyReading> _points = new();
    private SurveyPosition? _fixed;
    private readonly Queue<(long At, SurveyPosition Position)> _fixes = new();
    private long _start;
    public string? Radio { get; private set; }
    public bool Recording { get; private set; }
    public int Gaps { get; private set; }
    public IReadOnlyCollection<SurveyReading> Points => _points;

    public void Start(string radio, SurveyPosition? stationary, long now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(radio);
        if (stationary is { Valid: false }) throw new ArgumentException("Invalid position.");
        if (Radio != radio) Clear();
        Radio = radio;
        _start = now;
        _fixed = stationary;
        _fixes.Clear();
        Recording = true;
    }

    public void Stop(bool interrupted = false)
    {
        if (Recording && interrupted) Gaps++;
        Recording = false;
        _fixed = null;
        _fixes.Clear();
    }

    public void Clear()
    {
        Stop();
        Gaps = 0;
        Radio = null;
        _points.Clear();
    }

    public void Load(string radio, IReadOnlyList<SurveyReading> readings, int gaps)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(radio);
        if (Recording || readings.Count > Capacity || gaps < 0 ||
            readings.Any(r => !r.Position.Valid || !r.Station.IsRepeater || !Enum.IsDefined(r.Result) ||
                r.AtMs is < 1 or > 253402214399999 || r.Snr is { } value && !double.IsFinite(value)))
            throw new InvalidOperationException("Invalid survey or recording in progress.");
        Clear();
        Radio = radio;
        Gaps = gaps;
        foreach (var reading in readings) _points.Enqueue(reading);
    }

    public void UpdateGps(SurveyPosition position, long measuredMs, double accuracyMetres)
    {
        if (!Recording || _fixed != null || !position.Valid || measuredMs < _start ||
            !(accuracyMetres is > 0 and <= 75)) return;
        _fixes.Enqueue((measuredMs, position));
        if (_fixes.Count > 60) _fixes.Dequeue();
    }

    public SurveyPosition? PositionAt(long at)
    {
        if (!Recording || at < _start) return null;
        if (_fixed.HasValue) return _fixed;
        // Don't reuse a stale fix or move an earlier transmission to the next GPS fix.
        foreach (var fix in _fixes.Reverse())
            if (fix.At <= at && at - fix.At <= 15_000) return fix.Position;
        return null;
    }

    public bool Observe(string radio, ActivityStation station, SurveyResult result, long at, double? snr)
    {
        if (Radio != radio || !station.IsRepeater || PositionAt(at) is not { } position) return false;
        if (result == SurveyResult.Reach && !(snr is double s && double.IsFinite(s))) return false;
        if (_points.Count == Capacity) _points.Dequeue();
        _points.Enqueue(new(position, station, result, at,
            result != SurveyResult.NoReply && snr is double value && double.IsFinite(value) ? value : null));
        return true;
    }
}
