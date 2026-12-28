using System.Net;
using System.Net.Http;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Avalonia.Threading;

namespace MC1.Windows.Services;

// One public CartoLite v2 stream, shared by every visible desktop preview.
// The initial JSON is parsed on a worker. Only the UI dispatcher mutates the
// published dictionaries. No radio identifiers, position or chat data are sent.
internal static class CartoFeed
{
    private static readonly SemaphoreSlim Single = new(1, 1);
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10)
    })
    {
        BaseAddress = new Uri("https://carto.canadaverse.org/"),
        Timeout = Timeout.InfiniteTimeSpan
    };

    static CartoFeed() => Client.DefaultRequestHeaders.UserAgent.ParseAdd($"MeshCore-XCAN/{ViewModels.AppHost.BuildVersion}");

    internal readonly record struct Station(double Lat, double Lon, bool Observer, string Name = "", bool Relay = false);
    internal readonly record struct Link(string From, string To, long Heard, string Kind = "Other",
        string? Channel = null, string? PacketHash = null, int Step = 0);
    internal readonly record struct Hop(Station From, Station To, Link Link);
    private readonly record struct Segment(string Id, Link Link);

    internal sealed class Network
    {
        internal readonly Dictionary<string, Station> Nodes = [];
        internal readonly Dictionary<string, Link> Links = [];
        internal long ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private readonly long _started = Environment.TickCount64;
        private long _nextTrim = Environment.TickCount64 + 600_000;
        internal long Now => ServerTime + (Environment.TickCount64 - _started);
        internal bool Ready, Connected, Retrying;

        internal void TrimHistory()
        {
            if (Environment.TickCount64 < _nextTrim) return;
            _nextTrim = Environment.TickCount64 + 600_000;
            var oldest = Now - 86_400_000;
            foreach (var (id, link) in Links)
                if (link.Heard < oldest) Links.Remove(id);
        }
    }

    internal static Network Current { get; private set; } = new();
    private static Action<Hop[]>? _changed;
    private static CancellationTokenSource? _session;
    private static IDisposable? _pendingStop;

    internal static void Subscribe(Action<Hop[]> changed)
    {
        _pendingStop?.Dispose();
        _pendingStop = null;
        _changed += changed;
        if (_session != null) return;
        var source = _session = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Single.WaitAsync(source.Token);
                try { await FollowAsync(source.Token); }
                finally { Single.Release(); }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            finally { source.Dispose(); }
        });
    }

    internal static void Unsubscribe(Action<Hop[]> changed)
    {
        _changed -= changed;
        if (_changed != null) return;
        // Home can detach just before Chats attaches. Share the same snapshot
        // across a layout pass instead of downloading the whole network again.
        _pendingStop = DispatcherTimer.RunOnce(() =>
        {
            _pendingStop = null;
            if (_changed != null) return;
            _session?.Cancel();
            _session = null;
            Current = new();
        }, TimeSpan.FromMilliseconds(450), DispatcherPriority.Background);
    }

    // Queued work from a closed surface cannot leak across a new session.
    private static void Publish(CancellationToken token, Func<Hop[]?> apply) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (token.IsCancellationRequested) return;
            if (apply() is { } hops) _changed?.Invoke(hops);
        }, DispatcherPriority.Background);

    private static string Text(JsonElement data, string key) =>
        Has(data, key, JsonValueKind.String) && data.GetProperty(key).GetString() is { Length: > 0 } value
            ? value : throw new InvalidDataException();

    private static long Stamp(JsonElement data, string key) =>
        Has(data, key, JsonValueKind.Number) && data.GetProperty(key).TryGetInt64(out var ms)
            && ms is >= 0 and <= 9007199254740991 ? ms : throw new InvalidDataException();

    private static Station? Locate(JsonElement node)
    {
        if (!Has(node, "lat", JsonValueKind.Number) || !Has(node, "lng", JsonValueKind.Number)) return null;
        var lat = node.GetProperty("lat").GetDouble();
        var lon = node.GetProperty("lng").GetDouble();
        if (lat is not (>= -MapMath.MaxLatitude and <= MapMath.MaxLatitude) || lon is not (>= -180 and <= 180)) return null;
        return new(lat, lon, Has(node, "observer", JsonValueKind.True), Label(node, "label", ""),
            Label(node, "role", "") == "repeater");
    }

    private static string Label(JsonElement item, string key, string fallback = "Other") =>
        Has(item, key, JsonValueKind.String) && item.GetProperty(key).GetString() is { Length: > 0 and <= 100 } text
            ? text : fallback;

    private static bool Online(JsonElement data) =>
        Has(data, "status", JsonValueKind.Object) && Text(data.GetProperty("status"), "feed") == "connected";

    private static Network ReadState(JsonElement data, CancellationToken token)
    {
        var world = new Network { ServerTime = Stamp(data, "serverTime"), Connected = Online(data) };
        foreach (var node in data.GetProperty("nodes").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (Locate(node) is { } point) world.Nodes[Text(node, "id")] = point;
        }
        foreach (var route in data.GetProperty("routes").EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            var heard = Stamp(route, "lastHeard");
            if (heard >= world.ServerTime - 86_400_000)
                world.Links[Text(route, "id")] = new(Text(route, "fromId"), Text(route, "toId"), heard, Label(route, "lastKind"));
        }
        return world;
    }

    private static void Apply(string type, JsonElement data, bool replay, CancellationToken cancel)
    {
        if (type == "node")
        {
            var node = data.GetProperty("node");
            var id = Text(node, "id");
            var point = Locate(node);
            Publish(cancel, () =>
            {
                if (point is { } n)
                {
                    // A last-seen change typically doesn't move a station.
                    if (Current.Nodes.TryGetValue(id, out var old) && n == old) return null;
                    Current.Nodes[id] = n;
                }
                else if (!Current.Nodes.Remove(id)) return null;
                return [];
            });
        }
        else if (type == "status")
        {
            bool connected = Online(data);
            Publish(cancel, () =>
            {
                if (Current.Connected == connected) return null;
                Current.Connected = connected;
                return [];
            });
        }
        else if (Text(data, "mode") == "observer")
        {
            if (!replay && Has(data, "observer", JsonValueKind.Object) && Locate(data.GetProperty("observer")) is { } here)
            {
                var ping = new Link("", "", Stamp(data, "at"), Label(data, "payloadType"));
                Publish(cancel, () => [new(here, here, ping)]);
            }
        }
        else
        {
            if (!Has(data, "segments", JsonValueKind.Array)) throw new InvalidDataException();
            var at = Stamp(data, "at");
            var kind = Label(data, "payloadType");
            var parts = data.GetProperty("segments").EnumerateArray().Select((s, step) =>
                new Segment(Text(s, "routeId"), new(Text(s, "fromId"), Text(s, "toId"), at, kind, Step: step))).ToArray();
            Publish(cancel, () =>
            {
                List<Hop>? hops = null;
                foreach (var (id, link) in parts)
                {
                    if (!Current.Links.TryGetValue(id, out var previous) || link.Heard > previous.Heard)
                        Current.Links[id] = link;
                    if (!replay && Current.Nodes.TryGetValue(link.From, out var a) && Current.Nodes.TryGetValue(link.To, out var b))
                        (hops ??= []).Add(new(a, b, link));
                }
                // A replay can refresh history but must never start an animation.
                return replay ? [] : hops?.ToArray();
            });
        }
    }

    private static async Task FollowAsync(CancellationToken cancel)
    {
        string? boot = null;
        long cursor = 0;
        int delay = 500;
        bool offline = false;
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                if (boot == null)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    using var snapshot = await Client.GetAsync("api/state", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    snapshot.EnsureSuccessStatusCode();
                    using var input = await snapshot.Content.ReadAsStreamAsync(timeout.Token);
                    using var document = await JsonDocument.ParseAsync(input, cancellationToken: timeout.Token);
                    var data = document.RootElement;
                    if (!Has(data, "schemaVersion", JsonValueKind.Number) ||
                        !data.GetProperty("schemaVersion").TryGetInt32(out var version) || version != 2 ||
                        !Has(data, "nodes", JsonValueKind.Array) || !Has(data, "routes", JsonValueKind.Array) ||
                        !Has(data, "bootId", JsonValueKind.String) ||
                        data.GetProperty("bootId").GetString() is not { Length: > 0 } id)
                        throw new InvalidDataException();
                    var network = ReadState(data, timeout.Token);
                    timeout.Token.ThrowIfCancellationRequested();
                    cursor = Stamp(data, "seq");
                    boot = id;
                    offline = false;
                    Publish(cancel, () => { Current = network; return []; });
                }

                using var streamCancel = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                streamCancel.CancelAfter(TimeSpan.FromSeconds(25));
                var token = streamCancel.Token;
                var url = FormattableString.Invariant($"api/events?bootId={Uri.EscapeDataString(boot)}&after={cursor}");
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Accept.ParseAdd("text/event-stream");
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentType?.MediaType != "text/event-stream")
                    throw new InvalidDataException();
                using var stream = await response.Content.ReadAsStreamAsync(token);
                long replayThrough = -1;
                await foreach (var item in SseParser.Create(stream).EnumerateAsync(token))
                {
                    token.ThrowIfCancellationRequested();
                    var type = item.EventType;
                    if (type == "reset") throw new InvalidDataException();
                    if (type is not ("hello" or "node" or "packet" or "status")) continue;
                    using var document = JsonDocument.Parse(item.Data);
                    var data = document.RootElement;
                    var seq = Stamp(data, "seq");
                    if (type == "hello")
                    {
                        if (!Has(data, "bootId", JsonValueKind.String) ||
                            data.GetProperty("bootId").GetString() != boot || seq < cursor)
                            throw new InvalidDataException();
                        // Hello announces the high-water mark, not the last applied event.
                        replayThrough = seq;
                        streamCancel.CancelAfter(Timeout.InfiniteTimeSpan);
                        offline = false;
                        Publish(cancel, () => { Current.Ready = true; Current.Retrying = false; return []; });
                        continue;
                    }
                    if (replayThrough < 0 || seq == 0) throw new InvalidDataException();
                    if (seq <= cursor) continue;
                    if (seq != cursor + 1 || (type != "packet" && !Has(data, type, JsonValueKind.Object)))
                        throw new InvalidDataException();
                    Apply(type, data, seq <= replayThrough, cancel);
                    cursor = seq;
                    delay = 500;
                }
            }
            // A broken connection resumes from the last delivered event. A broken
            // protocol or an expired cursor needs a replacement snapshot instead.
            catch (Exception ex) when (ex is InvalidDataException or JsonException) { boot = null; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { }

            cancel.ThrowIfCancellationRequested();
            if (!offline) Publish(cancel, () => { Current.Ready = false; Current.Retrying = true; return []; });
            offline = true;
            await Task.Delay(delay, cancel);
            delay = Math.Min(delay * 2, 15000);
        }
    }

    private static bool Has(JsonElement obj, string property, JsonValueKind kind) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(property, out var value) && value.ValueKind == kind;
}
