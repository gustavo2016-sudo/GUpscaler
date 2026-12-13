using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace GUpscaler;

public static class FrameRate
{
    public static double Parse(string text)
    {
        var parts = (text ?? "").Trim().Split('/');
        if (parts.Length is < 1 or > 2 || parts.Any(p => p.Length == 0 || p.Any(c => !char.IsAsciiDigit(c) && c != '.')) ||
            !double.TryParse(parts[0], CultureInfo.InvariantCulture, out var n) ||
            (parts.Length == 2 && (!double.TryParse(parts[1], CultureInfo.InvariantCulture, out var d) || d <= 0)))
            throw new ArgumentException("Enter a positive FPS, for example 59.94 or 60000/1001.");
        var value = n / (parts.Length == 2 ? double.Parse(parts[1], CultureInfo.InvariantCulture) : 1);
        if (!double.IsFinite(value) || value <= 0)
            throw new ArgumentException("FPS must be positive and finite.");
        return value;
    }
    public static double OrZero(string text)
    {
        try
        {
            return Parse(text);
        }
        catch (ArgumentException) { return 0; }
    }
}

public enum Backend
{
    Nvidia, Amd, Cpu, Intel
}
public record JobOptions
{
    public Backend Backend { get; init; } = Backend.Cpu;
    public string Codec { get; init; } = "h264";
    public string Filter { get; init; } = "Lanczos";
    public int Height { get; init; } = 1080;
    public string Fps { get; init; } = "Source";
    public string Mode { get; init; } = "crf";
    public string Preset { get; init; } = "medium";
    public double Bitrate { get; init; } = 45;
    public double MaxBitrate { get; init; } = 65;
    public int Quality { get; init; } = 18;
    public int QpI { get; init; } = 12;
    public int QpP { get; init; } = 12;
    public int QpB { get; init; } = 12;
    public string Container { get; init; } = "mp4";
    public bool CopyAudio { get; init; } = true;
    public int AudioBitrate { get; init; } = 192;
    public int AudioSampleRate { get; init; } = 48000;
    public string StreamPolicy { get; init; } = "Preserve";
    public bool PreserveMetadata { get; init; } = true;
    public bool PreserveFolders
    {
        get; init;
    }

    public string Encoder => Backend switch
    {
        Backend.Nvidia => Codec == "h264" ? "h264_nvenc" : "hevc_nvenc",
        Backend.Amd => Codec == "h264" ? "h264_amf" : "hevc_amf",
        Backend.Intel => Codec == "h264" ? "h264_qsv" : "hevc_qsv",
        _ => Codec == "h264" ? "libx264" : "libx265"
    };
    public static JobOptions For(Backend backend) => new() { Backend = backend, Mode = backend switch { Backend.Cpu => "crf", Backend.Amd => "cqp", Backend.Intel => "quality", _ => "vbr" }, Preset = backend switch { Backend.Nvidia => "p7", Backend.Amd => "quality", Backend.Intel => "medium", _ => "medium" }, Bitrate = backend == Backend.Nvidia ? 250 : 45 };
}

public record MediaStream(int Index, string Type, string Codec, int Width, int Height, string PixelFormat, string AverageFps, string NominalFps, double Sar, int Rotation, bool AttachedPicture, double StartTime, double Duration, string Language, int SampleRate, int Channels, int BitDepth);
public record MediaInfo(string Path, double Duration, IReadOnlyList<MediaStream> Streams, long Length, DateTime LastWriteTime, string Format, string ProbeJson)
{
    public MediaStream Video => Streams.FirstOrDefault(s => s.Type == "video" && !s.AttachedPicture) ?? throw new ArgumentException("No video stream was found.");
    public double SourceFps => FrameRate.OrZero(Video.AverageFps);
    public double DisplayAspect => Math.Abs(Video.Rotation % 180) == 90 ? (double)Video.Height / (Video.Width * Video.Sar) : Video.Width * Video.Sar / Video.Height;
    public int DisplayHeight => Math.Abs(Video.Rotation % 180) == 90 ? Video.Width : Video.Height;
    public static MediaInfo Parse(string path, string json)
    {
        using var doc = JsonDocument.Parse(json);
        static string S(JsonElement e, string key, string fallback = "") => e.TryGetProperty(key, out var v) ? v.ToString() : fallback;
        static double D(JsonElement e, string key) => double.TryParse(S(e, key), CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
        static int I(JsonElement e, string key) => (int)D(e, key);
        var streams = new List<MediaStream>();
        foreach (var s in doc.RootElement.GetProperty("streams").EnumerateArray())
        {
            var rotation = 0;
            if (s.TryGetProperty("side_data_list", out var side))
                foreach (var data in side.EnumerateArray())
                    if (data.TryGetProperty("rotation", out _))
                        rotation = I(data, "rotation");
            var lang = "";
            if (s.TryGetProperty("tags", out var tags))
            {
                lang = S(tags, "language");
                if (rotation == 0)
                    rotation = I(tags, "rotate");
            }
            var sar = S(s, "sample_aspect_ratio", "1:1").Split(':');
            var ratio = sar.Length == 2 ? FrameRate.OrZero(string.Join('/', sar)) : 1;
            streams.Add(new(I(s, "index"), S(s, "codec_type"), S(s, "codec_name"), I(s, "width"), I(s, "height"), S(s, "pix_fmt"), S(s, "avg_frame_rate"), S(s, "r_frame_rate"), ratio > 0 ? ratio : 1, rotation, s.TryGetProperty("disposition", out var disp) && I(disp, "attached_pic") == 1, D(s, "start_time"), D(s, "duration"), lang, I(s, "sample_rate"), I(s, "channels"), I(s, "bits_per_raw_sample")));
        }
        var format = doc.RootElement.TryGetProperty("format", out var f) ? f : default;
        var file = new FileInfo(path);
        var info = new MediaInfo(System.IO.Path.GetFullPath(path), f.ValueKind == JsonValueKind.Object ? D(f, "duration") : streams.Select(s => s.Duration).DefaultIfEmpty().Max(), streams, file.Exists ? file.Length : 0, file.Exists ? file.LastWriteTimeUtc : default, f.ValueKind == JsonValueKind.Object ? S(f, "format_name") : "", json);
        if (info.Video.Width <= 0 || info.Video.Height <= 0)
            throw new ArgumentException("Video dimensions are missing or invalid.");
        return info;
    }
}

public sealed class QueueJob : INotifyPropertyChanged
{
    public Guid Id { get; } = Guid.NewGuid();
    public required string Input
    {
        get; init;
    }
    public string ImportRoot { get; init; } = "";
    public MediaInfo? Media
    {
        get; set;
    }
    public string Name => System.IO.Path.GetFileName(Input);
    public string Source => Media is null ? "—" : $"{Media.Video.Width}×{Media.Video.Height} / {Media.SourceFps:0.###} fps";
    public string Duration => Media is null ? "—" : TimeSpan.FromSeconds(Media.Duration).ToString(@"hh\:mm\:ss");
    public string Size => Media is null ? "—" : $"{Media.Length / 1048576d:0.0} MB";
    public string Output { get; set; } = "";
    private string status = "Waiting";
    public string Status
    {
        get => status; set
        {
            status = value;
            Changed();
            Changed(nameof(Source));
            Changed(nameof(Duration));
            Changed(nameof(Size));
        }
    }
    public string Error { get; set; } = "";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
