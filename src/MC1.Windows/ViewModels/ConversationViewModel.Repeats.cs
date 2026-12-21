using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ConversationViewModel
{
    // A missing local echo is not a delivery failure. Offer a manual action for
    // only the newest channel send, once. Never retry automatically or change TX.
    internal const int RepeatGraceSeconds = 12;
    internal const int RepeatExpirySeconds = 120;
    private MessageItemViewModel? _repeatPrompt;
    private string? _dismissedSend;
    private DispatcherTimer? _repeatTimer;

    internal static bool EligibleForRepeatPrompt(MessageRecord? message, long now) =>
        message is { } record && WaitingForRepeat(record) &&
        now - record.Timestamp is >= RepeatGraceSeconds and < RepeatExpirySeconds;

    private static bool WaitingForRepeat(MessageRecord message) =>
        message is { IsOutgoing: true, ChannelIndex: not null, MessageStatus: MessageStatus.Sent,
            SendCount: 1, HeardRepeats: 0 };

    private void UpdateRepeatPrompt()
    {
        _repeatTimer?.Stop();
        MessageItemViewModel? prompt = null;
        if (_active && _open && IsChannel && CanPost && _radioId == Core.RadioId && Core.IsReady &&
            Core.Settings.Current is { ShowHeardRepeats: true, RxLogEnabled: true })
        {
            var candidate = Messages.LastOrDefault(m => m.IsOutgoing);
            if (candidate?.Record is { } record && record.Id != _dismissedSend)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                var age = now - record.Timestamp;
                if (age is >= 0 and < RepeatExpirySeconds && WaitingForRepeat(record))
                {
                    if (age >= RepeatGraceSeconds) prompt = candidate;
                    if (_repeatTimer == null)
                    {
                        _repeatTimer = new DispatcherTimer();
                        _repeatTimer.Tick += (_, _) => UpdateRepeatPrompt();
                    }
                    _repeatTimer.Interval = TimeSpan.FromSeconds((prompt == null ? RepeatGraceSeconds : RepeatExpirySeconds) - age);
                    _repeatTimer.Start();
                }
            }
        }
        if (prompt == _repeatPrompt) return;
        if (_repeatPrompt != null) _repeatPrompt.NoRepeat = false;
        _repeatPrompt = prompt;
        if (prompt != null) prompt.NoRepeat = true;
    }

    [RelayCommand]
    private async Task ResendUnheard(MessageItemViewModel item)
    {
        if (item != _repeatPrompt || !item.NoRepeat || !_open || !_active || _radioId != Core.RadioId) return;
        // Reception events are debounced. Check the stored record again at click time.
        var latest = Core.Db.GetMessage(item.Id);
        _dismissedSend = item.Id;
        UpdateRepeatPrompt();
        if (!CanPost || !Core.IsReady || latest?.RadioId != _radioId || latest.ChannelIndex != Channel?.Idx ||
            Core.Settings.Current is not { ShowHeardRepeats: true, RxLogEnabled: true } ||
            !EligibleForRepeatPrompt(latest, DateTimeOffset.UtcNow.ToUnixTimeSeconds())) return;
        await RetryWithPowerAsync(item);
    }
}
