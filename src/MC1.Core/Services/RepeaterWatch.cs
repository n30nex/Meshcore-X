using MC1.Core.Models;

namespace MC1.Core.Services;

public sealed record RepeaterWatchPreference(string PublicKeyHex, bool AlertOnReturn);

/// <summary>One local reception. Signal bars only describe a recent reading at this radio.</summary>
public readonly record struct RepeaterSignal(long LastMs, double? Snr)
{
    public const long QuietMs = 30 * 60_000;

    public bool Quiet(long now) => LastMs > 0 && now - LastMs >= QuietMs;

    public int Bars(long now) => LastMs <= 0 || now < LastMs || Quiet(now) || Snr is not double snr || !double.IsFinite(snr)
        ? 0 : snr switch { >= 10 => 4, >= 3 => 3, >= -5 => 2, _ => 1 };

    public bool ReturnedAt(long receivedAt) => Quiet(receivedAt) && receivedAt > LastMs;
}

/// <summary>Only an actual radio timeout has null SNRs. HeardAt uses Unix seconds. StartedMs is the send time in milliseconds.</summary>
public sealed record RepeaterProbe(string RadioId, string PublicKeyHex, long HeardAt, double? ToRepeater, double? ToRadio)
{
    public long StartedMs { get; init; }
    public bool Replied => ToRepeater.HasValue;

    internal static RepeaterProbe FromTrace(string radio, string key, long startedMs, byte[] target, TraceRunResult trace)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!trace.Success)
        {
            if (trace.TimedOut) return new(radio, key, now, null, null) { StartedMs = startedMs };
            throw new InvalidOperationException(trace.Error ?? "Could not send a trace.");
        }

        // A one-hop trace carries the SNR at the repeater, then a final sample at our own radio.
        // A tag match alone cannot prove these samples describe the two requested directions.
        if (target.Length == 0 || trace.HashSize != target.Length || !trace.Path.AsSpan().SequenceEqual(target) ||
            trace.Hops is not [{ Hash: { } hash } relay, { Hash: null } local] ||
            !hash.AsSpan().SequenceEqual(target) || !double.IsFinite(relay.Snr) || !double.IsFinite(local.Snr))
            throw new InvalidOperationException("The reply did not match the direct path. Test stopped.");
        return new(radio, key, now, relay.Snr, local.Snr) { StartedMs = startedMs };
    }
}

public sealed partial class MeshApp
{
    public event Action<RepeaterProbe>? RepeaterProbeCompleted;
    private int _probeRunning;
    private long? _lastProbeTick;
    public const int ProbeSpacingSeconds = 15;

    internal static byte ProbeMode(RepeaterIndex index, string key, byte preferred, bool variableWidth)
    {
        if (index.Find(key) is null) throw new InvalidOperationException("Choose an available repeater.");
        // Trace hashes have widths 1, 2 or 4. A blocked station still counts towards a collision.
        var min = variableWidth ? Math.Max(1, (int)preferred) : preferred;
        for (var mode = min; mode <= (variableWidth ? 2 : preferred) && mode <= 2; mode++)
        {
            var prefix = key[..(2 << mode)];
            if (prefix.All(c => c == 'F') || prefix.All(c => c == '0')) continue;
            if (index.Stations.Values.Any(s => s.IsRepeater && s.Key != key && s.Key.StartsWith(prefix, StringComparison.Ordinal))) continue;
            return (byte)mode;
        }
        throw new InvalidOperationException("This radio cannot uniquely address that repeater.");
    }

    /// <summary>One explicitly requested direct trace. No discovery, retries or fallback flooding.</summary>
    public async Task<RepeaterProbe> RunRepeaterProbeAsync(string radioId, string publicKeyHex, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var session = Session;
        if (!IsReady || radioId != RadioId || session is null)
            throw new InvalidOperationException("Connect this radio before testing.");
        if (Interlocked.CompareExchange(ref _probeRunning, 1, 0) != 0)
            throw new InvalidOperationException("A test is already running.");
        try
        {
            var proposed = publicKeyHex.ToUpperInvariant();
            var index = await Task.Run(() => RepeaterIndex.Load(Db, radioId), ct).ConfigureAwait(false);
            var mode = ProbeMode(index, proposed, Capabilities?.PathHashMode ?? 0, Capabilities is { FirmwareVersion: >= 11 });
            var target = Convert.FromHexString(proposed[..(2 << mode)]);
            var tick = Environment.TickCount64;
            if (_lastProbeTick is long last && tick - last < ProbeSpacingSeconds * 1000)
                throw new InvalidOperationException($"Wait {Math.Ceiling(ProbeSpacingSeconds - (tick - last) / 1000d)} s before another test.");

            ct.ThrowIfCancellationRequested();
            if (!IsReady || RadioId != radioId || Session != session) throw new OperationCanceledException();
            _lastProbeTick = tick;
            var startedMs = Time.Now();
            var trace = await Tools.RunTraceOnSessionAsync(session, target, mode, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!IsReady || RadioId != radioId || Session != session) throw new OperationCanceledException();
            var result = RepeaterProbe.FromTrace(radioId, proposed, startedMs, target, trace);
            try { RepeaterProbeCompleted?.Invoke(result); }
            catch (Exception ex) { Log.Warn("Repeater watch", ex.Message); }
            return result;
        }
        finally { Volatile.Write(ref _probeRunning, 0); }
    }
}
