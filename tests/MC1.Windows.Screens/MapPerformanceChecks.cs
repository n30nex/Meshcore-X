using MC1.Windows.Controls;
using MC1.Windows.Services;
using Tile = MC1.Windows.Services.TileService.TileKey;

internal static class MapPerformanceChecks
{
    public static void Run()
    {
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

    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException(reason);
    }
}
