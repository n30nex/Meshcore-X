using Android.Media;

namespace Xcan.Mobile;

internal static class AndroidFieldChime
{
    // Called on the field sound worker. Use the media stream and honour system volume.
    internal static void Play(byte[] pcm, int rate)
    {
        using var attributes = new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Media)!
            .SetContentType(AudioContentType.Sonification)!
            .Build();
        using var format = new AudioFormat.Builder()
            .SetSampleRate(rate)!
            .SetChannelMask(ChannelOut.Mono)!
            .SetEncoding(Android.Media.Encoding.Pcm16bit)!
            .Build();
        if (attributes == null || format == null) return;
        using var track = new AudioTrack.Builder()
            .SetAudioAttributes(attributes)!
            .SetAudioFormat(format)!
            .SetBufferSizeInBytes(pcm.Length)!
            .SetTransferMode(AudioTrackMode.Static)!
            .Build();
        if (track == null || track.Write(pcm, 0, pcm.Length) != pcm.Length) return;
        track.Play();
        Thread.Sleep(40 + pcm.Length * 500 / rate);
        track.Stop();
        track.Release();
    }
}
