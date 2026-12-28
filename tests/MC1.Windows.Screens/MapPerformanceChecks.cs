using MC1.Windows.Controls;
using MC1.Windows.Services;
using Tile = MC1.Windows.Services.TileService.TileKey;

internal static class MapPerformanceChecks
{
    public static void Run()
    {
        CheckDecodedTiles(false, 48, 12);
        CheckDecodedTiles(true, 16, 6);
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
        cache.Resize(0, 8);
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
        Check(cache.Count >= 120 && cache.Find(Key(404)) != null, "Large visible maps fit without tile churn");
        Check(!cache.Resize(112, 0) && cache.Bytes == active * mib, "Shrinking keeps the other map warm");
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
