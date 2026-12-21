namespace MeshCore;

// Digitaino Wio L1 custom firmware. No probing or writes during normal connection.
public sealed partial class MeshCoreSession
{
    public async Task<byte[]> ReadAlertRulesAsync(CancellationToken ct = default)
    {
        var slots = await SendAndWaitWithErrorAsync([0x46], e => e as MeshEvent.DeviceRuleSlots,
            TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        if (slots.Ids.Count(id => id == 1) != 1) throw new NotSupportedException("Radio alert sync is unavailable.");
        var value = await SendAndWaitWithErrorAsync([0x44, 1],
            e => e is MeshEvent.DeviceRuleValue { Id: 1 } v ? v : null, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false);
        return value.Data;
    }

    public async Task WriteAlertRulesAsync(byte[] data, byte[] expected, CancellationToken ct = default)
    {
        if (data.Length is < 4 or > 148 || data[0] != 1) throw new ArgumentException("Invalid alert rules.");
        if (!(await ReadAlertRulesAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(expected))
            throw new InvalidOperationException("Radio alerts changed. Check again before syncing.");
        await SendSimpleCommandAsync([0x45, 1, (byte)data.Length, 0, .. data], ct).ConfigureAwait(false);
        if (!(await ReadAlertRulesAsync(ct).ConfigureAwait(false)).AsSpan().SequenceEqual(data))
            throw new InvalidOperationException("Radio did not confirm the new rules. Check its alerts.");
    }
}
