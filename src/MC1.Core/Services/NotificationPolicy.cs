using MC1.Core.Models;

namespace MC1.Core.Services;

public enum MessageAlertKind { Normal, Mention, Favourite }

/// <summary>Filters alerts only. Message delivery, read state and the unread badge are independent.</summary>
public static class NotificationPolicy
{
    // Local wall-clock time also handles daylight saving changes. Equal endpoints mean quiet all day.
    public static bool IsQuiet(this AppSettings settings, TimeSpan localTime)
    {
        if (!settings.QuietHoursEnabled) return false;
        var start = settings.QuietHoursStart;
        var end = settings.QuietHoursEnd;
        return start < end
            ? localTime >= start && localTime < end
            : localTime >= start || localTime < end;
    }

    public static bool AllowsAlerts(this AppSettings settings) =>
        settings.AllowsAlertsAt(DateTimeOffset.Now);

    public static bool AllowsAlertsAt(this AppSettings settings, DateTimeOffset now) =>
        settings.NotificationsEnabled && !(settings.PauseAlertsUntil > now) && !settings.IsQuiet(now.TimeOfDay);

    public static MessageAlertKind AlertKind(this AppSettings settings, bool mention = false, bool favourite = false) =>
        !settings.MarkPriorityAlerts ? MessageAlertKind.Normal :
        mention ? MessageAlertKind.Mention : favourite ? MessageAlertKind.Favourite : MessageAlertKind.Normal;

    public static bool AllowsDirectAlert(this AppSettings settings, ContactRecord contact) =>
        settings.AllowsAlerts() && settings.NotifyDirectMessages && !contact.IsMuted && !contact.IsBlocked &&
        (!settings.NotifyFavoritesOnly || contact.IsFavorite);

    public static bool AllowsChannelAlert(this AppSettings settings, ChannelRecord channel, bool mentioned) =>
        settings.AllowsAlerts() && settings.NotifyChannelMessages && (mentioned || (!settings.NotifyMentionsOnly && !settings.ImportantChatsOnly)) &&
        (channel.NotificationLevel == (int)NotificationLevel.All ||
         channel.NotificationLevel == (int)NotificationLevel.MentionsOnly && mentioned);
}
