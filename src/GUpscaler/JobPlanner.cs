using System.Globalization;

namespace GUpscaler;

public record JobPlan(IReadOnlyList<string> Arguments, int Width, int Height, int AudioTracks, int SubtitleTracks, IReadOnlyList<string> Warnings);
public static class JobPlanner
{
    public static readonly string[] Filters = ["Lanczos", "Point", "HQX", "FSRCNNX"];
    public static readonly string[] CpuPresets = ["ultrafast", "superfast", "veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"];
    public static string[] Modes(Backend backend) => backend switch { Backend.Cpu => ["crf", "abr"], Backend.Intel => ["quality", "vbr", "cbr"], _ => ["vbr", "cbr", "cqp"] };
    public static string[] Presets(Backend backend) => backend switch { Backend.Nvidia => ["p1", "p2", "p3", "p4", "p5", "p6", "p7"], Backend.Amd => ["quality", "balanced", "speed"], Backend.Intel => ["veryfast", "faster", "fast", "medium", "slow", "slower", "veryslow"], _ => CpuPresets };
    public static bool CanScale(MediaInfo media, string filter, int height)
    {
        height -= height % 2;
        var width = Math.Round(height * media.DisplayAspect / 2) * 2;
        var inputWidth = Math.Abs(media.Video.Rotation % 180) == 90 ? media.Video.Height : media.Video.Width;
        return filter switch
        {
            "HQX" => height > 0 && media.Video.Sar == 1 && height % media.DisplayHeight == 0 && height / media.DisplayHeight is >= 2 and <= 4,
            "FSRCNNX" => height > 0 && (double)height / media.DisplayHeight > 1.3 && width / inputWidth > 1.3,
            _ => true
        };
    }
    public static IReadOnlyList<string> EncoderArguments(JobOptions o)
    {
        var args = new List<string>();
        static string N(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
        if (o.Backend == Backend.Amd)
        {
            args.AddRange(["-quality", o.Preset, "-rc", o.Mode == "vbr" ? "vbr_peak" : o.Mode]);
            if (o.Mode == "cqp")
            {
                args.AddRange(["-qp_i", N(o.QpI), "-qp_p", N(o.QpP)]);
                if (o.Codec == "h264") args.AddRange(["-qp_b", N(o.QpB)]);
            }
            else
            {
                args.AddRange(["-b:v", N(o.Bitrate) + "M"]);
                if (o.Mode == "vbr")
                    args.AddRange(["-maxrate", N(o.MaxBitrate) + "M"]);
            }
        }
        else
        {
            args.AddRange(["-preset", o.Preset]);
            if (o.Backend == Backend.Cpu)
                args.AddRange(o.Mode == "crf" ? ["-crf", N(o.Quality)] : ["-b:v", N(o.Bitrate) + "M"]);
            else if (o.Backend == Backend.Intel)
            {
                if (o.Mode == "quality")
                    args.AddRange(["-global_quality", N(o.Quality)]);
                else
                {
                    args.AddRange(["-b:v", N(o.Bitrate) + "M", "-maxrate", N(o.Mode == "cbr" ? o.Bitrate : Math.Max(o.Bitrate, o.MaxBitrate)) + "M"]);
                }
            }
            else
            {
                args.AddRange(["-rc", o.Mode == "cqp" ? "constqp" : o.Mode]);
                if (o.Mode == "cqp")
                    args.AddRange(["-qp", N(o.Quality)]);
                else
                {
                    args.AddRange(["-b:v", N(o.Bitrate) + "M"]);
                    if (o.Mode == "vbr")
                        args.AddRange(["-cq", N(o.Quality)]);
                    else
                        args.AddRange(["-minrate", N(o.Bitrate) + "M", "-maxrate", N(o.Bitrate) + "M", "-bufsize", N(o.Bitrate * 2) + "M"]);
                }
            }
        }
        return args;
    }
    public static void Validate(JobOptions o)
    {
        if (!Enum.IsDefined(o.Backend) || o.Codec is not ("h264" or "hevc") || !Filters.Contains(o.Filter) || o.Container is not ("mp4" or "mkv" or "mov") || o.StreamPolicy is not ("Preserve" or "Convert" or "Omit"))
            throw new ArgumentException("Unsupported video, stream or container setting.");
        if (o.Height != 0 && (o.Height < 16 || o.Height > 16384))
            throw new ArgumentException("Output height must be 16–16384, or Original.");
        if (o.Fps != "Source")
            FrameRate.Parse(o.Fps);
        if (!double.IsFinite(o.Bitrate) || !double.IsFinite(o.MaxBitrate) || o.Bitrate <= 0 || o.Bitrate > 10000 || o.MaxBitrate <= 0 || o.MaxBitrate > 10000 || o.Quality is < 0 or > 51 || o.QpI is < 0 or > 51 || o.QpP is < 0 or > 51 || o.QpB is < 0 or > 51)
            throw new ArgumentException("Invalid bitrate or quality value.");
        var modes = Modes(o.Backend);
        if (!modes.Contains(o.Mode))
            throw new ArgumentException("Rate control is incompatible with the encoder.");
        var presets = Presets(o.Backend);
        if (!presets.Contains(o.Preset))
            throw new ArgumentException("Preset is incompatible with the encoder.");
        if (o.Backend == Backend.Amd && o.Mode == "vbr" && o.MaxBitrate < o.Bitrate)
            throw new ArgumentException("Maximum bitrate must be at least the target bitrate.");
        if (o.AudioBitrate is < 32 or > 1024 || o.AudioSampleRate is not (22050 or 24000 or 32000 or 44100 or 48000 or 96000))
            throw new ArgumentException("Invalid audio settings.");
    }
    public static JobPlan Build(MediaInfo media, JobOptions o, string destination, string vulkanDevice = "0")
    {
        Validate(o);
        if (!int.TryParse(vulkanDevice, out var device) || device is < 0 or > 63) throw new ArgumentException("Invalid Vulkan device index.");
        if (string.Equals(Path.GetFullPath(destination), media.Path, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Output must be different from the input.");
        var height = o.Height == 0 ? media.DisplayHeight : o.Height;
        height -= height % 2;
        var width = (int)Math.Round(height * media.DisplayAspect / 2) * 2;
        if (width is < 2 or > 32768)
            throw new ArgumentException("Output width is outside the supported range.");
        var args = new List<string> { "-hide_banner", "-nostdin", "-n", "-loglevel", "warning", "-progress", "pipe:1", "-nostats" };
        var filters = new List<string>();
        if (o.Height != 0 && o.Filter == "FSRCNNX")
        {
            if (!CanScale(media, o.Filter, height))
                throw new ArgumentException("This FSRCNNX shader activates above 1.3× in both dimensions. Choose a larger resolution or a conventional filter.");
            args.AddRange(["-init_hw_device", "vulkan=vk:" + vulkanDevice, "-filter_hw_device", "vk"]);
            filters.Add($"format=yuv420p,hwupload,libplacebo=w={width}:h={height}:custom_shader_path=Shaders/FSRCNNX.glsl,hwdownload,format=yuv420p");
        }
        else if (o.Height != 0 && o.Filter == "HQX")
        {
            var factor = height / media.DisplayHeight;
            if (factor is < 2 or > 4 || height != media.DisplayHeight * factor || media.Video.Sar != 1)
                throw new ArgumentException("HQX requires an exact 2×, 3× or 4× height and square pixels.");
            filters.Add($"hqx=n={factor}");
        }
        else if (o.Height != 0 || media.Video.Width % 2 != 0 || media.Video.Height % 2 != 0 || media.Video.Sar != 1)
            filters.Add($"scale={width}:{height}:flags={(o.Filter == "Point" ? "neighbor" : "lanczos")}");
        filters.Add("setsar=1");
        if (o.Fps != "Source")
            filters.Add("fps=" + o.Fps);
        args.AddRange(["-protocol_whitelist", "file,pipe,data", "-i", media.Path, "-map", $"0:{media.Video.Index}", "-vf", string.Join(',', filters), "-c:v:0", o.Encoder, "-pix_fmt:v:0", "yuv420p", "-fps_mode:v:0", o.Fps == "Source" ? "passthrough" : "cfr"]);
        args.AddRange(EncoderArguments(o));
        var warnings = new List<string>();
        if (height < media.DisplayHeight)
            warnings.Add("The selected resolution downscales this input.");
        if (media.Video.BitDepth > 8 || media.Video.PixelFormat.Contains("10") || media.Video.PixelFormat.Contains("12"))
            warnings.Add("This pipeline converts video to 8-bit YUV 4:2:0. Review HDR/color conversion before proceeding.");
        int audio = 0, subs = 0;
        foreach (var stream in media.Streams.Where(s => s.Index != media.Video.Index))
        {
            var compatible = stream.Type switch
            {
                "audio" => o.Container == "mkv" || (o.Container == "mov" && stream.Codec.StartsWith("pcm_")) || new[] { "aac", "mp3", "ac3", "eac3", "alac" }.Contains(stream.Codec),
                "subtitle" => o.Container == "mkv" ? stream.Codec != "mov_text" : stream.Codec == "mov_text",
                "attachment" => o.Container == "mkv",
                _ => false
            };
            var convert = stream.Type == "audio" && !o.CopyAudio || (!compatible && o.StreamPolicy == "Convert" && (stream.Type == "audio" || stream.Type == "subtitle" && new[] { "subrip", "srt", "ass", "ssa", "webvtt", "mov_text", "text" }.Contains(stream.Codec)));
            if (!compatible && !convert)
            {
                var description = $"Stream {stream.Index}: {stream.Type}/{stream.Codec}";
                if (o.StreamPolicy != "Omit")
                    throw new ArgumentException(description + " cannot be copied. Select Convert or Omit explicitly, or choose MKV.");
                warnings.Add("Omitted " + description);
                continue;
            }
            if (convert)
                warnings.Add($"Converted stream {stream.Index}: {stream.Codec} → {(stream.Type == "audio" ? "AAC" : o.Container == "mkv" ? "SRT" : "mov_text")}");
            args.AddRange(["-map", $"0:{stream.Index}"]);
            if (stream.Type == "audio")
            {
                args.AddRange([$"-c:a:{audio}", convert ? "aac" : "copy"]);
                if (convert)
                    args.AddRange([$"-b:a:{audio}", o.AudioBitrate + "k", $"-ar:a:{audio}", o.AudioSampleRate.ToString(CultureInfo.InvariantCulture)]);
                audio++;
            }
            else if (stream.Type == "subtitle")
            {
                args.AddRange([$"-c:s:{subs}", convert ? o.Container == "mkv" ? "srt" : "mov_text" : "copy"]);
                subs++;
            }
            else
                args.AddRange(["-c:t", "copy"]);
        }
        args.AddRange(["-map_metadata", o.PreserveMetadata ? "0" : "-1", "-map_chapters", o.PreserveMetadata ? "0" : "-1"]);
        if (o.Container is "mp4" or "mov")
            args.AddRange(["-movflags", "+faststart"]);
        args.AddRange(["-f", o.Container == "mkv" ? "matroska" : o.Container, destination]);
        return new(args, width, height, audio, subs, warnings);
    }
}
