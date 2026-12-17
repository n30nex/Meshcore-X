using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Models;

namespace MC1.Windows.ViewModels;

public sealed record ArchivedDmLine(string Detail, string Text);
public sealed record ArchivedDmThread(string Title, IReadOnlyList<ArchivedDmLine> Messages);

public sealed partial class ArchivedDmsViewModel : ViewModelBase
{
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
