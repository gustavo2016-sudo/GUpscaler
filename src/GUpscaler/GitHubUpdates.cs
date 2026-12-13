using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace GUpscaler;

public sealed record UpdateRelease(Version Version, Uri DownloadUrl, string Sha256, long Size, Uri Page);

public sealed class GitHubUpdates
{
    public const string AssetName = "GUpscaler-Setup.exe";
    public static string Repository => typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GitHubRepository")?.Value ?? "";
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromMinutes(15) };
    private readonly string repository;
    private readonly HttpClient http;

    public GitHubUpdates(string repository, HttpClient? http = null)
    {
        if (!Regex.IsMatch(repository, @"\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})/[A-Za-z0-9_.-]{1,100}\z") || repository.Split('/')[1] is "." or "..")
            throw new ArgumentException("A GitHub owner/repository is required.");
        this.repository = repository;
        this.http = http ?? Client;
    }

    public async Task<UpdateRelease?> Check(Version current, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = Request(new("https://api.github.com/repos/" + repository + "/releases/latest"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int read;
        while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
        {
            if (buffer.Length + read > 2_000_000) throw new InvalidDataException("Release metadata is too large.");
            buffer.Write(chunk, 0, read);
        }
        return ParseRelease(System.Text.Encoding.UTF8.GetString(buffer.ToArray()), current);
    }

    public UpdateRelease? ParseRelease(string json, Version current)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Regex.IsMatch(tag, @"\Av?(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)\z") || !Version.TryParse(tag.TrimStart('v'), out var version))
            throw new InvalidDataException("The release tag must be vMAJOR.MINOR.PATCH.");
        if (version <= new Version(current.Major, current.Minor, Math.Max(0, current.Build))) return null;
        var assets = root.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == AssetName).ToArray();
        if (assets.Length != 1) throw new InvalidDataException("The release does not contain one Windows x64 installer.");
        var asset = assets[0];
        var expected = "https://github.com/" + repository + "/releases/download/" + tag + "/" + AssetName;
        var page = "https://github.com/" + repository + "/releases/tag/" + tag;
        var digest = asset.GetProperty("digest").GetString() ?? "";
        var size = asset.GetProperty("size").GetInt64();
        if (asset.GetProperty("browser_download_url").GetString() != expected || root.GetProperty("html_url").GetString() != page || !Regex.IsMatch(digest, @"\Asha256:[A-Fa-f0-9]{64}\z") || size is <= 0 or > 1_073_741_824)
            throw new InvalidDataException("Untrusted release URL, size or SHA-256 digest.");
        return new(version, new(expected), digest[7..], size, new(page));
    }

    private static HttpRequestMessage Request(Uri url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("GUpscaler/" + typeof(App).Assembly.GetName().Version?.ToString(3));
        request.Headers.Accept.ParseAdd(url.Host == "api.github.com" ? "application/vnd.github+json" : "application/octet-stream");
        return request;
    }

    public async Task Download(UpdateRelease release, string file, IProgress<double>? progress, CancellationToken cancellation)
    {
        // GitHub's digest authenticates bytes against the selected release; account security remains the publisher's responsibility.
        var url = release.DownloadUrl;
        for (int redirect = 0; redirect <= 5; redirect++)
        {
            if (url.Scheme != "https" || !url.IsDefaultPort || url.UserInfo.Length > 0 || url.Host is not ("github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com"))
                throw new InvalidDataException("Update download redirected outside GitHub.");
            using var request = Request(url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } location)
            {
                url = location.IsAbsoluteUri ? location : new Uri(url, location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            bool created = false;
            try
            {
                await using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    created = true;
                    await using var input = await response.Content.ReadAsStreamAsync(cancellation);
                    var buffer = new byte[65536];
                    long total = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellation)) > 0)
                    {
                        total += read;
                        if (total > release.Size) throw new InvalidDataException("Update download exceeds the declared size.");
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellation);
                        progress?.Report(total * 100d / release.Size);
                    }
                    if (total != release.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Update SHA-256 verification failed. Current installation was kept.");
                }
                return;
            }
            catch { if (created && File.Exists(file)) File.Delete(file); throw; }
        }
        throw new HttpRequestException("Too many update redirects.");
    }

}
