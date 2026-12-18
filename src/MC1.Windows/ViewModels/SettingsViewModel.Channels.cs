using CommunityToolkit.Mvvm.ComponentModel;
using MC1.Core.Models;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class SettingsViewModel
{
    [ObservableProperty] private IReadOnlyList<ChannelRuleRow> _channelRules = [];

    private void RefreshChannelRules()
    {
        if (!IsNotifications) return;
        var channels = Core.Channels.GetAll().Where(c => c.IsConfigured).ToList();
        if (channels.Count == ChannelRules.Count && channels.Select((c, i) => ChannelRules[i].Matches(c)).All(same => same))
            return;
        ChannelRules = channels.Select(c => new ChannelRuleRow(c, SetChannelRule)).ToList();
    }

    private void SetChannelRule(ChannelRecord channel, NotificationLevel level)
    {
        // A sync or a radio switch can replace a channel while the picker is open.
        var current = Core.Db.GetChannel(channel.RadioId, channel.Idx);
        if (Core.RadioId != channel.RadioId || current is null || !current.Secret.AsSpan().SequenceEqual(channel.Secret))
        {
            RefreshChannelRules();
            return;
        }
        Core.Channels.SetNotificationLevel(current, level);
    }
}

/// <summary>The same radio-local level as the channel's mute command. No separate list of channel keys is saved.</summary>
public sealed class ChannelRuleRow(ChannelRecord channel, Action<ChannelRecord, NotificationLevel> save) : ObservableObject
{
    public string Name => channel.DisplayName;
    public string Slot => L.F("Slot {0}", channel.Idx);
    public IReadOnlyList<string> Levels { get; } = [L.T("All messages"), L.T("Mentions only"), L.T("Muted")];
    private int _level = channel.NotificationLevel;
    public int Level
    {
        get => _level;
        set
        {
            if (value is < 0 or > 2 || !SetProperty(ref _level, value)) return;
            save(channel, (NotificationLevel)value);
        }
    }

    public bool Matches(ChannelRecord other) =>
        other.RadioId == channel.RadioId && other.Idx == channel.Idx && other.Name == channel.Name &&
        other.NotificationLevel == Level && other.Secret.AsSpan().SequenceEqual(channel.Secret);
}
