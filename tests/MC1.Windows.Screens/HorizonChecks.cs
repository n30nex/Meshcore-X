using MC1.Windows.Controls;
using SkiaSharp;

internal static class HorizonChecks
{
    public static void Run()
    {
        using var bitmap = new SKBitmap(1280, 820, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        using var cache = new CanadaverseHorizon.SkyCache();
        bool Draw(float time, bool dark = true, int width = 1280)
        {
            canvas.Clear(SKColors.Transparent);
            return cache.Draw(canvas, width, 820, time, dark);
        }

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        Check(CanadaverseHorizon.FrameInterval(false, true).TotalMilliseconds >= 190 &&
              CanadaverseHorizon.FrameInterval(false, false) < CanadaverseHorizon.FrameInterval(false, true),
              "Desktop scenery must settle to its low-power cadence");
        Check(CanadaverseHorizon.FrameInterval(true, false) == CanadaverseHorizon.FrameInterval(false, false) &&
              CanadaverseHorizon.FrameInterval(true, true).TotalMilliseconds == 250,
              "Phone keeps the opening animation then settles to four background frames per second");
        Check(CanadaverseHorizon.FrameInterval(false, true, true) > CanadaverseHorizon.FrameInterval(false, true) &&
              CanadaverseHorizon.FrameInterval(true, true, true).TotalMilliseconds == 500,
              "Both platforms slow the background while reading messages");
        Check(!CanadaverseHorizon.ShouldRest(false, 999, 1000) &&
              CanadaverseHorizon.ShouldRest(false, 1000, 1000) &&
              !CanadaverseHorizon.ShouldRest(true, 1001, 1000),
              "A desktop left idle must settle without stopping phone animation");
        Check(!Draw(0, width: 0), "Empty bounds must skip rasterization");
        Check(Draw(2), "The first visible frame needs a particle layer");
        var first = bitmap.GetPixelSpan().ToArray();
        Check(first.Any(p => p != 0), "The horizon layer must be visible");
        for (int i = 0; i < 8; i++)
            Check(!Draw(2), "An unrelated repaint regenerated the particles");
        Check(bitmap.GetPixelSpan().SequenceEqual(first), "A cached frame must be identical");
        Check(cache.HasScratch, "Animation can reuse its background");
        cache.SetResting(true);
        Check(!cache.HasScratch && !Draw(2) && bitmap.GetPixelSpan().SequenceEqual(first),
              "Rest drops scratch storage while keeping the exact final frame");
        Check(Draw(2.5f) && !cache.HasScratch, "Late paints cannot pin scratch pixels");
        cache.SetResting(false);
        Check(CanadaverseHorizon.RestDelay(true) < CanadaverseHorizon.RestDelay(false) &&
              CanadaverseHorizon.FrameInterval(false, false, true) == CanadaverseHorizon.FrameInterval(false, true, true),
              "Chats skip the startup burst and rest sooner");
        Check(Draw(3) && !bitmap.GetPixelSpan().SequenceEqual(first), "Motion must advance the layer");
        Check(Draw(2, dark: false) && !bitmap.GetPixelSpan().SequenceEqual(first), "Theme change must refresh the layer");
        Check(Draw(2, dark: false, width: 520) && !Draw(2, dark: false, width: 520), "Narrow cache did not settle");
        canvas.Save();
        canvas.Scale(2);
        Check(Draw(2, dark: false, width: 520), "Display scale change must invalidate the layer");
        canvas.Restore();
        Check(Draw(2) && bitmap.GetPixelSpan().SequenceEqual(first), "Returning to the desktop should reproduce the scene");
        cache.Dispose();
        Check(!Draw(4), "A late compositor command must not resurrect a retired layer");
        using var reopened = new CanadaverseHorizon.SkyCache();
        Check(reopened.Draw(canvas, 1280, 820, 2, true), "A new window must own a fresh layer");
        Console.WriteLine("Horizon checks passed. Repaints reuse identical pixels, motion and display changes refresh the scene.");
    }
}
