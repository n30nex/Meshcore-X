using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed partial class ConversationViewModel
{
    // Never called on a timer. A power step applies only to an explicit channel retry.
    private Task RetryWithPowerAsync(MessageItemViewModel item) => Guard(async () =>
    {
        if (!Core.IsReady || Core.Session is not { } session || Core.SelfInfo is not { } self) return;
        bool Current() => Core.Session == session && _active && _open && CanPost && Core.IsReady &&
            !Core.Messages.ScreenLocked && _radioId == Core.RadioId &&
            Core.Settings.Current is { ShowHeardRepeats: true, RxLogEnabled: true } &&
            Core.Db.GetMessage(item.Id) is { } msg && msg.ChannelIndex == Channel?.Idx && msg.RadioId == _radioId &&
            EligibleForRepeatPrompt(msg, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        int next = AppHost.Main?.Radio.RetryPower(session, self) ?? self.TxPower;
        if (next > self.TxPower)
        {
            if (!await AppHost.Dialogs.Confirm($"Resend at {next} dBm?",
                $"Power is {self.TxPower} dBm. This changes the radio’s power until you adjust it again. Check your antenna and permitted limits first.", "Set power and resend")) return;
            if (!Current() || Core.SelfInfo?.TxPower != self.TxPower ||
                AppHost.Main?.Radio.RetryPower(session, self) != next) return;
            await Core.Device.SetTxPowerAsync(next);
            if (session != Core.Session) return;
            if (Core.SelfInfo?.TxPower != next) throw new InvalidOperationException("Power was not confirmed. Message not sent.");
        }
        if (Current()) Core.Messages.ResendChannel(item.Id);
    }, "Could not resend");
}
