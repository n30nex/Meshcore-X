using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed partial class RadioViewModel
{
    private MeshCoreSession? _powerSession;
    private MeshCoreSession? _alertSession;
    [ObservableProperty] private bool _showDeviceAlerts;
    [ObservableProperty] private string _alertSummary = "";
    [ObservableProperty] private int _retryCeiling;
    [ObservableProperty] private bool _stepOnRetry;
    partial void OnStepOnRetryChanged(bool value)
    {
        _powerSession = value && Core.IsReady ? Core.Session : null;
        if (value && Core.SelfInfo is { } self) RetryCeiling = self.TxPower;
    }

    private void RefreshRadioOptions()
    {
        if (Core.Session != _powerSession || !Core.IsConnected) StepOnRetry = false;
        if (Core.Session != _alertSession) AlertSummary = "";
        ShowDeviceAlerts = Core.IsReady && RadioAlerts.Compatible(Core.Capabilities?.Model);
    }

    internal int RetryPower(MeshCoreSession session, SelfInfo self) =>
        StepOnRetry && _powerSession == session
            ? RadioAlerts.NextPower(self.TxPower, RetryCeiling, self.MaxTxPower) : self.TxPower;

    [RelayCommand]
    private Task SyncAlertRules() => Guard(async () =>
    {
        if (!Core.IsReady || Core.Session is not { } session || Core.RadioId is not { } radioId ||
            !RadioAlerts.Compatible(Core.Capabilities?.Model)) return;
        if (!await AppHost.Dialogs.Confirm("Check device alerts?",
                "Only for Wio L1 running Digitaino firmware. Check for notification support before copying any rules.", "Check")) return;
        bool Same() => session == Core.Session && Core.IsReady && radioId == Core.RadioId && !Core.Messages.ScreenLocked;
        if (!Same()) return;
        _alertSession = session;
        AlertSummary = "Checking alert support…";
        try
        {
            var before = await session.ReadAlertRulesAsync();
            if (!Same()) return;
            var current = RadioAlerts.Describe(before);
            byte[] Local() => RadioAlerts.Encode(Core.Db.GetChannels(radioId), Core.Db.GetContacts(radioId));
            var data = Local();
            if (before.AsSpan().SequenceEqual(data)) { AlertSummary = "In sync · " + current; return; }
            AlertSummary = "On radio · " + current;
            if (!await AppHost.Dialogs.Confirm("Replace device alerts?",
                    $"On radio · {current}\nNew · {RadioAlerts.Describe(data)}\n\nCopies channel and contact rules, including mutes. Quiet hours and app-wide limits stay on this device.", "Copy to radio") || !Same()) return;
            if (!Local().AsSpan().SequenceEqual(data)) { AlertSummary = "Settings changed. Check again."; return; }
            await session.WriteAlertRulesAsync(data, before);
            if (Same()) AlertSummary = "Verified · " + RadioAlerts.Describe(data);
        }
        catch (Exception ex) when (ex is MeshCoreException or TimeoutException or NotSupportedException)
        {
            if (Same()) AlertSummary = "Device alerts unavailable or unconfirmed. Check the firmware and connection.";
        }
        catch
        {
            if (Same()) AlertSummary = "Could not verify device alerts.";
            throw;
        }
    }, "Device alerts");
}
