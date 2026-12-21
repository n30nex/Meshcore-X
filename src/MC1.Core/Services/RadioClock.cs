using MeshCore;

namespace MC1.Core.Services;

/// <summary>Offsets are radio minus PC, in whole UTC seconds as reported by the companion.</summary>
public sealed record RadioClockResult(long InitialOffsetSeconds, long OffsetSeconds, bool WriteAccepted)
{
    public bool WithinTolerance => Math.Abs(OffsetSeconds) <= RadioClock.ToleranceSeconds;

    public string Message => OffsetSeconds switch
    {
        > RadioClock.ToleranceSeconds => L.F("Radio clock is {0} ahead. Normal sync can only move it forward.", AheadBy),
        < -RadioClock.ToleranceSeconds => L.F("The radio clock is still {0} s behind this PC after the update.", -OffsetSeconds),
        _ when WriteAccepted => L.F("Radio clock updated and verified. Offset from this PC is {0} s.", OffsetSeconds),
        _ => L.F("Radio clock already within tolerance. Offset from this PC is {0} s.", OffsetSeconds)
    };

    public string AheadBy => OffsetSeconds < 60 ? L.F("{0} s", Math.Max(0, OffsetSeconds)) :
        TimeSpan.FromSeconds(OffsetSeconds).ToString(
        OffsetSeconds >= 86400 ? @"d\d\ hh\h\ mm\m" : OffsetSeconds >= 3600 ? @"h\h\ mm\m\ ss\s" : @"m\m\ ss\s");
}

internal static class RadioClock
{
    internal const int ToleranceSeconds = 5;

    internal static Task<RadioClockResult> SyncAsync(MeshCoreSession session, bool automatic, CancellationToken ct) =>
        SyncAsync(session.GetTimeAsync, session.SetTimeAsync, () => DateTimeOffset.UtcNow, automatic, ct);

    internal static async Task<RadioClockResult> SyncAsync(
        Func<CancellationToken, Task<DateTimeOffset>> read,
        Func<DateTimeOffset, CancellationToken, Task> write,
        Func<DateTimeOffset> utcNow, bool automatic, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var device = await read(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var target = utcNow();
        var offset = device.ToUnixTimeSeconds() - target.ToUnixTimeSeconds();
        // Companion firmware rejects CMD_SET_DEVICE_TIME when the supplied epoch precedes its RTC.
        if (offset >= (automatic ? -ToleranceSeconds : 0))
            return new(offset, offset, false);

        try
        {
            await write(target, ct).ConfigureAwait(false);
        }
        catch (MeshCoreException ex) when (ex.FirmwareError == ErrorCode.IllegalArgument)
        {
            // The clock can advance between the two commands. Never retry a stale timestamp.
            var current = await ReadOffsetAsync().ConfigureAwait(false);
            if (current < -ToleranceSeconds) throw;
            return new(offset, current, false);
        }
        return new(offset, await ReadOffsetAsync().ConfigureAwait(false), true);

        async Task<long> ReadOffsetAsync()
        {
            ct.ThrowIfCancellationRequested();
            var current = await read(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return current.ToUnixTimeSeconds() - utcNow().ToUnixTimeSeconds();
        }
    }
}
