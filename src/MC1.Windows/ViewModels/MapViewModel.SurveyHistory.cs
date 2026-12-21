using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Data;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class MapViewModel
{
    private string? _historyRadio;
    private long? _loadedSession;
    [ObservableProperty] private bool _surveyBusy;
    [ObservableProperty] private bool _unsavedSurvey;
    [ObservableProperty] private bool _historyOpen;
    [ObservableProperty] private IReadOnlyList<CoverageSession> _savedSurveys = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasSavedSurvey))]
    private CoverageSession? _chosenSurvey;
    public bool HasSavedSurvey => ChosenSurvey != null;

    private void ResetHistory()
    {
        _historyRadio = null;
        _loadedSession = null;
        ChosenSurvey = null;
        SavedSurveys = [];
        HistoryOpen = false;
    }

    private bool SameRadio(string radio) => !_surveyDisposed && Core.RadioId == radio &&
        _historyRadio == radio && !Core.Messages.ScreenLocked;

    private async Task SurveyAction(Func<string, Task> action)
    {
        if (SurveyBusy || SurveyRecording || _surveyDisposed || Core.Messages.ScreenLocked) return;
        if (Core.RadioId is not { } radio)
        {
            SurveyStatus = "Choose a radio first.";
            return;
        }
        if (_historyRadio != null && _historyRadio != radio) ResetHistory();
        _historyRadio = radio;
        SurveyBusy = true;
        try
        {
            await action(radio);
        }
        catch (InvalidDataException ex)
        {
            if (SameRadio(radio)) SurveyStatus = ex.Message;
        }
        catch (Exception)
        {
            if (SameRadio(radio)) SurveyStatus = "Could not open or save this survey. Check the file and storage.";
        }
        finally { SurveyBusy = false; }
    }

    private async Task ReadHistory(string radio)
    {
        var rows = await Task.Run(() => Core.Db.CoverageHistory(radio));
        if (!SameRadio(radio)) return;
        SavedSurveys = rows;
        ChosenSurvey = rows.FirstOrDefault();
    }

    [RelayCommand]
    private Task ToggleHistory() => SurveyAction(async radio =>
    {
        HistoryOpen = !HistoryOpen;
        if (!HistoryOpen) return;
        await ReadHistory(radio);
        if (SameRadio(radio)) SurveyStatus = HasSavedSurvey ? "" : "No saved surveys for this radio.";
    });

    [RelayCommand]
    private Task SaveSurvey() => SurveyAction(async radio =>
    {
        if (_survey.Radio != radio || _survey.Points.Count == 0 || !UnsavedSurvey) return;
        if (!await AppHost.Dialogs.Confirm("Save survey on this device?",
            "This stores the sampled locations, times, repeater names and signal readings in this radio’s local history.", "Save") ||
            !SameRadio(radio)) return;
        var points = _survey.Points.ToArray();
        var gaps = _survey.Gaps;
        var id = await Task.Run(() => Core.Db.SaveCoverage(radio, points, gaps));
        if (!SameRadio(radio)) return;
        if (id != null)
        {
            _loadedSession = id;
            UnsavedSurvey = false;
            SurveyStatus = $"Saved {points.Length:N0} readings locally.";
        }
        else SurveyStatus = "20 surveys saved. Delete an old one to make room.";
        HistoryOpen = true;
        await ReadHistory(radio);
    });

    private async Task<bool> MayReplace(string radio) => (!UnsavedSurvey ||
        await AppHost.Dialogs.Confirm("Replace current readings?", "Unsaved readings will be lost.", "Replace", true)) &&
        SameRadio(radio);

    private void ShowSurvey(string radio, SurveyReading[] points, int gaps, long? id)
    {
        if (!SameRadio(radio)) return;
        if (points.Length == 0)
        {
            SurveyStatus = id == null ? "No known repeaters heard near these GPX times." : "Survey no longer available.";
            return;
        }
        _survey.Load(radio, points, gaps);
        _loadedSession = id;
        UnsavedSurvey = id == null;
        _surveyDirty = false;
        SurveyFilter = 0;
        SurveyStatus = id == null ? "Matched GPX positions to local RX." : "Showing saved survey.";
        if (!SurveyVisible) return;
        SelectedMarker = null;
        ComposeSurvey();
        if (_active) FitPoints(_overlayPoints);
    }

    [RelayCommand]
    private Task OpenSurvey() => SurveyAction(async radio =>
    {
        if (ChosenSurvey is not { } row || !await MayReplace(radio)) return;
        var points = await Task.Run(() => Core.Db.ReadCoverage(radio, row.Id));
        ShowSurvey(radio, points, checked((int)row.Gaps), row.Id);
    });

    [RelayCommand]
    private Task RemoveSurvey() => SurveyAction(async radio =>
    {
        if (ChosenSurvey is not { } row || !await AppHost.Dialogs.Confirm("Delete saved survey?",
                row.Label, "Delete", true) || !SameRadio(radio)) return;
        await Task.Run(() => Core.Db.DeleteCoverage(radio, row.Id));
        if (!SameRadio(radio)) return;
        if (_loadedSession == row.Id && !UnsavedSurvey)
        {
            _loadedSession = null;
            _survey.Clear();
            if (SurveyVisible) ComposeSurvey();
        }
        SurveyStatus = "Saved survey deleted.";
        await ReadHistory(radio);
    });

    [RelayCommand]
    private Task ImportTrack() => SurveyAction(async radio =>
    {
        var path = await AppHost.Dialogs.PickOpenFile("Match GPS track to local RX", ["gpx"], "GPS track (.gpx)");
        if (path == null) return;
        try
        {
            if (!SameRadio(radio) || !await MayReplace(radio)) return;
            SurveyStatus = "Matching local receptions…";
            var points = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return CoverageTrack.Match(Core.Db, radio, stream);
            });
            ShowSurvey(radio, points, 0, null);
        }
        finally { AppHost.Dialogs.ReleaseImport(path); }
    });
}
