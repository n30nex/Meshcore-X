using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MeshCore;

namespace MC1.Windows.ViewModels;

public sealed record StudioSnapshot(RepeaterSnapshot Reading)
{
    public override string ToString() => DateTimeOffset.FromUnixTimeMilliseconds(Reading.CapturedAt).LocalDateTime.ToString("G");
}

public sealed partial class RemoteAdminWorkspace
{
    private RepeaterNotebook _book = RepeaterNotebook.Empty;
    private RepeaterSnapshot? _reading;
    private bool _notebookAvailable;
    [ObservableProperty] private string _maintenanceNote = "";
    [ObservableProperty] private string _favouriteLabel = "☆";
    [ObservableProperty] private bool _canFavourite;
    [ObservableProperty] private IReadOnlyList<string> _cliChoices = [];
    [ObservableProperty] private IReadOnlyList<StudioSnapshot> _savedSnapshots = [];
    [ObservableProperty] private StudioSnapshot? _baseline;
    [ObservableProperty] private bool _canSaveSnapshot;
    [ObservableProperty] private string _comparison = "";
    [ObservableProperty] private IReadOnlyList<DetailRow> _pastTelemetry = [];

    public string Destination => RepeaterCommandUi.Label(_contact);
    public string CommandModeLabel => RepeaterCommandUi.ModeLabel;

    [RelayCommand]
    private void CommandSettings()
    {
        if (Busy || !IsRepeater || AppHost.Main is not { } main) return;
        Close?.Invoke();
        main.Navigate(Page.Settings);
        main.Settings.ShowSetting("RepeaterCommandMode");
    }

    private bool IsCurrentRadio => Core.RadioId == _contact.RadioId;
    private bool CanSend() => !Busy && CanTarget();

    private bool CanTarget()
    {
        if (!IsCurrentRadio || !Core.IsConnected) { Message = L.T("Reconnect the original radio first."); return false; }
        if (Core.Db.GetContactByKey(_contact.RadioId, _contact.PublicKey) is not { IsBlocked: false } current ||
            current.ContactType != _contact.ContactType)
        {
            Message = L.T("This contact is no longer available.");
            return false;
        }
        _contact = current;
        return true;
    }

    private void LoadNotebook()
    {
        if (!IsRepeater || !IsCurrentRadio) return;
        try
        {
            _book = Core.Db.RepeaterNotes(_contact.RadioId, _contact.PublicKey);
            _notebookAvailable = true;
            MaintenanceNote = _book.Note;
            UpdateSnapshots();
            UpdateChoices();
        }
        catch { Message = L.T("Couldn’t open local repeater notes."); }
    }

    private bool SaveNotebook(RepeaterNotebook next)
    {
        if (!_notebookAvailable || !IsCurrentRadio)
        {
            Message = L.T("Open this repeater on its original radio profile.");
            return false;
        }
        try
        {
            Core.Db.SaveRepeaterNotes(_contact.RadioId, _contact.PublicKey, next);
            _book = next;
            return true;
        }
        catch { Message = L.T("Couldn’t save local repeater data."); return false; }
    }

    [RelayCommand]
    private void SaveNote()
    {
        if (SaveNotebook(_book with { Note = MaintenanceNote.Trim() })) Message = L.T("Maintenance notes saved locally.");
    }

    private void UpdateSnapshots()
    {
        SavedSnapshots = _book.Snapshots.Select(s => new StudioSnapshot(s)).ToList();
        var latest = _reading?.CapturedAt ?? SavedSnapshots.FirstOrDefault()?.Reading.CapturedAt;
        Baseline = SavedSnapshots.FirstOrDefault(s => s.Reading.CapturedAt != latest) ?? SavedSnapshots.FirstOrDefault();
        UpdateComparison();
    }

    partial void OnBaselineChanged(StudioSnapshot? value) => UpdateComparison();

    private void UpdateComparison()
    {
        CanSaveSnapshot = _reading is { Values.Count: > 0 } && _book.Snapshots.All(s => s.CapturedAt != _reading.CapturedAt);
        var after = _reading ?? SavedSnapshots.FirstOrDefault()?.Reading;
        if (after == null) { Comparison = L.T("Load settings to capture a reading."); return; }
        var summary = L.F("Last reading · {0} · {1} settings", new StudioSnapshot(after), after.Values.Count);
        if (Baseline is not { } before || before.Reading.CapturedAt == after.CapturedAt)
        {
            Comparison = summary;
            return;
        }
        var missing = L.T("Unavailable");
        var changes = before.Reading.CompareTo(after)
            .Select(c => $"{FieldName(c.Key)}   {c.Before ?? missing} → {c.After ?? missing}").ToList();
        Comparison = summary + "\n" + (changes.Count == 0 ? L.T("No differences.") : string.Join("\n", changes));
    }

    private static string FieldName(string key) => key switch
    {
        "name" => L.T("Name"), "lat" => L.T("Latitude"), "lon" => L.T("Longitude"),
        "tx" => L.T("TX power (dBm)"), "repeat" => L.T("Repeat packets"), "radio" => L.T("Radio"),
        "advert.interval" => L.T("Advert interval (min)"), "flood.advert.interval" => L.T("Flood interval (h)"),
        "flood.max" => L.T("Max flood hops"), _ => key
    };

    [RelayCommand]
    private void SaveSnapshot()
    {
        if (!CanSaveSnapshot || _reading == null) return;
        if (!SaveNotebook(_book with { Snapshots = [_reading, .. _book.Snapshots.Take(11)] })) return;
        UpdateSnapshots();
        Message = L.T("Reading saved on this device.");
    }

    [RelayCommand]
    private async Task DeleteSnapshot()
    {
        if (Baseline is not { } selected || !await AppHost.Dialogs.Confirm(L.T("Delete snapshot?"),
                L.F("Remove the local reading from {0}?", selected), L.T("Delete"), true)) return;
        if (SaveNotebook(_book with { Snapshots = _book.Snapshots.Where(s => s != selected.Reading).ToArray() }))
            UpdateSnapshots();
    }

    [RelayCommand]
    private void ToggleFavourite()
    {
        var cmd = CliInput.Trim().ToLowerInvariant();
        if (!CanFavourite || !RepeaterCommands.IsQuery(cmd)) return;
        var next = RepeaterCommandUi.Toggle(_book.Favourites, cmd);
        if (next == null) { Message = L.T("Remove a favourite first. You can save up to 12."); return; }
        if (SaveNotebook(_book with { Favourites = next })) UpdateChoices();
    }

    private void UpdateChoices()
    {
        if (!IsRepeater) return;
        var input = CliInput.TrimStart();
        CanFavourite = _notebookAvailable && RepeaterCommands.IsQuery(input);
        FavouriteLabel = _book.Favourites.Contains(input.Trim(), StringComparer.OrdinalIgnoreCase) ? "★" : "☆";
        // Display history only in this session. Nothing selected from this list is sent automatically.
        var hints = _book.Favourites.Concat(_history.Recent).Concat(CliViewModel.RemoteCommands);
        CliChoices = hints.Where(c => c.StartsWith(input, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
    }

    private async Task<bool> ConfirmChange(string title, string details, string? caution = null)
    {
        if (!CanSend()) return false;
        var connection = Core.Session;
        var target = $"{_contact.DisplayName} · {KeyText[..10]}";
        var body = target + "\n\n" + details + (caution == null ? "" : "\n\n" + caution);
        if ((!IsRepeater || Core.Settings.Current.ConfirmRepeaterCommands) &&
            !await AppHost.Dialogs.Confirm(title, body, L.T("Apply"), true)) return false;
        if (connection != Core.Session || !CanSend())
        {
            Message = L.T("Connection changed. Review the change again.");
            return false;
        }
        return true;
    }

    private string ChangeText(string command)
    {
        var parts = command.Split(' ', 3);
        if (parts.Length != 3 || parts[0] != "set" || CommandHistory.Transcript(command, command) != command)
            return CommandHistory.Transcript(command, command);
        var previous = _reading?.Values.GetValueOrDefault(parts[1]);
        return previous != null ? $"{FieldName(parts[1])}\n{previous} → {parts[2]}" : command;
    }

    private static string? WarningFor(string command) =>
        command.StartsWith("set radio ", StringComparison.OrdinalIgnoreCase) || command.StartsWith("set freq ", StringComparison.OrdinalIgnoreCase)
            ? L.T("If the new settings don't match your radio, you may lose contact after the node reboots.")
            : null;
}
