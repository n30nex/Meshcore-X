using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MC1.Windows.Services;

/// <summary>Short, gently enveloped field tones. The survey owns opt-in and rate limits.</summary>
public static class FieldChime
{
    private const int SampleRate = 24000;
    private static int _playing;
    public static Action<byte[], int>? PlayMobilePcm { get; set; }

    internal static double Pitch(double snr) => 330 * Math.Pow(2, Math.Clamp((snr + 20) / 35, 0, 1) * 1.75);

    public static void Play(double snr)
    {
        if (!double.IsFinite(snr) || Interlocked.Exchange(ref _playing, 1) != 0) return;
        _ = Task.Run(() =>
        {
            try
            {
                byte[] wav = Tone(snr);
                if (OperatingSystem.IsAndroid()) PlayMobilePcm?.Invoke(wav[44..], SampleRate);
                else if (OperatingSystem.IsWindows()) PlaySound(wav, IntPtr.Zero, 0x0004 | 0x0002 | 0x0010);
                else PlayUnix(wav);
            }
            catch (Exception) { /* An unavailable audio output must not stop a field survey. */ }
            finally { Volatile.Write(ref _playing, 0); }
        });
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    private static extern bool PlaySound(byte[] sound, IntPtr module, uint flags);

    internal static byte[] Tone(double snr)
    {
        const int samples = SampleRate * 110 / 1000;
        using var output = new MemoryStream(44 + samples * 2);
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(36 + samples * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(samples * 2);
        double step = 2 * Math.PI * Pitch(snr) / SampleRate;
        for (int i = 0; i < samples; i++)
        {
            double edge = Math.Sin(Math.PI * i / (samples - 1));
            writer.Write((short)(8200 * edge * edge * Math.Sin(step * i)));
        }
        return output.ToArray();
    }

    private static void PlayUnix(byte[] wav)
    {
        string[] players = OperatingSystem.IsMacOS()
            ? ["/usr/bin/afplay"] : ["/usr/bin/paplay", "/usr/bin/pw-play", "/usr/bin/aplay"];
        string path = Path.Combine(Path.GetTempPath(), "xcan-" + Guid.NewGuid().ToString("N") + ".wav");
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write)) file.Write(wav);
        try
        {
            foreach (var player in players)
            {
                if (!File.Exists(player)) continue;
                var start = new ProcessStartInfo(player) { UseShellExecute = false, CreateNoWindow = true };
                start.ArgumentList.Add(path);
                using var process = Process.Start(start);
                if (process == null) continue;
                if (!process.WaitForExit(2000)) { process.Kill(); break; }
                if (process.ExitCode == 0) break;
            }
        }
        finally { File.Delete(path); }
    }
}
