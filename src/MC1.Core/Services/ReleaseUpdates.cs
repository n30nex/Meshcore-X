using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MC1.Core.Services;

public enum UpdateTarget { Unsupported, WindowsX64, MacX64, MacArm64, LinuxX64, LinuxArm64, DebianX64, DebianArm64, Android }

public sealed record ReleasePackage(string Tag, string Name, long Size, string Sha256)
{
    internal long ChecksumSize { get; init; }
    internal string ChecksumHash { get; init; } = "";
}

public sealed record PublishedRelease(string Tag, ReleasePackage? Package);

/// <summary>Only the stable XCAN release feed and its published binaries. No user, radio or location identifiers.</summary>
public sealed class ReleaseUpdates : IDisposable
{
    private const string Latest = "https://api.github.com/repos/n30nex/Meshcore-X/releases/latest";
    private const string Downloads = "https://github.com/n30nex/Meshcore-X/releases/download/";
    private const long MaxPackageBytes = 256L * 1024 * 1024;
    private const int MaxChecksumBytes = 256;
    private readonly HttpClient _http;

    public ReleaseUpdates(string buildVersion) : this(buildVersion, new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(12),
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    }) { }

    internal ReleaseUpdates(string buildVersion, HttpMessageHandler handler)
    {
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"MeshCore-XCAN/{buildVersion}");
    }

    public void Dispose() => _http.Dispose();

    public static Version? ParseTag(string tag)
    {
        if (string.IsNullOrEmpty(tag) || tag.Length > 40) return null;
        var m = Regex.Match(tag, @"^v?([0-9]{1,4})\.([0-9]{1,4})(?:\.([0-9]{1,4}))?(?:-xcan\.[0-9]+)?\z", RegexOptions.CultureInvariant);
        return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0) : null;
    }

    private static string? AssetName(UpdateTarget target, string tag) => target switch
    {
        UpdateTarget.WindowsX64 => "MeshCore-XCAN-x64.zip",
        UpdateTarget.MacX64 => "MeshCore-XCAN-osx-x64.zip",
        UpdateTarget.MacArm64 => "MeshCore-XCAN-osx-arm64.zip",
        UpdateTarget.LinuxX64 => "MeshCore-XCAN-linux-x64.tar.gz",
        UpdateTarget.LinuxArm64 => "MeshCore-XCAN-linux-arm64.tar.gz",
        UpdateTarget.DebianX64 => "MeshCore-XCAN-linux-x64.deb",
        UpdateTarget.DebianArm64 => "MeshCore-XCAN-linux-arm64.deb",
        UpdateTarget.Android => $"MeshCore-XCAN-{tag.TrimStart('v').Split('-')[0]}-Android.apk",
        _ => null
    };

    public async Task<PublishedRelease> LatestAsync(UpdateTarget target, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await _http.GetAsync(Latest, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("GitHub release unavailable.");
        await response.Content.LoadIntoBufferAsync(512 * 1024, timeout.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("prerelease", out var preview) || preview.ValueKind != JsonValueKind.False ||
            Text(root, "tag_name") is not { } tag || ParseTag(tag) == null)
            throw new InvalidDataException("Invalid public release.");

        var name = AssetName(target, tag);
        if (name == null || !root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array ||
            !FindAsset(assets, tag, name, MaxPackageBytes, out var size, out var hash) ||
            !FindAsset(assets, tag, name + ".sha256", MaxChecksumBytes, out var checksumSize, out var checksumHash))
            return new(tag, null);
        return new(tag, new(tag, name, size, hash) { ChecksumSize = checksumSize, ChecksumHash = checksumHash });
    }

    private static string? Text(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;

    private static bool FindAsset(JsonElement assets, string tag, string name, long limit, out long size, out string hash)
    {
        size = 0;
        hash = "";
        foreach (var item in assets.EnumerateArray())
        {
            if (Text(item, "name") != name) continue;
            if (size != 0 || Text(item, "state") != "uploaded" ||
                Text(item, "browser_download_url") != $"{Downloads}{tag}/{name}" ||
                !item.TryGetProperty("size", out var bytes) || bytes.ValueKind != JsonValueKind.Number ||
                !bytes.TryGetInt64(out size) || size <= 0 || size > limit ||
                Text(item, "digest") is not { } digest || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                !IsHash(digest[7..])) return false;
            hash = digest[7..].ToLowerInvariant();
        }
        return size != 0;
    }

    private static bool IsHash(string value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    // GitHub returns a time-limited HTTPS URL. Never follow redirects to arbitrary hosts or send credentials.
    private async Task<HttpResponseMessage> OpenAssetAsync(string tag, string name, long expectedSize, CancellationToken token)
    {
        var uri = new Uri($"{Downloads}{tag}/{name}");
        for (var hop = 0; hop < 4; hop++)
        {
            var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                if (response.Content.Headers.ContentLength is not { } length || length == expectedSize) return response;
                response.Dispose();
                throw new InvalidDataException("Unexpected release asset size.");
            }
            using (response)
            {
                if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                    throw new HttpRequestException("Release asset unavailable.");
                if (response.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", IsDefaultPort: true } location ||
                    location.UserInfo.Length != 0 ||
                    location.IdnHost is not ("release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                    throw new InvalidDataException("Unexpected release asset destination.");
                uri = location;
            }
        }
        throw new InvalidDataException("Too many release asset redirects.");
    }

    private async Task CheckSidecarAsync(ReleasePackage package, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var response = await OpenAssetAsync(package.Tag, package.Name + ".sha256", package.ChecksumSize, timeout.Token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(MaxChecksumBytes, timeout.Token).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        var line = Encoding.ASCII.GetString(bytes);
        var expected = $"{package.Sha256}  {package.Name}";
        if (bytes.Length != package.ChecksumSize || Convert.ToHexStringLower(SHA256.HashData(bytes)) != package.ChecksumHash ||
            (line != expected && line != expected + "\n" && line != expected + "\r\n"))
            throw new InvalidDataException("Release checksums disagree.");
    }

    public static async Task<bool> MatchesAsync(ReleasePackage package, string path, CancellationToken token)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Length != package.Size || file.Name != package.Name ||
            file.Directory!.Attributes.HasFlag(FileAttributes.ReparsePoint)) return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, true);
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash) == package.Sha256;
    }

    public async Task<string> DownloadAsync(ReleasePackage package, string directory, IProgress<int> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ParseTag(package.Tag) == null || !IsHash(package.Sha256) || !IsHash(package.ChecksumHash) ||
            package.Size is <= 0 or > MaxPackageBytes || package.ChecksumSize is <= 0 or > MaxChecksumBytes ||
            !Enum.GetValues<UpdateTarget>().Any(t => t != UpdateTarget.Unsupported && AssetName(t, package.Tag) == package.Name))
            throw new InvalidDataException("Unrecognized release package.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var ct = timeout.Token;
        progress.Report(0);
        var cache = Directory.CreateDirectory(Path.GetFullPath(directory));
        if (cache.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unexpected update folder link.");
        var slot = cache.CreateSubdirectory("xcan-" + package.Sha256);
        if ((slot.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Unexpected cache link.");
        var destination = new FileInfo(Path.Combine(slot.FullName, package.Name));
        if (destination.LinkTarget != null) throw new IOException("Unexpected package link.");
        if (await MatchesAsync(package, destination.FullName, ct).ConfigureAwait(false))
        {
            progress.Report(100);
            return destination.FullName;
        }
        await CheckSidecarAsync(package, ct).ConfigureAwait(false);
        using var response = await OpenAssetAsync(package.Tag, package.Name, package.Size, ct).ConfigureAwait(false);
        var partial = Path.Combine(slot.FullName, $"{Guid.NewGuid():N}.part");
        try
        {
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            await using (var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int last = 0;
                int read;
                while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > package.Size) throw new InvalidDataException("Oversized release package.");
                    sha.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    var percent = (int)Math.Min(99, total * 100 / package.Size);
                    if (percent > last)
                    {
                        last = percent;
                        progress.Report(percent);
                    }
                }
                if (total != package.Size || Convert.ToHexStringLower(sha.GetHashAndReset()) != package.Sha256)
                    throw new InvalidDataException("Release package verification failed.");
            }
            ct.ThrowIfCancellationRequested();
            File.Move(partial, destination.FullName, overwrite: true);
        }
        finally { File.Delete(partial); }
        progress.Report(100);
        PruneCache(cache, package);
        return destination.FullName;
    }

    private static void PruneCache(DirectoryInfo cache, ReleasePackage current)
    {
        // Only clean XCAN package slots, keeping the previous one for an interrupted handoff.
        try
        {
            var older = cache.EnumerateDirectories()
                .Where(d => d.Name.StartsWith("xcan-", StringComparison.Ordinal) && IsHash(d.Name[5..]) &&
                    d.Name != "xcan-" + current.Sha256 && !d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .OrderByDescending(d => d.LastWriteTimeUtc).Skip(1);
            foreach (var dir in older)
            {
                foreach (var file in dir.EnumerateFiles())
                {
                    if (file.LinkTarget != null || (file.Name != current.Name &&
                        !(current.Name.EndsWith(".apk", StringComparison.Ordinal) &&
                          Regex.IsMatch(file.Name, @"^MeshCore-XCAN-[0-9]{1,4}\.[0-9]{1,4}(?:\.[0-9]{1,4})?-Android\.apk\z")))) continue;
                    file.Delete();
                }
                if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* best effort */ }
    }
}
