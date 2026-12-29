using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MC1.Core.Maps;
using MC1.Core.Services;
using MC1.Windows.Services.VectorTiles;

namespace MC1.Windows.Services;

/// <param name="IsDark">A dark basemap: markers' labels are drawn dark on it whatever the app's theme.</param>
public sealed record MapLayerInfo(string Id, string Name, string UrlTemplate, string Attribution, int MaxZoom, string[] Subdomains, int MaxOfflineZoom,
    OpenFreeMapSource? VectorSource = null, string? Background = null, bool IsDark = false)
{
    public bool IsVector => VectorSource != null;
    public override string ToString() => Name;

    /// <summary>What can be saved of this layer for offline use.</summary>
    public OfflineMapProfile Offline => OfflineMapPolicy.Profile(Id);
}

/// <summary>Raster map tiles with a memory LRU + disk cache (%APPDATA%\MeshCore\tiles).</summary>
public sealed class TileService
{
    private const string VectorAttribution = "OpenFreeMap · © OpenMapTiles.org · © OpenStreetMap contributors";
    public static TileService Instance { get; } = new();

    public static readonly IReadOnlyList<MapLayerInfo> Layers =
    [
        new("Standard", "Standard", "https://tile.openstreetmap.org/{z}/{x}/{y}.png", "© OpenStreetMap contributors", 19, [], 16),
        // Both vector styles can draw the same saved areas, including at zooms beyond data zoom 14.
        new("Dark", "Dark", OpenFreeMapSource.Dark.StyleUrl, VectorAttribution, 19, [], OfflineMapPolicy.VectorDataMaxZoom + 1,
            VectorSource: OpenFreeMapSource.Dark, Background: "#0C0C0C", IsDark: true),
        new("Liberty", "Street · Liberty", OpenFreeMapSource.Liberty.StyleUrl, VectorAttribution, 19, [], OfflineMapPolicy.VectorDataMaxZoom + 1,
            VectorSource: OpenFreeMapSource.Liberty, Background: "#F8F4F0"),
        new("Satellite", "Satellite", "https://server.arcgisonline.com/arcgis/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}", "Imagery © Esri, Maxar, Earthstar Geographics", 19, [], 17),
        // View only: no offline downloads (OpenTopoMap's terms don't clearly allow them); areas saved earlier still show.
        new("Topo", "Topographic", "https://{s}.tile.opentopomap.org/{z}/{x}/{y}.png", "© OpenStreetMap contributors, SRTM · © OpenTopoMap (CC-BY-SA)", 17, ["a", "b", "c"], 0),
    ];

    public static MapLayerInfo Layer(string? id)
    {
        for (int i = 0; i < Layers.Count; i++)
            if (Layers[i].Id == id) return Layers[i];
        return Layers[0];
    }

    // Avoid formatting a path for every cached tile on each redraw. Capture the
    // language with the request so a language change cannot pollute a different cache.
    internal readonly record struct TileKey(string LayerId, string Language, int Z, int X, int Y)
    {
        public static TileKey For(string layer, int z, int x, int y) =>
            new(layer, Layer(layer).IsVector ? MapLabelLocalizer.NameLanguage(L.Code) : "", z, x, y);

        // Regenerate old black pattern fills in every language without discarding shared offline vectors.
        public string Folder
        {
            get
            {
                var folder = LayerId == "Liberty" ? "Liberty-v2" : LayerId;
                return Language is "" or MapLabelLocalizer.DefaultLanguageCode ? folder : $"{folder}-{Language}";
            }
        }
        public string PathOnDisk => Path.Combine(AppPaths.TileCache, Folder, Z.ToString(), X.ToString(), Y + ".tile");
    }

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(6, 6);
    private readonly HashSet<TileKey> _inflight = new();
    private readonly object _lock = new();
    private static readonly int FailureCapacity = OperatingSystem.IsAndroid() ? 384 : 1600;
    private readonly DecodedTiles<Bitmap> _memory;
    private List<Bitmap>? _retired;

    // Accessed under _lock. A vector-style tile occupies four times as many
    // decoded pixels as a standard tile. Keep a smaller working set when the
    // last map goes away and leave all offline data on disk.
    internal sealed class DecodedTiles<T>(bool mobile, Action<T> retire) where T : class
    {
        private readonly record struct Entry(TileKey Key, T Image, long Bytes);
        private readonly Dictionary<TileKey, LinkedListNode<Entry>> _index = new();
        private readonly LinkedList<Entry> _lru = new();
        private const long MiB = 1024 * 1024;
        private int _visible;
        internal long Bytes { get; private set; }
        internal int Count => _index.Count;
        // Keep up to a second viewport warm for pans. A small embedded map
        // needn't keep a desktop-sized cache after returning from fullscreen.
        // Always fit all active viewports plus at least eight neighbouring tiles.
        private long Budget
        {
            get
            {
                if (_visible == 0) return (mobile ? 6 : 12) * MiB;
                long warm = Math.Clamp(2L * _visible, 16L, mobile ? 16L : 48L);
                return Math.Max(warm, _visible + 8L) * MiB;
            }
        }

        internal bool Resize(int previous, int current)
        {
            _visible += current - previous;
            Trim();
            return _visible == 0;
        }

        internal T? Find(TileKey key, bool touch = true)
        {
            if (!_index.TryGetValue(key, out var node)) return null;
            if (touch && node != _lru.First)
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
            }
            return node.Value.Image;
        }

        internal void Store(TileKey key, T image, int width, int height)
        {
            if (_index.TryGetValue(key, out var old)) Remove(old);
            long bytes = 4L * width * height;
            _index[key] = _lru.AddFirst(new Entry(key, image, bytes));
            Bytes += bytes;
            Trim();
        }

        private void Trim()
        {
            while (_lru.Count > 1 && (Bytes > Budget || Count > Math.Max(mobile ? 96 : 400, _visible + 8)))
                Remove(_lru.Last!);
        }

        private void Remove(LinkedListNode<Entry> node)
        {
            _lru.Remove(node);
            _index.Remove(node.Value.Key);
            Bytes -= node.Value.Bytes;
            retire(node.Value.Image);
        }

        internal void Clear()
        {
            while (_lru.Last is { } last) Remove(last);
        }
    }

    internal void ResizeViewport(int previous, int current)
    {
        bool idle;
        lock (_lock) idle = _memory.Resize(previous, current);
        if (idle) OpenFreeMapSource.TrimParsed();
    }

    // A worker may evict a tile after Render borrowed it but before DrawImage.
    // Batch the releases on the UI thread, after that render call has returned.
    private void Retire(Bitmap image)
    {
        if (_retired is null)
        {
            _retired = [];
            Dispatcher.UIThread.Post(ReleaseRetired, DispatcherPriority.Background);
        }
        _retired.Add(image);
    }

    private void ReleaseRetired()
    {
        List<Bitmap>? batch;
        lock (_lock)
        {
            batch = _retired;
            _retired = null;
        }
        if (batch != null)
            foreach (var image in batch) image.Dispose();
    }

    private readonly HashSet<TileKey> _failed = new();
    private readonly Queue<(TileKey Key, long RetryAt)> _cooldowns = new();

    private TileService()
    {
        _memory = new(OperatingSystem.IsAndroid(), Retire);
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MeshCore-Windows/1.0 (+https://github.com/meshcore-dev)");
    }

    // Tile decoding finishes on workers. Schedule one dispatcher callback for
    // all completions since the previous drain, even during a fast disk-cache hit.
    internal sealed class TileCompletions
    {
        private readonly object _gate = new();
        private List<TileKey> _ready = [];

        internal bool Enqueue(TileKey key)
        {
            lock (_gate)
            {
                _ready.Add(key);
                return _ready.Count == 1;
            }
        }

        internal List<TileKey> Drain()
        {
            lock (_gate)
            {
                var batch = _ready;
                _ready = [];
                return batch;
            }
        }
    }

    private readonly TileCompletions _completions = new();
    internal event Action<List<TileKey>>? TilesLoaded;
    private void PublishTiles()
    {
        // Always drain, even if the last map detached while the callback was queued.
        var batch = _completions.Drain();
        TilesLoaded?.Invoke(batch);
    }

    public bool OfflineOnly { get; set; }

    /// <summary>
    /// The cache folder of a layer's map images. The vector map draws its place names in the app's language, so its
    /// images are kept per language ("Dark-es"); the vector data they're drawn from is shared.
    /// </summary>
    public static string CacheLayer(string layer) => TileKey.For(layer, 0, 0, 0).Folder;

    /// <summary>Writes a cache file through a temporary file, so an interrupted write never leaves half a tile behind.</summary>
    internal static async Task WriteAtomicAsync(string path, byte[] bytes, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes, ct).ConfigureAwait(false);
            File.Move(tmp, path, true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* best effort */ }
        }
    }

    private string Url(MapLayerInfo l, int z, int x, int y)
    {
        var url = l.UrlTemplate.Replace("{z}", z.ToString()).Replace("{x}", x.ToString()).Replace("{y}", y.ToString());
        if (l.Subdomains.Length > 0) url = url.Replace("{s}", l.Subdomains[(x + y) % l.Subdomains.Length]);
        return url;
    }

    /// <summary>Returns the tile if it is in memory; otherwise starts loading it and returns null.</summary>
    public Bitmap? GetTile(string layer, int z, int x, int y) => GetTile(TileKey.For(layer, z, x, y));

    internal Bitmap? GetTile(TileKey key)
    {
        lock (_lock)
        {
            if (_memory.Find(key) is { } image) return image;
            // Expire failures in arrival order, including places we panned away from.
            var now = Environment.TickCount64;
            while (_cooldowns.TryPeek(out var first) && now >= first.RetryAt)
                _failed.Remove(_cooldowns.Dequeue().Key);
            if (_failed.Contains(key) || !_inflight.Add(key)) return null;
        }
        QueueLoad(key);
        return null;
    }

    private void QueueLoad(TileKey key) => _ = Task.Run(() => LoadAsync(key));

    internal const int MaxFallbackLevels = 4;

    /// <summary>Returns a lower-zoom ancestor that is already in memory, used as a blurry placeholder.</summary>
    public (Bitmap Bitmap, int Dz, int Ox, int Oy)? GetFallback(string layer, int z, int x, int y)
    {
        var key = TileKey.For(layer, z, x, y);
        lock (_lock)
        {
            for (var dz = 1; dz <= MaxFallbackLevels && z - dz >= 0; dz++)
            {
                var px = x >> dz;
                var py = y >> dz;
                if (_memory.Find(key with { Z = z - dz, X = px, Y = py }, touch: false) is { } image)
                    return (image, dz, x - (px << dz), y - (py << dz));
            }
        }
        return null;
    }

    private async Task LoadAsync(TileKey key)
    {
        var loaded = false;
        try
        {
            var bytes = await FetchBytesAsync(key, OfflineOnly).ConfigureAwait(false);
            if (bytes is null) return;
            Bitmap bmp;
            try
            {
                using var ms = new MemoryStream(bytes);
                bmp = new Bitmap(ms);
            }
            catch
            {
                // A damaged cache file (e.g. from an older interrupted download): drop it so it's fetched again.
                try { File.Delete(key.PathOnDisk); } catch { /* in use */ }
                throw;
            }
            lock (_lock)
            {
                _memory.Store(key, bmp, bmp.PixelSize.Width, bmp.PixelSize.Height);
                loaded = true;
            }
            if (_completions.Enqueue(key))
                Dispatcher.UIThread.Post(PublishTiles, DispatcherPriority.Background);
        }
        catch { /* Missing or invalid tile. Retry after a cooldown. */ }
        finally
        {
            lock (_lock)
            {
                _inflight.Remove(key);
                if (!loaded)
                {
                    if (_cooldowns.Count >= FailureCapacity)
                        _failed.Remove(_cooldowns.Dequeue().Key);
                    _failed.Add(key);
                    _cooldowns.Enqueue((key, Environment.TickCount64 + 120_000));
                }
            }
        }
    }

    private async Task<byte[]?> FetchBytesAsync(TileKey key, bool offlineOnly, CancellationToken ct = default)
    {
        var (layer, language, z, x, y) = key;
        var path = key.PathOnDisk;
        if (File.Exists(path)) return await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        if (Layer(layer).VectorSource is { } source)
        {
            // Drawn here from vector tiles (cached separately), then kept like any other tile.
            var png = await source.RenderTileAsync(z, x, y, offlineOnly, ct, language).ConfigureAwait(false);
            if (png is null) return null;
            await WriteAtomicAsync(path, png, ct).ConfigureAwait(false);
            return png;
        }
        if (offlineOnly) return null;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var l = Layer(layer);
            using var resp = await _http.GetAsync(Url(l, z, x, y), ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            await WriteAtomicAsync(path, bytes, ct).ConfigureAwait(false);
            return bytes;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// Saves an area of a layer for offline use, from zoom 1 up to <paramref name="maxZoom"/>. Files already saved are
    /// skipped, so running it again after an interruption continues where it stopped. A vector layer saves its vector
    /// data (drawn later, at any zoom). Returns how many files couldn't be downloaded.
    /// </summary>
    public async Task<int> DownloadAreaAsync(string layer, GeoBounds area, int maxZoom, IProgress<(int Done, int Total)>? progress, CancellationToken ct)
    {
        var info = Layer(layer);
        var profile = info.Offline;
        if (OfflineOnly || !profile.AllowsDownload || !OfflineMapPolicy.Summary(area, layer, maxZoom).PermitsDownload)
            throw new InvalidOperationException(L.T("This area cannot be downloaded."));
        var jobs = OfflineMapPolicy.Tiles(area, OfflineMapPolicy.DownloadZooms(profile, maxZoom)).ToList();
        var total = jobs.Count;
        var done = 0;
        var failed = 0;
        var source = info.VectorSource;
        if (source != null) await source.PrepareOfflineAsync(ct).ConfigureAwait(false);
        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (j, token) =>
        {
            try
            {
                bool ok;
                if (source != null)
                    ok = await source.SaveVectorTileAsync(j.Z, j.X, j.Y, token).ConfigureAwait(false);
                else
                {
                    var key = TileKey.For(layer, j.Z, j.X, j.Y);
                    ok = File.Exists(key.PathOnDisk) || await FetchBytesAsync(key, false, token).ConfigureAwait(false) is not null;
                }
                if (!ok) Interlocked.Increment(ref failed);
            }
            catch (OperationCanceledException) { throw; }
            catch { Interlocked.Increment(ref failed); }
            var d = Interlocked.Increment(ref done);
            if (d % 8 == 0 || d == total) progress?.Report((d, total));
        }).ConfigureAwait(false);
        return failed;
    }

    /// <summary>Free space on the drive holding the map cache, or null when unknown.</summary>
    public static long? AvailableBytes()
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(AppPaths.TileCache));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch { return null; }
    }

    public static long CacheSizeBytes()
    {
        try
        {
            if (!Directory.Exists(AppPaths.TileCache)) return 0;
            return new DirectoryInfo(AppPaths.TileCache).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { return 0; }
    }

    internal void RetryRestoredTiles()
    {
        lock (_lock) { _failed.Clear(); _cooldowns.Clear(); }
    }

    public void ClearCache()
    {
        lock (_lock) { _memory.Clear(); _failed.Clear(); _cooldowns.Clear(); }
        OpenFreeMapSource.ResetAll();
        try { if (Directory.Exists(AppPaths.TileCache)) Directory.Delete(AppPaths.TileCache, true); } catch { /* in use */ }
    }
}

/// <summary>Web-Mercator helpers (256 px tiles).</summary>
public static class MapMath
{
    public const double TileSize = 256;
    public const double MaxLatitude = 85.05112878;

    public static (double X, double Y) ToPixel(double lat, double lon, double zoom)
    {
        lat = Math.Clamp(lat, -MaxLatitude, MaxLatitude);
        var scale = TileSize * Math.Pow(2, zoom);
        var x = (lon + 180.0) / 360.0 * scale;
        var sin = Math.Sin(lat * Math.PI / 180);
        var y = (0.5 - Math.Log((1 + sin) / (1 - sin)) / (4 * Math.PI)) * scale;
        return (x, y);
    }

    public static (double Lat, double Lon) FromPixel(double x, double y, double zoom)
    {
        var scale = TileSize * Math.Pow(2, zoom);
        var lon = x / scale * 360.0 - 180.0;
        var n = Math.PI - 2.0 * Math.PI * y / scale;
        var lat = 180.0 / Math.PI * Math.Atan(0.5 * (Math.Exp(n) - Math.Exp(-n)));
        return (lat, lon);
    }

    public static (int X, int Y) TileXY(double lat, double lon, int z)
    {
        var (px, py) = ToPixel(lat, lon, z);
        var max = (1 << z) - 1;
        return (Math.Clamp((int)(px / TileSize), 0, max), Math.Clamp((int)(py / TileSize), 0, max));
    }

    /// <summary>Zoom that fits the bounds into a viewport.</summary>
    public static double FitZoom(double north, double south, double west, double east, double width, double height, double padding = 60)
    {
        for (var z = 18.0; z >= 1; z -= 0.25)
        {
            var (x0, y0) = ToPixel(north, west, z);
            var (x1, y1) = ToPixel(south, east, z);
            if (Math.Abs(x1 - x0) + padding * 2 <= width && Math.Abs(y1 - y0) + padding * 2 <= height) return z;
        }
        return 1;
    }
}
