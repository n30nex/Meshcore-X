using System.Text.Json;
using Dapper;
using MC1.Core.Services;

namespace MC1.Core.Data;

public sealed record CoverageSession(long Id, long Started, long Samples, long Gaps)
{
    public string Label => $"{DateTimeOffset.FromUnixTimeMilliseconds(Started).LocalDateTime:MMM d, HH:mm} · {Samples:N0} samples";
}

public sealed partial class AppDatabase
{
    public const int CoverageLimit = 20;

    // Store only user-saved signal readings. Raw GPS tracks, packets, message text
    // and the radio's own location never enter this archive.
    private sealed record Sample(double Lat, double Lon, string Key, string Name, SurveyResult Result, long At, double? Snr);

    public IReadOnlyList<CoverageSession> CoverageHistory(string radio)
    {
        using var c = Open();
        return c.Query<CoverageSession>("""
            SELECT Id, Started, Samples, Gaps FROM CoverageSessions
            WHERE RadioId=@radio ORDER BY Id DESC LIMIT @limit
            """, new { radio, limit = CoverageLimit }).AsList();
    }

    public long? SaveCoverage(string radio, SurveyReading[] readings, int gaps)
    {
        var check = new SignalSurvey();
        check.Load(radio, readings, gaps);
        if (readings.Length == 0) throw new ArgumentException("No readings.");
        var json = JsonSerializer.Serialize(readings.Select(r => new Sample(r.Position.Latitude, r.Position.Longitude,
            r.Station.Key, r.Station.Name, r.Result, r.AtMs, r.Snr)).ToArray());
        using var c = Open();
        // Never evict a saved journey silently. The count and insert are atomic.
        return c.ExecuteScalar<long?>("""
            INSERT INTO CoverageSessions (RadioId, Started, Samples, Gaps, Readings)
            SELECT @radio, @first, @count, @gaps, @json
            WHERE (SELECT COUNT(*) FROM CoverageSessions WHERE RadioId=@radio) < @limit
            RETURNING Id
            """, new { radio, first = readings.Min(r => r.AtMs), count = readings.Length, gaps, json, limit = CoverageLimit });
    }

    public SurveyReading[] ReadCoverage(string radio, long id)
    {
        using var c = Open();
        var json = c.ExecuteScalar<string>("""
            SELECT Readings FROM CoverageSessions WHERE RadioId=@radio AND Id=@id
            """, new { radio, id });
        if (json == null) return [];
        var points = JsonSerializer.Deserialize<Sample[]>(json) ?? [];
        return points.Select(p => new SurveyReading(new(p.Lat, p.Lon),
            new ActivityStation(p.Key, p.Name, 0, 0) { IsRepeater = true }, p.Result, p.At, p.Snr)).ToArray();
    }

    public void DeleteCoverage(string radio, long id)
    {
        using var c = Open();
        c.Execute("DELETE FROM CoverageSessions WHERE RadioId=@radio AND Id=@id", new { radio, id });
    }
}
