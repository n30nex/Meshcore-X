using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed record AdvertSignal(double Height, string Hint);
public sealed record InboundRoute(string When, string Path, string Signal, string Hint);

public sealed partial class ContactDetailViewModel
{
    private CancellationTokenSource? _loading;
    internal bool Paused { get; private set; }
    [ObservableProperty] private bool _advanced;
    [ObservableProperty] private string _locationText = "";
    [ObservableProperty] private string _lastHeard = "";
    [ObservableProperty] private string _sampleNote = "Reading local RX log…";
    [ObservableProperty] private IReadOnlyList<AdvertSignal> _samples = [];
    [ObservableProperty] private IReadOnlyList<InboundRoute> _recentPaths = [];

    internal void Pause()
    {
        Paused = true;
        _loading?.Cancel();
        Beacon.Cancel();
    }

    internal void UpdateTimes()
    {
        var time = Contact.LastHeard;
        LastHeard = time > 0 ? $"Heard {Formatters.AgoMs(time)}" : "No local reception time";
    }

    internal void LoadHistory()
    {
        if (_loading is { IsCancellationRequested: false }) return;
        Paused = false;
        _ = ReadHistoryAsync();
    }

    [RelayCommand] private void RefreshHistory() => LoadHistory();

    private async Task ReadHistoryAsync()
    {
        using var request = _loading = new CancellationTokenSource();
        var ct = request.Token;
        var contact = Contact;
        var db = Core.Db;
        try
        {
            // Delay rapid arrow-key selections. Only the local radio's RX log is read automatically.
            await Task.Delay(100, ct);
            var (rows, stations) = await Task.Run(() =>
            {
                var adverts = db.GetBeaconLocalAdverts(contact.RadioId, contact.PublicKey, DateTimeOffset.UtcNow.AddDays(-7), 50);
                ct.ThrowIfCancellationRequested();
                var known = adverts.Count == 0 ? [] : db.GetContacts(contact.RadioId)
                    .Where(c => !c.IsBlocked).Select(c => (c.PublicKeyHex, c.DisplayName)).ToArray();
                return (adverts, known);
            }, ct);
            if (ct.IsCancellationRequested || Core.RadioId != contact.RadioId) return;
            string Label(string hash)
            {
                var candidates = stations.Where(s => s.PublicKeyHex.StartsWith(hash, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
                return candidates.Length == 1 ? candidates[0].DisplayName : $"{hash}?";
            }
            static string Signal(BeaconLocalAdvert row) =>
                string.Join(" · ", new[] { row.Snr is { } snr ? $"SNR {snr:0.#} dB" : null,
                    row.Rssi is { } rssi ? $"RSSI {rssi} dBm" : null }.OfType<string>());
            static string Tip(BeaconLocalAdvert row) =>
                $"{row.ReceivedAt.LocalDateTime:g}   {Signal(row)}\nSNR is signal relative to noise. RSSI is received signal power.\nHigher values mean a stronger reading at your radio.";
            Samples = rows.Where(r => r.Snr.HasValue).Take(24).Reverse()
                .Select(r => new AdvertSignal(4 + Math.Clamp(r.Snr!.Value + 24, 0, 44), Tip(r))).ToArray();
            RecentPaths = rows.Take(3).Select(row => new InboundRoute(
                $"{row.ReceivedAt.LocalDateTime:MMM d} · {Formatters.Clock(row.ReceivedAt)}",
                row.Hops.Count == 0 ? "Direct" : string.Join(" → ", row.Hops.Select(Label)),
                Signal(row), Tip(row) + "\n" + string.Join(" → ", row.Hops))).ToArray();
            SampleNote = rows.Count == 0 ? "No advert captures in the last 7 days. Check RX logging in Settings."
                : L.Plural(rows.Count, "{0} reception", "{0} receptions") + " · " +
                    L.Plural(rows.Select(r => string.Join("/", r.Hops)).Distinct().Count(), "{0} path", "{0} paths") +
                    (rows.Count == 50 ? " · latest 50 only" : "") +
                    (Samples.Count == 0 ? " · no signal readings" : "");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                Core.Log.Warn("Contact history", ex.GetType().Name);
                SampleNote = "Couldn’t read the local RX log. Refresh to try again.";
            }
        }
        finally { if (_loading == request) _loading = null; }
    }
}
