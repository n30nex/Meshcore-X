using System.IO.Compression;
using MC1.Windows.Services.VectorTiles;
using MC1.Windows.Controls;
using MC1.Windows.Services;
using Tile = MC1.Windows.Services.TileService.TileKey;

internal static class MapPerformanceChecks
{
    public static void Run()
    {
        CheckVectorDecoding();
        CheckParsedTiles(false);
        CheckParsedTiles(true);
        CheckDecodedTiles(false, 28, 1);
        CheckDecodedTiles(true, 16, 4);
        var queue = new TileService.TileCompletions();
        var tile = new Tile("Dark", "en", 10, 101, 190);
        var first = new MapControl.MissingTiles();
        var second = new MapControl.MissingTiles();
        first.Watch(tile, null);
        second.Watch(tile with { X = 500 }, null);

        var posts = 0;
        Parallel.For(0, 128, i =>
        {
            if (queue.Enqueue(tile with { X = i })) Interlocked.Increment(ref posts);
        });
        var ready = queue.Drain();
        Check(posts == 1 && ready.Distinct().Count() == 128, "One UI post per batch without lost tiles");
        Check(!second.NeedsRedraw(ready), "A different viewport ignores the batch");
        Check(first.NeedsRedraw(ready) && !first.NeedsRedraw(ready), "One invalidation per frame");
        Check(queue.Enqueue(tile) && queue.Drain().Single() == tile, "Rearm after drain");

        var parent = new Tile("Dark", "en", 9, 50, 95);
        first.Watch(tile, 2);
        Check(!first.NeedsRedraw([tile with { Language = "fr" }, tile with { LayerId = "Satellite" },
            parent with { Z = 8, X = 25, Y = 47 }]), "Ignore other layers, languages and existing fallback");
        Check(first.NeedsRedraw([parent]), "A sharper fallback redraws");
        first.Watch(tile, 1);
        Check(!first.NeedsRedraw([parent]) && first.NeedsRedraw([tile]), "Full resolution replaces fallback");
        second.Clear();
        Check(!second.NeedsRedraw([tile with { X = 500 }]), "Cleared viewport ignores late completions");
        Console.WriteLine("Map tile checks passed: 128 completions, one UI post, no unrelated map redraws.");
    }

    private static void CheckVectorDecoding()
    {
        static byte[] Field(byte tag, byte[] data)
        {
            using var buffer = new MemoryStream();
            using var writer = new BinaryWriter(buffer);
            writer.Write(tag);
            writer.Write7BitEncodedInt(data.Length);
            writer.Write(data);
            return buffer.ToArray();
        }

        // Geometry precedes the type, and keys and values follow the features.
        static byte[] Feature(byte kind, byte[] commands) =>
            Field(18, [.. Field(34, commands), 24, kind, 18, 2, 0, 0]);
        static byte[] TileBytes(byte[] features) => Field(26,
            [10, 1, (byte)'m', .. features, 26, 1, (byte)'k', 34, 3, 10, 1, (byte)'v']);
        var raw = TileBytes([
            .. Feature(1, [17, 2, 4, 4, 5]),
            .. Feature(2, [9, 128, 1, 7, 18, 6, 8, 1, 1]),
            .. Feature(3, [9, 0, 0, 26, 10, 0, 0, 10, 9, 0, 15])
        ]);
        using var zipped = new MemoryStream();
        using (var gzip = new GZipStream(zipped, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(raw);
        foreach (var input in new[] { raw, zipped.ToArray() })
        {
            var features = OpenFreeMapSource.DecodeTile(input).Layers["m"].Features;
            Check(features.Count == 3 && features.All(f => (string)f.Properties["k"] == "v"),
                "Vector property indexes resolve after feature parsing");
            Check(features[0].Parts.Count == 2 && features[0].Parts[1][0] == (3f, -1f),
                "Multi-point deltas continue across parts");
            Check(features[1].Parts.Single().SequenceEqual([(64f, -4f), (67f, 0f), (66f, -1f)]),
                "Multi-byte coordinates and signed line deltas decode directly");
            var ring = features[2].Parts.Single();
            Check(ring.Count == 5 && ring[0] == ring[^1] && VectorFeature.SignedArea(ring) == 25,
                "Polygon closure and winding remain intact");
        }

        // 10,000 one-step segments. The final float pairs need 80,008 bytes.
        // A packed uint scratch buffer would consume another 80,000+ bytes.
        var longLine = TileBytes(Feature(2, [9, 0, 0, 130, 241, 4, .. Enumerable.Repeat((byte)2, 20_000)]));
        var before = GC.GetAllocatedBytesForCurrentThread();
        var line = MvtReader.Read(longLine);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        var points = line.Layers["m"].Features.Single().Parts.Single();
        Check(line.DecodeBytes is >= 80_008 and < 130_000, "Cache weight includes decoded geometry");
        Check(points.Count == 10_001 && points[^1] == (10_000f, 10_000f) && allocated < 130_000,
            "A long vector line needs only its final point storage and small metadata");
        Console.WriteLine($"Vector decoder checks passed. 10,001 vertices allocated {allocated:N0} bytes.");
    }

    private static void CheckParsedTiles(bool mobile)
    {
        const long mib = 1024 * 1024;
        var cache = new OpenFreeMapSource.ParsedTiles(mobile);
        var size = 4 * mib;
        Task<VectorTile?> Fetch(string key) =>
            cache.Get(key, () => Task.FromResult<VectorTile?>(new() { DecodeBytes = size }));
        var first = Fetch("first");
        var second = Fetch("second");
        Check(first == Fetch("first"), "Recently used parents move to the front");
        Fetch("third");
        Check(first == Fetch("first") && second != Fetch("second"), "Dense tiles evict the least recent parent by cost");
        var pending = new TaskCompletionSource<VectorTile?>();
        cache.Get("busy", () => pending.Task);
        if (!mobile)
        {
            cache.SetViewport(6);
            Check(Fetch("first") != first, "Desktop chat drops unneeded fullscreen parents");
            size = mib;
            var one = Fetch("one");
            var two = Fetch("two");
            Check(two == Fetch("two") && one != Fetch("one"), "A small map releases excess vector geometry");
        }
        cache.SetViewport(0);
        Check(Fetch("busy") == pending.Task, "In-flight reads remain shared when maps close");
        pending.SetResult(new() { DecodeBytes = size });
        Check(Fetch("busy") != pending.Task && Fetch("first") != first, "Late decodes respect the idle limit");
        if (!mobile)
        {
            var tiny = cache.Get("tiny", () => Task.FromResult<VectorTile?>(new() { DecodeBytes = 1024 }));
            Check(tiny != Fetch("tiny"), "A hidden desktop map does not retain even small late decodes");
        }
        cache.SetViewport(24);
        var missing = cache.Get("retry", () => Task.FromResult<VectorTile?>(null));
        Check(Fetch("retry") != missing, "Missing tiles can be retried");
        var warm = Fetch("clear");
        cache.Clear();
        Check(Fetch("clear") != warm, "Clearing tiles also clears geometry");
    }

    private static void CheckDecodedTiles(bool mobile, int active, int idle)
    {
        const long mib = 1024 * 1024;
        var retired = new HashSet<object>();
        var cache = new TileService.DecodedTiles<object>(mobile,
            image => Check(retired.Add(image), "Retire each image only once"));
        Tile Key(int x) => new("Dark", "en", 11, x, 32);
        int inserted = 0;
        void Store(int x, int size = 512)
        {
            cache.Store(Key(x), new object(), size, size);
            inserted++;
        }
        var viewport = mobile ? 8 : 24;
        cache.Resize(0, viewport);
        for (int x = 0; x < 400; x++) Store(x);
        Check(cache.Count == active && cache.Bytes == active * mib &&
            retired.Count == 400 - active, "Panning limits decoded tile memory by pixel area");

        var oldest = Key(400 - active);
        var next = Key(401 - active);
        var retained = cache.Find(oldest);
        var fallback = cache.Find(next, touch: false);
        for (int x = 400; x < 404; x++) Store(x, 256);
        Check(retained != null && cache.Find(oldest) == retained && fallback != null &&
            retired.Contains(fallback) && cache.Find(next) == null && cache.Bytes == active * mib &&
            cache.Count == active + 3, "A true hit keeps its place, four small tiles replace a large one");

        cache.Resize(0, 112);
        for (int x = 404; x < 524; x++) Store(x);
        // Probe without promoting the oldest tile ahead of the compact map's working set.
        for (int i = 404; i < 524; i++)
            Check(cache.Find(Key(i), touch: false) != null, "Large visible maps fit without tile churn");
        Check(!cache.Resize(112, 0) && cache.Bytes == active * mib, "Shrinking keeps the other map warm");
        Check(!cache.Resize(viewport, 8) && cache.Bytes == (mobile ? 16 : 10) * mib,
            "Returning to a compact panel releases fullscreen tiles");
        for (int i = mobile ? 508 : 514; i < 524; i++)
            Check(cache.Find(Key(i), touch: false) != null, "The visible compact map and its pan margin remain decoded");
        Check(cache.Resize(8, 0) && cache.Bytes == idle * mib, "Last map releases idle tiles");
        Store(523);
        Check(cache.Bytes == idle * mib, "Replacing a tile does not count it twice");
        cache.Clear();
        Check(cache.Bytes == 0 && cache.Count == 0 && retired.Count == inserted, "Clearing releases all remaining images");
        Console.WriteLine($"Decoded tile checks passed (mobile={mobile}, active={active} MiB, idle={idle} MiB).");
    }

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
