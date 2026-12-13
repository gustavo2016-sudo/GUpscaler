using System.Diagnostics;

namespace GUpscaler;

public static class UpdateInstaller
{
    public static void RequireNormalPath(string path)
    {
        for (var current = new DirectoryInfo(Path.GetFullPath(path)); current is not null; current = current.Parent)
            if (current.Exists && current.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked installation folders are not supported.");
    }

    public static async Task<string> Prepare(GitHubUpdates updater, UpdateRelease release, string dataDirectory, IProgress<double>? progress, CancellationToken cancellation)
    {
        var directory = Path.Combine(dataDirectory, "Updates", release.Version + "-" + Guid.NewGuid().ToString("N"));
        RequireNormalPath(directory);
        Directory.CreateDirectory(directory);
        var installer = Path.Combine(directory, GitHubUpdates.AssetName);
        await updater.Download(release, installer, progress, cancellation);
        var version = FileVersionInfo.GetVersionInfo(installer);
        if (new Version(version.FileMajorPart, version.FileMinorPart, version.FileBuildPart) != release.Version) throw new InvalidDataException("The installer version does not match its GitHub release.");
        return installer;
    }

    public static void Launch(string installer)
    {
        var start = new ProcessStartInfo(installer) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(installer)!, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var argument in new[] { "/SILENT", "/SP-", "/NORESTART", "/NOFORCECLOSEAPPLICATIONS", "/GUUPDATE=1" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Could not start the update installer.");
    }
}
