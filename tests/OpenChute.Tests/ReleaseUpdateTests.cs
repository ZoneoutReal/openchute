using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using OpenChute.Core;

namespace OpenChute.Tests;

public sealed class ReleaseUpdateTests
{
    private static readonly byte[] Payload = [0x4d, 0x5a, 0x01, 0x02];
    private static readonly string Digest = Convert.ToHexString(SHA256.HashData(Payload)).ToLowerInvariant();
    private const string AssetName = "OpenChute-0.3.0-win-arm64-setup.exe";
    private const string AssetUrl = ReleaseUpdate.ReleasesUrl + "/download/v0.3.0/" + AssetName;

    private static JsonElement Manifest(bool prerelease = false, bool draft = false, string? digest = null,
        string url = AssetUrl, string tag = "v0.3.0", long size = 4) =>
        JsonSerializer.SerializeToElement(new
        {
            prerelease, draft, tag_name = tag,
            assets = new[] { new
            {
                name = AssetName, state = "uploaded", browser_download_url = url,
                digest = digest ?? "sha256:" + Digest, size
            } }
        });

    [Fact]
    public void StableUpdateMustMatchNativeArchitectureAndBeNewer()
    {
        var update = ReleaseUpdate.Parse(Manifest(), new(0, 2, 1), "win-arm64");
        Assert.NotNull(update);
        Assert.Equal(new Version(0, 3, 0), update.Version);
        Assert.Equal(AssetUrl, update.Download.AbsoluteUri);
        Assert.Null(ReleaseUpdate.Parse(Manifest(), new(0, 2, 1), "win-x64"));
        Assert.Null(ReleaseUpdate.Parse(Manifest(), new(0, 3, 0), "win-arm64"));
        Assert.Null(ReleaseUpdate.Parse(Manifest(), new(0, 4, 0), "win-arm64"));
        Assert.Null(ReleaseUpdate.Parse(Manifest(prerelease: true), new(0, 2, 1), "win-arm64"));
        Assert.Null(ReleaseUpdate.Parse(Manifest(draft: true), new(0, 2, 1), "win-arm64"));
        Assert.Null(ReleaseUpdate.Parse(Manifest(tag: "v0.3.0-beta"), new(0, 2, 1), "win-arm64"));
    }

    [Fact]
    public void RejectUnverifiedOrUnexpectedAssets()
    {
        Assert.Throws<InvalidDataException>(() => ReleaseUpdate.Parse(Manifest(digest: "sha256:invalid"), new(0, 2, 1), "win-arm64"));
        Assert.Throws<InvalidDataException>(() => ReleaseUpdate.Parse(Manifest(url: "https://example.com/setup.exe"), new(0, 2, 1), "win-arm64"));
        Assert.Throws<InvalidDataException>(() => ReleaseUpdate.Parse(Manifest(size: long.MaxValue), new(0, 2, 1), "win-arm64"));
    }

    [Fact]
    public async Task DownloadVerifiesBytesAndRejectsTamperingAndExternalRedirects()
    {
        var update = ReleaseUpdate.Parse(Manifest(), new(0, 2, 1), "win-arm64")!;
        string directory = Path.Combine(Path.GetTempPath(), "OpenChute-update-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var client = new HttpClient(new FakeHandler(_ => new(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Payload)
            })))
            {
                string path = await update.DownloadAsync(client, directory, CancellationToken.None);
                Assert.Equal(".exe", Path.GetExtension(path));
                Assert.Equal(Payload, await File.ReadAllBytesAsync(path));
                File.Delete(path);
            }
            using (var client = new HttpClient(new FakeHandler(_ => new(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([0x4d, 0x5a, 0x03, 0x04])
            })))
                await Assert.ThrowsAsync<InvalidDataException>(() => update.DownloadAsync(client, directory, CancellationToken.None));

            int requests = 0;
            using (var client = new HttpClient(new FakeHandler(_ =>
            {
                requests++;
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri("https://example.com/setup.exe");
                return response;
            })))
                await Assert.ThrowsAsync<InvalidDataException>(() => update.DownloadAsync(client, directory, CancellationToken.None));
            Assert.Equal(1, requests);
            Assert.Empty(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
