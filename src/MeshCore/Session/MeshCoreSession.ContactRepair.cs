namespace MeshCore;

public sealed partial class MeshCoreSession
{
    /// <summary>
    /// Corrects only the modification time of a future-dated contact on supported companions.
    /// The caller must check firmware support and obtain confirmation before calling. The radio
    /// has no conditional update, so re-read immediately before writing and verify afterwards.
    /// Cancellation is honored up to the write. Once submitted, finish verification without retry.
    /// </summary>
    public async Task<MeshContact> RepairContactTimestampAsync(MeshContact expected, DateTimeOffset replacement,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        RequireFullKey(expected.PublicKey, "repairContactTimestamp");
        expected = expected with { PublicKey = [.. expected.PublicKey], OutPath = [.. expected.OutPath] };
        var seconds = replacement.ToUnixTimeSeconds();
        void ValidateTime()
        {
            var now = DateTimeOffset.UtcNow;
            if (expected.LastModified <= now || expected.LastModified.ToUnixTimeSeconds() > uint.MaxValue ||
                seconds is < 1_577_836_800 or > uint.MaxValue || replacement > now || replacement >= expected.LastModified)
                throw new MeshCoreException(MeshCoreErrorKind.InvalidInput,
                    "Only a future modification time can be replaced with a valid past or current time.");
        }

        ValidateTime();
        return await WithSerialization(async () =>
        {
            ct.ThrowIfCancellationRequested();
            var fresh = await ReadContactFrameAsync(expected.PublicKey, ct).ConfigureAwait(false);
            var observed = fresh.Value;
            // MeshContact's generated equality compares arrays by reference, so compare both
            // arrays by content before using record equality for all the other fields.
            if (!observed.PublicKey.AsSpan().SequenceEqual(expected.PublicKey) ||
                !observed.OutPath.AsSpan().SequenceEqual(expected.OutPath) ||
                (observed with { PublicKey = expected.PublicKey, OutPath = expected.OutPath }) != expected)
                throw new MeshCoreException(MeshCoreErrorKind.InvalidResponse, "The contact changed since it was reviewed.");

            // v1.19.0 MyMesh::updateContactFromFrame forces name[31] to NUL. Four
            // 32-bit fields follow the name (advert, latitude, longitude, lastmod).
            if (fresh.Payload.Span[^17] != 0)
                throw new MeshCoreException(MeshCoreErrorKind.InvalidResponse, "Updating this contact would change its name.");
            var update = new ByteWriter((byte)CommandCode.UpdateContact)
                .Raw(fresh.Payload.Span[..^4]).U32((uint)seconds).ToArray();
            // Preserve the exact payload for readback even if a transport reuses the sent buffer.
            var proposed = update[1..];
            await SendAndMatchHoldingSerialization(update, OkOrDeviceError, null, CancellationToken.None,
                beforeSend: () =>
                {
                    ct.ThrowIfCancellationRequested();
                    ValidateTime();
                    Contacts.RequireFullRefresh();
                }).ConfigureAwait(false);

            var verified = await ReadContactFrameAsync(expected.PublicKey, CancellationToken.None).ConfigureAwait(false);
            if (!verified.Payload.Span.SequenceEqual(proposed) ||
                !verified.Value.PublicKey.AsSpan().SequenceEqual(expected.PublicKey) ||
                verified.Value.LastModified.ToUnixTimeSeconds() != seconds)
                throw new MeshCoreException(MeshCoreErrorKind.InvalidResponse, "The radio did not verify the exact contact update.");
            return verified.Value;
        }, ct).ConfigureAwait(false);
    }

    // Caller holds RequestSerializer across both reads and the single write. Never use
    // cached or re-encoded data as a fallback if a contact is missing or malformed.
    private Task<MeshEvent.Contact> ReadContactFrameAsync(byte[] key, CancellationToken ct) =>
        SendAndMatchHoldingSerialization(PacketBuilder.GetContactByKey(key), e => e switch
        {
            MeshEvent.Contact c when c.Payload.Length == PacketSize.Contact => Match<MeshEvent.Contact>.Ok(c),
            MeshEvent.Contact or MeshEvent.ParseFailure => Match<MeshEvent.Contact>.Fail(
                new MeshCoreException(MeshCoreErrorKind.InvalidResponse, "Expected an exact companion contact frame.")),
            MeshEvent.Error err => Match<MeshEvent.Contact>.Fail(MeshCoreException.Device(err.Code)),
            _ => Match<MeshEvent.Contact>.Skip,
        }, null, ct, drainOnCancel: true);
}
