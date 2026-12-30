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
    internal const int SmallLeadSeconds = 60;

    internal static Task<RadioClockResult> SyncAsync(MeshCoreSession session, bool automatic, CancellationToken ct) =>
        SyncAsync(session.GetTimeAsync, session.SetTimeAsync, () => DateTimeOffset.UtcNow, automatic, ct);

    // A whole-second reading taken on the edge of two ticks can turn a five-second
    // offset into a restart warning. Confirm borderline readings without writing.
    internal static async Task<(long Initial, long Offset, DateTimeOffset At)> MeasureAsync(
        Func<CancellationToken, Task<DateTimeOffset>> read, Func<DateTimeOffset> utcNow, CancellationToken ct)
    {
        async Task<(long Offset, DateTimeOffset At)> SampleAsync()
        {
            ct.ThrowIfCancellationRequested();
            var device = await read(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var at = utcNow();
            return (device.ToUnixTimeSeconds() - at.ToUnixTimeSeconds(), at);
        }

        var (first, at) = await SampleAsync().ConfigureAwait(false);
        if (first < ToleranceSeconds || first > ToleranceSeconds + 1) return (first, first, at);

        var (second, _) = await SampleAsync().ConfigureAwait(false);
        var (third, last) = await SampleAsync().ConfigureAwait(false);
        var median = Math.Clamp(third, Math.Min(first, second), Math.Max(first, second));
        return (first, median, last);
    }

    internal static async Task<RadioClockResult> SyncAsync(
        Func<CancellationToken, Task<DateTimeOffset>> read,
        Func<DateTimeOffset, CancellationToken, Task> write,
        Func<DateTimeOffset> utcNow, bool automatic, CancellationToken ct = default)
    {
        var (initial, offset, target) = await MeasureAsync(read, utcNow, ct).ConfigureAwait(false);
        // A surprising change while sampling an ahead clock must never trigger a write.
        if (initial >= (automatic ? -ToleranceSeconds : 0))
            return new(initial, offset, false);

        try
        {
            await write(target, ct).ConfigureAwait(false);
        }
        catch (MeshCoreException ex) when (ex.FirmwareError == ErrorCode.IllegalArgument)
        {
            // The clock can advance between the two commands. Never retry a stale timestamp.
            var (_, current, _) = await MeasureAsync(read, utcNow, ct).ConfigureAwait(false);
            if (current < -ToleranceSeconds) throw;
            return new(offset, current, false);
        }
        var (_, verified, _) = await MeasureAsync(read, utcNow, ct).ConfigureAwait(false);
        return new(initial, verified, true);
    }
}
