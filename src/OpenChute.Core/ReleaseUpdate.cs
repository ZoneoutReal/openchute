using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenChute.Core;

public sealed record ReleaseUpdate(Version Version, Uri Download, string Sha256, long Size)
{
    public const string ReleasesUrl = "https://github.com/ZoneoutReal/openchute/releases";
    private const string LatestUrl = "https://api.github.com/repos/ZoneoutReal/openchute/releases/latest";
    private const long MaximumInstallerSize = 300L * 1024 * 1024;

    public static async Task<ReleaseUpdate?> CheckAsync(HttpClient client, Version installed,
        string architecture, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestUrl);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("OpenChute", installed.ToString(3)));
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        return Parse(json.RootElement, installed, architecture);
    }

    public static ReleaseUpdate? Parse(JsonElement release, Version installed, string architecture)
    {
        if (architecture is not ("win-x64" or "win-arm64"))
            return null;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            return null;
        string? tag = release.GetProperty("tag_name").GetString();
        if (tag is null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version) ||
            version.Build < 0 || version.Revision >= 0 || tag != "v" + version.ToString(3) ||
            version <= installed)
            return null;

        string filename = $"OpenChute-{version}-{architecture}-setup.exe";
        string expectedUrl = $"{ReleasesUrl}/download/{tag}/{filename}";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != filename)
                continue;
            if (asset.GetProperty("state").GetString() != "uploaded" ||
                asset.GetProperty("browser_download_url").GetString() != expectedUrl ||
                !asset.TryGetProperty("digest", out var digestElement) ||
                digestElement.GetString() is not { } digest ||
                !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71 ||
                !digest[7..].All(Uri.IsHexDigit) ||
                !asset.GetProperty("size").TryGetInt64(out long size) ||
                size <= 0 || size > MaximumInstallerSize)
                throw new InvalidDataException("The release installer has incomplete or invalid verification information.");
            return new(version, new Uri(expectedUrl), digest[7..], size);
        }
        return null;
    }

    // The caller supplies a client without automatic redirects. Follow only the official
    // GitHub download hosts; API and model credentials are never attached.
    public async Task<string> DownloadAsync(HttpClient client, string directory, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".download");
        string destination = Path.ChangeExtension(temporary, ".exe");
        try
        {
            Uri location = Download;
            HttpResponseMessage? response = null;
            try
            {
                for (int redirects = 0; redirects <= 5; redirects++)
                {
                    if (location.Scheme != "https" ||
                        location.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com") ||
                        !location.IsDefaultPort || !string.IsNullOrEmpty(location.UserInfo))
                        throw new InvalidDataException("The installer download redirected outside GitHub.");
                    response = await client.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, token);
                    if ((int)response.StatusCode is < 300 or > 399)
                        break;
                    location = new Uri(location, response.Headers.Location ??
                        throw new InvalidDataException("The installer download has no redirect location."));
                    response.Dispose();
                    response = null;
                }
                if (response is null)
                    throw new InvalidDataException("The installer download redirected too many times.");
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is { } length && length != Size)
                    throw new InvalidDataException("The installer download has an unexpected size.");
                await using var source = await response.Content.ReadAsStreamAsync(token);
                await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 81920, FileOptions.Asynchronous))
                {
                    byte[] buffer = new byte[81920];
                    long total = 0;
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    int count;
                    while ((count = await source.ReadAsync(buffer, token)) != 0)
                    {
                        total += count;
                        if (total > Size)
                            throw new InvalidDataException("The installer download exceeds the expected size.");
                        hash.AppendData(buffer, 0, count);
                        await target.WriteAsync(buffer.AsMemory(0, count), token);
                    }
                    if (total != Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The installer failed its SHA-256 verification.");
                }
                File.Move(temporary, destination);
                return destination;
            }
            finally { response?.Dispose(); }
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
