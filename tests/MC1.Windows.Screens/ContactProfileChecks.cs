using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

internal static class ContactProfileChecks
{
    public static void Run(MainWindowViewModel main, Action<bool, string> check)
    {
        var detail = main.Contacts.Detail!;
        check(detail.Reception is { Path: "Direct", Frequency: "9 of 18 · tied" }
            && detail.RecentPaths[1].Path == "Pine Ridge", "Most recent path breaks a tie and named relays are resolved");
        check(detail.ShowLocationMap && detail.LocationMarkers is [{ Latitude: 43.46, Longitude: -80.51 }]
            && !detail.Beacon.Opened, "Local profile map has one marker and no automatic Beacon lookup");
        check(detail.CanWatchNode && detail.Nearby.Any(x => x.Name == "Pine Ridge"), "Local profile offers watch and nearby activity");
        detail.MetricIndex = 1;
        detail.SampleIndex = 0;
        check(detail.Samples.Count == 18 && detail.SampleLabel.Contains("dBm") && detail.SampleLabel.Contains("Last hop"),
            "Oldest relayed sample shows local RSSI and final-hop attribution");
        detail.RangeIndex = 0;
        check(detail.Samples.Count is >= 3 and <= 5 && detail.SampleLabel.Contains("Direct"),
            "Signal history filters by hour and selects the most recent direct sample");
        detail.RangeIndex = 2;
        detail.DirectOnly = true;
        check(detail.Samples.Count == 9 && detail.Samples.All(x => x.Label.Contains("Direct")),
            "Direct-only graph excludes relay signal measurements");
        detail.DirectOnly = false;
        detail.MetricIndex = 0;
        var filtered = ContactDetailViewModel.Series([
            new(DateTimeOffset.UnixEpoch.AddHours(2), "", [], 12, null),
            new(DateTimeOffset.UnixEpoch.AddHours(-2), "", [], 8, null),
            new(DateTimeOffset.UnixEpoch, "", [], double.NaN, -80)], DateTimeOffset.UnixEpoch, 0, 0);
        check(filtered.Length == 0, "Excluded invalid, stale and future samples");
        var snapshot = ContactDetailViewModel.SnapshotRows(new() { TelemetryJson = """[{"name":"Temperature","text":"6 °C"}]""" });
        check(snapshot is [{ Value: "6 °C" }], "Telemetry displays the stored unit without a radio request");
        var channels = RegionalDiscoveryViewModel.Channels("YKF", [new("#ykf", 2, 3, 2, DateTimeOffset.UtcNow)]);
        check(channels is [{ Name: "#ykf", Slot: 2 }, { Name: "Public", Slot: null }] &&
            channels[0].Description.Contains("2 matched in YKF") && channels[1].Description.Contains("unknown"),
            "Only observed traffic counts as regional activity, suggestions are labelled and deduplicated");

        static BeaconLocalAdvert Advert(string[] path, double? snr, int? rssi = null) =>
            new(DateTimeOffset.UnixEpoch, "", path, snr, rssi);
        var summary = ContactReceptionSummary.From(
            [Advert(["AB"], 2), Advert(["ab"], 12), Advert(["ce"], 6), Advert([], 8)], _ => "Hill");
        check(summary is { Path: "Hill", Frequency: "2 of 4", TypicalSignal: "7 dB" },
            "Profile groups by route bytes before resolving names and reports median SNR");
        summary = ContactReceptionSummary.From([Advert([], double.NaN, -90), Advert([], null, -100)], x => x);
        check(summary.TypicalSignal == $"{-95:0.#} dBm", "RSSI is a fallback when no valid SNR readings exist");
        var anonymous = new ContactDetailViewModel(new ContactRecord { PublicKey = new byte[32] }, main, profileOnly: true);
        check(!anonymous.HasLocation && !anonymous.ShowLocationMap && anonymous.LocationMarkers.Count == 0
            && anonymous.Reception == ContactReceptionSummary.Empty && !anonymous.Beacon.Opened,
            "Unsaved profile shows no inferred location or fabricated reception");
    }
}
