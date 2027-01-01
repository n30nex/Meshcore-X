using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class HomeViewModel
{
    [ObservableProperty] private string _briefing = "";
    [ObservableProperty] private string _batteryEstimate = "";
    [ObservableProperty] private string _quickText = "";
    [ObservableProperty] private string _quickTitle = "";
    [ObservableProperty] private bool _quickOpen;
    [ObservableProperty] private bool _showFindings;
    [ObservableProperty] private string _leadFinding = "";
    [ObservableProperty] private IReadOnlyList<MeshFinding> _findings = [];
    private readonly BatteryTrend _drain = new();
    private (string Radio,string Key,string? Channel)? _destination;
    private int _insightEpoch;

    internal void SampleBattery(string? radio, int? percent) =>
        BatteryEstimate = _drain.Observe(radio,percent,Time.Now());

    private void RefreshBriefing()
    {
        if (_destination is { } picked && picked.Radio!=Core.RadioId) CancelQuick();
        if (!HasRadio || Main.Chats.ItemsRadioId != Core.RadioId) { Briefing = ""; return; }
        var rows=Main.Chats.AllItems.Where(i=>!i.IsMuted && i.IsUnread).ToArray();
        var count=rows.Sum(c=>c.Unread);
        var mentions=rows.Sum(c=>c.Mentions);
        Briefing = rows.Length == 0 ? L.T("All caught up") :
            L.Plural(rows.Length, "{1} unread in {0} chat", "{1} unread in {0} chats", count) +
            (mentions > 0 ? " · " + L.Plural(mentions, "{0} mention", "{0} mentions") : "");
    }

    private void ResetInsights(MapSnapshot? data)
    {
        if(data == null)
        {
            _insightEpoch++;
            Findings=[];
            LeadFinding="";
            ShowFindings=false;
            return;
        }
        LeadFinding=MeshInsights.Summarize(data.Activity).FirstOrDefault()?.Title ?? "";
    }

    [RelayCommand]
    private async Task Insights()
    {
        if (ShowFindings) { ShowFindings=false; return; }
        if (Core.RadioId is not { } radio || Core.Messages.ScreenLocked) return;
        int epoch=++_insightEpoch;
        await Guard(async () =>
        {
            var db=Core.Db;
            var today=ActivityWindow.EndingAt(Time.Now(),TimeSpan.FromDays(1));
            var before=ActivityWindow.EndingAt(today.StartMs-1,TimeSpan.FromDays(1));
            var rows=await Task.Run(()=>MeshInsights.Summarize(MapActivity.Read(db,radio,today,before,includeLinks:false)));
            if (!_activeHome || _disposed || Core.RadioId!=radio || epoch!=_insightEpoch || Core.Messages.ScreenLocked) return;
            Findings=rows.Count>0?rows:[new MeshFinding(L.T("Waiting for local traffic"),L.T("Keep RX logging on to see trends."))];
            ShowFindings=true;
        });
    }

    [RelayCommand]
    private async Task Evidence(MeshFinding item)
    {
        if (!Findings.Contains(item) || _displayedRadio!=Core.RadioId) return;
        if (item.Station is { } station)
        {
            if (await AppHost.Dialogs.Confirm(item.Title,item.Evidence,L.T("Open node")) && _displayedRadio==Core.RadioId && Findings.Contains(item))
                await OpenRepeater(new HomeRepeater(station,0,"",0));
        }
        else await AppHost.Dialogs.ShowInfo(item.Title,item.Evidence);
    }

    [RelayCommand]
    private void CancelQuick()
    {
        _destination=null;
        QuickOpen=false;
        QuickText=QuickTitle="";
    }

    [RelayCommand]
    private void Quick(ConversationListItem item)
    {
        if (Core.RadioId is not { } radio || Main.Chats.ItemsRadioId!=radio || !RecentChats.Contains(item)) return;
        if (item.Key.StartsWith("room:")) { OpenChat(item); return; }
        string? channelId = null;
        if (item.Key.StartsWith("ch:") && int.TryParse(item.Key.AsSpan(3), out var slot))
        {
            var current=Core.Db.GetChannel(radio,slot);
            if(current==null || current.DisplayName!=item.Title) { OpenChat(item); return; }
            channelId=current.Id;
        }
        if (_destination != (radio,item.Key,channelId)) QuickText="";
        _destination=(radio,item.Key,channelId);
        QuickTitle=item.Title;
        QuickOpen=true;
    }

    [RelayCommand]
    private Task SendQuick() => Guard(async () =>
    {
        if (_destination is not { } target || Core.RadioId!=target.Radio || Core.Messages.ScreenLocked) return;
        string text=QuickText.Trim();
        if (text.Length==0) return;
        if (!Core.IsConnected) { await AppHost.Dialogs.ShowInfo(L.T("Offline"),L.T("Connect this companion before replying.")); return; }
        if (target.Channel != null && int.TryParse(target.Key.AsSpan(3),out var slot))
            Core.Messages.QueueChannelMessage(slot,text,target.Channel);
        else if(target.Key.StartsWith("dm:") && Core.Db.GetContact(target.Key[3..]) is { IsBlocked:false } contact && contact.RadioId==target.Radio)
            Core.Messages.QueueDirectMessage(contact,text);
        else { CancelQuick(); return; }
        CancelQuick();
    });
}
