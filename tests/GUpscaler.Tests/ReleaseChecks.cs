using GUpscaler;
using System.IO;

static class ReleaseChecks
{
    public static async Task Run()
    {
        var updater = new GitHubUpdates(GitHubUpdates.Repository);
        var release = await updater.Check(new Version(0, 0, 0), CancellationToken.None) ?? throw new Exception("No published stable release is available.");
        var root = Path.Combine(Path.GetTempPath(), "GUpscaler-release-check-" + Guid.NewGuid().ToString("N"));
        var installer = await UpdateInstaller.Prepare(updater, release, root, null, CancellationToken.None);
        if (!File.Exists(installer)) throw new Exception("Verified installer missing.");
        Console.WriteLine("PASS live GitHub update: stable release, CDN download, size/SHA-256 and installer version " + release.Version);
        Console.WriteLine("Verified installer (not executed): " + installer);
    }
}
