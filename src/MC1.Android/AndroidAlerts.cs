using MC1.Core.Localization;
using Android.App;
using Android.Content;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace Xcan.Mobile;

/// <summary>Only receives messages the core already approved for alerts (including mute and quiet hours).</summary>
internal sealed class AndroidAlerts : INotifier
{
    internal const string RadioChannel = "radio";
    private const string Messages = "messages";
    private const string Silent = "silent_messages";
    private const int ChatId = 200, InfoId = 201, TestId = 202;
    private static Context Context => Application.Context;
    private static NotificationManager Manager => (NotificationManager)Context.GetSystemService(Context.NotificationService!)!;
    internal static bool Enabled => Manager.AreNotificationsEnabled();
    internal static bool RadioCardEnabled
    {
        get
        {
            try { return Enabled && Manager.GetNotificationChannel(RadioChannel) is { Importance: not NotificationImportance.None }; }
            catch (Java.Lang.RuntimeException) { return false; }
        }
    }
    private readonly MeshApp _core;
    private readonly INotifier _inApp;
    private readonly Lazy<AlertRoutes> _routes = new(() =>
    {
        var prefs = Context.GetSharedPreferences("alert-routes", FileCreationMode.Private)!;
        return new AlertRoutes(prefs.GetString("routes", null),
            json => prefs.Edit()!.PutString("routes", json)!.Apply());
    });

    internal AndroidAlerts(MeshApp core)
    {
        _core = core;
        _inApp = core.Notifier;
        var radio = new NotificationChannel(RadioChannel, L.T("Radio connection"), NotificationImportance.Low);
        radio.SetShowBadge(false);
        radio.SetSound(null, null);
        var messages = new NotificationChannel(Messages, L.T("Messages"), NotificationImportance.Default);
        var silent = new NotificationChannel(Silent, L.T("Quiet messages"), NotificationImportance.Low);
        silent.SetSound(null, null);
        Manager.CreateNotificationChannels([radio, messages, silent]);
        core.Messages.ConversationRead += Clear;
        AppHost.OpenNotificationSettings = Settings;
        AppHost.TestSystemNotification = () =>
            Post("MeshCore-XCAN", L.T("Message alerts are working."), null, TestId);
    }

    private static void Settings()
    {
        try
        {
            Context.StartActivity(new Intent(Android.Provider.Settings.ActionAppNotificationSettings)
                .PutExtra(Android.Provider.Settings.ExtraAppPackage, Context.PackageName)
                .AddFlags(ActivityFlags.NewTask));
        }
        catch (Java.Lang.RuntimeException)
        {
            AppHost.Main?.ShowToast(L.T("Android settings"), L.T("Open Settings → Apps → MeshCore-XCAN → Notifications."));
        }
    }

    internal static Notification.Builder Card(string channel, int icon, string title, string body)
    {
        var builder = new Notification.Builder(Context, channel);
        builder.SetSmallIcon(icon);
        builder.SetColor(unchecked((int)0xff007f93));
        builder.SetContentTitle(title);
        builder.SetContentText(body);
        builder.SetVisibility(NotificationVisibility.Private);
        return builder;
    }

    internal static PendingIntent? OpenApp(string? route = null)
    {
        var intent = new Intent(Context, typeof(MainActivity))
            .SetAction(route ?? Intent.ActionMain)
            .AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        return PendingIntent.GetActivity(Context, 0, intent, PendingIntentFlags.Immutable);
    }

    public void ShowMessage(string title, string body, string conversationKey, bool allowReply) =>
        ShowMessage(title, body, conversationKey, allowReply, MessageAlertKind.Normal);

    public void ShowMessage(string title, string body, string conversationKey, bool allowReply, MessageAlertKind kind,
        string? channelId = null)
    {
        if (_core.Messages.AppIsForeground) _inApp.ShowMessage(title, body, conversationKey, allowReply, kind, channelId);
        else Post(title, body, conversationKey, ChatId);
    }

    public void ShowChat(ChatAlert notice)
    {
        if (_core.Messages.AppIsForeground) _inApp.ShowChat(notice);
        else Post(notice.DisplayTitle, notice.Body, notice.Key, ChatId, notice.Silent);
    }

    public void ShowInfo(string title, string body, string? actionKey = null)
    {
        if (_core.Messages.AppIsForeground) _inApp.ShowInfo(title, body, actionKey);
        else if (_core.Settings.Current.NotificationsEnabled) Post(title, body, null, InfoId);
    }

    public void UpdateBadge(int unread) => _inApp.UpdateBadge(unread);

    private void Post(string title, string body, string? key, int id, bool silent = false)
    {
        try
        {
            var channel = _core.Settings.Current.NotificationSound && !silent ? Messages : Silent;
            if (!Enabled || Manager.GetNotificationChannel(channel)?.Importance == NotificationImportance.None)
            {
                if (id == TestId) AppHost.Main?.ShowToast(L.T("Alerts are off"), L.T("Open Android notifications to allow alerts."));
                return;
            }
            // The exported launcher only accepts opaque pending-intent tokens minted here.
            // No chat text, keys or radio identifiers go in intent extras or notification tags.
            string? token = null;
            if (key != null && _core.RadioId is { } radio)
            {
                token = _routes.Value.For(radio, key);
            }
            var icon = Resource.Drawable.ic_xcan_chat;
            var hidden = Card(channel, icon, "MeshCore-XCAN", id == ChatId ? L.T("New message") : L.T("Radio update")).Build();
            var builder = Card(channel, icon, title, body);
            if (silent) builder.SetOnlyAlertOnce(true);
            builder.SetPublicVersion(hidden);
            builder.SetCategory(id == ChatId ? Notification.CategoryMessage : Notification.CategoryStatus);
            builder.SetContentIntent(OpenApp(token));
            builder.SetAutoCancel(true);
            builder.SetStyle(new Notification.BigTextStyle().BigText(body));
            Manager.Notify(token, id, builder.Build());
            // A chat can be opened on the UI thread while a worker is posting its alert.
            if (token != null && _routes.Value.Resolve(_core.RadioId, token) == null)
                Manager.Cancel(token, id);
        }
        catch (Java.Lang.RuntimeException ex)
        {
            _core.Log.Warn("Android", "Alert unavailable: " + ex.GetType().Name);
            if (id == TestId) AppHost.Main?.ShowToast(L.T("Couldn't post an alert"), L.T("Check Android notifications."));
        }
    }

    private void Clear(string key)
    {
        try
        {
            if (_core.RadioId is { } radio && _routes.Value.Remove(radio, key) is { } token)
                Manager.Cancel(token, ChatId);
        }
        catch (Java.Lang.RuntimeException) { /* Read state is already saved. */ }
    }

    internal string? Destination(string? token)
    {
        if (token is not { Length: 32 }) return null;
        var key = _routes.Value.Resolve(_core.RadioId, token);
        return key != null && _core.Messages.IsUnread(key) ? key : null;
    }

    internal void Open(string? token)
    {
        if (AppHost.Main is not { } main || Destination(token) is not { } key) return;
        main.CloseConnection();
        main.Search.Close();
        main.Chats.Active?.CloseInspectionCommand.Execute(null);
        main.OpenConversation(key);
    }
}
