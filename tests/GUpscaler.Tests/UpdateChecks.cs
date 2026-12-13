using GUpscaler;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

static class UpdateChecks
{
    public static async Task Run()
    {
        static void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); }
        static void Reject(Action action) { try { action(); } catch (Exception e) when (e is ArgumentException or InvalidDataException or JsonException) { return; } throw new Exception("Unsafe update accepted"); }
        foreach (var repository in new[] { "", "../repo", "user/repo/extra", "https://evil.test/user/repo", "user/repo?x=1" })
            Reject(() => new GitHubUpdates(repository));
        var updater = new GitHubUpdates("owner/GUpscaler");
        string Release(string tag = "v0.2.0", bool prerelease = false, string? url = null, string? digest = null) => JsonSerializer.Serialize(new
        {
            tag_name = tag, draft = false, prerelease, html_url = "https://github.com/owner/GUpscaler/releases/tag/" + tag,
            assets = new[] { new { name = "GUpscaler-Setup.exe", size = 123, browser_download_url = url ?? "https://github.com/owner/GUpscaler/releases/download/" + tag + "/GUpscaler-Setup.exe", digest = digest ?? "sha256:" + new string('a', 64) } }
        });
        Check(updater.ParseRelease(Release(), new(0, 1, 0))?.Version == new Version(0, 2, 0), "GitHub stable update selected");
        Check(updater.ParseRelease(Release(), new(0, 2, 0)) is null && updater.ParseRelease(Release(), new(1, 0, 0)) is null, "updates never downgrade or reinstall current version");
        Check(updater.ParseRelease(Release(prerelease: true), new(0, 1, 0)) is null, "prereleases ignored");
        Reject(() => updater.ParseRelease(Release(tag: "v0.2.0;exit"), new(0, 1, 0)));
        Reject(() => updater.ParseRelease(Release(url: "https://evil.test/payload.zip"), new(0, 1, 0)));
        Reject(() => updater.ParseRelease(Release(digest: "sha256:bad"), new(0, 1, 0)));
        Check(true, "update metadata rejects injected tags, foreign URLs and missing SHA-256");
        var directory = Path.Combine(Path.GetTempPath(), "GUpscaler-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using var http = new HttpClient(new ReplyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("tampered")) }));
        var networkUpdater = new GitHubUpdates("owner/GUpscaler", http);
        var release = updater.ParseRelease(Release(), new(0, 1, 0))!;
        try { await networkUpdater.Download(release with { Size = 8 }, Path.Combine(directory, "download.exe"), null, CancellationToken.None); throw new Exception("Tampered download accepted"); }
        catch (InvalidDataException) { }
        Check(!File.Exists(Path.Combine(directory, "download.exe")), "bad download is rejected and removed");
        var validBytes = Encoding.UTF8.GetBytes("verified");
        using var good = new HttpClient(new ReplyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(validBytes) }));
        await new GitHubUpdates("owner/GUpscaler", good).Download(release with { Size = validBytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(validBytes)) }, Path.Combine(directory, "valid.exe"), null, CancellationToken.None);
        Check(File.ReadAllBytes(Path.Combine(directory, "valid.exe")).SequenceEqual(validBytes), "update downloader accepts matching size and SHA-256");
        using var redirect = new HttpClient(new ReplyHandler(_ => new HttpResponseMessage(HttpStatusCode.Redirect) { Headers = { Location = new Uri("https://evil.test/payload.exe") } }));
        try { await new GitHubUpdates("owner/GUpscaler", redirect).Download(release, Path.Combine(directory, "redirect.exe"), null, CancellationToken.None); throw new Exception("Foreign redirect accepted"); } catch (InvalidDataException) { }
        Check(!File.Exists(Path.Combine(directory, "redirect.exe")), "update redirects outside GitHub are refused");
        using var offline = new HttpClient(new ReplyHandler(_ => throw new HttpRequestException("Offline")));
        try { await new GitHubUpdates("owner/GUpscaler", offline).Check(new(0, 1, 0), CancellationToken.None); throw new Exception("Offline check ignored"); } catch (HttpRequestException) { }
        using var missing = new HttpClient(new ReplyHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));
        Check(await new GitHubUpdates("owner/GUpscaler", missing).Check(new(0, 1, 0), CancellationToken.None) is null, "empty GitHub repository handled without crashing");
        var officialArchive = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../.tools/ffmpeg-8.1.1-official.7z"));
        if (!File.Exists(officialArchive)) officialArchive = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../.tools/ffmpeg.7z"));
        if (File.Exists(officialArchive))
        {
            await ToolBootstrapper.InstallArchive(officialArchive, Path.Combine(directory, "bootstrap"), CancellationToken.None);
            Check(File.Exists(Path.Combine(directory, "bootstrap", "bin", "ffmpeg.exe")), "first-run tools install verifies the official archive and both binary hashes");
        }
        Check(ToolBootstrapper.DefaultDirectory == @"C:\ffmpeg", @"FFmpeg defaults to C:\ffmpeg");
        Console.WriteLine("Update test artifacts: " + directory);
    }
    sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(reply(request));
    }
}
