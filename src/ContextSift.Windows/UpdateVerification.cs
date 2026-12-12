using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ContextSift.Windows;

internal static class UpdateVerification
{
    private static readonly byte[] Installer = "ContextSift package fixture"u8.ToArray();
    private static readonly Version Installed = new(1, 1, 0);
    private const string Token = "github_pat_TEST_ONLY";

    public static async Task RunAsync(string folder)
    {
        var destination = Path.Combine(folder, "upgrade-" + Guid.NewGuid().ToString("N"));
        using (var publicUpdater = new GitHubUpdater(new Response(request =>
        {
            Require(request.Headers.Authorization is null, "A public release check sent credentials.");
            return Release("v1.2.0");
        })))
        {
            var publicRelease = await publicUpdater.CheckAsync(Installed, "", CancellationToken.None);
            Require(publicRelease?.Version == new Version(1, 2, 0), "Public GitHub release not detected.");
        }

        var requests = 0;
        using (var updater = new GitHubUpdater(new Response(request =>
        {
            requests++;
            if (request.RequestUri!.Host == "release-assets.githubusercontent.com")
            {
                Require(request.Headers.Authorization is null, "The GitHub token was sent to the asset host.");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Installer) };
            }
            Require(request.RequestUri.Host == "api.github.com" && request.Headers.Authorization?.Parameter == Token,
                "Private update request lacked its GitHub token.");
            if (request.RequestUri.AbsolutePath.EndsWith("/latest", StringComparison.Ordinal))
                return Release("v1.2.0");
            Require(request.RequestUri.AbsolutePath.EndsWith("/assets/123"), "Unexpected installer asset ID.");
            return Redirect("https://release-assets.githubusercontent.com/file");
        })))
        {
            var release = await updater.CheckAsync(Installed, Token, CancellationToken.None) ??
                throw new InvalidOperationException("Private GitHub release not detected.");
            var download = await updater.DownloadAsync(release, Token, destination, null, CancellationToken.None);
            Require((await File.ReadAllBytesAsync(download)).SequenceEqual(Installer), "Verified installer bytes changed.");
            Require(requests == 3, "The update did not use the expected release and asset flow.");
        }

        foreach (var tag in new[] { "v1.0.0", "v1.1.0" })
        {
            using var updater = new GitHubUpdater(new Response(_ => Release(tag)));
            Require(await updater.CheckAsync(Installed, "", CancellationToken.None) is null, "Updater offered an older or equal build.");
        }
        using (var updater = new GitHubUpdater(new Response(_ => Release("v2.0.0", prerelease: true))))
            Require(await updater.CheckAsync(Installed, "", CancellationToken.None) is null, "Updater offered a prerelease.");

        using (var updater = new GitHubUpdater(new Response(_ => Release("v1.2.0", digest: ""))))
            await RejectAsync(() => updater.CheckAsync(Installed, "", CancellationToken.None), "checksum");

        var next = new WindowsUpdate(new(1, 2, 0), 123, Installer.LongLength, SHA256.HashData(Installer));
        var invalidRedirect = Path.Combine(destination, "invalid-redirect");
        using (var updater = new GitHubUpdater(new Response(_ => Redirect("https://example.com/installer.exe"))))
            await RejectAsync(() => updater.DownloadAsync(next, Token, invalidRedirect, null, CancellationToken.None), "redirect");
        Require(!Directory.EnumerateFileSystemEntries(invalidRedirect).Any(), "Redirect refusal left a partial installer.");

        var corruptDownload = Path.Combine(destination, "corrupt");
        using (var updater = new GitHubUpdater(new Response(_ => new(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(new byte[Installer.Length])
        })))
            await RejectAsync(() => updater.DownloadAsync(next, Token, corruptDownload, null, CancellationToken.None), "checksum");
        Require(!Directory.EnumerateFileSystemEntries(corruptDownload).Any(), "Checksum failure left a partial installer.");

        var cancelDownload = Path.Combine(destination, "cancelled");
        using (var updater = new GitHubUpdater(new Response(_ => throw new OperationCanceledException())))
        {
            try { await updater.DownloadAsync(next, Token, cancelDownload, null, CancellationToken.None); }
            catch (OperationCanceledException) { }
        }
        Require(!Directory.EnumerateFileSystemEntries(cancelDownload).Any(), "Cancellation left a partial installer.");
    }

    private static HttpResponseMessage Release(string tag, string? digest = null, bool prerelease = false) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(JsonSerializer.Serialize(new
        {
            tag_name = tag, draft = false, prerelease,
            assets = new[] { new { name = GitHubUpdater.InstallerName, state = "uploaded", id = 123, size = Installer.LongLength,
                digest = digest ?? "sha256:" + Convert.ToHexString(SHA256.HashData(Installer)) } }
        }), Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Redirect(string url)
    {
        var result = new HttpResponseMessage(HttpStatusCode.Redirect);
        result.Headers.Location = new Uri(url);
        return result;
    }

    private static async Task RejectAsync(Func<Task> work, string reason)
    {
        try { await work(); }
        catch (InvalidDataException error) when (error.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidOperationException($"Expected the updater to reject the {reason}.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    private sealed class Response(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(respond(request));
    }
}
