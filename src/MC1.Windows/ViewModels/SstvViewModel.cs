using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Core.Sstv;
using MC1.Windows.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed partial class SstvViewModel : ToolPage
{
    private bool _shown, _disposed;
    private string? _owner;
    private CancellationTokenSource? _cancel;
    private MeshCoreSession? _sendingOn;
    private SstvPicture? _repairs;
    private ReceivedPicture[] _pictures = [];
    private ReceivedPicture? _selection;
    private SstvImage? _image;
    private SstvImage[]? _sizes;

    [ObservableProperty] private string _radioLine = "";
    [ObservableProperty] private bool _canJoin;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _transmitting;
    [ObservableProperty] private bool _preparing;
    private bool _initialised;
    [ObservableProperty] private string _region = "";
    [ObservableProperty] private int _format;
    [ObservableProperty] private int _size;
    [ObservableProperty] private string _estimate = "";
    [ObservableProperty] private string _notice = "";
    [ObservableProperty] private string _reception = "";
    [ObservableProperty] private string _caption = "";
    [ObservableProperty] private double _rxProgress;
    [ObservableProperty] private double _txProgress;
    [ObservableProperty] private bool _canSend;
    [ObservableProperty] private bool _canRepair;
    [ObservableProperty] private bool _hasReceived;
    [ObservableProperty] private bool _hasSeveral;
    [ObservableProperty] private Bitmap? _preview;
    [ObservableProperty] private Bitmap? _received;
    public string[] Formats { get; } = ["Classic", "Recovery v3.2"];
    public string[] Sizes { get; } = [L.T("Small · 512 B"), L.T("Medium · 1 KB"), L.T("Large · 2 KB"), L.T("Max · 4 KB")];

    public SstvViewModel()
    {
        Core.Pictures.Changed += ReceivedFrame;
        OnStatus(() => Ui(() =>
        {
            if (_disposed) return;
            if (!Core.IsReady || Core.Session != _sendingOn) _cancel?.Cancel();
            if (_shown) Refresh();
        }));
        OnData(change => { if (change.Kind == DataKind.Channels) Ui(() => { if (_shown && !_disposed) Refresh(); }); });
        Track(() =>
        {
            _disposed = true;
            _cancel?.Cancel();
            Core.Pictures.Changed -= ReceivedFrame;
            Preview?.Dispose();
            Received?.Dispose();
        });
    }

    public override void OnShown()
    {
        if (!_initialised) Region = Core.Settings.Current.BeaconRegion?.TrimStart('#').ToLowerInvariant() ?? "";
        _initialised = _shown = true;
        Refresh();
    }

    internal void OnHidden()
    {
        _shown = false;
        _cancel?.Cancel();
    }

    private void ReceivedFrame() => Ui(() => { if (!_disposed && _shown) UpdateGallery(); });

    private void Refresh()
    {
        if (_owner != Core.RadioId)
        {
            _owner = Core.RadioId;
            _repairs = null;
            _sizes = null;
            SetPreview(null);
            Notice = "";
        }
        var supported = Core.IsReady && Core.Capabilities is { FirmwareVersion: >= 11 };
        CanJoin = supported && Core.Pictures.CurrentChannel() == null;
        RadioLine = !Core.IsReady ? L.T("Connect a companion to listen.") :
            !supported ? L.T("Connect a binary-capable companion (protocol 11 or later).") :
            CanJoin ? L.T("Join #sstv to exchange pictures.") : L.F("{0} · Listening on #sstv", Core.SelfName);
        UpdateGallery();
        EstimateSend();
    }

    private void UpdateGallery()
    {
        var (recent, state) = Core.Pictures.Snapshot();
        bool follow = _selection == null || _selection == _pictures.FirstOrDefault();
        _pictures = recent;
        HasSeveral = recent.Length > 1;
        Select(follow || _selection == null || !recent.Contains(_selection) ? recent.FirstOrDefault() : _selection);
        Reception = state switch
        {
            { Invalid: true } => L.T("Picture verification failed. Waiting for the next picture."),
            { Image: null } => L.F("Receiving · {0} of {1}", state.Received, state.Required),
            _ => ""
        };
        RxProgress = state is { Invalid: false, Image: null } ? 100d * state.Received / state.Required : 0;
    }

    private void Select(ReceivedPicture? item)
    {
        bool changed = _selection != item;
        _selection = item;
        var image = item?.Result.Image;
        if (changed)
        {
            var old = Received;
            Received = null;
            old?.Dispose();
            if (image != null)
            {
                try { Received = new Bitmap(new MemoryStream(image.Bytes)); }
                catch { /* a structurally valid WebP may still fail the pixel decoder */ }
            }
        }
        HasReceived = Received != null;
        if (item == null || image == null) { Caption = ""; return; }
        if (!HasReceived) { Caption = L.T("Could not decode this picture."); return; }
        string route = item.Path == 255 ? L.T("Direct") : L.F("{0} hops", item.Path & 63);
        Caption = L.F("{0} · {1:t} · {2} of {3}", item.Result.Station, item.At.ToLocalTime(),
            Array.IndexOf(_pictures, item) + 1, _pictures.Length) + "\n" +
            L.F("{0} × {1} · {2} · {3} repaired", image.Width, image.Height, route, item.Result.Repaired);
    }

    [RelayCommand] private void Older() => Move(1);
    [RelayCommand] private void Newer() => Move(-1);
    private void Move(int by)
    {
        if (_pictures.Length > 1 && _selection != null)
            Select(_pictures[(Array.IndexOf(_pictures, _selection) + by + _pictures.Length) % _pictures.Length]);
    }

    [RelayCommand]
    private async Task Clear()
    {
        if (await AppHost.Dialogs.Confirm(L.T("Clear pictures?"), L.T("Clear received pictures from this session? Saved files stay on your device."), L.T("Clear")))
            Core.Pictures.Clear();
    }

    [RelayCommand]
    private Task Save()
    {
        if (_selection?.Result is not { Image: { } image } picture || !HasReceived) return Task.CompletedTask;
        string? owner = _owner;
        return SaveDocument(L.T("Save picture"), "SSTV-" + picture.Id + ".webp", "webp", "WebP",
            file => owner == Core.RadioId && !Core.Messages.ScreenLocked ? AppHost.Dialogs.WriteBytes(file, image.Bytes) : Task.CompletedTask);
    }

    [RelayCommand]
    private async Task Join()
    {
        if (Busy || Core.Session is not { } session) return;
        Busy = true;
        try
        {
            if (!await AppHost.Dialogs.Confirm(L.T("Join #sstv?"),
                L.T("Use an empty channel slot for public pictures. The channel stays on this radio."), L.T("Join"))) return;
            if (_disposed || !_shown || session != Core.Session || Core.Messages.ScreenLocked) return;
            await Core.Pictures.JoinAsync(session, CancellationToken.None);
            Notice = "";
        }
        catch (Exception e) { Notice = e.Message; }
        finally { Busy = false; Refresh(); }
    }

    partial void OnFormatChanged(int value) { _repairs = null; EstimateSend(); }
    partial void OnRegionChanged(string value) { _repairs = null; EstimateSend(); }
    partial void OnSizeChanged(int value)
    {
        if (_sizes == null || value is < 0 or > 3) return;
        SetPreview(_sizes[value]);
        Notice = "";
    }
    partial void OnBusyChanged(bool value) => EstimateSend();

    private void SetPreview(SstvImage? image)
    {
        _repairs = null;
        _image = null;
        var old = Preview;
        Preview = null;
        old?.Dispose();
        TxProgress = 0;
        if (image != null)
        {
            Preview = new Bitmap(new MemoryStream(image.Bytes));
            _image = image;
        }
        EstimateSend();
    }

    [RelayCommand]
    private async Task Choose()
    {
        if (Busy) return;
        var radio = Core.RadioId;
        var dialogs = AppHost.Dialogs;
        Busy = true;
        try
        {
            var path = await dialogs.PickOpenFile(L.T("Choose picture"), ["jpg", "jpeg", "png", "webp"], L.T("Pictures"));
            if (path == null) return;
            try
            {
                Preparing = true;
                var result = await Task.Run(() => SstvImages.Prepare(path));
                if (radio == Core.RadioId && !_disposed)
                {
                    _sizes = result;
                    SetPreview(result[Math.Clamp(Size, 0, 3)]);
                    Notice = "";
                }
            }
            finally { Preparing = false; dialogs.ReleaseImport(path); }
        }
        catch (Exception e) { Notice = e.Message; }
        finally { Busy = false; }
    }

    private void EstimateSend()
    {
        CanSend = CanRepair = false;
        Estimate = "";
        if (_image == null) return;
        string region;
        try { region = SstvWire.Region(Region); }
        catch (ArgumentException) { Estimate = L.T("Choose a local mesh region."); return; }
        int count = SstvWire.FrameCount(_image.Bytes.Length, Format == 1);
        Estimate = L.F("{0} × {1} · {2} B · {3}", _image.Width, _image.Height, _image.Bytes.Length, region) +
            "\n" + Duration(count, Core.Pictures.Interval);
        CanSend = !Busy && Core.IsReady && Core.Capabilities is { FirmwareVersion: >= 11 } &&
            Core.Pictures.CurrentChannel() != null && Format is 0 or 1;
        CanRepair = CanSend && _repairs is { NextCount: > 0 } && _sendingOn == Core.Session;
    }

    private static string Duration(int count, TimeSpan delay) =>
        L.F("{0} frames · about {1} s", count, Math.Ceiling(count * delay.TotalSeconds));

    [RelayCommand] private Task Send() => Transmit(false);
    [RelayCommand] private Task Repair() => Transmit(true);
    [RelayCommand] private void Stop() => _cancel?.Cancel();

    private async Task Transmit(bool repair)
    {
        if (Busy || !CanSend || _image == null || Core.Session is not { } session || (repair && !CanRepair)) return;
        Busy = true;
        using var stop = new CancellationTokenSource();
        _cancel = stop;
        _sendingOn = session;
        try
        {
            string region = SstvWire.Region(Region), station = Core.SelfName;
            var picture = repair ? _repairs! : new SstvPicture(_image, station, Format == 1);
            int count = picture.NextCount;
            var delay = Core.Pictures.Interval;
            if (!await AppHost.Dialogs.Confirm(repair ? L.T("Send extra repair frames?") : L.T("Send picture on #sstv?"),
                L.F("{0} via {1} · {2}", station, region, Duration(count, delay)) + "\n" +
                L.T("Anyone listening can save the picture and see your station name."), L.T("Send"))) return;
            stop.Token.ThrowIfCancellationRequested();
            if (_disposed || !_shown || session != Core.Session || station != Core.SelfName || Core.Messages.ScreenLocked) return;
            _repairs = picture.Recovery ? picture : null;
            Transmitting = true;
            TxProgress = 0;
            Notice = L.T("Checking the radio channel…");
            await Core.Pictures.SendAsync(session, picture, region, delay, new Progress<int>(sent =>
            {
                if (_cancel != stop || !Transmitting) return;
                TxProgress = 100d * sent / count;
                Notice = L.F("Sending · {0} of {1}", sent, count);
            }), stop.Token);
            TxProgress = 100;
            Notice = L.T("Sent to radio. Listeners do not reply.");
        }
        catch (OperationCanceledException) { Notice = L.T("Transmission stopped."); }
        catch (ScopeRestoreException) { Notice = L.T("Scope not confirmed. Restart the companion before reconnecting."); }
        catch (Exception ex) { Notice = ex.Message; }
        finally { Transmitting = false; _cancel = null; Busy = false; }
    }
}
