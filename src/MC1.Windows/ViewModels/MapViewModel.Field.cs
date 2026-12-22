using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Controls;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class MapViewModel
{
    [ObservableProperty] private bool _fieldMode;
    [ObservableProperty] private bool _audibleSignal;
    [ObservableProperty] private string _fieldSignal = "Waiting for a signal";
    private long _chimeAt;
    private string? _noteRadio;
    private readonly List<(SurveyPosition Position,string Text)> _notes = [];

    [RelayCommand]
    private void Field()
    {
        if (!FieldMode && !SurveyVisible) return;
        FieldMode=!FieldMode;
        if (!FieldMode) AudibleSignal=false;
        else if(!SurveyRecording && !UseSurveyGps && string.IsNullOrWhiteSpace(SurveyCoordinates)) UseMapCentre();
    }

    private void FieldReading(double? snr)
    {
        if (snr is not double signal || !double.IsFinite(signal)) return;
        FieldSignal=$"{signal:+0.#;-0.#;0} dB · last hop";
        if (!AudibleSignal || !FieldMode || !_active || !Core.Messages.AppIsForeground || Core.Messages.ScreenLocked) return;
        long now=Environment.TickCount64;
        if (now-_chimeAt<1800) return;
        _chimeAt=now;
        FieldChime.Play(signal);
    }

    [RelayCommand]
    private Task AddFieldNote() => Guard(async () =>
    {
        if (Core.RadioId is not { } radio || Core.Messages.ScreenLocked) return;
        var position=new SurveyPosition(CenterLatitude,CenterLongitude);
        if(!position.Valid) return;
        var note=await AppHost.Dialogs.Prompt("Mark map centre","Note at "+position+" · temporary until cleared. Export notes to keep them.");
        if (string.IsNullOrWhiteSpace(note) || radio!=Core.RadioId || Core.Messages.ScreenLocked || !SurveyVisible) return;
        if (_noteRadio!=radio) _notes.Clear();
        _noteRadio=radio;
        if (_notes.Count>=100) { await AppHost.Dialogs.ShowInfo("Notes full","Export and clear your notes before adding another."); return; }
        _notes.Add((position,note.Trim()[..Math.Min(note.Trim().Length,240)]));
        ComposeSurvey();
    });

    private void AddNoteMarkers(List<MapMarker> markers)
    {
        if (_noteRadio!=Core.RadioId){ _notes.Clear(); _noteRadio=null; }
        int i=0;
        foreach(var note in _notes) markers.Add(new MapMarker {
            Id="survey:note-"+(++i), Latitude=note.Position.Latitude,Longitude=note.Position.Longitude,
            Kind=MapMarkerKind.Sample,Label=note.Text,Badge="★",Color="#BF661C",Tag=new CoverageNote("Field note",note.Text,true)
        });
    }

    [RelayCommand]
    private Task FieldNotes() => Guard(async () =>
    {
        if (_noteRadio!=Core.RadioId || _notes.Count==0) { await AddFieldNote(); return; }
        var notes=string.Join("\n",_notes.Select(n=>n.Position+" · "+n.Text));
        var radio=Core.RadioId;
        if (await AppHost.Dialogs.Confirm("Save field notes?","Includes all marked coordinates and text on this radio.","Export") && radio==Core.RadioId)
            await SaveDocument("Field notes","XCAN-field-notes.txt","txt","Text",p=>AppHost.Dialogs.WriteText(p,notes));
    });

    [RelayCommand]
    private async Task ClearNotes()
    {
        var radio=_noteRadio;
        if (_notes.Count>0 && await AppHost.Dialogs.Confirm("Clear field notes?","This clears the pins and the notes in memory.","Clear",true) && radio==Core.RadioId)
        { _notes.Clear(); ComposeSurvey(); }
    }

    [RelayCommand]
    private Task ExportSurvey(string format) => SurveyAction(async radio =>
    {
        if (_survey.Radio!=radio || _survey.Points.Count==0) { SurveyStatus="Record a survey or show a saved one first."; return; }
        var rows=_survey.Points.ToArray();
        if (format=="png")
        {
            string summary=$"{rows.Length} readings · {rows.Select(r=>r.Station.Key).Distinct().Count()} stations";
            string key=$"{rows.Count(r=>r.Result==SurveyResult.Heard)} heard   ·   {rows.Count(r=>r.Result==SurveyResult.Reach)} confirmed   ·   {rows.Count(r=>r.Result==SurveyResult.NoReply)} no reply";
            await ShareCardViewModel.Show(new CardInfo("Coverage survey",Core.Settings.Current.BeaconRegion??"",
                DateTimeOffset.FromUnixTimeMilliseconds(rows.Max(x=>x.AtMs)),summary,key,[],Samples:rows),radio);
            return;
        }
        if (format is not ("csv" or "gpx") || !await AppHost.Dialogs.Confirm("Export exact positions?",
            "This file includes locations, timestamps, station names and signal readings. Only share it with people you trust.","Export") || !SameRadio(radio)) return;
        var data=await Task.Run(()=>FieldReport.Export(rows,format=="gpx"));
        if (SameRadio(radio)) await SaveDocument("Export survey","XCAN-survey."+format,format,"Survey",path=>
            SameRadio(radio)?AppHost.Dialogs.WriteText(path,data):Task.CompletedTask);
    });

    [RelayCommand]
    private Task CompareSurvey() => SurveyAction(async radio =>
    {
        if(ChosenSurvey is not {} row || _survey.Radio!=radio || _survey.Points.Count==0)
        { SurveyStatus="Show one survey first, then choose another to compare.";return; }
        if(row.Id==_loadedSession && !UnsavedSurvey) { SurveyStatus="Choose a different saved survey."; return; }
        var a=_survey.Points.ToArray();
        var result=await Task.Run(()=>FieldReport.Compare(a,Core.Db.ReadCoverage(radio,row.Id)));
        if(SameRadio(radio))await AppHost.Dialogs.ShowInfo("Compare surveys",result);
    });
}
