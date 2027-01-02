using Dapper;
using MC1.Core.Models;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Core.Data;

public sealed partial class AppDatabase
{
    public BeaconChatLocal? GetBeaconChatLocal(MessageRecord message, Dictionary<string, BeaconQueuedMessage>? queued = null,
        string? expectedChannelId = null, CancellationToken ct = default) =>
        message.ChannelIndex is { } idx && message.ContactId is null
            ? GetBeaconChatIndex(message.RadioId, idx, [message], ct, queued: queued, expectedChannelId: expectedChannelId).GetValueOrDefault(message.Id)
            : null;

    /// <summary>Return uniquely identified Public and standard hashtag packets from the RX log.</summary>
    public IReadOnlyDictionary<string, BeaconChatLocal> GetBeaconChatIndex(
        string radioId, int channelIndex, IEnumerable<MessageRecord> messages, CancellationToken ct = default,
        Dictionary<string, BeaconQueuedMessage>? queued = null, string? expectedChannelId = null)
    {
        ct.ThrowIfCancellationRequested();
        queued?.Clear();
        var result = new Dictionary<string, BeaconChatLocal>();
        if (string.IsNullOrWhiteSpace(radioId) || channelIndex is < 0 or > byte.MaxValue) return result;

        var eligible = messages.Where(m => m.RadioId == radioId && m.ChannelIndex == channelIndex &&
            m.ContactId is null && !string.IsNullOrWhiteSpace(m.SenderName) &&
            (m.SenderTimestamp ?? m.Timestamp) is >= 0 and <= uint.MaxValue);

        using var c = Open();
        var channel = c.QuerySingleOrDefault<ChannelRecord>(
            "SELECT Id, RadioId, Idx, Name, Secret FROM Channels WHERE RadioId = @radioId AND Idx = @channelIndex",
            new { radioId, channelIndex });
        if (channel is null || (expectedChannelId != null && channel.Id != expectedChannelId) ||
            !BeaconChatLocal.IsEligible(channel)) return result;

        // Pin each batch to the name and key we checked, even if a radio sync reuses the slot.
        // Keep parameter lists bounded when scrolling through large histories. IX_RxLog_Channel
        // covers the radio, slot and original (possibly clock-corrected in the UI) sender times.
        foreach (var batch in eligible.Chunk(500))
        {
            ct.ThrowIfCancellationRequested();
            var rows = c.Query<BeaconChatLocal.Capture>("""
                SELECT r.Id, r.ReceivedAt, r.SenderTimestamp, r.PacketPayload, COALESCE(r.PathLength, -1) AS PathLength, r.PathNodes, r.Snr, r.Rssi
                FROM RxLog r JOIN Channels c ON c.RadioId = r.RadioId AND c.Idx = r.ChannelIndex
                WHERE r.RadioId = @radioId AND r.ChannelIndex = @channelIndex
                  AND c.Name = @Name AND c.Secret = @Secret
                  AND r.SenderTimestamp IN @timestamps AND r.PayloadType = @groupText
                  AND r.ReceivedAt BETWEEN 0 AND @maxTime
                ORDER BY r.ReceivedAt, r.rowid
                """, new
                {
                    radioId, channelIndex, channel.Name, channel.Secret,
                    timestamps = batch.Select(m => (long)m.WireTimestamp).Distinct().ToArray(),
                    groupText = (int)PayloadType.GroupText, maxTime = Time.ToMs(DateTimeOffset.MaxValue)
                }, buffered: false);

            // Only a collision in the decoded message identity needs explicit links.
            IEnumerable<MessageRepeatRecord> ReadLinks() => c.Query<MessageRepeatRecord>("""
                SELECT MessageId, RxLogEntryId FROM MessageRepeats
                WHERE MessageId IN @ids AND RxLogEntryId IS NOT NULL
                """, new { ids = batch.Select(m => m.Id).ToArray() }, buffered: false);
            BeaconChatLocal.MatchBatch(channel, batch, rows, ReadLinks, result, ct, queued);
        }
        // A reused slot must not expose queued candidates from either channel on the old screen.
        if (queued is { Count: > 0 } && c.ExecuteScalar<int>(
            "SELECT count(*) FROM Channels WHERE RadioId=@radioId AND Idx=@channelIndex AND Id=@Id AND Name=@Name AND Secret=@Secret",
            new { radioId, channelIndex, channel.Id, channel.Name, channel.Secret }) != 1)
        {
            queued.Clear();
            result.Clear();
        }
        return result;
    }
}
