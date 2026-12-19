using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Data;
using MC1.Core.Models;
using MC1.Core.Services;

namespace MC1.Windows.ViewModels;

public sealed record ArchivedDmLine(string Detail, string Text);
public sealed record ArchivedDmThread(string Title, IReadOnlyList<ArchivedDmLine> Messages);

public sealed partial class ArchivedDmsViewModel : ViewModelBase
{
    public string Hint { get; } = L.T("These read-only messages are grouped by their original contact ID. The contacts are missing from this radio.");

    public ArchivedDmsViewModel(AppDatabase db, string radioId)
    {
        var names = db.GetChannels(radioId).ToDictionary(c => MessageService.ChannelKey(c.Idx), c => c.DisplayName);
        foreach (var c in db.GetContacts(radioId).Where(c => !c.IsBlocked))
            names[MessageService.DmKey(c.Id)] = c.DisplayName;
        foreach (var r in db.GetRemoteSessions(radioId).Where(r => r.IsRoom))
            names[MessageService.RoomKey(r.Id)] = r.Name;

        var rows = db.GetRadioHistory(radioId);
        Threads = rows.GroupBy(m => m.Key).Select(group => new ArchivedDmThread(
            names.GetValueOrDefault(group.Key, group.Key) + " · " + L.Plural(group.Count(), "{0} message", "{0} messages"),
            group.Reverse().Select(m => new ArchivedDmLine(
                (m.IsOutgoing ? L.T("You") : m.SenderName ?? names.GetValueOrDefault(group.Key, L.T("Incoming")))
                    + " · " + m.Date.LocalDateTime.ToString("G"), m.Text)).ToArray())).ToArray();
        Hint = Threads.Count == 0 ? L.T("No saved messages for this radio.")
            : L.F("Read only · up to {0:N0} recent messages on this PC", AppDatabase.WorkspaceHistoryDepth);
        Selected = Threads.FirstOrDefault();
    }

    public ArchivedDmsViewModel(IReadOnlyList<MessageRecord> rows)
    {
        Threads = rows.GroupBy(m => m.ContactId)
            .OrderByDescending(group => group.Last().SortDate)
            .Select(group => new ArchivedDmThread(
                L.Plural(group.Count(), "{0} message", "{0} messages") + " · " + group.Key,
                group.Select(m => new ArchivedDmLine(
                    (m.IsOutgoing ? L.T("Outgoing") : L.T("Incoming")) + " · " + m.Date.LocalDateTime.ToString("G"),
                    m.Text)).ToArray()))
            .ToArray();
        Selected = Threads.FirstOrDefault();
    }

    public IReadOnlyList<ArchivedDmThread> Threads { get; }
    [ObservableProperty] private ArchivedDmThread? _selected;
    public Action? Close { get; set; }
    [RelayCommand] private void Dismiss() => Close?.Invoke();
}
