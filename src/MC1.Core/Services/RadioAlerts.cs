using MC1.Core.Models;

namespace MC1.Core.Services;

public static class RadioAlerts
{
    public static bool Compatible(string? model)
    {
        if (string.IsNullOrEmpty(model)) return false;
        var text = new string(model.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return text.Contains("wiol1") || text.Contains("wiotrackerl1");
    }

    // Encoding documented by DigitainoMesh, NotifPrefsBlob version 1.
    public static byte[] Encode(IEnumerable<ChannelRecord> channels, IEnumerable<ContactRecord> contacts)
    {
        static byte Mode(int level) => (NotificationLevel)level switch
        {
            NotificationLevel.All => 1, NotificationLevel.MentionsOnly => 2, NotificationLevel.Muted => 0,
            _ => throw new InvalidDataException("Unknown notification setting.")
        };
        var channelRules = channels.Where(c => c.NotificationLevel != 0).OrderBy(c => c.Idx).ToList();
        var all = contacts.ToArray();
        var contactRules = all.Where(c => c.NotificationLevel != 0 || c.IsBlocked)
            .OrderBy(c => Convert.ToHexString(c.PublicKey), StringComparer.Ordinal).ToList();
        if (channelRules.Count > 16 || contactRules.Count > 16)
            throw new InvalidOperationException("The radio holds 16 rules of each kind. No rules were sent.");
        List<byte> data = [1, 1, (byte)channelRules.Count];
        foreach (var c in channelRules)
        {
            data.Add(checked((byte)c.Idx));
            data.Add(Mode(c.NotificationLevel));
        }
        data.Add((byte)contactRules.Count);
        foreach (var c in contactRules)
        {
            if (c.PublicKey.Length != 32 || all.Count(o => o.PublicKey.AsSpan().StartsWith(c.PublicKey.AsSpan(0, 6))) != 1)
                throw new InvalidOperationException("A contact cannot be identified uniquely. No rules were sent.");
            data.AddRange(c.PublicKey.Take(6));
            data.Add(c.IsBlocked ? (byte)0 : Mode(c.NotificationLevel));
        }
        return data.ToArray();
    }

    public static string Describe(byte[] data)
    {
        if (data.Length == 0) return "No saved rules";
        const string invalid = "Unknown radio alert format. No rules were sent.";
        if (data.Length < 4 || data[0] != 1 || data[1] > 2 || data[2] > 16) throw new InvalidDataException(invalid);
        int index = 3 + 2 * data[2];
        if (index >= data.Length || data[index] > 16 || data.Length != index + 1 + 7 * data[index])
            throw new InvalidDataException(invalid);
        for (int i = 4; i < index; i += 2) if (data[i] > 2) throw new InvalidDataException(invalid);
        for (int i = index + 7; i < data.Length; i += 7) if (data[i] > 2) throw new InvalidDataException(invalid);
        var mode = data[1] switch { 0 => "Silent", 1 => "All", _ => "Mentions" };
        return $"{mode} by default · Channels {data[2]} · Contacts {data[index]}";
    }

    // A manual retry can take at most one 3 dB step toward a user-selected cap.
    public static int NextPower(int current, int ceiling, int firmwareMax) =>
        Math.Max(current, Math.Min(current + 3, Math.Min(ceiling, firmwareMax)));
}
