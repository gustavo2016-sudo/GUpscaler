using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace GUpscaler;

public static class ToolBootstrapper
{
    public const string DefaultDirectory = @"C:\ffmpeg";
    public static string DefaultExecutable(string name) => File.Exists(Path.Combine(DefaultDirectory, name)) && !File.Exists(Path.Combine(DefaultDirectory, "bin", name)) ? Path.Combine(DefaultDirectory, name) : Path.Combine(DefaultDirectory, "bin", name);
    private static JsonDocument Dependencies()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GUpscaler.Dependencies.json")!;
        return JsonDocument.Parse(stream);
    }

    public static async Task DownloadAndInstall(string directory, IProgress<double>? progress, CancellationToken cancellation)
    {
        UpdateInstaller.RequireNormalPath(directory);
        Directory.CreateDirectory(directory);
        var archive = Path.Combine(directory, ".ffmpeg-download-" + Guid.NewGuid().ToString("N") + ".7z");
        using var json = Dependencies();
        var tools = json.RootElement.GetProperty("ffmpeg");
        var release = new UpdateRelease(new Version(tools.GetProperty("version").GetString()!), new Uri(tools.GetProperty("archive").GetString()!), tools.GetProperty("archiveSha256").GetString()!, tools.GetProperty("archiveSize").GetInt64(), new Uri("https://github.com/GyanD/codexffmpeg"));
        try
        {
            await new GitHubUpdates("GyanD/codexffmpeg").Download(release, archive, progress, cancellation);
            await InstallArchive(archive, directory, cancellation);
        }
        finally { if (File.Exists(archive)) File.Delete(archive); }
    }

    public static async Task InstallArchive(string archive, string directory, CancellationToken cancellation)
    {
        UpdateInstaller.RequireNormalPath(directory);
        Directory.CreateDirectory(directory);
        using var json = Dependencies();
        var tools = json.RootElement.GetProperty("ffmpeg");
        string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
        if (!Hash(archive).Equals(tools.GetProperty("archiveSha256").GetString(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Official FFmpeg archive SHA-256 mismatch.");
        var work = Path.Combine(directory, ".ffmpeg-extract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var prefix = "ffmpeg-" + tools.GetProperty("version").GetString() + "-full_build/bin/";
        var result = await MediaProcess.Run(Path.Combine(Environment.SystemDirectory, "tar.exe"), ["-xf", Path.GetFullPath(archive), "-C", work, prefix + "ffmpeg.exe", prefix + "ffprobe.exe"], cancellation);
        if (result.ExitCode != 0) throw new IOException("Windows tar could not extract FFmpeg. You can set existing tool paths in Misc. " + result.Error);
        foreach (var name in new[] { "ffmpeg", "ffprobe" })
        {
            var path = Path.Combine(work, prefix + name + ".exe");
            if (!Hash(path).Equals(tools.GetProperty(name + "Sha256").GetString(), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(name + " SHA-256 mismatch.");
        }
        var destination = Path.Combine(directory, "bin");
        Directory.CreateDirectory(destination);
        UpdateInstaller.RequireNormalPath(destination);
        foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
        {
            var target = Path.Combine(destination, name);
            if (File.Exists(target) && File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked tool files cannot be replaced.");
            File.Move(Path.Combine(work, prefix + name), target, true);
        }
        Directory.Delete(Path.Combine(work, prefix));
        Directory.Delete(Path.Combine(work, "ffmpeg-" + tools.GetProperty("version").GetString() + "-full_build"));
        Directory.Delete(work);
    }
}
