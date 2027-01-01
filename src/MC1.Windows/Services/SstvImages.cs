using MC1.Core.Sstv;
using SkiaSharp;

namespace MC1.Windows.Services;

internal static class SstvImages
{
    // Decode in a worker. Only the fitted output is retained. A new raster strips
    // location metadata and the preview uses exactly the bytes sent over the air.
    public static SstvImage[] Prepare(string path)
    {
        using var source = File.OpenRead(path);
        if (source.Length is <= 0 or > 24 * 1024 * 1024)
            throw new InvalidDataException(L.T("Choose a picture under 24 MB."));
        using var codec = SKCodec.Create(source);
        if (codec == null || codec.Info.Width is < 1 or > 12000 || codec.Info.Height is < 1 or > 12000 ||
            (long)codec.Info.Width * codec.Info.Height > 50_000_000 || codec.FrameCount > 1)
            throw new InvalidDataException(L.T("Choose a still JPG, PNG or WebP picture."));
        var origin = codec.EncodedOrigin;
        var size = codec.GetScaledDimensions(Math.Min(1f, 1024f / Math.Max(codec.Info.Width, codec.Info.Height)));
        if ((long)size.Width * size.Height > 20_000_000)
            throw new InvalidDataException(L.T("Choose a smaller picture."));
        using var input = SKBitmap.Decode(codec, new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
            ?? throw new InvalidDataException(L.T("Could not decode this picture."));
        bool turn = (int)origin >= 5;
        int w = turn ? input.Height : input.Width, h = turn ? input.Width : input.Height;
        int longest = Math.Max(w, h);
        var choices = new SstvImage[4];
        int index = 3;
        for (int edge = Math.Min(320, longest); edge > 0; edge = (int)(edge * 0.78))
        {
            int width = Math.Max(1, w * edge / longest), height = Math.Max(1, h * edge / longest);
            using var target = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using (var canvas = new SKCanvas(target))
            {
                canvas.Clear(SKColors.Black);
                canvas.Translate(width / 2f, height / 2f);
                canvas.Scale(width / (float)w, height / (float)h);
                // EXIF orientation, including mirrored camera previews.
                canvas.RotateDegrees((int)origin switch { 3 or 4 => 180, 6 or 7 => 90, 5 or 8 => -90, _ => 0 });
                if ((int)origin is 2 or 4 or 5 or 7) canvas.Scale(-1, 1);
                using var sampling = new SKPaint { FilterQuality = SKFilterQuality.Medium };
                canvas.DrawBitmap(input, -input.Width / 2f, -input.Height / 2f, sampling);
            }
            using var image = SKImage.FromBitmap(target);
            foreach (var quality in new[] { 82, 58, 38, 21 })
            {
                using var encoded = image.Encode(SKEncodedImageFormat.Webp, quality)
                    ?? throw new InvalidDataException(L.T("WebP encoding unavailable."));
                if (encoded.Size > (512 << index)) continue;
                var bytes = encoded.ToArray();
                if (!SstvWire.ValidImage(bytes, width, height)) continue;
                var candidate = new SstvImage(bytes, width, height);
                do { choices[index--] = candidate; }
                while (index >= 0 && bytes.Length <= (512 << index));
                if (index < 0) return choices;
            }
            if (edge <= 16) break;
        }
        throw new InvalidDataException(L.T("Choose a smaller picture."));
    }
}
