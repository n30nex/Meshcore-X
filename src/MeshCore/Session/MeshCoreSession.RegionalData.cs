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
    public Task AddChannelIfEmptyAsync(ChannelInfo channel, CancellationToken ct = default, Action? beforeWrite = null) =>
        WithSerialization(async () =>
        {
            if (channel.Secret.Length != 16 || string.IsNullOrWhiteSpace(channel.Name) ||
                (await ReadSlotLocked(channel.Index, ct).ConfigureAwait(false)).IsConfigured)
                throw new InvalidOperationException("Channel unavailable. Refresh channels.");
            await SendAndMatchHoldingSerialization(PacketBuilder.SetChannel(channel.Index, channel.Name, channel.Secret),
                OkOrDeviceError, null, CancellationToken.None, beforeSend: () =>
                {
                    ct.ThrowIfCancellationRequested();
                    beforeWrite?.Invoke();
                }).ConfigureAwait(false);
            var actual = await ReadSlotLocked(channel.Index, CancellationToken.None).ConfigureAwait(false);
            if (actual.Name != channel.Name || !actual.Secret.SequenceEqual(channel.Secret))
                throw new InvalidOperationException("The new channel could not be verified.");
            return true;
        }, ct);

    private static void CheckPictureWrite(CancellationToken ct, Func<bool>? authorize)
    {
        ct.ThrowIfCancellationRequested();
        if (authorize?.Invoke() == false) throw new OperationCanceledException(ct);
        ct.ThrowIfCancellationRequested();
    }

    // Never touch the session scope for a direct (0-hop) binary packet.
    public Task SendNearbyDataAsync(ChannelInfo channel, ushort type, byte[] payload, CancellationToken ct = default,
        Func<bool>? authorize = null)
    {
        if (DeviceCapabilities is not { FirmwareVersion: >= 11 })
            throw new InvalidOperationException("Nearby pictures need companion protocol 11 or later.");
        var command = PacketBuilder.SendChannelData(channel.Index, type, payload, 0);
        return WithSerialization(async () =>
        {
            var actual = await ReadSlotLocked(channel.Index, ct).ConfigureAwait(false);
            if (actual.Name != channel.Name || !actual.Secret.SequenceEqual(channel.Secret))
                throw new InvalidOperationException("The channel changed. Refresh channels before sending.");
            return await SendAndMatchHoldingSerialization(command, OkOrDeviceError, null, CancellationToken.None,
                beforeSend: () => CheckPictureWrite(ct, authorize)).ConfigureAwait(false);
        }, ct);
    }

    /// <summary>Re-read the slot, apply a temporary region, send one binary flood and restore
    /// the companion default as one operation. A cancelled caller waits for any outstanding
    /// reply and the restore. No caller may consume one of this transaction's OKs.</summary>
    public Task SendRegionalDataAsync(ChannelInfo channel, FloodScope.Region region, ushort type, byte[] payload,
        CancellationToken ct = default, Func<bool>? authorize = null)
    {
        if (DeviceCapabilities is not { FirmwareVersion: >= 11 } || string.IsNullOrWhiteSpace(region.Name.TrimStart('#')))
            throw new InvalidOperationException("A regional binary send requires a region and companion protocol 11 or later.");
        var command = PacketBuilder.SendChannelData(channel.Index, type, payload, PacketBuilder.FloodPathSentinel);
        return SendRegionalFrameAsync(channel, region, command, ct, authorize);
    }

    public Task SendRegionalTextAsync(ChannelInfo channel, FloodScope.Region region, string text,
        CancellationToken ct = default, bool shortPacket = false, Func<bool>? authorize = null)
    {
        // Protocol 8 introduced temporary flood scopes. Only explicitly
        // selected S4 text frames work below the binary protocol threshold.
        if (DeviceCapabilities is not { } caps || caps.FirmwareVersion < (shortPacket ? 8 : 11) ||
            string.IsNullOrWhiteSpace(region.Name.TrimStart('#')) || text.Length == 0 ||
            text.Length > (shortPacket ? 80 : 100) || text.Any(c => c is < '!' or > '~'))
            throw new InvalidOperationException("Invalid scoped picture packet.");
        return SendRegionalFrameAsync(channel, region,
            PacketBuilder.SendChannelMessage(channel.Index, text, DateTimeOffset.UtcNow), ct, authorize);
    }

    public Task ClearTemporaryPictureSlotAsync(ChannelInfo channel, CancellationToken ct = default) =>
        WithSerialization(async () =>
        {
            var actual = await ReadSlotLocked(channel.Index, ct).ConfigureAwait(false);
            if (!actual.IsConfigured) return true;
            if (channel.Name != "SSTV temporary" || actual.Name != channel.Name || !actual.Secret.SequenceEqual(channel.Secret))
                throw new InvalidOperationException("Temporary slot changed. The radio was left alone.");
            await SendAndMatchHoldingSerialization(PacketBuilder.SetChannel(channel.Index, "", new byte[16]),
                OkOrDeviceError, null, CancellationToken.None, beforeSend: ct.ThrowIfCancellationRequested).ConfigureAwait(false);
            if ((await ReadSlotLocked(channel.Index, CancellationToken.None).ConfigureAwait(false)).IsConfigured)
                throw new InvalidOperationException("Could not clear the temporary channel.");
            return true;
        }, ct);

    private Task SendRegionalFrameAsync(ChannelInfo channel, FloodScope.Region region, byte[] command, CancellationToken ct,
        Func<bool>? authorize = null)
    {
        var scope = PacketBuilder.SetFloodScope(region.ScopeKey());
        return WithSerialization(async () =>
        {
            var actual = await ReadSlotLocked(channel.Index, ct).ConfigureAwait(false);
            if (channel.Name != actual.Name || !actual.Secret.SequenceEqual(channel.Secret))
                throw new InvalidOperationException("The channel changed. Refresh channels before sending.");
            ct.ThrowIfCancellationRequested();
            Task<bool> Ack(byte[] cmd) =>
                SendAndMatchHoldingSerialization(cmd, OkOrDeviceError, null, CancellationToken.None);
            bool applied = false, writing = false, uncertain = false;
            try
            {
                await Ack(scope).ConfigureAwait(false);
                applied = true;
                await SendAndMatchHoldingSerialization(command, OkOrDeviceError, null, CancellationToken.None,
                    beforeSend: () =>
                    {
                        CheckPictureWrite(ct, authorize);
                        writing = true;
                    }).ConfigureAwait(false);
                return true;
            }
            catch (MeshCoreException ex) when (ex.Kind == MeshCoreErrorKind.DeviceError) { throw; }
            catch
            {
                // A local veto after setting the scope only needs a reset. For
                // unconfirmed writes, a late OK could instead mask a failed reset.
                uncertain = !applied || writing;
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
