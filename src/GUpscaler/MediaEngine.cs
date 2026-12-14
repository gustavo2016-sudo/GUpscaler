using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace GUpscaler;

public record ProcessResult(int ExitCode, string Output, string Error);
public static class MediaProcess
{
    public static async Task<ProcessResult> Run(string executable, IEnumerable<string> arguments, CancellationToken token, Action<string>? stdout = null, string? workingDirectory = null)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(executable))
            throw new FileNotFoundException("Tool not found. Check the path in Misc.", executable);
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = workingDirectory ?? AppContext.BaseDirectory };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        process.Start();
        using var cancel = token.Register(() => { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } });
        static async Task<string> Drain(StreamReader reader, Action<string>? lineCallback)
        {
            var buffer = new StringBuilder();
            while (await reader.ReadLineAsync() is { } line)
            {
                lineCallback?.Invoke(line);
                if (buffer.Length < 2_000_000)
                    buffer.AppendLine(line);
            }
            return buffer.ToString();
        }
        var output = Drain(process.StandardOutput, stdout);
        var error = Drain(process.StandardError, null);
        await process.WaitForExitAsync(CancellationToken.None);
        await Task.WhenAll(output, error);
        token.ThrowIfCancellationRequested();
        return new(process.ExitCode, await output, await error);
    }
}

public record Capabilities(string Version, HashSet<string> Filters, Dictionary<string, string?> Encoders, Dictionary<string, string> EncoderHelp, string? ShaderError, string BuildConfiguration = "", string ProbeVersion = "", string VulkanDevice = "0", Dictionary<string, string?>? Configurations = null, Dictionary<string, string?>? FilterTests = null)
{
    public bool Usable(string encoder) => Encoders.TryGetValue(encoder, out var error) && error is null;
    public static string Key(JobOptions o) => o.Encoder + "/" + o.Preset + "/" + o.Mode;
    public bool Supports(JobOptions o) => Usable(o.Encoder) && (Configurations is null || Configurations.TryGetValue(Key(o), out var error) && error is null);
    public IEnumerable<string> Codecs(Backend backend) => new[] { "h264", "hevc" }.Where(codec => JobPlanner.Presets(backend).Any(preset => JobPlanner.Modes(backend).Any(mode => Supports(JobOptions.For(backend) with { Codec = codec, Preset = preset, Mode = mode }))));
    public IEnumerable<string> Presets(JobOptions o) => JobPlanner.Presets(o.Backend).Where(preset => JobPlanner.Modes(o.Backend).Any(mode => Supports(o with { Preset = preset, Mode = mode })));
    public IEnumerable<string> Modes(JobOptions o) => JobPlanner.Modes(o.Backend).Where(mode => Supports(o with { Mode = mode }));
    public IEnumerable<string> AvailableFilters() => JobPlanner.Filters.Where(filter => filter switch { "FSRCNNX" => ShaderError is null, "HQX" => Filters.Contains("hqx"), _ => Filters.Contains("scale") }).Where(filter => FilterTests is null || FilterTests.TryGetValue(filter, out var error) && error is null);
}
public record EncodeProgress(double Percent, double Seconds, string Fps, string Speed, string Size, string Stage);

public sealed class MediaEngine(string ffmpeg, string ffprobe, string? baseDirectory = null)
{
    public string Ffmpeg { get; } = ffmpeg;
    public string Ffprobe { get; } = ffprobe;
    public string BaseDirectory { get; } = baseDirectory ?? AppContext.BaseDirectory;
    public static IReadOnlyList<string> VulkanDevices(string log) => Regex.Matches(log, @"(?m)\[Vulkan[^\]]*\]\s+(\d+):\s").Select(m => m.Groups[1].Value).Distinct().Where(s => int.TryParse(s, out var n) && n is >= 0 and <= 63).ToArray();
    public async Task<MediaInfo> Probe(string path, CancellationToken token)
    {
        var file = new FileInfo(path);
        if (!file.Exists)
            throw new FileNotFoundException("Input is missing or inaccessible.", path);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        ProcessResult result;
        try
        {
            result = await MediaProcess.Run(Ffprobe, ["-v", "error", "-protocol_whitelist", "file,pipe,data", "-show_streams", "-show_format", "-of", "json", file.FullName], timeout.Token);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException("Media probing timed out after 30 seconds."); }
        if (result.ExitCode != 0)
            throw new InvalidOperationException("Probing failed: " + result.Error);
        return MediaInfo.Parse(file.FullName, result.Output);
    }
    public async Task<Capabilities> Detect(CancellationToken token, IProgress<string>? progress = null)
    {
        async Task<ProcessResult> Run(string[] args, int seconds = 15)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            return await MediaProcess.Run(Ffmpeg, args, timeout.Token, workingDirectory: BaseDirectory);
        }
        var version = await Run(["-version"]);
        if (version.ExitCode != 0)
            throw new InvalidOperationException("FFmpeg version check failed.");
        var probeVersion = await MediaProcess.Run(Ffprobe, ["-version"], token);
        if (probeVersion.ExitCode != 0)
            throw new InvalidOperationException("FFprobe version check failed.");
        var filtersText = await Run(["-hide_banner", "-filters"]);
        var encodersText = await Run(["-hide_banner", "-encoders"]);
        static HashSet<string> Names(string text) => Regex.Matches(text, @"(?m)^\s*[A-Z.]{2,6}\s+(\w+)\s").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var filters = Names(filtersText.Output);
        var listed = Names(encodersText.Output);
        var encoders = new Dictionary<string, string?>();
        var help = new Dictionary<string, string>();
        foreach (var encoder in new[] { "libx264", "libx265", "h264_nvenc", "hevc_nvenc", "h264_amf", "hevc_amf", "h264_qsv", "hevc_qsv" })
        {
            token.ThrowIfCancellationRequested();
            if (!listed.Contains(encoder))
            {
                encoders[encoder] = "Encoder is not included in this FFmpeg build.";
                continue;
            }
            try
            {
                var details = await Run(["-hide_banner", "-h", "encoder=" + encoder]);
                help[encoder] = details.Output + details.Error;
                var result = await Run(["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=size=256x256:rate=1,format=yuv420p", "-frames:v", "1", "-c:v", encoder, "-f", "null", "-"]);
                encoders[encoder] = result.ExitCode == 0 ? null : result.Error.Trim();
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { encoders[encoder] = "Encoder initialization timed out."; }
            catch (Exception e) when (e is not OperationCanceledException) { encoders[encoder] = e.Message; }
        }
        var configurations = new Dictionary<string, string?>();
        foreach (var backend in Enum.GetValues<Backend>())
            foreach (var codec in new[] { "h264", "hevc" })
            {
                var defaults = JobOptions.For(backend) with { Codec = codec };
                if (!encoders.TryGetValue(defaults.Encoder, out var error) || error is not null) continue;
                foreach (var preset in JobPlanner.Presets(backend))
                    foreach (var mode in JobPlanner.Modes(backend))
                    {
                        var options = defaults with { Preset = preset, Mode = mode };
                        progress?.Report("Testing " + Capabilities.Key(options));
                        try
                        {
                            var args = new List<string> { "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=size=256x256:rate=60,format=yuv420p", "-frames:v", "2", "-c:v", options.Encoder };
                            args.AddRange(JobPlanner.EncoderArguments(options));
                            args.AddRange(["-f", "null", "-"]);
                            var result = await Run(args.ToArray());
                            configurations[Capabilities.Key(options)] = result.ExitCode == 0 ? null : result.Error.Trim();
                        }
                        catch (OperationCanceledException) when (!token.IsCancellationRequested) { configurations[Capabilities.Key(options)] = "Configuration probe timed out."; }
                    }
            }
        var filterTests = new Dictionary<string, string?>();
        foreach (var filter in JobPlanner.Filters.Where(f => f != "FSRCNNX"))
        {
            var name = filter == "HQX" ? "hqx" : "scale";
            if (!filters.Contains(name)) { filterTests[filter] = name + " is missing."; continue; }
            try
            {
                var result = await Run(["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "color=size=256x256:rate=60,format=yuv420p", "-vf", filter == "HQX" ? "hqx=n=2" : "scale=512:512:flags=" + (filter == "Point" ? "neighbor" : "lanczos"), "-frames:v", "1", "-f", "null", "-"]);
                filterTests[filter] = result.ExitCode == 0 ? null : result.Error.Trim();
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { filterTests[filter] = "Filter probe timed out."; }
        }
        string? shaderError = null;
        var vulkanDevice = "0";
        if (!filters.Contains("libplacebo"))
            shaderError = "libplacebo is not included in this FFmpeg build.";
        else if (!File.Exists(Path.Combine(BaseDirectory, "Shaders", "FSRCNNX.glsl")))
            shaderError = "Shaders/FSRCNNX.glsl is missing.";
        else
            try
            {
                var listing = await Run(["-hide_banner", "-loglevel", "verbose", "-init_hw_device", "vulkan=vk", "-f", "lavfi", "-i", "color=size=256x256:rate=60", "-frames:v", "1", "-f", "null", "-"]);
                var devices = VulkanDevices(listing.Error);
                if (devices.Count == 0) devices = ["0"];
                var failures = new List<string>();
                foreach (var device in devices)
                {
                    progress?.Report("Testing FSRCNNX · Vulkan device " + device);
                    try
                    {
                        var result = await Run(["-hide_banner", "-loglevel", "error", "-init_hw_device", "vulkan=vk:" + device, "-filter_hw_device", "vk", "-f", "lavfi", "-i", "color=size=256x256:rate=60,format=yuv420p", "-vf", "hwupload,libplacebo=w=512:h=512:custom_shader_path=Shaders/FSRCNNX.glsl,hwdownload,format=yuv420p", "-frames:v", "1", "-f", "null", "-"], 60);
                        if (result.ExitCode == 0) { vulkanDevice = device; break; }
                        failures.Add("Device " + device + ": " + result.Error.Trim());
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { failures.Add("Device " + device + ": shader initialization timed out."); }
                    if (device == devices[^1]) shaderError = string.Join("\n", failures);
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { shaderError = "Vulkan/shader initialization timed out."; }
            catch (Exception e) when (e is not OperationCanceledException) { shaderError = e.Message; }
        filterTests["FSRCNNX"] = shaderError;
        return new(version.Output.Split('\n')[0].Trim(), filters, encoders, help, shaderError, version.Output, probeVersion.Output.Split('\n')[0].Trim(), vulkanDevice, configurations, filterTests);
    }
    public async Task VerifyPlan(JobPlan plan, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var args = plan.Arguments.Take(plan.Arguments.Count - 3).ToList();
        args.AddRange(["-frames:v:0", "1", "-an", "-sn", "-dn", "-f", "null", "-"]);
        try
        {
            var result = await MediaProcess.Run(Ffmpeg, args, timeout.Token, workingDirectory: BaseDirectory);
            if (result.ExitCode != 0) throw new InvalidOperationException("The selected options failed the one-frame preflight.\n" + result.Error);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new TimeoutException("The one-frame compatibility check timed out."); }
    }
    public async Task Encode(MediaInfo source, JobOptions options, string destination, bool replaceExisting, Capabilities capabilities, IProgress<EncodeProgress>? progress, Action<string>? log, CancellationToken token)
    {
        JobPlanner.Validate(options);
        if (!capabilities.Supports(options)) throw new InvalidOperationException("Encoder configuration was not supported by the functional diagnostic: " + Capabilities.Key(options));
        if (!capabilities.Usable(options.Encoder))
            throw new InvalidOperationException(options.Encoder + " is unavailable: " + capabilities.Encoders.GetValueOrDefault(options.Encoder));
        if (options.Height != 0 && options.Filter == "FSRCNNX" && capabilities.ShaderError is not null)
            throw new InvalidOperationException("FSRCNNX unavailable: " + capabilities.ShaderError);
        var requiredFilter = options.Filter switch
        {
            "FSRCNNX" => "libplacebo",
            "HQX" => "hqx",
            _ => "scale"
        };
        if (options.Height != 0 && !capabilities.Filters.Contains(requiredFilter))
            throw new InvalidOperationException("Filter unavailable: " + requiredFilter);
        if (string.Equals(source.Path, Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Never overwrite an input file.");
        var before = new FileInfo(source.Path);
        if (!before.Exists || before.Length != source.Length || before.LastWriteTimeUtc != source.LastWriteTime)
            throw new IOException("Input changed while queued. Remove and add it again.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        if (File.Exists(destination) && !replaceExisting)
            throw new IOException("Output already exists.");
        var originalOutput = new FileInfo(destination);
        var originalIdentity = originalOutput.Exists ? (originalOutput.Length, originalOutput.LastWriteTimeUtc) : ((long, DateTime)?)null;
        var partial = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, "." + Path.GetFileNameWithoutExtension(destination) + "." + Guid.NewGuid().ToString("N") + ".partial." + options.Container);
        var validated = false;
        try
        {
            var plan = JobPlanner.Build(source, options, partial, capabilities.VulkanDevice);
            log?.Invoke("Arguments: " + string.Join(' ', plan.Arguments.Select(a => '"' + a.Replace("\"", "\\\"") + '"')));
            var fps = "—";
            var speed = "—";
            var size = "—";
            double seconds = 0;
            var result = await MediaProcess.Run(Ffmpeg, plan.Arguments, token, line =>
            {
                var pair = line.Split('=', 2);
                if (pair.Length != 2)
                    return;
                switch (pair[0])
                {
                    case "fps":
                        fps = pair[1];
                        break;
                    case "speed":
                        speed = pair[1];
                        break;
                    case "total_size":
                        if (long.TryParse(pair[1], out var bytes))
                            size = $"{bytes / 1048576d:0.0} MB";
                        break;
                    case "out_time_us":
                        if (double.TryParse(pair[1], CultureInfo.InvariantCulture, out var us))
                            seconds = Math.Max(0, us / 1_000_000);
                        break;
                    case "progress":
                        progress?.Report(new(source.Duration > 0 ? Math.Clamp(seconds / source.Duration * 100, 0, 99) : 0, seconds, fps, speed, size, "Encoding"));
                        break;
                }
            }, BaseDirectory);
            if (result.ExitCode != 0)
                throw new InvalidOperationException("Encoding failed.\n" + result.Error);
            token.ThrowIfCancellationRequested();
            progress?.Report(new(99, seconds, fps, speed, size, "Validating"));
            var output = await Probe(partial, token);
            if (output.Length <= 0 || output.Video.Width != plan.Width || output.Video.Height != plan.Height || output.Streams.Count(s => s.Type == "audio") != plan.AudioTracks || output.Streams.Count(s => s.Type == "subtitle") != plan.SubtitleTracks)
                throw new IOException("Output validation failed: unexpected video dimensions or stream count.");
            var expectedFps = options.Fps == "Source" ? source.SourceFps : FrameRate.Parse(options.Fps);
            if (options.Fps != "Source" && Math.Abs(output.SourceFps - expectedFps) > .02)
                throw new IOException("Output validation failed: unexpected FPS.");
            if (source.Duration > 0 && Math.Abs(source.Duration - output.Duration) > Math.Max(.25, 2 / Math.Max(1, expectedFps)))
                throw new IOException("Output validation failed: duration changed.");
            var sourceOffsets = source.Streams.Where(s => s.Type == "audio").Select(s => s.StartTime - source.Video.StartTime).ToArray();
            var outputOffsets = output.Streams.Where(s => s.Type == "audio").Select(s => s.StartTime - output.Video.StartTime).ToArray();
            if (sourceOffsets.Length == outputOffsets.Length && sourceOffsets.Zip(outputOffsets).Any(p => Math.Abs(p.First - p.Second) > .15))
                throw new IOException("Output validation failed: audio/video start offset changed.");
            validated = true;
            token.ThrowIfCancellationRequested();
            progress?.Report(new(99, seconds, fps, speed, size, "Saving"));
            try
            {
                var currentOutput = new FileInfo(destination);
                if (currentOutput.Exists && originalIdentity is { } identity && (currentOutput.Length, currentOutput.LastWriteTimeUtc) != identity)
                    throw new IOException("The existing output changed during processing.");
                File.Move(partial, destination, replaceExisting && originalIdentity is not null);
            }
            catch (IOException e) { throw new IOException("Could not publish the output. A validated copy is retained at: " + partial, e); }
            progress?.Report(new(100, seconds, fps, speed, size, "Completed"));
            log?.Invoke("Completed: " + destination);
        }
        finally
        {
            if (!validated && File.Exists(partial))
            {
                try
                {
                    File.Delete(partial);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
