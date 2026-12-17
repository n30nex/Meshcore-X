using MC1.Core.Utilities;

namespace MC1.Core.Services;

/// <summary>Canadian Beacon region. A centre is for comparing approximate distances, never a radio location.</summary>
public sealed record BeaconRegion(string Code, string Name, string Province, double? Latitude, double? Longitude)
{
    public string Label => $"{Code} · {Name}" + (Province.Length == 0 ? "" : $", {Province}");

    public static string NormalizeCode(string? code) =>
        code?.Trim() is { Length: 3 } trimmed && trimmed.All(char.IsAsciiLetter) ? trimmed.ToUpperInvariant() : "";

    // Broad bounds only reject unusable centres. The Canadian Beacon directory provides region membership.
    internal static bool UsableCentre(double? lat, double? lon) => lat is >= 41 and <= 84 && lon is >= -142 and <= -52;

    public static BeaconRegion? Nearest(IEnumerable<BeaconRegion> regions, double lat, double lon)
    {
        if (!UsableCentre(lat, lon)) return null;
        return regions.Where(r => UsableCentre(r.Latitude, r.Longitude))
            .MinBy(r => RfCalculator.Distance(lat, lon, r.Latitude!.Value, r.Longitude!.Value));
    }

    // https://live.meshcore.ca/api/v1/iatas, December 2026. Unnamed codes use the corresponding
    // Canadian IATA locality. Do not invent a centre when Beacon has no published coordinates.
    public static IReadOnlyList<BeaconRegion> Offline { get; } = Array.AsReadOnly<BeaconRegion>(
    [
        new("XCM", "Chatham-Kent", "ON", 42.406519, -82.188273),
        new("XPH", "Port Hope", "ON", 43.972045, -78.209874),
        new("YBL", "Campbell River", "BC", 49.99008, -125.26207),
        new("YCD", "Nanaimo", "BC", 49.164167, -123.936389),
        new("YEG", "Edmonton", "AB", 53.551268, -113.491265),
        new("YGK", "Kingston", "ON", 44.264112, -76.454529),
        new("YHM", "Hamilton", "ON", null, null),
        new("YHU", "Montréal–Saint-Hubert", "QC", null, null),
        new("YHZ", "Nova Scotia", "NS", 44.887021, -63.51375),
        new("YKA", "Kamloops", "BC", 50.686535, -120.349611),
        new("YKF", "Waterloo", "ON", 43.343679, -80.670063),
        new("YKL", "Schefferville", "QC", null, null),
        new("YLK", "Barrie", "ON", 44.329265, -80.186228),
        new("YML", "La Malbaie", "QC", 47.73137, -70.240941),
        new("YOW", "Ottawa–Gatineau", "ON/QC", 45.40638, -75.698393),
        new("YPQ", "Peterborough", "ON", null, null),
        new("YQA", "Muskoka", "ON", 45.54754, -79.069812),
        new("YQB", "Québec City", "QC", 46.787714, -71.388206),
        new("YQL", "Lethbridge", "AB", 49.684963, -112.834123),
        new("YQQ", "Courtenay", "BC", 49.671948, -125.016697),
        new("YQR", "Regina", "SK", 50.431, -104.666),
        new("YQS", "St. Thomas", "ON", null, null),
        new("YQT", "Thunder Bay", "ON", 49.478633, -88.448439),
        new("YQY", "Cape Breton Island", "NS", 46.563464, -60.979047),
        new("YRQ", "Trois-Rivières", "QC", null, null),
        new("YSE", "Squamish", "BC", 49.697058, -123.152517),
        new("YSJ", "Saint John", "NB", 45.25591, -66.076612),
        new("YTF", "Saguenay–Lac-Saint-Jean", "QC", 48.503553, -71.618181),
        new("YTR", "Quinte West", "ON", 44.157979, -77.368694),
        new("YTS", "Timmins", "ON", null, null),
        new("YUL", "Montréal", "QC", 45.506474, -73.583082),
        new("YUY", "Rouyn-Noranda", "QC", 47.977329, -79.049409),
        new("YVE", "Vernon", "BC", 50.247, -119.328),
        new("YVO", "Val-d’Or", "QC", 48.120706, -77.36764),
        new("YVR", "Vancouver", "BC", 49.28173, -123.11928),
        new("YWG", "Winnipeg", "MB", 49.896517, -97.130584),
        new("YWS", "Whistler", "BC", 50.317004, -122.789747),
        new("YXH", "Medicine Hat", "AB", null, null),
        new("YXU", "London", "ON", 42.992904, -81.241093),
        new("YXX", "Abbotsford", "BC", 49.023309, -122.368297),
        new("YYB", "North Bay", "ON", 46.3091, -79.4608),
        new("YYC", "Calgary", "AB", 51.016738, -114.001493),
        new("YYG", "Charlottetown", "PE", 46.263552, -63.11619),
        new("YYJ", "Victoria", "BC", 48.43719, -123.361624),
        new("YYT", "St. John’s", "NL", 47.571462, -52.764006),
        new("YYY", "Bas-Saint-Laurent–Gaspésie", "QC", 48.609293, -68.206893),
        new("YYZ", "Toronto", "ON", 43.791241, -79.301717),
        new("ZBM", "Bromont", "QC", null, null)
    ]);
}

public sealed partial class BeaconService
{
    private sealed record DirectoryEntry(string? Iata, string? DisplayName, double? Lat, double? Lon);

    public async Task<IReadOnlyList<BeaconRegion>> GetRegionsAsync(CancellationToken ct = default)
    {
        var directory = await GetAsync<DirectoryEntry?[]>("iatas", ct).ConfigureAwait(false);
        var regions = new Dictionary<string, BeaconRegion>();
        foreach (var row in directory ?? [])
        {
            if (row is null) continue;
            var code = BeaconRegion.NormalizeCode(row.Iata);
            if (code.Length == 0 || regions.ContainsKey(code)) continue;
            var fallback = BeaconRegion.Offline.FirstOrDefault(r => r.Code == code);
            var name = Clean(row.DisplayName) ?? fallback?.Name;
            var hasCentre = BeaconRegion.UsableCentre(row.Lat, row.Lon);
            if (string.IsNullOrWhiteSpace(name) || (!hasCentre && fallback is null)) continue;
            regions.Add(code, new(code, name, fallback?.Province ?? "",
                hasCentre ? row.Lat : fallback?.Latitude, hasCentre ? row.Lon : fallback?.Longitude));
        }
        if (regions.Count == 0) throw new BeaconException("Beacon did not return any Canadian regions.");
        return regions.Values.OrderBy(r => r.Code, StringComparer.Ordinal).ToArray();
    }
}
