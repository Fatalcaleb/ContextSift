using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;

namespace ContextSift.Windows;

internal sealed record WindowsUpdate(Version Version, long AssetId, long Size, byte[] Digest);

internal sealed class GitHubUpdater : IDisposable
{
    public const string Repository = "Fatalcaleb/ContextSift";
    public const string InstallerName = "ContextSift-Setup.exe";
    private const long MaxInstallerBytes = 300L * 1024 * 1024;
    private const int MaxReleaseBytes = 1024 * 1024;
    private const int MaxRedirects = 3;
    private static readonly Uri Api = new($"https://api.github.com/repos/{Repository}/releases/");
    private static readonly string[] AssetHosts =
        ["release-assets.githubusercontent.com", "objects.githubusercontent.com", "github-releases.githubusercontent.com"];

    private readonly HttpClient http;

    public GitHubUpdater() : this(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
    }

    internal GitHubUpdater(HttpMessageHandler handler)
    {
        http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<WindowsUpdate?> CheckAsync(Version installed, string token, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await SendAsync(new Uri(Api, "latest"), token, "application/vnd.github+json", timeout.Token);
        EnsureGitHubSuccess(response);
        if (response.Content.Headers.ContentLength > MaxReleaseBytes)
            throw new InvalidDataException("The GitHub release response is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var json = new MemoryStream();
        await CopyBoundedAsync(stream, json, MaxReleaseBytes, null, null, timeout.Token);
        json.Position = 0;
        using var parsed = await JsonDocument.ParseAsync(json, cancellationToken: timeout.Token);
        var release = parsed.RootElement;
        if (release.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("GitHub did not return valid release metadata.");
        if (IsTrue(release, "draft") || IsTrue(release, "prerelease"))
            return null;

        var tag = StringProperty(release, "tag_name");
        if (!TryVersion(tag, out var version))
            throw new InvalidDataException("The latest GitHub release must have a version tag such as v1.2.0.");
        if (version <= installed)
            return null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The latest release does not list a Windows installer.");
        var matching = assets.EnumerateArray().Where(asset => asset.ValueKind == JsonValueKind.Object &&
            StringProperty(asset, "name") == InstallerName && StringProperty(asset, "state") == "uploaded").ToArray();
        if (matching.Length != 1)
            throw new InvalidDataException($"The latest release must contain one uploaded {InstallerName}.");
        var entry = matching[0];
        var digest = StringProperty(entry, "digest");
        if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
            !digest[7..].All(Uri.IsHexDigit))
            throw new InvalidDataException("GitHub did not provide a valid SHA-256 checksum for the installer.");
        if (!ReadLong(entry, "id", out var id) || id <= 0 ||
            !ReadLong(entry, "size", out var size) || size is <= 0 or > MaxInstallerBytes)
            throw new InvalidDataException("GitHub reported an invalid installer size or asset ID.");

        return new(version, id, size, Convert.FromHexString(digest[7..]));
    }

    public async Task<string> DownloadAsync(WindowsUpdate update, string token, string updateRoot,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(12));
        var destination = Path.Combine(updateRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(destination);
        var part = Path.Combine(destination, InstallerName + ".part");
        var final = Path.Combine(destination, InstallerName);
        try
        {
            var uri = new Uri(Api, $"assets/{update.AssetId.ToString(CultureInfo.InvariantCulture)}");
            var initial = true;
            for (var redirect = 0; redirect <= MaxRedirects; redirect++)
            {
                using var response = await SendAsync(uri, initial ? token : null, "application/octet-stream", timeout.Token);
                initial = false;
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                {
                    if (redirect == MaxRedirects || response.Headers.Location is not { } location ||
                        !Uri.TryCreate(uri, location, out var target) || !IsTrustedAssetUrl(target))
                        throw new InvalidDataException("GitHub returned an unsupported installer redirect.");
                    uri = target;
                    continue;
                }

                EnsureGitHubSuccess(response);
                if (response.Content.Headers.ContentLength is long length && length != update.Size)
                    throw new InvalidDataException("The installer size did not match the GitHub release.");
                await using (var stream = await response.Content.ReadAsStreamAsync(timeout.Token))
                await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
                using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var written = await CopyBoundedAsync(stream, file, update.Size, hash, progress, timeout.Token);
                    if (written != update.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), update.Digest))
                        throw new InvalidDataException("The installer checksum or size did not match the GitHub release. Nothing was installed.");
                }
                File.Move(part, final);
                return final;
            }
            throw new InvalidDataException("GitHub redirected the installer too many times.");
        }
        finally
        {
            if (!File.Exists(final))
            {
                File.Delete(part);
                Directory.Delete(destination);
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(Uri uri, string? token, string mediaType, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("ContextSift-Updater/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(mediaType));
        if (uri.Host.Equals(Api.Host, StringComparison.OrdinalIgnoreCase))
        {
            request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
            if (!string.IsNullOrEmpty(token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    private static async Task<long> CopyBoundedAsync(Stream input, Stream output, long maximum,
        IncrementalHash? hash, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var buffer = new byte[128 * 1024];
        long total = 0;
        var lastPercentage = -1;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (read > maximum - total)
                throw new InvalidDataException("The GitHub download exceeded its expected size.");
            total += read;
            hash?.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            var percentage = (int)(total * 100 / maximum);
            if (progress is not null && percentage != lastPercentage)
            {
                progress.Report(percentage);
                lastPercentage = percentage;
            }
        }
        return total;
    }

    private static bool IsTrustedAssetUrl(Uri uri) => uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 && AssetHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase);

    private static void EnsureGitHubSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.OK)
            return;
        throw new InvalidDataException(response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "GitHub rejected the update token. Check whether it has expired.",
            HttpStatusCode.Forbidden => "GitHub denied the update request. Check token permissions or try again later.",
            HttpStatusCode.NotFound => "GitHub could not find a published release. If the repository is private, enter a GitHub update token.",
            _ => $"GitHub returned HTTP {(int)response.StatusCode}."
        });
    }

    private static bool TryVersion(string? tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (tag is null || !tag.StartsWith('v') || !Version.TryParse(tag[1..], out var parsed) ||
            parsed.Build < 0 || parsed.Revision >= 0 || parsed.ToString(3) != tag[1..])
            return false;
        version = parsed;
        return true;
    }

    private static bool IsTrue(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? StringProperty(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool ReadLong(JsonElement element, string name, out long number)
    {
        number = 0;
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out number);
    }

    public void Dispose() => http.Dispose();
}
