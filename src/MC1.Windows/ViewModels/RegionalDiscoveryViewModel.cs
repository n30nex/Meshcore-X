using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed partial class HomeViewModel
{
    [RelayCommand] private Task DiscoverRegion() => Guard(RegionalDiscoveryViewModel.ShowAsync);
}

public sealed partial class ContactsViewModel
{
    [RelayCommand]
    private Task InspectDiscovery(DiscoveredRow row) => Guard(() =>
        ContactProfile.OpenAsync(ContactProfile.FromDiscovery(row.Node)));
}

public sealed record DiscoveryEntry(string Name, string Description, string Action, int? Slot = null,
    BeaconNode? Node = null, ContactType Type = ContactType.Repeater);

/// <summary>Bounded discovery for the current region. Only the visible category issues requests.
/// Private slots, text and radio identifiers never go to Beacon.</summary>
public sealed partial class RegionalDiscoveryViewModel : ViewModelBase, IDisposable
{
    private readonly string? _radio = Core.RadioId;
    private readonly string _region = BeaconViewModel.CurrentRegion;
    private readonly BeaconService _beacon = new(BeaconViewModel.CurrentRegion);
    private CancellationTokenSource? _pending;
    private bool _closed;
    private IReadOnlyList<DiscoveryEntry> _all = [];
    private int _take = 24;
    private bool Current => !_closed && !Core.Messages.ScreenLocked && Core.RadioId == _radio &&
        BeaconViewModel.CurrentRegion == _region;
    public Action? Close { get; set; }
    public IReadOnlyList<string> Sections { get; } = ["Channels", "Repeaters", "Services"];
    [ObservableProperty] private int _section;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _showMore;
    [ObservableProperty] private bool _empty;
    [ObservableProperty] private IReadOnlyList<DiscoveryEntry> _rows = [];

    public static async Task ShowAsync()
    {
        if (Core.Messages.ScreenLocked || !await BeaconViewModel.EnsureRegionAsync()) return;
        using var model = new RegionalDiscoveryViewModel();
        _ = model.ReadAsync();
        await AppHost.Dialogs.ShowDialog(model, $"Discover · {model._region}", 560, 660);
    }

    public void Dispose()
    {
        _closed = true;
        _pending?.Cancel();
    }

    partial void OnSectionChanged(int value)
    {
        if (value is >= 0 and < 3)
        {
            Search = "";
            _ = ReadAsync();
        }
    }

    partial void OnSearchChanged(string value) { _take = 24; Filter(); }
    [RelayCommand] private void More() { _take += 24; Filter(); }
    [RelayCommand] private Task Refresh() => ReadAsync();

    private void Filter()
    {
        var term = Search.Trim();
        var matching = _all.Where(x => x.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            x.Node?.PublicKey.StartsWith(term, StringComparison.OrdinalIgnoreCase) == true).Take(_take + 1).ToArray();
        ShowMore = matching.Length > _take;
        Rows = matching.Take(_take).ToArray();
        Empty = !Busy && Rows.Count == 0;
    }

    private async Task ReadAsync()
    {
        _pending?.Cancel();
        if (!Current) { Close?.Invoke(); return; }
        using var request = _pending = new CancellationTokenSource();
        var ct = request.Token;
        var section = Section;
        _take = 24;
        Busy = true;
        _all = [];
        Filter();
        Status = section switch
        {
            0 => "Public and hashtag channels · 48 hours",
            1 => $"Repeaters heard in {_region} · 24 hours",
            _ => $"Rooms and sensors heard in {_region} · 7 days"
        };
        var offline = TileService.Instance.OfflineOnly;
        Notice = offline ? "Offline mode · no Beacon updates" : "";
        try
        {
            if (section == 0)
            {
                var index = new Dictionary<string, BeaconChannelSummary>(StringComparer.OrdinalIgnoreCase);
                string? warning = null;
                if (_radio != null && !offline)
                    try
                    {
                        var results = await _beacon.GetChannelIndexAsync(ct, true);
                        foreach (var row in results) index[row.Key] = row.Value;
                    }
                    catch (BeaconException ex) { warning = ex.Message; }
                ct.ThrowIfCancellationRequested();
                var local = _radio == null ? [] : await Task.Run(() =>
                    ChannelActivity.Read(Core.Db, _radio, index, DateTimeOffset.UtcNow, ct), ct);
                if (!Current || ct.IsCancellationRequested) return;
                if (warning != null) Notice = warning + " Showing local captures.";
                Status = _radio == null ? "Suggestions · connect a radio to see activity" :
                    "Public and hashtag channels · latest 200 messages each, up to 48 hours";
                _all = Channels(_region, local);
            }
            else if (!offline)
            {
                var results = section == 1
                    ? (await _beacon.GetRegionalRepeatersAsync(ct)).Select(n => new RegionalService(n, ContactType.Repeater))
                    : await _beacon.GetCommunityServicesAsync(ct);
                ct.ThrowIfCancellationRequested();
                var blocked = _radio == null ? new HashSet<string>() : await Task.Run(() =>
                    Core.Db.GetContacts(_radio).Where(c => c.IsBlocked).Select(c => c.PublicKeyHex)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase), ct);
                if (!Current || ct.IsCancellationRequested || TileService.Instance.OfflineOnly) return;
                var now = DateTimeOffset.UtcNow;
                var start = now.AddDays(section == 1 ? -1 : -7);
                _all = results.Where(r => !blocked.Contains(r.Node.PublicKey) &&
                        r.Node.RegionLastHeard >= start && r.Node.RegionLastHeard <= now)
                    .Select(r => new DiscoveryEntry(r.Node.Name,
                        $"{Formatters.TypeName(r.Type)} · {r.Node.PublicKey[..8]} · {Formatters.Ago(r.Node.RegionLastHeard!.Value)}",
                        "Profile", Node: r.Node, Type: r.Type)).ToArray();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested) Notice = ex is BeaconException ? ex.Message : "Couldn’t load activity. Try refreshing.";
        }
        finally
        {
            if (_pending == request)
            {
                _pending = null;
                Busy = false;
                if (Current) Filter();
                else Close?.Invoke();
            }
        }
    }

    internal static IReadOnlyList<DiscoveryEntry> Channels(string region, IReadOnlyList<ChannelActivity> local)
    {
        var rows = new List<DiscoveryEntry>();
        foreach (var ch in local)
        {
            var summary = ch.LastLocal is { } last
                ? $"{ch.Local} captured · {Formatters.Ago(last)}" : "Joined · no recent captures";
            if (ch.Regional > 0) summary += $" · {ch.Regional} matched in {region}";
            rows.Add(new(ch.Name, summary, "Open", ch.Slot));
        }
        foreach (var name in new[] { "Public", "#" + region.ToLowerInvariant() })
            if (!rows.Any(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                rows.Add(new(name, "Suggested · activity unknown", "Join"));
        return rows;
    }

    [RelayCommand]
    private Task Choose(DiscoveryEntry item) => Guard(async () =>
    {
        if (!Current || !_all.Contains(item)) return;
        if (item.Node != null)
        {
            if (!TileService.Instance.OfflineOnly)
                await ContactProfile.OpenRegionalAsync(item.Node, _region, item.Type);
            return;
        }
        if (_radio == null) { Notice = "Connect your radio before joining a channel."; return; }
        var slot = item.Slot;
        if (slot == null)
        {
            if (!Core.IsReady) { Notice = "Connect your radio to join."; return; }
            if (!await AppHost.Dialogs.Confirm($"Join {item.Name}?", "Add this channel to your radio? Anyone can read its messages.", "Join")
                || !Current || !Core.IsReady) return;
            var channel = item.Name == "Public" ? await Core.Channels.AddPublicAsync() :
                await Core.Channels.JoinHashtagAsync(item.Name);
            slot = channel.Idx;
        }
        if (!Current) return;
        var saved = Core.Channels.GetAll().FirstOrDefault(c => c.Idx == slot);
        if (saved == null || !BeaconChatLocal.IsEligible(saved) || (saved.IsPublic ? "Public" : saved.Name) != item.Name)
        {
            Notice = "The channel changed. Refresh to see its current slot.";
            return;
        }
        Close?.Invoke();
        AppHost.Main?.Chats.OpenByKeyForce(MessageService.ChannelKey(slot.Value));
    });
}
