using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MC1.Core.Sstv;
using MeshCore;

namespace MC1.Core.Services;

// Only validated public MCB/1 data can enter this store. No session keys or private pictures.
public sealed partial class SstvService
{
    private sealed record Archive(ReceivedPicture[] History, SstvPartial[] Partial);
    private string? _cache;
    private readonly string _directory = Path.Combine(AppPaths.Root, "sstv");
    private const int HistoryLimit = 12;
    private static string Prefix(string owner) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(owner))) + "-";

    internal void LoadChannel()
    {
        if (app.RadioId is not { } owner) return;
        var channel = CurrentChannel();
        lock (_lock)
        {
            if (owner != app.RadioId) return;
            if (channel == null)
            {
                if (_owner != owner || app.IsReady) ResetLocked();
                return;
            }
            OpenLocked(owner, channel.Index);
        }
    }

    private void ResetLocked()
    {
        ResetRepairsLocked();
        _owner = _cache = null;
        _receiver = new();
        _source = null;
        _progress = null;
        _recent.Clear();
    }

    private void OpenLocked(string owner, byte slot)
    {
        string path = Path.Combine(_directory, $"{Prefix(owner)}sstv-{slot}.json");
        if (path == _cache) { _source = app.Session; return; }
        ResetLocked();
        _cache = path;
        _owner = owner;
        _source = app.Session;
        var now = DateTimeOffset.UtcNow;
        try
        {
            if (!File.Exists(path)) return;
            if (new FileInfo(path).Length is <= 0 or > 200000) throw new InvalidDataException();
            var data = JsonSerializer.Deserialize<Archive>(File.ReadAllBytes(path)) ?? throw new InvalidDataException();
            if (app.Settings.Current.KeepSstvHistory)
            {
                foreach (var pic in data.History.Take(HistoryLimit))
                {
                    if (pic?.Private != false || pic.Result is not { Invalid: false, Image: { } image, Id.Length: 16, Station.Length: > 0 and <= 31 } result ||
                        image.Bytes == null || !result.Id.All(Uri.IsHexDigit) ||
                        !SstvWire.ValidImage(image.Bytes, image.Width, image.Height) ||
                        SstvWire.Label(result.Station) != result.Station || _recent.Any(p => p.Result.Id == result.Id)) continue;
                    _recent.Add(pic);
                    _receiver.Remember(result.Id);
                }
            }
            _progress = _receiver.Restore(data.Partial, now);
            SaveLocked();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NullReferenceException or ArgumentException)
        {
            _receiver = new(); _progress = null; _recent.Clear();
            app.Log.Info("SSTV", "Skipped unreadable public picture cache.");
        }
    }

    private void SaveLocked()
    {
        if (_cache is not { } path) return;
        try
        {
            var pending = _receiver.Export(DateTimeOffset.UtcNow);
            var history = app.Settings.Current.KeepSstvHistory ? _recent.Where(p => !p.Private).ToArray() : [];
            if (pending.Length == 0 && history.Length == 0) { File.Delete(path); return; }
            Directory.CreateDirectory(_directory);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Archive(history, pending));
            File.WriteAllBytes(path + ".tmp", bytes);
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            app.Log.Info("SSTV", "Public picture history could not be saved.");
        }
    }

    public void SetHistory(bool enabled)
    {
        app.Settings.Update(s => s.KeepSstvHistory = enabled);
        lock (_lock)
        {
            if (!enabled && Directory.Exists(_directory))
            {
                try
                {
                    foreach (var path in Directory.EnumerateFiles(_directory, "*-sstv-*.json*")) File.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { app.Log.Info("SSTV", "Could not clear all picture history."); }
            }
            SaveLocked();
        }
    }

    internal void Forget(string owner)
    {
        lock (_lock)
        {
            if (_owner == owner) ResetLocked();
            if (!Directory.Exists(_directory)) return;
            foreach (var path in Directory.EnumerateFiles(_directory, Prefix(owner) + "sstv-*.json*")) File.Delete(path);
        }
    }
}