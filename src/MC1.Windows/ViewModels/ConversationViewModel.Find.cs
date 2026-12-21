using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Data;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class ConversationViewModel
{
    [ObservableProperty] private bool _finding;
    [ObservableProperty] private string _findText = "";
    [ObservableProperty] private string _findCounter = "";
    [ObservableProperty] private bool _canStep;
    private CancellationTokenSource? _findRequest;
    private List<(string Id, int Depth)> _hits = [];
    private int _hitIndex;

    [RelayCommand]
    internal void OpenFind()
    {
        if (!_active || Finding || _retired || Core.Messages.ScreenLocked) return;
        CloseInspection();
        ClearSearchMatch();
        Finding = true;
    }

    [RelayCommand]
    internal void CloseFind()
    {
        if (!Finding) return;
        FindText = "";
        Finding = false;
    }

    partial void OnFindTextChanged(string value)
    {
        ClearSearchMatch();
        _hits.Clear();
        CanStep = false;
        FindCounter = string.IsNullOrWhiteSpace(value) ? "" : "…";
        QueueFind();
    }

    private void QueueFind()
    {
        _findRequest?.Cancel();
        _findRequest = null;
        if (Finding && !string.IsNullOrWhiteSpace(FindText) && _active)
            _ = FindAsync(FindText.Trim(), _findRequest = new CancellationTokenSource());
    }

    // Match text locally, independent of the current page of virtualized bubbles. Keep
    // only IDs and depths, and defer constructing older messages until a hit is visited.
    private async Task FindAsync(string query, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            await Task.Delay(180, token);
            if (!CanSearch()) return;
            var db = Core.Db;
            int depth = Math.Max(AppDatabase.WorkspaceHistoryDepth, Messages.Count);
            var results = await Task.Run(() => db.FindInConversation(_radioId, Key, query, depth, token), token);
            if (!CanSearch()) return;
            _hits = results;
            CanStep = _hits.Count > 1;
            // Appending matching traffic must not move the message being read.
            _hitIndex = SearchMatch is { } current ? _hits.FindIndex(x => x.Id == current.Id) : -1;
            if (_hitIndex < 0)
            {
                ClearSearchMatch();
                if (_hits.Count > 0) StepFind(0);
                else FindCounter = "0/0";
            }
            else UpdateCounterText();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!CanSearch()) return;
            Core.Log.Warn("Chat find", ex.GetType().Name);
            FindCounter = L.T("Error");
        }
        finally
        {
            if (_findRequest == request) _findRequest = null;
            request.Dispose();
        }

        bool CanSearch() => !token.IsCancellationRequested && _active && Finding &&
            _radioId == Core.RadioId && !Core.Messages.ScreenLocked;
    }

    private void UpdateCounterText() => FindCounter = $"{_hits.Count - _hitIndex}/{_hits.Count}";

    [RelayCommand] private void FindOlder() => StepFind(1);
    [RelayCommand] private void FindNewer() => StepFind(-1);

    internal void StepFind(int direction)
    {
        if (!Finding || !_active || _hits.Count == 0 || _radioId != Core.RadioId || Core.Messages.ScreenLocked) return;
        _hitIndex = direction == 0 ? 0 : (_hitIndex + direction + _hits.Count) % _hits.Count;
        var hit = _hits[_hitIndex];
        if (hit.Depth > Messages.Count && CanLoadOlder)
        {
            _limit = Math.Max(_limit, Math.Min(AppDatabase.WorkspaceHistoryDepth, hit.Depth + 10));
            LoadHistoryPage();
        }
        if (!Messages.Any(m => m.Id == hit.Id))
        {
            QueueFind();
            return;
        }
        UpdateCounterText();
        HighlightMessage(hit.Id);
    }
}
