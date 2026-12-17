using System.Text.Json;
using System.Text.Json.Serialization;
using MC1.Core.Utilities;

namespace MC1.Core.Services;

/// <summary>Optional, user-initiated self-lookup. Neither the IP nor its estimated location is persisted.</summary>
public sealed class BeaconGeoIp(HttpClient? http = null)
{
    private const string Endpoint = "https://ipwho.is/?fields=success,country_code,latitude,longitude";
    private static readonly HttpClient Shared = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private sealed record Lookup(bool Success, [property: JsonPropertyName("country_code")] string? CountryCode,
        double? Latitude, double? Longitude);

    /// <summary>Call only when the user requests the IP suggestion. No Beacon identifiers or client data are sent.</summary>
    public async Task<BeaconRegion?> SuggestAsync(IEnumerable<BeaconRegion> regions, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var token = timeout.Token;
        try
        {
            using var response = await (http ?? Shared).GetAsync(Endpoint, HttpCompletionOption.ResponseHeadersRead, token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            await response.Content.LoadIntoBufferAsync(16 * 1024, token).ConfigureAwait(false);
            using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var lookup = await JsonSerializer.DeserializeAsync<Lookup>(stream, JsonSerializerOptions.Web, token).ConfigureAwait(false);
            if (lookup is not { Success: true, CountryCode: "CA", Latitude: { } lat, Longitude: { } lon }) return null;
            var nearest = BeaconRegion.Nearest(regions, lat, lon);
            // Avoid proposing a distant mesh when the user is outside the current coverage.
            return nearest is not null && RfCalculator.Distance(lat, lon, nearest.Latitude!.Value, nearest.Longitude!.Value) <= 250_000
                ? nearest : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException) { return null; }
    }
}
