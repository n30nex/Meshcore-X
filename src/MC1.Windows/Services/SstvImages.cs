using MC1.Core.Sstv;
using SkiaSharp;

namespace MC1.Windows.Services;

internal static class SstvImages
{
    // Build the public lead-in from the exact cropped and annotated WebP.
    // A tiny image can travel as-is. Larger images get a one/two-frame
    // miniature, so loss of the preview never prevents full reception.
    internal static SstvImage? Thumbnail(SstvImage image)
    {
        if (image.Bytes.Length <= 216 && image.Width <= 256 && image.Height <= 256) return image;
        using var source = SKBitmap.Decode(image.Bytes);
        if (source == null) return null;
        int longest = Math.Max(source.Width, source.Height);
        foreach (int edge in new[] { 52, 36, 24, 16, 10 })
        {
            int w = Math.Max(1, source.Width * Math.Min(edge, longest) / longest);
            int h = Math.Max(1, source.Height * Math.Min(edge, longest) / longest);
            using var scaled = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
            using (var canvas = new SKCanvas(scaled))
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium })
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(source, new SKRect(0, 0, w, h), paint);
            }
            using var bitmap = SKImage.FromBitmap(scaled);
            foreach (int quality in new[] {38, 18})
            {
                using var encoded = bitmap.Encode(SKEncodedImageFormat.Webp, quality);
                if (encoded == null || encoded.Size > 216) continue;
                var bytes = encoded.ToArray();
                if (SstvWire.ValidImage(bytes, w, h)) return new(bytes, w, h);
            }
        }
        return null;
    }

    internal static byte[] FileBytes(SstvImage image)
    {
        if (!image.IsPalette) return image.Bytes;
        if (image is not { Width: 16, Height: 10, Bytes.Length: 48 }) throw new InvalidDataException();
        // Mesh SSTV 95 test card: four RGB565 entries + 160 packed indices.
        var colours = new SKColor[4];
        for (int i = 0; i < colours.Length; i++)
        {
            int v = (image.Bytes[2 * i] << 8) | image.Bytes[2 * i + 1];
            colours[i] = new SKColor((byte)(((v >> 11) * 255 + 15) / 31),
                (byte)((((v >> 5) & 63) * 255 + 31) / 63), (byte)(((v & 31) * 255 + 15) / 31));
        }
        using var bitmap = new SKBitmap(16, 10);
        for (int i = 0; i < 160; i++)
            bitmap.SetPixel(i % 16, i / 16, colours[(image.Bytes[8 + i / 4] >> (6 - 2 * (i % 4))) & 3]);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }

    // Use an in-memory original only while editing. Re-encoding drops location metadata.
    public const int ImportLimit = 24 * 1024 * 1024;
    public static SstvImage[] Prepare(string path) => Prepare(Read(File.OpenRead(path)));

    public static byte[] Read(Stream stream)
    {
        using (stream)
        using (var target = new MemoryStream())
        {
            var block = new byte[64 * 1024];
            int n;
            while ((n = stream.Read(block)) > 0)
            {
                if (target.Length + n > ImportLimit) throw new InvalidDataException(L.T("Choose a picture under 24 MB."));
                target.Write(block, 0, n);
            }
            return target.ToArray();
        }
    }

    public static SstvImage[] Prepare(byte[] data, int crop = 0, double anchor = 50, string? text = null)
    {
        if (data.Length is <= 0 or > ImportLimit) throw new InvalidDataException(L.T("Choose a picture under 24 MB."));
        using var source = new MemoryStream(data, writable: false);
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
        int originalW = w, originalH = h;
        double ratio = crop switch { 1 => 1, 2 => 16d/9, 3 => 4d/5, _ => w / (double)h };
        if (w > h * ratio) w = Math.Max(1, (int)Math.Round(h * ratio));
        else h = Math.Max(1, (int)Math.Round(w / ratio));
        float focus = (float)Math.Clamp(anchor / 100, 0, 1);
        var label = (text ?? "").Trim();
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
                canvas.Translate((originalW - w) * (0.5f - focus), (originalH - h) * (0.5f - focus));
                canvas.RotateDegrees((int)origin switch { 3 or 4 => 180, 6 or 7 => 90, 5 or 8 => -90, _ => 0 });
                if ((int)origin is 2 or 4 or 5 or 7) canvas.Scale(-1, 1);
                using var sampling = new SKPaint { FilterQuality = SKFilterQuality.Medium };
                canvas.DrawBitmap(input, -input.Width / 2f, -input.Height / 2f, sampling);
                if (label.Length > 0)
                {
                    canvas.ResetMatrix();
                    using var paint = new SKPaint
                    {
                        IsAntialias = true, Color = new SKColor(0, 0, 0, 215),
                        TextSize = height * .16f, TextAlign = SKTextAlign.Center, FakeBoldText = true
                    };
                    paint.TextSize *= Math.Min(1, width * .94f / Math.Max(1, paint.MeasureText(label)));
                    var band = Math.Min(height, paint.TextSize * 1.42f);
                    canvas.DrawRect(0, height - band, width, band, paint);
                    paint.Color = SKColors.White;
                    canvas.DrawText(label, width / 2f, height - band * .27f, paint);
                }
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
