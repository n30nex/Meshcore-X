using MC1.Core.Models;
using MC1.Core.Utilities;
using MeshCore;

namespace MC1.Core.Services;

/// <summary>Opt-in local rules. No names, packet text or station keys are stored in preferences.</summary>
public sealed record SmartAlertOptions
{
    public bool ReturningRepeaters { get; init; }
    public bool FavouriteAdverts { get; init; }
    public bool StrongSignal { get; init; }
    public bool PlainMentions { get; init; }
    public int SnrThreshold { get; init; } = 12;
    public int CooldownMinutes { get; init; } = 5;

    internal static SmartAlertOptions Default { get; } = new();

    // Wire-format mentions are always recognised. Plain mentions require an exact name
    // delimited by whitespace or punctuation. Skip addresses, URLs and longer call signs.
    internal bool Mentions(string text, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !text.Contains('@')) return false;
        if (MentionUtilities.ContainsSelfMention(text, name)) return true;
        if (!PlainMentions) return false;
        for (int i = 0; (i = text.IndexOf('@', i)) >= 0; i++)
        {
            if (i > 0 && !char.IsWhiteSpace(text[i - 1]) && text[i - 1] is not ('(' or '"' or '\'' or '“')) continue;
            var tail = text.AsSpan(i + 1);
            if (!tail.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = tail[name.Length..];
            if (rest.IsEmpty || char.IsWhiteSpace(rest[0]) || ",!?:;)\"'”".Contains(rest[0]) ||
                rest[0] == '.' && (rest.Length == 1 || char.IsWhiteSpace(rest[1]))) return true;
        }
        return false;
    }
}

internal enum StationAlert { NewNode, RepeaterReturn, WatchReturn, FavouriteAdvert, StrongSignal, CoverageChange }

/// <summary>One small window per event type, independent of busy network size.
/// Never limits message delivery, unread counts, battery alerts or message notifications.</summary>
internal sealed class SmartAlertMonitor
{
    private readonly Dictionary<StationAlert, long> _sent = [];
    private string? _radio;
    private int _samples, _strong, _threshold;
    private bool _above;
    private long _lastSignal;

    private void SelectRadio(string radio)
    {
        if (radio == _radio) return;
        _radio = radio;
        _sent.Clear();
        ResetSignal();
    }

    public bool TryClaim(string radio, StationAlert rule, long tick, int cooldownMinutes)
    {
        lock (_sent)
        {
            SelectRadio(radio);
            if (_sent.TryGetValue(rule, out var last) &&
                tick - last < Math.Clamp(cooldownMinutes, 1, 60) * 60_000L) return false;
            _sent[rule] = tick;
            return true;
        }
    }

    public void ResetSignal()
    {
        lock (_sent)
        {
            _samples = _strong = 0;
            _lastSignal = 0;
            _above = false;
        }
    }

    // Signal describes the last hop into our own receiver. Wake on a sustained transition,
    // never a single noisy sample. No station identity or message content is inferred.
    public bool SignalRising(string radio, long at, double? snr, int threshold)
    {
        if (at <= 0 || snr is not double value || !double.IsFinite(value)) return false;
        lock (_sent)
        {
            SelectRadio(radio);
            if (at < _lastSignal) return false;
            if (_threshold != threshold || at - _lastSignal > 15 * 60_000) ResetSignal();
            _threshold = threshold;
            _lastSignal = at;
            if (value >= threshold) _strong++;
            if (++_samples < 5) return false;
            var high = _strong >= 3;
            var rising = high && !_above;
            _above = high;
            _samples = _strong = 0;
            return rising;
        }
    }

    internal static StationAlert? Classify(ContactRecord node, SmartAlertOptions rules, long now)
    {
        if (node.IsMuted || node.IsBlocked || node.PublicKey.Length != 32) return null;
        if (rules.ReturningRepeaters && node.ContactType == ContactType.Repeater &&
            node.LastHeard > 0 && now - node.LastHeard >= RepeaterSignal.QuietMs)
            return StationAlert.RepeaterReturn;
        return rules.FavouriteAdverts && node.IsFavorite ? StationAlert.FavouriteAdvert : null;
    }
}

public sealed partial class MeshApp
{
    internal SmartAlertMonitor StationAlerts { get; } = new();
    private readonly object _syncAlerts = new();
    private int _queuedAlerts;
    private PendingAlert? _singleAlert;

    internal ChatBursts Bursts { get; } = new();
    private readonly record struct PendingAlert(string Title, string Body, string Key,
        bool AllowReply, MessageAlertKind Kind, string? ChannelId, bool Mentioned);

    private void Deliver(PendingAlert alert)
    {
        var settings = Settings.Current;
        if (!settings.AllowsAlerts()) return;
        var notice = Bursts.Next(settings, RadioId, alert.Key, alert.ChannelId, alert.Title, alert.Body,
            alert.AllowReply, alert.Kind, alert.Mentioned, Environment.TickCount64);
        Notifier.ShowChat(notice);
    }

    // Called only after deduplication, mute, quiet-hours and active-chat checks.
    // Keep one actionable notification or a count, never a queue of message text.
    internal void ShowMessageAlert(string title, string body, string key, bool allowReply,
        MessageAlertKind kind = MessageAlertKind.Normal, string? channelId = null, bool mentioned = false)
    {
        var alert = new PendingAlert(title, body, key, allowReply, kind, channelId, mentioned);
        if (_initialSyncRunning)
        {
            lock (_syncAlerts)
            {
                if (_initialSyncRunning)
                {
                    _singleAlert = ++_queuedAlerts == 1 ? alert : null;
                    return;
                }
            }
        }
        Deliver(alert);
    }

    private void FinishSyncAlerts(bool completed)
    {
        PendingAlert? only;
        int count;
        lock (_syncAlerts)
        {
            _initialSyncRunning = false;
            only = _singleAlert;
            count = _queuedAlerts;
            _singleAlert = null;
            _queuedAlerts = 0;
        }
        if (!completed || count == 0 || !Settings.Current.AllowsAlerts()) return;
        try
        {
            if (only is { } single)
            {
                if (StillEligible(single)) Deliver(single);
            }
            else Notifier.ShowInfo("While disconnected", $"{count} new messages");
        }
        catch (Exception ex) { Log.Debug("Notifications", ex.GetType().Name); }
    }

    // The user may have read or muted the chat while the rest of the radio's
    // queue was draining. A replacement channel must never inherit a reply target.
    private bool StillEligible(PendingAlert alert)
    {
        if (RadioId is not { } radio || Messages.IsConversationOpen(alert.Key)) return false;
        var settings = Settings.Current;
        if (alert.Key.StartsWith("dm:", StringComparison.Ordinal))
            return Db.GetContact(alert.Key[3..]) is { UnreadCount: > 0 } contact &&
                   contact.RadioId == radio && settings.AllowsDirectAlert(contact);
        if (alert.Key.StartsWith("ch:", StringComparison.Ordinal) && int.TryParse(alert.Key[3..], out var idx))
            return Db.GetChannel(radio, idx) is { UnreadCount: > 0 } channel &&
                   channel.Id == alert.ChannelId && settings.AllowsChannelAlert(channel, alert.Mentioned);
        return alert.Key.StartsWith("room:", StringComparison.Ordinal) && !settings.ImportantChatsOnly && settings.NotifyRoomMessages &&
               Db.GetRemoteSession(alert.Key[5..]) is { UnreadCount: > 0 } room &&
               room.NotificationLevel != (int)NotificationLevel.Muted;
    }

    public bool LiveAlertsEnabled(string radio) =>
        radio == RadioId && IsReady && !IsInitialSyncRunning && Settings.Current.AllowsAlerts();

    internal bool ClaimStationAlert(string radio, StationAlert rule)
    {
        if (!LiveAlertsEnabled(radio)) return false;
        var settings = Settings.Current;
        var rules = settings.SmartAlerts ?? SmartAlertOptions.Default;
        bool enabled = rule switch
        {
            StationAlert.NewNode => settings.NotifyNewContacts,
            StationAlert.WatchReturn => settings.NotifyWatchReturns,
            StationAlert.RepeaterReturn => rules.ReturningRepeaters,
            StationAlert.FavouriteAdvert => rules.FavouriteAdverts,
            StationAlert.StrongSignal => rules.StrongSignal,
            StationAlert.CoverageChange => settings.NotifyCoverageChanges,
            _ => false
        };
        return enabled && StationAlerts.TryClaim(radio, rule, Environment.TickCount64, rules.CooldownMinutes);
    }

    // Capture the previous timestamp before TouchContactHeard advances it. Keep the
    // default receive path free of additional database reads.
    private ContactRecord? PreviousAdvertContact(string radio, byte[] key)
    {
        var rules = Settings.Current.SmartAlerts;
        return (rules is { ReturningRepeaters: true } or { FavouriteAdverts: true }) &&
               key.Length == 32 && LiveAlertsEnabled(radio) ? Db.GetContactByKey(radio, key) : null;
    }

    private void NotifyAdvert(ContactRecord contact, long receivedAt)
    {
        var settings = Settings.Current;
        var rules = settings.SmartAlerts ?? SmartAlertOptions.Default;
        if (SmartAlertMonitor.Classify(contact, rules, receivedAt) is not { } rule) return;
        // A Home watch is scoped to a local last hop. Defer to its alert rather
        // than calling a forwarded advert proof that the watched link returned.
        if (settings.NotifyWatchReturns &&
            settings.RepeaterWatches?.GetValueOrDefault(contact.RadioId) is { AlertOnReturn: true } watch &&
            string.Equals(watch.PublicKeyHex, contact.PublicKeyHex, StringComparison.OrdinalIgnoreCase)) return;
        if (ClaimStationAlert(contact.RadioId, rule))
            Notifier.ShowInfo(rule == StationAlert.RepeaterReturn ? "Repeater heard again" : "Favourite station heard",
                contact.DisplayName + " · Advert received");
    }

    public void NotifyWatchReturn(string radio, string key, string name)
    {
        if (!LiveAlertsEnabled(radio) || Settings.Current.RepeaterWatches?.GetValueOrDefault(radio) is not
            { AlertOnReturn: true } watch || !string.Equals(watch.PublicKeyHex, key, StringComparison.OrdinalIgnoreCase)
            || key.Length != 64 || !key.All(Uri.IsHexDigit)) return;
        if (Db.GetContactByKey(radio, Convert.FromHexString(key)) is { IsMuted: true } or { IsBlocked: true }) return;
        if (ClaimStationAlert(radio, StationAlert.WatchReturn))
            Notifier.ShowInfo("Repeater heard again", name);
    }
}
