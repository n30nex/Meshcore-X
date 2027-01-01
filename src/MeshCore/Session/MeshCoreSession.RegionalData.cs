namespace MeshCore;

public sealed class ScopeRestoreException(Exception inner)
    : Exception("Radio scope could not be confirmed. Restart the companion before reconnecting.", inner);

public sealed partial class MeshCoreSession
{
    private Task<ChannelInfo> ReadSlotLocked(byte slot, CancellationToken ct) =>
        SendAndMatchHoldingSerialization(PacketBuilder.GetChannel(slot), e => e switch
        {
            MeshEvent.ChannelInfoEvent c when c.Info.Index == slot => Match<ChannelInfo>.Ok(c.Info),
            MeshEvent.Error err => Match<ChannelInfo>.Fail(MeshCoreException.Device(err.Code)),
            _ => Match<ChannelInfo>.Skip
        }, null, ct);

    // This operation only creates a previously empty channel. It cannot rename or replace one.
    public Task AddChannelIfEmptyAsync(ChannelInfo channel, CancellationToken ct = default) =>
        WithSerialization(async () =>
        {
            if (channel.Secret.Length != 16 || string.IsNullOrWhiteSpace(channel.Name) ||
                (await ReadSlotLocked(channel.Index, ct).ConfigureAwait(false)).IsConfigured)
                throw new InvalidOperationException("Channel unavailable. Refresh channels.");
            await SendAndMatchHoldingSerialization(PacketBuilder.SetChannel(channel.Index, channel.Name, channel.Secret),
                OkOrDeviceError, null, CancellationToken.None, beforeSend: ct.ThrowIfCancellationRequested).ConfigureAwait(false);
            var actual = await ReadSlotLocked(channel.Index, CancellationToken.None).ConfigureAwait(false);
            if (actual.Name != channel.Name || !actual.Secret.SequenceEqual(channel.Secret))
                throw new InvalidOperationException("The new channel could not be verified.");
            return true;
        }, ct);

    /// <summary>Re-read the slot, apply a temporary region, send one binary flood and restore
    /// the companion default as one operation. A cancelled caller waits for any outstanding
    /// reply and the restore. No caller may consume one of this transaction's OKs.</summary>
    public Task SendRegionalDataAsync(ChannelInfo channel, FloodScope.Region region, ushort type, byte[] payload,
        CancellationToken ct = default)
    {
        if (DeviceCapabilities is not { FirmwareVersion: >= 11 } || string.IsNullOrWhiteSpace(region.Name.TrimStart('#')))
            throw new InvalidOperationException("A regional binary send requires a region and companion protocol 11 or later.");
        var command = PacketBuilder.SendChannelData(channel.Index, type, payload, PacketBuilder.FloodPathSentinel);
        var scope = PacketBuilder.SetFloodScope(region.ScopeKey());
        return WithSerialization(async () =>
        {
            var actual = await ReadSlotLocked(channel.Index, ct).ConfigureAwait(false);
            if (channel.Name != actual.Name || !actual.Secret.SequenceEqual(channel.Secret))
                throw new InvalidOperationException("The channel changed. Refresh channels before sending.");
            ct.ThrowIfCancellationRequested();
            Task<bool> Ack(byte[] cmd) =>
                SendAndMatchHoldingSerialization(cmd, OkOrDeviceError, null, CancellationToken.None);
            bool applied = false, uncertain = false;
            try
            {
                await Ack(scope).ConfigureAwait(false);
                applied = true;
                ct.ThrowIfCancellationRequested();
                await Ack(command).ConfigureAwait(false);
                return true;
            }
            catch (MeshCoreException ex) when (ex.Kind == MeshCoreErrorKind.DeviceError) { throw; }
            catch (OperationCanceledException) when (ct.IsCancellationRequested && applied) { throw; }
            catch
            {
                // A late OK would be indistinguishable from a restore OK. Retire this session.
                uncertain = true;
                throw;
            }
            finally
            {
                if (applied || uncertain)
                {
                    try
                    {
                        await Ack([(byte)CommandCode.SetFloodScope, 0]).ConfigureAwait(false);
                        if (uncertain) throw new InvalidOperationException("Unconfirmed command.");
                    }
                    catch (Exception ex)
                    {
                        try { await StopAsync().ConfigureAwait(false); } catch { /* already closing */ }
                        throw new ScopeRestoreException(ex);
                    }
                }
            }
        }, ct);
    }
}
