using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MC1.Core.Services;
using Xunit;

namespace MC1.Core.Tests;

public sealed class ReleaseUpdatesTests : IDisposable
{
    private const string Api = "https://api.github.com/repos/n30nex/Meshcore-X/releases/latest";
    private const string Assets = "https://github.com/n30nex/Meshcore-X/releases/download/1.11/";
    private const string Windows = "MeshCore-XCAN-x64.zip";
    private static readonly byte[] Payload = new byte[100_000];
    private static readonly string Digest = Hash(Payload);
    private readonly string _cache = Directory.CreateTempSubdirectory("xcan-release-tests-").FullName;

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static byte[] Sidecar(string name) => Encoding.ASCII.GetBytes($"{Digest}  {name}\r\n");

    private static object Asset(string name, byte[] data) => new
    {
        name, size = data.Length, digest = "sha256:" + Hash(data), state = "uploaded", browser_download_url = Assets + name
    };

    private static string Feed(string name = Windows, byte[]? checksum = null) => JsonSerializer.Serialize(new
    {
        tag_name = "1.11",
        draft = false,
        prerelease = false,
        assets = new[] { Asset(name, Payload), Asset(name + ".sha256", checksum ?? Sidecar(name)) }
    });

    private static HttpResponseMessage Body(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(location) } };

    private sealed class FakeGitHub(string metadata, Func<string, HttpResponseMessage>? respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("MeshCore-XCAN/1.10.0", request.Headers.UserAgent.ToString());
            Assert.Null(request.Headers.Authorization);
            var url = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(url == Api ? Body(Encoding.UTF8.GetBytes(metadata)) :
                respond?.Invoke(url) ?? throw new InvalidOperationException("Unexpected download"));
        }
    }

    private static ReleaseUpdates Client(string metadata, Func<string, HttpResponseMessage>? respond = null) =>
        new("1.10.0", new FakeGitHub(metadata, respond));

    private sealed class InlineProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    [Theory]
    [InlineData(UpdateTarget.WindowsX64, Windows)]
    [InlineData(UpdateTarget.MacX64, "MeshCore-XCAN-osx-x64.zip")]
    [InlineData(UpdateTarget.MacArm64, "MeshCore-XCAN-osx-arm64.zip")]
    public async Task ManualDownloadsDoNotChangeTheUpdaterPackage(UpdateTarget target, string original)
    {
        var manual = original.Replace("XCAN-", "XCAN-1.11-");
        var metadata = JsonSerializer.Serialize(new
        {
            tag_name = "1.11", draft = false, prerelease = false,
            assets = new[]
            {
                Asset(manual, Payload), Asset(manual + ".sha256", Sidecar(manual)),
                Asset(original, Payload), Asset(original + ".sha256", Sidecar(original))
            }
        });
        using var feed = Client(metadata);
        var package = Assert.IsType<ReleasePackage>((await feed.LatestAsync(target, default)).Package);
        Assert.Equal(original, package.Name);
        Assert.Equal(Hash(Sidecar(original)), package.ChecksumHash);
    }

    [Theory]
    [InlineData(UpdateTarget.WindowsX64, Windows)]
    [InlineData(UpdateTarget.LinuxX64, "MeshCore-XCAN-linux-x64.tar.gz")]
    [InlineData(UpdateTarget.LinuxArm64, "MeshCore-XCAN-linux-arm64.tar.gz")]
    [InlineData(UpdateTarget.DebianX64, "MeshCore-XCAN-linux-x64.deb")]
    [InlineData(UpdateTarget.DebianArm64, "MeshCore-XCAN-linux-arm64.deb")]
    [InlineData(UpdateTarget.MacX64, "MeshCore-XCAN-osx-x64.zip")]
    [InlineData(UpdateTarget.MacArm64, "MeshCore-XCAN-osx-arm64.zip")]
    [InlineData(UpdateTarget.Android, "MeshCore-XCAN-1.11-Android.apk")]
    public async Task SelectsExactPlatformAndDoesNotDownloadDuringCheck(UpdateTarget target, string filename)
    {
        using var feed = Client(Feed(filename));
        var release = await feed.LatestAsync(target, default);
        var package = Assert.IsType<ReleasePackage>(release.Package);
        Assert.Equal("1.11", release.Tag);
        Assert.Equal(filename, package.Name);
        Assert.Equal(Payload.Length, package.Size);
        Assert.Equal(Digest, package.Sha256);
        Assert.Null((await feed.LatestAsync(UpdateTarget.Unsupported, default)).Package);
    }

    [Theory]
    [InlineData("\"draft\":false", "\"draft\":true")]
    [InlineData("\"prerelease\":false", "\"prerelease\":true")]
    [InlineData("1.11", "1.11-preview.1")]
    [InlineData("1.11", "../1.11")]
    [InlineData("tag_name", "wrong")]
    public async Task RejectsUnpublishedOrUntrustedRelease(string before, string after)
    {
        using var feed = Client(Feed().Replace(before, after));
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.LatestAsync(UpdateTarget.WindowsX64, default));
    }

    [Theory]
    [InlineData("uploaded", "open")]
    [InlineData(".sha256", ".txt")]
    [InlineData("sha256:", "sha1:")]
    [InlineData("100000", "9999999999")]
    [InlineData("100000", "-1")]
    [InlineData("github.com/n30nex/", "github.com/another-fork/")]
    [InlineData("download/1.11/", "download/1.10/")]
    [InlineData("MeshCore-XCAN-x64.zip", "MeshCore-XCAN-Preview-x64.zip")]
    public async Task NoPackageWhenAssetOrChecksumIsUntrusted(string before, string after)
    {
        using var feed = Client(Feed().Replace(before, after));
        Assert.Null((await feed.LatestAsync(UpdateTarget.WindowsX64, default)).Package);
    }

    [Fact]
    public void StableUpgradePreservesTheSeparateWindowsProfile()
    {
        Assert.Equal(AppPaths.UpdaterProfile,
            AppPaths.ProfileForExecutable("MeshCore-XCAN", AppPaths.UpdaterExecutable));
        Assert.Equal("MeshCore-XCAN", AppPaths.ProfileForExecutable("MeshCore-XCAN", "MeshCore-XCAN-x64.exe"));
        Assert.Equal("MeshCore-XCAN", AppPaths.ProfileForExecutable("MeshCore-XCAN", null));
        Assert.Equal("OtherPreview", AppPaths.ProfileForExecutable("OtherPreview", AppPaths.UpdaterExecutable));
    }

    [Fact]
    public async Task RequiresOneUnambiguousAsset()
    {
        using var feed = Client(Feed().Replace("\"assets\":[", "\"assets\":[" + JsonSerializer.Serialize(Asset(Windows, Payload)) + ","));
        Assert.Null((await feed.LatestAsync(UpdateTarget.WindowsX64, default)).Package);
    }

    [Fact]
    public async Task ChecksBothFilesAndRevalidatesTheCacheBeforeReuse()
    {
        const string cdn = "https://release-assets.githubusercontent.com/example";
        var downloads = 0;
        using var feed = Client(Feed(), url =>
        {
            downloads++;
            return url switch
            {
                Assets + Windows + ".sha256" => Body(Sidecar(Windows)),
                Assets + Windows => Redirect(cdn),
                cdn => Body(Payload),
                _ => throw new InvalidOperationException()
            };
        });
        var package = (await feed.LatestAsync(UpdateTarget.WindowsX64, default)).Package!;
        var values = new List<int>();
        var progress = new InlineProgress(values.Add);
        var path = await feed.DownloadAsync(package, _cache, progress, default);
        Assert.Equal(Windows, Path.GetFileName(path));
        Assert.True(await ReleaseUpdates.MatchesAsync(package, path, default));
        Assert.False(await ReleaseUpdates.MatchesAsync(package with { Sha256 = new string('0', 64) }, path, default));
        Assert.Equal(Payload, File.ReadAllBytes(path));
        Assert.Equal(0, values.First());
        Assert.Equal(100, values.Last());
        Assert.Equal(values.Distinct().Order(), values);
        Assert.Equal(path, await feed.DownloadAsync(package, _cache, progress, default));
        Assert.Equal(3, downloads);
        File.WriteAllBytes(path, Enumerable.Repeat((byte)1, Payload.Length).ToArray());
        Assert.Equal(path, await feed.DownloadAsync(package, _cache, progress, default));
        Assert.Equal(Payload, File.ReadAllBytes(path));
        Assert.Equal(6, downloads);
    }

    [Theory]
    [InlineData("http://release-assets.githubusercontent.com/win")]
    [InlineData("https://release-assets.githubusercontent.com.invalid/win")]
    [InlineData("https://user@objects.githubusercontent.com/win")]
    [InlineData("https://release-assets.githubusercontent.com:8443/win")]
    [InlineData("https://127.0.0.1/win")]
    public async Task RejectsUnexpectedRedirectBeforeFollowingIt(string location)
    {
        using var feed = Client(Feed(), url =>
        {
            Assert.Equal(Assets + Windows + ".sha256", url);
            return Redirect(location);
        });
        var package = (await feed.LatestAsync(UpdateTarget.WindowsX64, default)).Package!;
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.DownloadAsync(package, _cache, new InlineProgress(_ => { }), default));
    }

    [Theory]
    [InlineData("wrong name")]
    [InlineData("wrong checksum")]
    [InlineData("tampered sidecar")]
    [InlineData("tampered payload")]
    [InlineData("oversize")]
    [InlineData("truncated")]
    public async Task RejectsTamperingWithoutPublishingPartialFiles(string kind)
    {
        var checksum = kind switch
        {
            "wrong name" => Sidecar("MeshCore-XCAN-x86.zip"),
            "wrong checksum" => Encoding.ASCII.GetBytes($"{new string('a', 64)}  {Windows}\n"),
            _ => Sidecar(Windows)
        };
        using var feed = Client(Feed(checksum: checksum), url =>
        {
            if (url.EndsWith(".sha256", StringComparison.Ordinal))
                return Body(kind == "tampered sidecar" ? new byte[checksum.Length] : checksum);
            var bytes = kind switch
            {
                "oversize" => new byte[Payload.Length + 1],
                "truncated" => new byte[Payload.Length - 1],
                "tampered payload" => Enumerable.Repeat((byte)1, Payload.Length).ToArray(),
                _ => throw new InvalidOperationException("Bad sidecar accepted")
            };
            var response = Body(bytes);
            response.Content.Headers.ContentLength = null; // streaming response without a length
            return response;
        });
        var package = (await feed.LatestAsync(UpdateTarget.WindowsX64, default)).Package!;
        var progress = new InlineProgress(value => Assert.NotEqual(100, value));
        await Assert.ThrowsAsync<InvalidDataException>(() => feed.DownloadAsync(package, _cache, progress, default));
        Assert.Empty(Directory.EnumerateFiles(_cache, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CancelMidTransferLeavesNoPendingFileAndKeepsUnrelatedFiles()
    {
        using var feed = Client(Feed(), url => Body(url.EndsWith(".sha256", StringComparison.Ordinal) ? Sidecar(Windows) : Payload));
        var package = (await feed.LatestAsync(UpdateTarget.WindowsX64, default)).Package!;
        var unrelated = Path.Combine(_cache, "other.part");
        File.WriteAllText(unrelated, "keep");
        using var source = new CancellationTokenSource();
        var progress = new InlineProgress(percent => { if (percent > 0) source.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => feed.DownloadAsync(package, _cache, progress, source.Token));
        Assert.Equal(unrelated, Assert.Single(Directory.EnumerateFiles(_cache, "*", SearchOption.AllDirectories)));
    }
}
