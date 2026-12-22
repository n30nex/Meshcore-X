namespace MC1.Core.Services;

public sealed partial class MeshApp
{
    public static IReadOnlyList<string> RadioProfileIcons { get; } =
        ["RadioTower", "Home", "Compass", "Antenna", "Star", "Earth", "MapMarker", "CellphoneLink"];

    public string? RadioNickname(string? radioId) =>
        radioId != null ? Settings.Current.RadioLinks.GetValueOrDefault(radioId)?.Nickname : null;

    /// <summary>A local label and icon only. Neither field changes the radio's advertised name.</summary>
    public void SaveRadioProfile(string radioId, string nickname, string icon)
    {
        nickname = nickname.Trim();
        if (nickname.Length > 32 || nickname.Any(char.IsControl) || !RadioProfileIcons.Contains(icon))
            throw new ArgumentException(L.T("Choose an icon and use a name up to 32 characters."));
        if (Db.GetRadio(radioId) == null || RadioLinksFor(radioId) is not { } previous)
            throw new InvalidOperationException(L.T("This radio is no longer in your profiles."));
        var old = Settings.Current.RadioLinks.GetValueOrDefault(radioId);
        var next = new SavedRadioLinks
        {
            Bluetooth = previous.Bluetooth, Usb = previous.Usb, Wifi = previous.Wifi,
            Nickname = nickname.Length == 0 ? null : nickname, Icon = icon
        };
        try { Settings.Update(s => s.RadioLinks[radioId] = next); }
        catch
        {
            if (old != null) Settings.Current.RadioLinks[radioId] = old;
            else Settings.Current.RadioLinks.Remove(radioId);
            throw;
        }
        Notify(DataKind.Radio);
    }

    private CancellationTokenSource? _waitingForRetry;
    public bool CanRetryNow => !_userDisconnect && Status == LinkStatus.Reconnecting &&
        _reconnectCts is { IsCancellationRequested: false } pending && pending == Volatile.Read(ref _waitingForRetry);

    private async Task WaitForRetryAsync(CancellationTokenSource recovery, TimeSpan delay, string message)
    {
        recovery.Token.ThrowIfCancellationRequested();
        _wakeSignal.Wait(0);
        Volatile.Write(ref _waitingForRetry, recovery);
        try
        {
            SetStatus(LinkStatus.Reconnecting, message);
            await _wakeSignal.WaitAsync(delay, recovery.Token).ConfigureAwait(false);
            recovery.Token.ThrowIfCancellationRequested();
        }
        finally { Interlocked.CompareExchange(ref _waitingForRetry, null, recovery); }
    }

    // Wake only the current retry delay. Never open another connection in parallel, or
    // revive one after the user pressed Disconnect or turned auto-reconnect off.
    public void RetryConnectionNow()
    {
        if (!CanRetryNow) return;
        try { _wakeSignal.Release(); } catch (SemaphoreFullException) { }
    }
}
