using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace GUpscaler;

public record SavedPreset(string Id, string Name, Backend Backend, JobOptions Options, bool BuiltIn = false)
{
    public override string ToString() => Name;
}
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;
    public Backend Backend { get; set; } = Backend.Cpu;
    public Dictionary<Backend, JobOptions> Profiles { get; set; } = Enum.GetValues<Backend>().ToDictionary(b => b, JobOptions.For);
    public Dictionary<Backend, string> SelectedPresets { get; set; } = [];
    public List<SavedPreset> Presets { get; set; } = [];
    public string OutputFolder { get; set; } = "";
    public string LastInputFolder { get; set; } = "";
    public bool BundledTools { get; set; } = true;
    public string FfmpegPath { get; set; } = "";
    public string FfprobePath { get; set; } = "";
    public bool KeepLogs { get; set; } = true;
    public bool IncludePrivatePaths
    {
        get; set;
    }
    public bool StopOnError
    {
        get; set;
    }
    public bool UniqueNames { get; set; } = true;
    public bool CheckUpdatesOnStartup { get; set; } = true;
    public double Width { get; set; } = 1000;
    public double Height { get; set; } = 900;
    public double? Left
    {
        get; set;
    }
    public double? Top
    {
        get; set;
    }
}

public sealed class Preferences
{
    public static string AppName => Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "GUpscaler";
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public string DataDirectory
    {
        get;
    }
    public string SettingsFile => Path.Combine(DataDirectory, "Settings", "settings.json");
    public string LogsDirectory => Path.Combine(DataDirectory, "Logs");
    public string? Notice
    {
        get; private set;
    }
    private readonly object logLock = new();
    public Preferences(string? dataDirectory = null)
    {
        var preferred = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
        try
        {
            CheckWritable(preferred);
            DataDirectory = preferred;
            if (dataDirectory is null && !File.Exists(SettingsFile))
            {
                var legacy = Path.Combine(AppContext.BaseDirectory, "Settings", "settings.json");
                if (File.Exists(legacy)) File.Copy(legacy, SettingsFile);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            DataDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);
            CheckWritable(DataDirectory);
            Notice = "Portable folder is read-only. Settings and logs: " + DataDirectory;
        }
    }
    private static void CheckWritable(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "Settings"));
        var probe = Path.Combine(root, "Settings", ".write-" + Guid.NewGuid().ToString("N"));
        using (File.Create(probe))
        {
        }
        File.Delete(probe);
    }
    public AppSettings Load()
    {
        if (!File.Exists(SettingsFile))
            return new();
        try
        {
            if (new FileInfo(SettingsFile).Length > 2_000_000)
                throw new JsonException("Settings file is too large.");
            var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), Json) ?? throw new JsonException("Empty settings.");
            if (settings.SchemaVersion is < 0 or > 1 || !Enum.IsDefined(settings.Backend))
                throw new JsonException("Unsupported settings schema.");
            settings.SchemaVersion = 1;
            settings.Profiles ??= [];
            settings.SelectedPresets ??= [];
            settings.Presets ??= [];
            foreach (var backend in Enum.GetValues<Backend>())
            {
                if (!settings.Profiles.TryGetValue(backend, out var options) || options is null)
                    settings.Profiles[backend] = JobOptions.For(backend);
                else
                {
                    JobPlanner.Validate(options);
                    if (options.Backend != backend)
                        throw new JsonException("Profile backend mismatch.");
                }
            }
            foreach (var preset in settings.Presets)
                ValidatePreset(preset);
            return settings;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            var backup = SettingsFile + ".invalid-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];
            File.Move(SettingsFile, backup);
            Notice = "Invalid settings were backed up. Defaults loaded. Backup: " + backup;
            return new();
        }
    }
    public static void ValidatePreset(SavedPreset preset)
    {
        if (preset is null || string.IsNullOrWhiteSpace(preset.Id) || preset.Id.Length > 128 || string.IsNullOrWhiteSpace(preset.Name) || preset.Name.Length > 80 || preset.Name.Any(char.IsControl) || preset.Options is null || preset.Backend != preset.Options.Backend)
            throw new ArgumentException("Invalid preset.");
        JobPlanner.Validate(preset.Options);
    }
    public void Save(AppSettings settings) => WriteJson(SettingsFile, settings);
    public static void WriteJson<T>(string file, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json));
            File.Move(temporary, file, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    public static IReadOnlyList<SavedPreset> BuiltIns(Backend backend)
    {
        var defaults = JobOptions.For(backend);
        return [new("youtube4k", "YouTube 4K", backend, defaults with { Filter = "FSRCNNX", Height = 2160, Fps = "60" }, true), new("youtube1440", "YouTube 1440p", backend, defaults with { Filter = "Lanczos", Height = 1440, Fps = "60" }, true), new("balanced", "Balanced / smaller file", backend, defaults with { Filter = "Lanczos", Height = 1080, Quality = 22, Bitrate = 25 }, true), new("preview", "Fast Preview", backend, defaults with { Filter = "Lanczos", Height = 720, Preset = backend switch { Backend.Nvidia => "p3", Backend.Amd => "speed", Backend.Intel => "veryfast", _ => "veryfast" } }, true)];
    }
    public string Redact(string text, bool includePaths = false)
    {
        if (includePaths)
            return text;
        return Regex.Replace(text, @"(?i)(?:[a-z]:[\\/]|\\\\)[^\""\r\n]*", "<path>");
    }
    public void Log(string text, AppSettings settings)
    {
        if (!settings.KeepLogs)
            return;
        lock (logLock)
        {
            Directory.CreateDirectory(LogsDirectory);
            var path = Path.Combine(LogsDirectory, "app.log");
            if (File.Exists(path) && new FileInfo(path).Length > 2_000_000)
            {
                for (int i = 4; i >= 1; i--)
                    if (File.Exists(path + "." + i))
                        File.Move(path + "." + i, path + "." + (i + 1), true);
                File.Move(path, path + ".1", true);
            }
            File.AppendAllText(path, DateTimeOffset.Now.ToString("O") + " " + Redact(text, settings.IncludePrivatePaths) + Environment.NewLine);
        }
    }
}
