namespace MC1.Windows.Controls;

/// <summary>Optional short radio blips timed to the arriving packet and its three branches.</summary>
public static class StartupSound
{
    private const int Rate = 44100;
    private static readonly Lazy<byte[]> s_wav = new(Render, LazyThreadSafetyMode.ExecutionAndPublication);

    public static byte[] Wav => s_wav.Value;
    public static double Seconds => StartupSplash.TotalDuration / 1000;

    private static byte[] Render()
    {
        var n = (int)(Seconds * Rate);
        var left = new float[n];
        var right = new float[n];
        Thump(left, right, .105, 110, 65, .12, .08);
        Blip(left, right, .26, 659.25, .11, 0);
        Blip(left, right, .43, 988, .07, -.32);
        Blip(left, right, .50, 988, .045, .32);
        return Encode(Master(left, right));
    }

    /// <summary>A soft retro note: a sine with a little square (odd harmonics) on top, quick to decay.</summary>
    private static void Blip(float[] l, float[] r, double at, double freq, double amp, double pan)
    {
        var len = (int)(0.22 * Rate);
        var i0 = (int)(at * Rate);
        for (var j = 0; j < len; j++)
        {
            var t = (double)j / Rate;
            var w = 2 * Math.PI * freq * t;
            var square = Math.Sin(w) + Math.Sin(3 * w) / 3 + Math.Sin(5 * w) / 5 + Math.Sin(7 * w) / 7;
            var tone = 0.55 * Math.Sin(w) + 0.45 * square * 0.8;
            var env = Math.Min(1, t / 0.003) * Math.Exp(-t / 0.055);
            Add(l, r, i0 + j, tone * env * amp, pan);
        }
    }

    /// <summary>A low "power on" thump: a sine sliding down in pitch.</summary>
    private static void Thump(float[] l, float[] r, double at, double from, double to, double amp, double decay)
    {
        var len = (int)(decay * 5 * Rate);
        var i0 = (int)(at * Rate);
        double phase = 0;
        for (var j = 0; j < len; j++)
        {
            var t = (double)j / Rate;
            var f = to + (from - to) * Math.Exp(-t / 0.06);
            phase += 2 * Math.PI * f / Rate;
            var env = Math.Min(1, t / 0.006) * Math.Exp(-t / decay);
            Add(l, r, i0 + j, Math.Sin(phase) * env * amp, 0);
        }
    }

    private static void Add(float[] l, float[] r, int i, double v, double pan)
    {
        if (i < 0 || i >= l.Length) return;
        var a = (pan + 1) * Math.PI / 4; // equal-power pan
        l[i] += (float)(v * Math.Cos(a) * 1.41);
        r[i] += (float)(v * Math.Sin(a) * 1.41);
    }

    private static (float[] L, float[] R) Master(float[] l, float[] r)
    {
        var peak = 1e-6f;
        for (var i = 0; i < l.Length; i++) peak = Math.Max(peak, Math.Max(Math.Abs(l[i]), Math.Abs(r[i])));
        const double drive = 2.2;
        var norm = Math.Tanh(drive);
        for (var i = 0; i < l.Length; i++)
        {
            l[i] = (float)(Math.Tanh(drive * l[i] / peak) / norm);
            r[i] = (float)(Math.Tanh(drive * r[i] / peak) / norm);
        }
        var gain = 0.28f;
        var fade = (int)(0.25 * Rate);
        for (var i = 0; i < l.Length; i++)
        {
            var g = gain * (i > l.Length - fade ? (float)(l.Length - i) / fade : 1);
            l[i] *= g;
            r[i] *= g;
        }
        return (l, r);
    }

    private static byte[] Encode((float[] L, float[] R) s)
    {
        var frames = s.L.Length;
        var data = frames * 4;
        using var ms = new MemoryStream(44 + data);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + data);
        w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);          // PCM
        w.Write((short)2);          // stereo
        w.Write(Rate);
        w.Write(Rate * 4);          // bytes per second
        w.Write((short)4);          // block align
        w.Write((short)16);         // bits per sample
        w.Write("data"u8.ToArray());
        w.Write(data);
        for (var i = 0; i < frames; i++)
        {
            w.Write((short)Math.Clamp(Math.Round(s.L[i] * 32767), -32768, 32767));
            w.Write((short)Math.Clamp(Math.Round(s.R[i] * 32767), -32768, 32767));
        }
        w.Flush();
        return ms.ToArray();
    }
}
