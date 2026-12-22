using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using MC1.Core.Maps;
using MC1.Windows.ViewModels;
using MC1.Core.Services;
using MC1.Windows.Services.VectorTiles;

namespace MC1.Windows.Services;

public sealed record OfflineArea(Guid Id, string Name, string Layer, GeoBounds Bounds,
    int Detail, int Zoom, int Tiles, int Total, long Bytes)
{
    public override string ToString() => Name;
    [System.Text.Json.Serialization.JsonIgnore]
    public string Description => $"{TileService.Layer(Layer).Name} · {Tiles:N0}/{Total:N0} tiles · {Formatters.Bytes(Bytes)}";
}

/// <summary>Named, profile-local OpenFreeMap packages. Saving and opening never request map data.</summary>
internal sealed class OfflineAreaStore(string directory, Func<int, int, int, string> tilePath)
{
    internal static OfflineAreaStore Default => new(Path.Combine(AppPaths.Root, "offline-areas"), OpenFreeMapSource.PbfPath);
    private sealed record Manifest(int Version, OfflineArea Area, Dictionary<string, string> Files);
    private string Archive(Guid id) => Path.Combine(directory, id.ToString("N") + ".xmap");
    private static string Key(int z, int x, int y) => FormattableString.Invariant($"{z}/{x}/{y}.pbf");
    private const int MaxTileBytes = 32 * 1024 * 1024;

    private static IEnumerable<(int Z, int X, int Y)> Files(string layer, GeoBounds area, int detail)
    {
        var profile = OfflineMapPolicy.Profile(layer);
        if (layer is not ("Dark" or "Liberty") || !profile.AllowsDownload || !profile.IsVector ||
            detail < profile.MinZoom || detail > profile.MaxZoom ||
            !double.IsFinite(area.North) || !double.IsFinite(area.South) ||
            area.North < area.South || area.North > GeoBounds.MaxLatitude || area.South < -GeoBounds.MaxLatitude ||
            area.East is not (>= -180 and <= 180) || area.West is not (>= -180 and <= 180) ||
            !OfflineMapPolicy.Summary(area, layer, detail).PermitsDownload)
            throw new InvalidDataException("Choose a smaller Dark or Street area.");
        return OfflineMapPolicy.Tiles(area, OfflineMapPolicy.DownloadZooms(profile, detail));
    }

    internal OfflineArea Save(string name, string layer, GeoBounds bounds, int detail, double zoom)
    {
        name = name.Trim();
        if (name.Length is < 1 or > 40 || !double.IsFinite(zoom)) throw new InvalidDataException("Name this area first.");
        var jobs = Files(layer, bounds, detail).ToArray();
        Directory.CreateDirectory(directory);
        Guid id = Guid.NewGuid();
        var target = Archive(id);
        var pending = target + ".part";
        var files = new Dictionary<string, string>();
        long bytes = 0;
        var counts = new int[detail + 1];
        try
        {
            OfflineArea result;
            using (var archive = ZipFile.Open(pending, ZipArchiveMode.Create))
            {
                foreach (var (z, x, y) in jobs)
                {
                    var file = tilePath(z, x, y);
                    if (!File.Exists(file)) continue;
                    using var input = File.OpenRead(file);
                    if (input.Length > MaxTileBytes) throw new InvalidDataException("Cached map data could not be verified.");
                    var key = Key(z, x, y);
                    files[key] = Convert.ToHexString(SHA256.HashData(input));
                    input.Position = 0;
                    using var output = archive.CreateEntry(key, CompressionLevel.NoCompression).Open();
                    input.CopyTo(output);
                    bytes += input.Length;
                    counts[z + 1]++;
                }
                if (files.Count == 0) throw new InvalidDataException("Download this area first. No cached tiles are available.");
                int closest = Enumerable.Range(1, detail).Where(i => counts[i] > 0).MinBy(i => Math.Abs(i - zoom));
                result = new(id, name, layer, bounds, detail, closest, files.Count, jobs.Length, bytes);
                using var manifest = archive.CreateEntry("area.json").Open();
                JsonSerializer.Serialize(manifest, new Manifest(1, result, files));
            }
            File.Move(pending, target);
            return result;
        }
        finally { if (File.Exists(pending)) File.Delete(pending); }
    }

    private static Manifest Read(ZipArchive archive, Guid id)
    {
        var file = archive.GetEntry("area.json");
        if (file == null || file.Length is <= 0 or > 1_000_000) throw new InvalidDataException();
        using var input = file.Open();
        var package = JsonSerializer.Deserialize<Manifest>(input);
        if (package is not { Version: 1, Area: { Name.Length: > 0 and <= 40 } area, Files: { } entries }
            || area.Id != id || area.Tiles != entries.Count || archive.Entries.Count != entries.Count + 1
            || entries.Count is < 1 or > OfflineMapPolicy.VectorTileLimit || area.Zoom < 1 || area.Zoom > area.Detail
            || area.Total != Files(area.Layer, area.Bounds, area.Detail).Count())
            throw new InvalidDataException();
        return package;
    }

    internal IReadOnlyList<OfflineArea> List()
    {
        List<OfflineArea> areas = [];
        if (!Directory.Exists(directory)) return areas;
        foreach (var file in Directory.EnumerateFiles(directory, "*.xmap"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id)) continue;
            try
            {
                using var archive = ZipFile.OpenRead(file);
                areas.Add(Read(archive, id).Area);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            { /* One unreadable local package must not hide the rest of the library. */ }
        }
        return areas.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal void Restore(OfflineArea area)
    {
        using var archive = ZipFile.OpenRead(Archive(area.Id));
        var manifest = Read(archive, area.Id);
        if (area != manifest.Area) throw new InvalidDataException();
        int verified = 0;
        long bytes = 0;
        // Build cache paths from the bounded map grid, never archive filenames.
        foreach (var (z, x, y) in Files(area.Layer, area.Bounds, area.Detail))
        {
            string key = Key(z, x, y);
            if (!manifest.Files.TryGetValue(key, out var sha)) continue;
            var entry = archive.GetEntry(key);
            if (entry == null || entry.Length > MaxTileBytes) throw new InvalidDataException();
            var data = new byte[checked((int)entry.Length)];
            using var input = entry.Open();
            input.ReadExactly(data);
            if (input.ReadByte() != -1 || Convert.ToHexString(SHA256.HashData(data)) != sha) throw new InvalidDataException();
            verified++;
            bytes += data.Length;
            string target = tilePath(z, x, y);
            if (File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            string tmp = target + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                File.WriteAllBytes(tmp, data);
                try { File.Move(tmp, target); }
                catch (IOException) when (File.Exists(target)) { /* A newer cached tile won the race. */ }
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
        }
        if (verified != area.Tiles || bytes != area.Bytes) throw new InvalidDataException();
    }

    internal void Remove(OfflineArea area) => File.Delete(Archive(area.Id));
}
