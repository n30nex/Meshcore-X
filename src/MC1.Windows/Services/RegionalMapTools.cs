using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Services;

/// <summary>Read-only exploration. Changing the map region never changes the radio or chat region.</summary>
public static class RegionalMapTools
{
    public static async Task ShowAsync()
    {
        if (!await BeaconViewModel.EnsureRegionAsync()) return;
        using var vm = new RegionalMapViewModel(BeaconViewModel.CurrentRegion);
        var load = vm.StartAsync();
        try { await AppHost.Dialogs.ShowDialog(vm, "Beacon · Regional explorer", 1050, 690); }
        finally { vm.Cancel(); await load; }
    }

    public static async Task InspectAsync(ContactRecord contact)
    {
        if (contact.PublicKey.Length != 32)
        {
            await AppHost.Dialogs.ShowInfo("Repeater intelligence", "A full public key is required for this lookup.");
            return;
        }
        if (!await BeaconViewModel.EnsureRegionAsync()) return;
        await ContactProfile.OpenAsync(contact, loadBeacon: true);
    }

    internal static Task InspectAsync(BeaconNode node, string region) =>
        ContactProfile.OpenRegionalAsync(node, region);
}
