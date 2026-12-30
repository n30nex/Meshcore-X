using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Core.Utilities;

namespace MC1.Windows.ViewModels;

public sealed record NodeSettingCheck(string Query, string Description, string Action);

public sealed partial class RemoteAdminWorkspace
{
    private readonly Dictionary<string, CliResponse> _known = [];
    private readonly Dictionary<string, string> _unverified = [];
    private CancellationTokenSource? _readStop;
    [ObservableProperty] private bool _readingSettings;
    [ObservableProperty] private IReadOnlyList<NodeSettingCheck> _settingChecks = [];

    private string[] Queries => IsRoom ? RemoteNodeService.RoomSettingQueries : RemoteNodeService.RepeaterSettingQueries;
    public bool KnowsName => _known.ContainsKey("get name");
    public bool KnowsRadio => _known.ContainsKey("get radio");
    public bool KnowsLocation => _known.ContainsKey("get lat") && _known.ContainsKey("get lon");
    public bool KnowsOwner => _known.ContainsKey("get owner.info");
    public bool KnowsTx => _known.ContainsKey("get tx");
    public bool KnowsRepeat => IsRepeater && _known.ContainsKey("get repeat");
    public bool KnowsAdvert => _known.ContainsKey("get advert.interval");
    public bool KnowsFloodAdvert => _known.ContainsKey("get flood.advert.interval");
    public bool KnowsFloodMax => IsRepeater && _known.ContainsKey("get flood.max");
    public bool KnowsReadOnly => IsRoom && _known.ContainsKey("get allow.read.only");

    private static string SettingLabel(string query) => query switch
    {
        "ver" => L.T("Firmware"), "clock" => L.T("Clock"), "get owner.info" => L.T("Owner info"),
        "get allow.read.only" => L.T("Allow read-only guests"), _ => FieldName(query[4..])
    };

    private void UpdateChecks()
    {
        SettingChecks = Queries.Where(q => !_known.ContainsKey(q) || _unverified.ContainsKey(q))
            .Select(q => new NodeSettingCheck(q, _known.ContainsKey(q) ? SettingLabel(q) :
                L.F("{0} · Unknown", SettingLabel(q)), _unverified.ContainsKey(q) ? L.T("Verify") : L.T("Retry")))
            .ToArray();
    }

    internal void MarkForVerification(string command)
    {
        if (command.Split(' ', 3) is not ["set", var field, var expected]) return;
        var query = "get " + field;
        if (!Queries.Contains(query)) return; // Never retain password changes.
        _unverified[query] = expected;
        UpdateChecks();
    }

    private static bool SameValue(string query, string actual, string expected)
    {
        if (query is "get owner.info" or "get name")
            return actual.ReplaceLineEndings("|") == expected;
        if (actual == expected) return true;
        var a = actual.Split(',');
        var b = expected.Split(',');
        return a.Length == b.Length && a.Zip(b).All(pair =>
            decimal.TryParse(pair.First, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) &&
            decimal.TryParse(pair.Second, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y);
    }

    internal bool AcceptReading(string query, CliResponse response)
    {
        var value = response switch
        {
            CliResponse.Version v when query == "ver" && v.Value.Length > 0 => v.Value,
            CliResponse.DeviceTime time when query == "clock" => time.Value,
            CliResponse.OwnerInfo owner when query == "get owner.info" => owner.Value,
            CliResponse.Raw raw when query == "get allow.read.only" && raw.Value.ToLowerInvariant() is "on" or "off"
                => raw.Value.ToLowerInvariant(),
            _ => RepeaterSnapshot.FieldValue(query, response)
        };
        if (value == null || (query.StartsWith("get ", StringComparison.Ordinal) &&
            !RepeaterCommands.ValidValue(query[4..], value)))
        {
            _known.Remove(query);
            if (query == "clock") NodeClock = "";
            if (query == "ver") NodeVersion = "";
            return false;
        }
        _known[query] = response;
        switch (query)
        {
            case "ver": NodeVersion = value; break;
            case "clock": NodeClock = value; break;
            case "get name": SetName = value; break;
            case "get radio":
                var parts = value.Split(',');
                (SetFrequency, SetBandwidth, SetSf, SetCr) = (parts[0], parts[1], parts[2], parts[3]);
                break;
            case "get tx": SetTx = value; break;
            case "get repeat": SetRepeat = value == "on"; break;
            case "get advert.interval": SetAdvertInterval = value; break;
            case "get flood.advert.interval": SetFloodAdvertInterval = value; break;
            case "get flood.max": SetFloodMax = value; break;
            case "get lat": SetLat = value; break;
            case "get lon": SetLon = value; break;
            case "get owner.info": SetOwnerInfo = value; break;
            case "get allow.read.only": SetAllowReadOnly = value == "on"; break;
        }
        if (_unverified.Remove(query, out var expected))
            Message = SameValue(query, value, expected)
                ? L.F("{0} verified.", SettingLabel(query))
                : L.F("{0} differs. Showing the value read from the node.", SettingLabel(query));
        return true;
    }

    internal void ShowReadings()
    {
        foreach (var property in new[] { nameof(KnowsName), nameof(KnowsRadio), nameof(KnowsLocation),
            nameof(KnowsOwner), nameof(KnowsTx), nameof(KnowsRepeat), nameof(KnowsAdvert),
            nameof(KnowsFloodAdvert), nameof(KnowsFloodMax), nameof(KnowsReadOnly), nameof(HiddenFromDiscovery) })
            OnPropertyChanged(property);
        if (IsRepeater)
        {
            _reading = RepeaterSnapshot.Capture(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _known);
            UpdateComparison();
        }
        SettingsLoaded = true;
        UpdateChecks();
    }

    [RelayCommand] private Task LoadSettings() => ReadFields(null);
    [RelayCommand] private Task RetrySetting(string query) => Queries.Contains(query) ? ReadFields(query) : Task.CompletedTask;
    [RelayCommand] private void StopReading() => _readStop?.Cancel();

    private async Task ReadFields(string? single)
    {
        if (!IsAdmin) { Message = L.T("Sign in as admin to read and change settings."); return; }
        if (!CanSend()) return;
        var session = Core.Session;
        bool Current() => Core.Session == session && IsCurrentRadio && Core.IsConnected && IsAdmin;
        string[] fields = single == null ? Queries : [single];
        using var stop = _readStop = new CancellationTokenSource();
        ReadingSettings = Busy = true;
        Message = null;
        if (single == null)
        {
            _known.Clear();
            SettingsLoaded = false;
            NodeVersion = NodeClock = "";
        }
        try
        {
            for (int i = 0; i < fields.Length; i++)
            {
                stop.Token.ThrowIfCancellationRequested();
                if (!Current() || !CanTarget()) break;
                string q = fields[i];
                SettingsProgress = L.F("{0} of {1} · {2}", i + 1, fields.Length, SettingLabel(q));
                var result = await Core.Remote.ReadNodeSettingsAsync(_contact, [q], ct: stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                if (!Current()) break;
                if (!AcceptReading(q, result[q]) && single != null)
                    Message = L.F("{0} · Unknown", SettingLabel(q));
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            Message = L.T("Stopped. Completed readings are still available.");
        }
        catch (Exception ex) { Message = L.F("Reading settings failed: {0}", ex.Message); }
        finally
        {
            _readStop = null;
            SettingsProgress = null;
            ReadingSettings = Busy = false;
            if (Current()) ShowReadings();
            else
            {
                SettingsLoaded = false;
                Message = L.T("Connection changed. Reload settings.");
            }
        }
    }
}
