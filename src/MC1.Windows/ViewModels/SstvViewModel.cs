using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Diagnostics;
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

    private byte[]? _original;
    [ObservableProperty] private int _route;
    [ObservableProperty] private bool _regional = true;
    [ObservableProperty] private int _packetMode;
    [ObservableProperty] private string _elapsed = "";
    [ObservableProperty] private string _privateHint = "";
    public bool PrivateMode => Route == 2;
    public int PublicRoute
    {
        get => Route == 1 ? 1 : 0;
        set { if (!PrivateMode && !Busy && value is 0 or 1) Route = value; }
    }

    // Match Mesh SSTV 95's default. Binary is always explicit, never negotiated.
    private PrivatePacketMode Carrier => PrivateMode && PacketMode == 0 ? PrivatePacketMode.Short : PrivatePacketMode.Binary;
    private bool RadioSupportsMode => Core.IsReady && Core.Capabilities is { } caps &&
        caps.FirmwareVersion >= Carrier.MinimumProtocol() && (!PrivateMode || PrivateAvailable && PacketMode is 0 or 1);
    public string[] PacketModes { get; } = [L.T("Short · S4"), L.T("Binary · S5")];
    [ObservableProperty] private bool _alerts;
    [ObservableProperty] private bool _keepHistory;
    [ObservableProperty] private int _crop;
    [ObservableProperty] private double _position = 50;
    [ObservableProperty] private string _markup = "";
    [ObservableProperty] private bool _dirty;
    [ObservableProperty] private bool _canReposition;
    public bool CameraAvailable => AppHost.TakeSstvPhoto != null;
    public string[] Routes { get; } = [L.T("Local mesh · regional"), L.T("Nearby · zero hops")];
    public string[] Crops { get; } = [L.T("Original"), L.T("Square"), L.T("Wide · 16:9"), L.T("Portrait · 4:5")];

    [ObservableProperty] private string _radioLine = "";
    [ObservableProperty] private bool _canJoin;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private bool _transmitting;
    [ObservableProperty] private bool _preparing;
    private bool _initialised;
    [ObservableProperty] private string _region = "";
    [ObservableProperty] private int _format = 1;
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
        _alerts = Core.Settings.Current.NotifySstv;
        _keepHistory = Core.Settings.Current.KeepSstvHistory;
        WatchPictures();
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
            _pictureClock.Stop();
            PaintBuffer(null);
            _cancel?.Cancel();
            Core.Pictures.Changed -= ReceivedFrame;
            _original = null;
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
        _pictureClock.Stop();
        PaintBuffer(null);
        _cancel?.Cancel();
        // Nearby is a one-visit choice. Never turn a private draft into a
        // public draft just because Android opened the picker or a user left.
        if (Route == 1) Route = 0;
    }

    private void ReceivedFrame() => Ui(() => { if (!_disposed && _shown) UpdateGallery(); });

    private void Refresh()
    {
        if (_owner != Core.RadioId)
        {
            if (Route == 1) Route = 0;
            _repairs = null;
            if (_owner != null)
            {
                _original = null;
                _sizes = null;
                Markup = "";
                Dirty = false;
                SetPreview(null);
            }
            _owner = Core.RadioId;
            Notice = "";
        }
        RefreshMode();
    }

    private void RefreshMode()
    {
        CanJoin = RadioSupportsMode && Core.Pictures.CurrentChannel() == null;
        RadioLine = !Core.IsReady ? L.T("Connect a companion to listen.") :
            PrivateMode && !PrivateAvailable ? L.T("One-to-one encryption is unavailable on this device.") :
            !RadioSupportsMode && PrivateMode && PacketMode == 0 ? L.T("Short requires a companion with regional scope support (protocol 8 or later).") :
            !RadioSupportsMode && PrivateMode ? L.T("Binary requires protocol 11 or later. Select Short on both radios.") :
            !RadioSupportsMode ? L.T("Connect a binary-capable companion (protocol 11 or later).") :
            CanJoin ? L.T("Join #sstv to exchange pictures.") :
            PrivateMode ? L.F("{0} · Encrypted mesh flood", Core.SelfName) : L.F("{0} · Listening on #sstv", Core.SelfName);
        UpdateGallery();
        EstimateSend();
    }

    private void UpdateGallery()
    {
        var (recent, _) = Core.Pictures.Snapshot();
        recent = recent.Where(r => r.Private == PrivateMode).ToArray();
        bool follow = _selection == null || _selection == _pictures.FirstOrDefault();
        _pictures = recent;
        HasSeveral = recent.Length > 1;
        Select(follow || _selection == null || !recent.Contains(_selection) ? recent.FirstOrDefault() : _selection);
        UpdatePublic();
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
                try { Received = new Bitmap(new MemoryStream(SstvImages.FileBytes(image))); }
                catch { /* a structurally valid WebP may still fail the pixel decoder */ }
            }
        }
        HasReceived = Received != null;
        if (item == null || image == null) { Caption = ""; return; }
        if (!HasReceived) { Caption = L.T("Could not decode this picture."); return; }
        string route = item.Path == 255 ? L.T("Direct") : L.F("{0} hops", item.Path & 63);
        Caption = (item.Private ? L.T("Private") + " · " : "") + L.F("{0} · {1:t} · {2} of {3}", item.Result.Station, item.At.ToLocalTime(),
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
        bool onlyPrivate = PrivateMode;
        if (!Busy && await AppHost.Dialogs.Confirm(L.T("Clear pictures?"), onlyPrivate
            ? L.T("Clear the private pictures in memory? Saved files stay on your device.")
            : L.T("Clear local pictures and partial transfers for this channel? Exported files stay on your device."), L.T("Clear")))
            Core.Pictures.Clear(onlyPrivate);
    }

    [RelayCommand]
    private Task Save()
    {
        if (_selection?.Result is not { Image: { } image } picture || !HasReceived) return Task.CompletedTask;
        string? owner = _owner;
        string ext = image.IsPalette ? "png" : "webp";
        return SaveDocument(L.T("Save picture"), "SSTV-" + picture.Id + "." + ext, ext, image.IsPalette ? "PNG" : "WebP",
            file => owner == Core.RadioId && !Core.Messages.ScreenLocked ?
                AppHost.Dialogs.WriteBytes(file, SstvImages.FileBytes(image)) : Task.CompletedTask);
    }

    [RelayCommand]
    private async Task Join()
    {
        if (Busy || !CanJoin || Core.Session is not { } session) return;
        Busy = true;
        try
        {
            if (!await AppHost.Dialogs.Confirm(L.T("Join #sstv?"),
                PrivateMode ? L.T("Use an empty slot for #sstv invitations. Leave a second slot empty for encrypted transfers.")
                : L.T("Use an empty channel slot for public pictures. The channel stays on this radio."), L.T("Join"))) return;
            if (_disposed || !_shown || session != Core.Session || Core.Messages.ScreenLocked) return;
            await Core.Pictures.JoinAsync(session, CancellationToken.None, Carrier);
            Notice = "";
        }
        catch (Exception e) { Notice = e.Message; }
        finally { Busy = false; Refresh(); }
    }

    partial void OnAlertsChanged(bool value) => Core.Settings.Update(s => s.NotifySstv = value);
    partial void OnKeepHistoryChanged(bool value) => Core.Pictures.SetHistory(value);
    [RelayCommand] private void UsePublic() { if (!Busy && PrivateMode) Route = 0; }
    [RelayCommand] private void UsePrivate() { if (!Busy) Route = 2; }

    partial void OnRouteChanged(int value)
    {
        _cancel?.Cancel();
        Regional = value is 0 or 2;
        AutoRepair = false;
        OnPropertyChanged(nameof(PrivateMode));
        OnPropertyChanged(nameof(PublicRoute));
        _repairs = null;
        Notice = "";
        RefreshMode();
    }

    partial void OnPacketModeChanged(int value)
    {
        if (!PrivateMode) return;
        _cancel?.Cancel();
        Notice = "";
        RefreshMode();
    }

    partial void OnCropChanged(int value) { CanReposition = value > 0; Edited(); }
    partial void OnPositionChanged(double value) => Edited();
    partial void OnMarkupChanged(string value) => Edited();
    private void Edited()
    {
        if (_original == null) return;
        Dirty = true;
        _repairs = null;
        EstimateSend();
    }
    partial void OnFormatChanged(int value) { _repairs = null; EstimateSend(); }
    partial void OnRegionChanged(string value)
    {
        _cancel?.Cancel();
        _repairs = null;
        EstimateSend();
        if (_shown && !_disposed) UpdatePublic();
    }
    partial void OnSizeChanged(int value)
    {
        if (_sizes == null || value is < 0 or > 3) return;
        if (Dirty) return;
        SetPreview(_sizes[value]);
        Notice = "";
    }
    partial void OnBusyChanged(bool value)
    {
        EstimateSend();
        if (_shown && !_disposed) UpdatePublic();
    }

    private void SetPreview(SstvImage? image)
    {
        _repairs = null;
        _image = null;
        _mini = null;
        AutoRepair = false;
        var old = Preview;
        Preview = null;
        old?.Dispose();
        TxProgress = 0;
        if (image != null)
        {
            Preview = new Bitmap(new MemoryStream(image.Bytes));
            _image = image;
            _mini = SstvImages.Thumbnail(image);
        }
        EstimateSend();
    }

    [RelayCommand]
    private Task Choose() => Import(async () =>
    {
        var dialogs = AppHost.Dialogs;
        var path = await dialogs.PickOpenFile(L.T("Choose picture"), ["jpg", "jpeg", "png", "webp"], L.T("Pictures"));
        if (path == null) return null;
        try { return await Task.Run(() => SstvImages.Read(File.OpenRead(path))); }
        finally { dialogs.ReleaseImport(path); }
    });

    [RelayCommand]
    private Task Camera() => AppHost.TakeSstvPhoto is { } capture ? Import(capture) : Task.CompletedTask;

    public async Task ImportSharedAsync(Func<Stream> read)
    {
        if (Busy || Core.Messages.ScreenLocked) return;
        if (_original != null && !await AppHost.Dialogs.Confirm("SSTV", L.T("Replace this draft with the shared picture?"), L.T("Open"))) return;
        await Import(async () => await Task.Run(() => SstvImages.Read(read())));
    }

    [RelayCommand]
    private Task Apply() => Import(() => Task.FromResult(_original), true);

    [RelayCommand]
    private void Discard()
    {
        if (Busy) return;
        _original = null;
        _sizes = null;
        Markup = Notice = "";
        Dirty = false;
        SetPreview(null);
    }

    private async Task Import(Func<Task<byte[]?>> read, bool edit = false)
    {
        if (Busy || _disposed || Core.Messages.ScreenLocked) return;
        var owner = Core.RadioId;
        Busy = true;
        try
        {
            var original = await read();
            if (original == null) return;
            Preparing = true;
            var crop = edit ? Crop : 0;
            var position = edit ? Position : 50;
            var label = edit ? Markup : "";
            var sizes = await Task.Run(() => SstvImages.Prepare(original, crop, position, label));
            if (_disposed || Core.Messages.ScreenLocked || (owner != null && owner != Core.RadioId)) return;
            _original = original;
            Crop = crop;
            Position = position;
            Markup = label;
            Dirty = false;
            _sizes = sizes;
            SetPreview(sizes[Math.Clamp(Size, 0, 3)]);
            Notice = "";
        }
        catch (Exception e) { Notice = e is InvalidDataException or InvalidOperationException ? e.Message : L.T("Could not open the shared picture."); }
        finally { Busy = Preparing = false; }
    }

    private void EstimateSend()
    {
        CanSend = CanRepair = CanListenPrivately = false;
        if (PrivateMode)
        {
            try
            {
                string scope = SstvWire.Region(Region);
                PrivateHint = scope == "#ykf" ? L.T("On Mesh SSTV 95 select Local mesh (#ykf).")
                    : L.T("Mesh SSTV 95 uses #ykf for Local mesh. Choose a matching region in XCAN.");
                CanListenPrivately = !Busy && RadioSupportsMode && Core.Pictures.CurrentChannel() != null;
            }
            catch (ArgumentException) { PrivateHint = L.T("Choose a local mesh region."); }
        }
        Estimate = "";
        if (_image == null) return;
        string region;
        if (Dirty) { Estimate = L.T("Apply edits to update the transmitted preview."); return; }
        if (Route is not (0 or 1 or 2) || PrivateMode && !PrivateAvailable) return;
        try { region = Regional ? SstvWire.Region(Region) : Routes[1]; }
        catch (ArgumentException) { Estimate = L.T("Choose a local mesh region."); return; }
        int count = PrivateMode ? (_image.Bytes.Length + Carrier.ChunkSize() - 1) / Carrier.ChunkSize() : SstvWire.FrameCount(_image.Bytes.Length, Format == 1)
            + (_mini == null ? 0 : _mini.Bytes.Length <= 92 ? 1 : 2);
        Estimate = L.F("{0} × {1} · {2} B · {3}", _image.Width, _image.Height, _image.Bytes.Length, region) +
            "\n" + (PrivateMode && count == 1 ? L.T("1 data packet") : Duration(count, Core.Pictures.Interval)) +
            (PrivateMode ? "\n" + L.T("Data only. Pairing and replies take extra time.") : "");
        CanSend = !Busy && RadioSupportsMode && Core.Pictures.CurrentChannel() != null && (PrivateMode || Format is 0 or 1);
        CanRepair = !PrivateMode && CanSend && _repairs is { NextCount: > 0 } && _sendingOn == Core.Session;
    }

    private string Duration(int count, TimeSpan delay) =>
        L.F("{0} packets · at least {1} s · ~{2:0.0} s airtime", count,
            Math.Ceiling((count - 1) * delay.TotalSeconds), count * Core.Pictures.Airtime.TotalSeconds);

    public bool PrivateAvailable => SstvService.SupportsPrivate;
    [ObservableProperty] private bool _canListenPrivately;

    [RelayCommand] private Task SendPrivate() => OneToOne(false);
    [RelayCommand] private Task ReceivePrivate() => OneToOne(true);

    private async Task OneToOne(bool receive)
    {
        if (!PrivateMode || !PrivateAvailable || !CanListenPrivately || !receive && !CanSend || Busy || !Regional ||
            Core.Session is not { } session || Core.Messages.ScreenLocked) return;
        var region = SstvWire.Region(Region);
        var carrier = Carrier;
        var settings = Core.Pictures.RadioSettings;
        int completed = 0, total = 0;
        bool LostLink() => !Core.IsReady || session != Core.Session || !session.IsRunning;
        string Interrupted(string detail)
        {
            if (total == 0) return detail;
            return L.F("Stopped at packet {0} of {1}.", completed, total) + " " + detail;
        }
        var packetLabel = PacketModes[PacketMode];
        var image = receive ? null : _image;
        if (!receive && image == null) return;
        Busy = true;
        using var stop = new CancellationTokenSource();
        _cancel = stop;
        _sendingOn = session;
        _repairs = null;
        bool Active() => _shown && !_disposed && !stop.IsCancellationRequested && session == Core.Session &&
            !Core.Messages.ScreenLocked && PrivateMode && carrier == Carrier && SstvWire.Region(Region) == region &&
            settings != null && Core.Pictures.RadioSettings == settings;
        Task<bool> Ask(string title, string body)
        {
            var reply = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Ui(async () =>
            {
                try { reply.TrySetResult(Active() && await AppHost.Dialogs.Confirm(title, body, L.T("Continue")) && Active()); }
                catch { reply.TrySetResult(false); }
            });
            return reply.Task.WaitAsync(stop.Token);
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        long started = Stopwatch.GetTimestamp();
        long deadline = 0;
        void UpdateElapsed()
        {
            var elapsed = Stopwatch.GetElapsedTime(started).ToString(@"hh\:mm\:ss");
            var left = Math.Ceiling((deadline - Environment.TickCount64) / 1000d);
            Elapsed = left > 0 ? L.F("Elapsed {0} · {1} s left to wait", elapsed, left) : L.F("Elapsed {0}", elapsed);
        }
        timer.Tick += (_, _) => UpdateElapsed();
        try
        {
            var explanation = receive ? L.T("Listen for one invitation. You choose whether to reply.") :
                L.T("Send a discovery request on #sstv. You will confirm the station before offering the picture.");
            if (!await Ask(packetLabel + " · " + region, explanation + "\n" +
                L.T("Discovery is public. The picture is encrypted. XCAN borrows an empty channel slot until you finish.")))
            {
                if (LostLink()) Notice = L.T("Companion disconnected. Reconnect and try again.");
                else if (settings != Core.Pictures.RadioSettings) Notice = L.T("Radio settings changed. Review the picture again.");
                return;
            }
            started = Stopwatch.GetTimestamp();
            UpdateElapsed();
            timer.Start();
            Notice = L.T("Checking the radio channel…");
            Transmitting = true;
            TxProgress = 0;
            await Core.Pictures.ExchangePrivateAsync(session, image, region, Ask,
                new Progress<string>(message => { if (_cancel == stop && Transmitting) Notice = message; }), stop.Token,
                carrier, new Progress<double>(percent => { if (_cancel == stop && Transmitting) TxProgress = percent; }),
                new Progress<TimeSpan>(wait =>
                {
                    if (_cancel != stop || !Transmitting) return;
                    deadline = Environment.TickCount64 + (long)wait.TotalMilliseconds;
                    UpdateElapsed();
                }), (n, max) => { completed = n; total = max; });
            Notice = receive ? L.T("Private picture verified. Save it before disconnecting.") : L.T("The other station verified your picture.");
        }
        catch (OperationCanceledException)
        {
            Notice = Interrupted(LostLink() ? L.T("Reconnect, then start Receive privately again.") : L.T("Private session ended."));
        }
        catch (PlatformNotSupportedException) { Notice = L.T("One-to-one encryption is unavailable on this device."); }
        catch (ScopeRestoreException) { Notice = Interrupted(L.T("Scope not confirmed. Restart the companion before reconnecting.")); }
        catch (TimeoutException e) { Notice = e.Message; }
        catch (Exception e)
        {
            string reason = e.Message;
            if (LostLink()) reason += " " + L.T("Reconnect, then start Receive privately again.");
            Notice = Interrupted(reason);
        }
        finally { timer.Stop(); Elapsed = ""; Transmitting = false; _cancel = null; Busy = false; }
    }

    [RelayCommand] private Task Send() => Transmit(false);
    [RelayCommand] private Task Repair() => Transmit(true);
    [RelayCommand] private void Stop() => _cancel?.Cancel();

    private async Task Transmit(bool repair)
    {
        if (PrivateMode || Busy || !CanSend || _image == null || Core.Session is not { } session || (repair && !CanRepair)) return;
        Busy = true;
        using var stop = new CancellationTokenSource();
        _cancel = stop;
        _sendingOn = session;
        try
        {
            var route = Route == 1 ? PictureRoute.Nearby : PictureRoute.Regional;
            string region = route == PictureRoute.Regional ? SstvWire.Region(Region) : Routes[1], station = Core.SelfName;
            bool automatic = !repair && AutoRepair;
            var picture = repair ? _repairs! : new SstvPicture(_image, station, Format == 1, _mini);
            var approved = Core.Pictures.RadioSettings;
            int count = picture.NextCount;
            var delay = Core.Pictures.Interval;
            if (!await AppHost.Dialogs.Confirm(repair ? L.T("Send extra repair frames?") : L.T("Send picture on #sstv?"),
                L.F("{0} via {1} · {2}", station, region, Duration(count, delay)) + "\n" +
                L.T("Anyone listening can save the picture and see your station name.") +
                (automatic ? "\n" + L.T("Answer public requests for this picture for 20 minutes on this route. Up to four replies of 12 packets each.") : ""),
                L.T("Send"))) return;
            stop.Token.ThrowIfCancellationRequested();
            if (_disposed || !_shown || session != Core.Session || station != Core.SelfName || Core.Messages.ScreenLocked ||
                (int)route != Route || (Regional && region != SstvWire.Region(Region)) || Dirty) return;
            if (!repair) _repairs = null;
            Transmitting = true;
            TxProgress = 0;
            Notice = L.T("Checking the radio channel…");
            await Core.Pictures.SendAsync(session, picture, region, delay, new Progress<int>(sent =>
            {
                if (_cancel != stop || !Transmitting) return;
                TxProgress = 100d * sent / count;
                Notice = L.F("Sending · {0} of {1}", sent, count);
            }), stop.Token, route, new Progress<bool>(waiting =>
            {
                if (_cancel == stop && Transmitting && waiting) Notice = L.T("Waiting for a quiet channel…");
            }), autoRepair: automatic, approved: approved);
            if (!repair) AutoRepair = false;
            _repairs = picture.Recovery ? picture : null;
            TxProgress = 100;
            Notice = L.F("{0} packets sent to radio · delivery unconfirmed", count);
        }
        catch (OperationCanceledException) { Notice = L.T("Transmission stopped."); }
        catch (ScopeRestoreException) { Notice = L.T("Scope not confirmed. Restart the companion before reconnecting."); }
        catch (Exception ex) { Notice = ex.Message; }
        finally { Transmitting = false; _cancel = null; Busy = false; }
    }
}
