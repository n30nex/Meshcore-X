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
