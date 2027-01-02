using System.Security.Cryptography;
using MC1.Core.Models;
using MC1.Core.Utilities;
using MeshCore;

namespace MC1.Core.Services;

public sealed partial class SstvService
{
    // A single write permit, separate from the fingerprints used to keep
    // temporary channels out of chat. Never persist either across app restarts.
    private const string TemporarySlotName = "SSTV temporary";
    private readonly object _slotGate = new();
    private readonly Dictionary<(string Owner, byte Index), byte[]> _slotDigests = [];
    private readonly HashSet<(string Owner, byte Index)> _occupied = [];
    private BorrowedSlot? _borrowed;

    private sealed class BorrowedSlot(MeshCoreSession source, RadioRecord owner, byte index, byte[] digest)
    {
        public readonly WeakReference<MeshCoreSession> Source = new(source);
        public readonly WeakReference<RadioRecord> Original = new(owner);
        public readonly string Owner = owner.Id;
        public readonly byte Index = index;
        public readonly byte[] Digest = digest;
        public CancellationToken Recovery;
        public long ArmedAt;
    }

    private bool SameCompanion(MeshCoreSession session, string? owner) =>
        owner != null && session == app.Session && session.IsRunning && session.Transport.IsConnected &&
        app.RadioId == owner && session.SelfInfo?.PublicKey is { Length: 32 } key && key.ToHex() == owner;

    // Only called after CMD31 proved the slot empty, under the radio's
    // serializer, immediately before CMD32. A failed read-back may still
    // leave this application-created slot on the radio.
    private BorrowedSlot Borrow(MeshCoreSession session, string? owner, ChannelInfo target)
    {
        if (!SameCompanion(session, owner) || app.Radio is not { } record || app.Messages.ScreenLocked ||
            target.Index == 0 || target.Name != TemporarySlotName || target.Secret.Length != 16 ||
            app.PendingConfig.ProtectsChannel(record.Id, target.Index))
            throw new InvalidOperationException(L.T("Choose a different session."));
        var lease = new BorrowedSlot(session, record, target.Index, SHA256.HashData(target.Secret));
        lock (_slotGate)
        {
            var key = (lease.Owner, lease.Index);
            _slotDigests[key] = lease.Digest;
            _occupied.Add(key);
            return _borrowed = lease;
        }
    }

    private void EndBorrow(BorrowedSlot lease, bool confirmed)
    {
        lock (_slotGate)
        {
            if (_borrowed != lease) return;
            _borrowed = null;
            if (confirmed) _occupied.Remove((lease.Owner, lease.Index));
        }
    }

    // Only the automatic recovery of this exact lost connection can spend
    // the permit. A normal login, a startup retry and a manual sync cannot.
    internal void ArmBorrowedSlotRecovery(string? owner, CancellationToken recovery)
    {
        lock (_slotGate)
        {
            if (_borrowed is not { } slot || slot.Owner != owner || slot.Recovery.CanBeCanceled ||
                !recovery.CanBeCanceled || recovery.IsCancellationRequested || app.Session != null ||
                !slot.Original.TryGetTarget(out var original) || original != app.Radio ||
                !slot.Source.TryGetTarget(out var old) || old.IsRunning) return;
            slot.ArmedAt = Environment.TickCount64;
            slot.Recovery = recovery;
        }
    }

    internal static TimeSpan BorrowedSlotTimeout(long elapsedMs) =>
        elapsedMs is < 0 or >= 1_200_000 ? TimeSpan.Zero :
        TimeSpan.FromMilliseconds(Math.Min(12_000, 1_200_000 - elapsedMs));

    internal async Task<byte?> RecoverBorrowedSlotAsync(MeshCoreSession session, string owner,
        IReadOnlyList<ChannelInfo> channels, CancellationToken ct)
    {
        BorrowedSlot slot;
        lock (_slotGate)
        {
            if (_borrowed is not { } candidate || !app.IsInitialSyncRunning || app.Status != LinkStatus.Syncing ||
                app.Session != session || (candidate.Source.TryGetTarget(out var prior) && prior == session)) return null;
            // Consume on the first new connection's initial scan, even if
            // verification fails or a response to the clear command is lost.
            _borrowed = null;
            if (candidate.Owner != owner || !ct.CanBeCanceled || ct != candidate.Recovery) return null;
            slot = candidate;
        }

        const string warning = "Check the SSTV temporary slot on your radio. Cleanup was not confirmed.";
        try
        {
            ct.ThrowIfCancellationRequested();
            int max = app.Capabilities?.MaxChannels ?? 0;
            var timeout = BorrowedSlotTimeout(Environment.TickCount64 - slot.ArmedAt);
            if (timeout == TimeSpan.Zero || !SameCompanion(session, owner) || max <= slot.Index ||
                channels.Count != max || channels.Any(c => c.Index >= max) ||
                channels.Select(c => c.Index).Distinct().Count() != max ||
                app.PendingConfig.ProtectsChannel(owner, slot.Index))
                throw new InvalidOperationException();
            var actual = channels.Single(c => c.Index == slot.Index);
            if (!actual.IsConfigured) return null;
            if (actual.Name != TemporarySlotName || !Matches(actual, slot.Digest) ||
                channels.Any(c => c.Index != slot.Index && Matches(c, slot.Digest)))
                throw new InvalidOperationException();

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stop.CancelAfter(timeout);
            // Re-reads under the command lock, requires the exact name and key
            // again, then confirms the now-empty slot. Never replay the exchange.
            await session.ClearTemporaryPictureSlotAsync(actual, stop.Token).ConfigureAwait(false);
            return slot.Index;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            app.Log.Warn("SSTV", warning);
            return null;
        }
    }

    private static bool Matches(ChannelInfo channel, byte[] digest) =>
        channel.Secret.Length == 16 && CryptographicOperations.FixedTimeEquals(digest, SHA256.HashData(channel.Secret));

    internal bool ObserveBorrowedSlot(string owner, ChannelInfo info)
    {
        lock (_slotGate)
        {
            var key = (owner, info.Index);
            if (info.IsConfigured && _slotDigests.Count != 0)
            {
                // A moved or renamed temporary key remains hidden, but
                // never grants permission to clear the changed channel.
                var digest = SHA256.HashData(info.Secret);
                if (_slotDigests.Any(p => p.Key.Owner == owner && CryptographicOperations.FixedTimeEquals(p.Value, digest)))
                {
                    _slotDigests[key] = digest;
                    _occupied.Add(key);
                    return true;
                }
            }
            _occupied.Remove(key);
            return false;
        }
    }

    internal bool PictureSlotOccupied(string owner, byte index)
    {
        lock (_slotGate) return _occupied.Contains((owner, index)) ||
            (_borrowed is { } slot && slot.Owner == owner && slot.Index == index);
    }
}
