using System.Net;
using System.Net.Http;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Avalonia.Threading;

namespace MC1.Windows.Services;

// One public CartoLite v2 stream, shared by all visible maps.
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
        internal Dictionary<string, Link> Links { get; private set; } = [];

        // Drop the backing arrays too. The route table can be much larger
        // than the station directory on a busy network.
        internal void ForgetRoutes() => Links = [];
        internal long ServerTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private readonly long _started = Environment.TickCount64;
        private long _nextTrim = Environment.TickCount64 + 600_000;
        internal long Now => ServerTime + (Environment.TickCount64 - _started);
        internal bool Ready, Connected, Retrying;

        // Keep the snapshot's shared endpoint strings as live traffic updates a
        // route. Otherwise a long session gradually replaces them with duplicates.
        internal void Record(string id, Link link)
        {
            if (Links.TryGetValue(id, out var old))
            {
                if (link.Heard <= old.Heard) return;
                link = link with
                {
                    From = link.From == old.From ? old.From : link.From,
                    To = link.To == old.To ? old.To : link.To,
                    Kind = link.Kind == old.Kind ? old.Kind : link.Kind
                };
            }
            Links[id] = link;
        }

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
    private static Action<Hop[], string?, Station?>? _changed;
    private static CancellationTokenSource? _session;
    private static IDisposable? _pendingStop;

    // The UI thread owns subscriptions. A compact map can stay attached
    // when another view switches history off, so count demand per subscriber.
    internal sealed class HistoryDemand
    {
        private readonly HashSet<Action<Hop[], string?, Station?>> _viewers = [];
        internal bool Required => _viewers.Count != 0;
        internal void Set(Action<Hop[], string?, Station?> viewer, bool enabled)
        {
            if (enabled) _viewers.Add(viewer);
            else _viewers.Remove(viewer);
        }
    }

    private static readonly HistoryDemand History = new();
    private static volatile bool _history;

    internal static void Subscribe(Action<Hop[], string?, Station?> changed, bool history)
    {
        _changed += changed;
        History.Set(changed, history);
        if (_session == null) Start(history);
        Reconcile();
    }

    internal static void SetHistory(Action<Hop[], string?, Station?> changed, bool history)
    {
        History.Set(changed, history);
        Reconcile();
    }

    private static void Reconcile()
    {
        _pendingStop?.Dispose();
        _pendingStop = null;
        if (_session == null) return;
        if (History.Required)
        {
            if (_history) return;
            // Promotion needs a fresh snapshot with its matching event cursor.
            _session.Cancel();
            Current.Ready = false;
            Start(true);
            return;
        }
        if (_changed != null && !_history) return;

        // Home can detach just before Chats attaches. Keep the station data
        // and the existing connection through a quick switch. A viewer which
        // changes its mind also cancels this delayed release.
        _pendingStop = DispatcherTimer.RunOnce(() =>
        {
            _pendingStop = null;
            if (History.Required) return;
            _history = false;
            if (_changed != null)
            {
                Current.ForgetRoutes();
                return;
            }
            _session?.Cancel();
            _session = null;
            Current = new();
        }, TimeSpan.FromMilliseconds(_changed == null ? 450 : 1500), DispatcherPriority.Background);
    }

    private static void Start(bool history)
    {
        _history = history;
        var source = _session = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Single.WaitAsync(source.Token);
                try { await FollowAsync(source.Token, history); }
                finally { Single.Release(); }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            finally { source.Dispose(); }
        });
    }

    internal static void Unsubscribe(Action<Hop[], string?, Station?> changed)
    {
        _changed -= changed;
        SetHistory(changed, false);
    }

    // Queued work from a closed surface cannot leak across a new session.
    private static void Publish(CancellationToken token, Func<Hop[]?> apply, string? station = null, Station? location = null) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (token.IsCancellationRequested) return;
            if (apply() is { } hops)
            {
                Current.TrimHistory();
                _changed?.Invoke(hops, station, location);
            }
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

    // Deserialize the large initial snapshot from the response stream. A DOM
    // keeps a second multi-megabyte copy and metadata for every unused field.
    private class Stations
    {
        public int SchemaVersion { get; set; }
        public string? BootId { get; set; }
        public long ServerTime { get; set; } = -1;
        public long Seq { get; set; } = -1;
        public JsonElement Status { get; set; }
        public List<SnapshotStation>? Nodes { get; set; }
    }

    // Unknown JSON properties are skipped while streaming, without building a
    // JsonElement, strings, or a temporary list for the routes on mini startup.
    private sealed class Snapshot : Stations
    {
        public List<SnapshotLink>? Routes { get; set; }
    }

    private readonly record struct SnapshotStation(string? Id, double? Lat, double? Lng,
        bool Observer, string? Label, string? Role);
    private readonly record struct SnapshotLink(string? Id, string? FromId, string? ToId,
        long? LastHeard, string? LastKind);

    private static readonly JsonSerializerOptions SnapshotOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static async Task<(Network World, string Boot, long Cursor)> ReadStateAsync(Stream input, CancellationToken token, bool history = true)
    {
        static string Required(string? value) => !string.IsNullOrEmpty(value) ? value : throw new InvalidDataException();
        static long Time(long? value) => value is >= 0 and <= 9007199254740991 ? value.Value : throw new InvalidDataException();

        var state = history
            ? await JsonSerializer.DeserializeAsync<Snapshot>(input, SnapshotOptions, token).ConfigureAwait(false)
            : await JsonSerializer.DeserializeAsync<Stations>(input, SnapshotOptions, token).ConfigureAwait(false);
        var routes = (state as Snapshot)?.Routes;
        if (state is not { SchemaVersion: 2, Nodes: { } nodes } || (history && routes == null))
            throw new InvalidDataException();
        var boot = Required(state.BootId);
        long cursor = Time(state.Seq);
        var world = new Network
        {
            ServerTime = Time(state.ServerTime),
            Connected = state.Status.ValueKind == JsonValueKind.Object && Text(state.Status, "feed") == "connected"
        };
        world.Nodes.EnsureCapacity(nodes.Count);
        if (routes != null) world.Links.EnsureCapacity(routes.Count);
        // Share repeated IDs and kinds within this snapshot only. Never intern
        // values from the network in the process-wide string pool.
        var names = history ? new HashSet<string>(nodes.Count, StringComparer.Ordinal) : null;
        string Shared(string value)
        {
            if (names == null) return value;
            if (names.TryGetValue(value, out var known)) return known;
            names.Add(value);
            return value;
        }
        foreach (var node in nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.Lat is not (>= -MapMath.MaxLatitude and <= MapMath.MaxLatitude) ||
                node.Lng is not (>= -180 and <= 180)) continue;
            world.Nodes[Shared(Required(node.Id))] = new(node.Lat.Value, node.Lng.Value, node.Observer,
                node.Label is { Length: <= 100 } label ? label : "", node.Role == "repeater");
        }
        if (routes == null) return (world, boot, cursor);
        foreach (var route in routes)
        {
            token.ThrowIfCancellationRequested();
            long heard = Time(route.LastHeard);
            if (heard < world.ServerTime - 86_400_000) continue;
            world.Links[Required(route.Id)] = new(Shared(Required(route.FromId)), Shared(Required(route.ToId)),
                heard, Shared(route.LastKind is { Length: > 0 and <= 100 } kind ? kind : "Other"));
        }
        return (world, boot, cursor);
    }

    private static void Apply(string type, JsonElement data, bool replay, CancellationToken cancel, bool history)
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
            }, id, point);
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
            // Backlog segments cannot start animations. Station and feed
            // updates above still apply even without a history consumer.
            if (!history && replay) return;
            var at = Stamp(data, "at");
            var kind = Label(data, "payloadType");
            var segments = data.GetProperty("segments");
            var parts = new Segment[segments.GetArrayLength()];
            int step = 0;
            foreach (var s in segments.EnumerateArray())
            {
                parts[step] = new(history ? Text(s, "routeId") : "", new(Text(s, "fromId"), Text(s, "toId"), at, kind, Step: step));
                step++;
            }
            Publish(cancel, () =>
            {
                Hop[]? hops = null;
                int count = 0;
                foreach (var (id, link) in parts)
                {
                    // A callback already queued when history closed must not refill it.
                    if (history && _history) Current.Record(id, link);
                    if (!replay && Current.Nodes.TryGetValue(link.From, out var a) && Current.Nodes.TryGetValue(link.To, out var b))
                        (hops ??= new Hop[parts.Length])[count++] = new(a, b, link);
                }
                // A replay can refresh history but must never start an animation.
                if (hops == null) return replay ? [] : null;
                return count == hops.Length ? hops : hops[..count];
            });
        }
    }

    // The SSE parser lends us a span for the callback. Keep one UTF-8 buffer
    // per connection, and dispose each document before requesting another item.
    // An unusually large event must not raise the connection's memory floor.
    internal static async Task ReadEventsAsync(Stream input, Action<string, JsonElement> handle,
        CancellationToken token)
    {
        byte[] buffer = [];
        ReadOnlyMemory<byte>? Copy(string type, ReadOnlySpan<byte> bytes)
        {
            if (type == "reset") throw new InvalidDataException();
            if (type is not ("hello" or "node" or "packet" or "status")) return default;
            if (bytes.Length > 16 * 1024) return bytes.ToArray();
            if (bytes.Length > buffer.Length)
                buffer = new byte[Math.Max(bytes.Length, Math.Clamp(buffer.Length * 2, 1024, 16 * 1024))];
            bytes.CopyTo(buffer);
            return buffer.AsMemory(0, bytes.Length);
        }

        await foreach (var item in SseParser.Create(input, Copy).EnumerateAsync(token).ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (item.Data is not { } bytes) continue;
            using var document = JsonDocument.Parse(bytes);
            handle(item.EventType, document.RootElement);
        }
    }

    private static async Task FollowAsync(CancellationToken cancel, bool history)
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
                    var state = await ReadStateAsync(input, timeout.Token, history && _history);
                    timeout.Token.ThrowIfCancellationRequested();
                    cursor = state.Cursor;
                    boot = state.Boot;
                    var network = state.World;
                    offline = false;
                    Publish(cancel, () =>
                    {
                        // The user may have closed history during the download.
                        if (!_history && network.Links.Count > 0) network.ForgetRoutes();
                        Current = network;
                        return [];
                    });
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
                await ReadEventsAsync(stream, (type, data) =>
                {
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
                        return;
                    }
                    if (replayThrough < 0 || seq == 0) throw new InvalidDataException();
                    if (seq <= cursor) return;
                    if (seq != cursor + 1 || (type != "packet" && !Has(data, type, JsonValueKind.Object)))
                        throw new InvalidDataException();
                    Apply(type, data, seq <= replayThrough, cancel, history && _history);
                    cursor = seq;
                    delay = 500;
                }, token);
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
