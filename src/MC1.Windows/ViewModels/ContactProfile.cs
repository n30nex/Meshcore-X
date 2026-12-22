using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

/// <summary>Open the same contact profile from message paths, local maps and the public directory.
/// Dialogs are read-only, even when the user has the node in their own radio.</summary>
public static class ContactProfile
{
    public static Task OpenAsync(ContactRecord contact, bool loadBeacon = false) =>
        ShowAsync(contact, loadBeacon, null, null);

    internal static ContactRecord FromDiscovery(DiscoveredNodeRecord node) => new()
    {
        RadioId = node.RadioId, Name = node.Name, PublicKey = node.PublicKey,
        Type = node.Type, LastAdvert = node.LastAdvert, LastHeard = node.LastHeard,
        Latitude = node.Latitude, Longitude = node.Longitude
    };

    internal static Task OpenHopAsync(string radioId, BeaconHop hop)
    {
        if (hop.Confidence is not ("high" or "local") || hop.PublicKey is not { Length: 64 } key ||
            !key.All(Uri.IsHexDigit) || AppHost.Core.RadioId != radioId) return Task.CompletedTask;
        return OpenAsync(new ContactRecord
        {
            RadioId = radioId, PublicKey = Convert.FromHexString(key), Name = hop.Label, Type = (int)ContactType.Repeater,
            Latitude = hop.Latitude ?? 0, Longitude = hop.Longitude ?? 0
        });
    }

    internal static Task OpenRegionalAsync(BeaconNode node, string region, ContactType type = ContactType.Repeater)
    {
        if (node.PublicKey.Length != 64 || !node.PublicKey.All(Uri.IsHexDigit))
            return AppHost.Dialogs.ShowInfo("Repeater", "This station has no full public key.");
        var contact = new ContactRecord
        {
            RadioId = AppHost.Core.RadioId ?? "", Name = node.Name, PublicKey = Convert.FromHexString(node.PublicKey),
            Type = (int)type
        };
        if (node.Latitude is { } lat && node.Longitude is { } lon)
            (contact.Latitude, contact.Longitude) = (lat, lon);
        return ShowAsync(contact, true, node, region);
    }

    private static async Task ShowAsync(ContactRecord contact, bool loadBeacon, BeaconNode? node, string? region)
    {
        if (AppHost.Main is not { } main || contact.PublicKey.Length != 32 || AppHost.Core.Messages.ScreenLocked) return;
        var radio = AppHost.Core.RadioId;
        if (contact.RadioId.Length > 0 && contact.RadioId != radio) return;
        var saved = radio == null ? null : AppHost.Core.Db.GetContactByKey(radio, contact.PublicKey);
        if (contact.IsBlocked || saved?.IsBlocked == true) return;
        // A directory entry without a saved route must not be described as flood-routed.
        var target = saved ?? (node == null ? contact : null);
        var beacon = new BeaconViewModel(target, region == null ? null : new BeaconService(region))
        {
            Standalone = loadBeacon
        };
        var detail = new ContactDetailViewModel(saved ?? contact, main, true, beacon)
        {
            RegionalHeard = node?.RegionLastHeard is { } heard ? $"Beacon · {region} · {Formatters.Ago(heard)}" : ""
        };
        detail.LoadHistory();
        var pending = node != null ? beacon.InspectAsync(node) :
            loadBeacon ? beacon.RefreshCommand.ExecuteAsync(null) : Task.CompletedTask;
        try { await AppHost.Dialogs.ShowDialog(detail, $"{detail.Name} · {contact.ShortKey}", 700, 730); }
        finally { detail.Pause(); await pending; }
    }
}
