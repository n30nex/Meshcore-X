using System.Numerics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Core.Sstv;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed partial class SstvViewModel
{
    private readonly DispatcherTimer _pictureClock = new() { Interval = TimeSpan.FromSeconds(2) };
    private string? _partialId;
    private string _requestRegion = "";
    private SstvUpdate? _partial;
    private SstvImage? _mini, _displayedMini;
    [ObservableProperty] private bool _autoRepair;
    [ObservableProperty] private bool _showEmptyGallery = true;
    [ObservableProperty] private bool _morePartial;
    [ObservableProperty] private bool _canRequestMissing;
    [ObservableProperty] private string _requestCaption = "";
    [ObservableProperty] private string _bufferInfo = "";
    [ObservableProperty] private string _packetDetails = "";
    [ObservableProperty] private string _repairLine = "";
    [ObservableProperty] private Bitmap? _buffer;

    private void WatchPictures()
    {
        _pictureClock.Tick += (_, _) =>
        {
            if (!_shown || _disposed) { _pictureClock.Stop(); return; }
            UpdatePublic();
        };
    }

    private void PaintBuffer(SstvImage? mini)
    {
        if (ReferenceEquals(_displayedMini, mini)) return;
        _displayedMini = mini;
        var old = Buffer;
        Buffer = null;
        old?.Dispose();
        if (mini == null) return;
        try { Buffer = new Bitmap(new MemoryStream(mini.Bytes, writable: false)); }
        catch (Exception) { /* A bad thumbnail never blocks the verified picture. */ }
    }

    private void UpdatePublic()
    {
        var now = DateTimeOffset.UtcNow;
        var grant = Core.Pictures.RepairStatus();
        RepairLine = grant switch
        {
            null => "",
            { Error: { } error } => error,
            { Sending: true } => L.F("Sending requested repairs · {0}", grant.Destination),
            { Remaining: 0 } => L.F("Auto-repair finished · {0} packets sent", grant.Sent),
            _ => L.F("Auto-repair · {0} · {1} min left · {2} sent", grant.Destination,
                Math.Max(1, (int)Math.Ceiling((grant.Until - now).TotalMinutes)), grant.Sent)
        };
        var all = PrivateMode ? [] : Core.Pictures.Incomplete();
        var state = all.FirstOrDefault(x => x.Id == _partialId) ?? all.FirstOrDefault();
        if (!PrivateMode && state == null && _partial is { } old && now >= old.LastPacket.AddMinutes(20) &&
            Core.IsReady && !Busy && string.IsNullOrEmpty(Notice) && _owner == Core.RadioId && !_pictures.Any(p => p.Result.Id == old.Id))
            Notice = L.F("Picture expired at {0} of {1}. Ask for a fresh broadcast.", old.Received, old.Required);
        if (_shown && !_disposed && (state != null || grant != null))
        {
            if (!_pictureClock.IsEnabled) _pictureClock.Start();
        }
        else _pictureClock.Stop();
        _partial = state;
        ShowEmptyGallery = !HasReceived && state == null;
        if (state?.Id != _partialId && _partialId != null) _partialId = null;
        MorePartial = all.Length > 1;
        PaintBuffer(state?.Preview);
        CanRequestMissing = false;
        if (state == null)
        {
            Reception = !PrivateMode && Core.Pictures.Snapshot().Progress?.Invalid == true
                ? L.T("Picture verification failed. Ask the sender for a new broadcast.") : "";
            RxProgress = 0;
            PacketDetails = BufferInfo = RequestCaption = "";
            return;
        }
        RxProgress = 100d * state.Received / state.Required;
        int need = state.Required - state.Received;
        var who = state.Station ?? L.F("Picture {0}", state.Id[..6]);
        Reception = L.F("{0} · {1}/{2} useful · {3} needed", who, state.Received, state.Required, need);
        var route = state.Path switch
        {
            255 => L.T("Nearby"),
            { } path => L.F("{0} hops", path & 63),
            _ => L.T("Route unknown")
        };
        string parts = state.Recovery ? L.F("Recovery · {0} repair packets", state.RepairSymbols) :
            L.F("Classic · {0} repaired", state.Repaired);
        if (state.NeedsDescription) parts += " · " + L.T("Missing picture details");
        if (state.Missing != 0) parts += "\n" + L.F("Missing packets {0}", Ranges(state.Missing));
        int minutes = Math.Max(1, (int)Math.Ceiling((state.LastPacket.AddMinutes(20) - now).TotalMinutes));
        PacketDetails = L.F("{0} · {1} · {2} min left", state.Id[..6], route, minutes) + "\n" + parts +
            "\n" + L.F("Last packet {0}", state.LastPacket.ToLocalTime().ToString("T"));
        if (state.Requests > 0)
            PacketDetails += "\n" + L.F("Repair requests · {0} of {1}", state.Requests, SstvWire.Repairs);
        _requestRegion = "";
        if (state.ReplyRoute is not { } target || state.Requests >= SstvWire.Repairs)
        {
            RequestCaption = "";
            BufferInfo = state.Requests >= SstvWire.Repairs
                ? L.T("Repair limit reached. Ask for a new broadcast.")
                : L.T("Route unclear. Listening for more packets.");
            return;
        }
        var delay = Core.Pictures.RequestWait(state, now);
        var asking = state.RequestedAt is { } at && at >= state.LastPacket && now < at.AddSeconds(30);
        string destination;
        try
        {
            _requestRegion = target == PictureRoute.Nearby ? "" : SstvWire.Region(Region);
            destination = target == PictureRoute.Nearby ? L.T("Nearby") : _requestRegion;
        }
        catch (ArgumentException) { destination = ""; }
        CanRequestMissing = !Busy && RadioSupportsMode && destination != "" && delay == TimeSpan.Zero &&
            Core.Pictures.CurrentChannel() != null && !Core.Messages.ScreenLocked;
        RequestCaption = destination == "" ? L.T("Set a region to request repairs") : L.F("Request missing · {0}", destination);
        if (asking) BufferInfo = L.T("Requested · waiting for the sender");
        else if (delay > TimeSpan.Zero) BufferInfo = Buffer == null ? L.T("Receiving · no preview yet") : L.T("Receiving · preview only");
        else if (state.RequestedAt is { } last && last >= state.LastPacket)
            BufferInfo = L.T("No repair heard yet. Check that the sender enabled auto-repair before requesting again.");
        else BufferInfo = L.T("Incomplete · send one public request on #sstv. The sender must have auto-repair on.");
        if (delay > TimeSpan.Zero && destination != "")
            RequestCaption += L.F(" · {0} s", Math.Ceiling(delay.TotalSeconds));
    }


    private static string Ranges(uint bits)
    {
        var parts = new List<string>();
        while (bits != 0)
        {
            int start = BitOperations.TrailingZeroCount(bits), end = start;
            bits &= bits - 1;
            while (bits != 0 && BitOperations.TrailingZeroCount(bits) == end + 1)
            {
                end++;
                bits &= bits - 1;
            }
            parts.Add(end == start ? (start + 1).ToString() : $"{start + 1}–{end + 1}");
        }
        return string.Join(", ", parts);
    }

    [RelayCommand] private void NextPartial()
    {
        var all = Core.Pictures.Incomplete();
        if (all.Length == 0) return;
        int index = Array.FindIndex(all, p => p.Id == _partial?.Id);
        _partialId = all[(index + 1) % all.Length].Id;
        UpdatePublic();
    }

    [RelayCommand] private void EndRepairs() => Core.Pictures.StopRepairs();

    [RelayCommand]
    private async Task RequestMissing()
    {
        if (!_shown || _disposed || Busy || PrivateMode || !CanRequestMissing || Core.Messages.ScreenLocked ||
            _partial is not { ReplyRoute: { } route } pending || Core.Session is not { } session ||
            Core.Pictures.CurrentChannel() is not { } slot) return;
        var region = _requestRegion;
        using var stop = new CancellationTokenSource();
        _cancel = stop;
        _sendingOn = session;
        Busy = Transmitting = true;
        TxProgress = 0;
        Notice = L.T("Requesting missing packets…");
        try
        {
            int sent = await Core.Pictures.RequestMissingAsync(session, pending.Id, slot.Index, route, region, stop.Token);
            Notice = sent == 0 ? L.T("Picture updated. No request needed.") : "";
        }
        catch (OperationCanceledException) { Notice = L.T("Transmission stopped."); }
        catch (ScopeRestoreException) { Notice = L.T("Scope not confirmed. Restart the companion before reconnecting."); }
        catch (Exception ex) { Notice = ex.Message; }
        finally { Transmitting = false; _cancel = null; Busy = false; if (_shown && !_disposed) UpdatePublic(); }
    }
}
