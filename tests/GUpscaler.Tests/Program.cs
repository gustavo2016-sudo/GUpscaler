using GUpscaler;
using System.IO;
using System.Security.Cryptography;

static void Check(bool condition, string name)
{
    if (!condition)
        throw new Exception(name);
    Console.WriteLine("PASS " + name);
}

if (args is ["--export-presets", var exportFolder])
{
    foreach (var backend in Enum.GetValues<Backend>())
        Preferences.WriteJson(Path.Combine(exportFolder, backend + ".example.json"), Preferences.BuiltIns(backend));
    Preferences.WriteJson(Path.Combine(exportFolder, "settings.example.json"), new AppSettings());
    return;
}

try
{
    if (args is ["--verify-published-update"]) { await ReleaseChecks.Run(); return; }
    CompatibilityChecks.Run();
    await UpdateChecks.Run();
    if (args is ["--updates-only"]) return;
    Check(Math.Abs(FrameRate.Parse("60000/1001") - 59.94005994) < .000001, "rational FPS");
    foreach (var value in new[] { "0", "-1", "1/0", "NaN", "1;exit", "" })
    {
        try
        {
            FrameRate.Parse(value);
            throw new Exception("Accepted invalid FPS: " + value);
        }
        catch (ArgumentException) { }
    }
    Console.WriteLine("PASS invalid FPS rejected");

    var media = MediaInfo.Parse("sample.mp4", """
{"streams":[{"index":0,"codec_type":"video","codec_name":"h264","width":320,"height":180,"avg_frame_rate":"33/1","r_frame_rate":"33/1","pix_fmt":"yuv420p","sample_aspect_ratio":"1:1"},{"index":1,"codec_type":"audio","codec_name":"aac"}],"format":{"duration":"2","format_name":"mov,mp4"}}
""");
    var options = JobOptions.For(Backend.Cpu) with
    {
        Height = 720,
        Fps = "60"
    };
    var plan = JobPlanner.Build(media, options, "output.mp4");
    Check(plan.Width == 1280 && plan.Height == 720, "aspect ratio and output dimensions");
    Check(plan.Arguments.Contains("libx264") && plan.Arguments.Contains("copy"), "CPU encoding and audio copy");
    Check(!JobPlanner.Build(media, JobOptions.For(Backend.Amd) with { Codec = "hevc" }, "amd.mkv").Arguments.Contains("-qp_b"), "AMF HEVC omits unsupported B-frame QP");
    Check(plan.Arguments.Any(a => a.Contains("fps=60")) && !plan.Arguments.Any(a => a.Contains("minterpolate")), "FPS conversion without interpolation");
    var withSubtitle = media with
    {
        Streams = media.Streams.Append(media.Streams[1] with
        {
            Index = 2,
            Type = "subtitle",
            Codec = "subrip"
        }).ToList()
    };
    Check(JobPlanner.Build(withSubtitle, options with
    {
        StreamPolicy = "Convert"
    }, "converted.mp4").Warnings.Any(w => w.Contains("Converted stream 2")), "preflight explicitly reports stream conversions");
    try
    {
        JobPlanner.Build(media, options, media.Path);
        throw new Exception("Input would be overwritten");
    }
    catch (ArgumentException) { }
    foreach (var backend in Enum.GetValues<Backend>())
    {
        foreach (var codec in new[] { "h264", "hevc" })
        {
            var p = JobPlanner.Build(media, JobOptions.For(backend) with
            {
                Codec = codec
            }, "output.mkv");
            Check(p.Arguments.Contains((JobOptions.For(backend) with
            {
                Codec = codec
            }).Encoder), backend + " " + codec);
        }
    }

    var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
    var engine = new MediaEngine(Path.Combine(root, "Tools", "ffmpeg.exe"), Path.Combine(root, "Tools", "ffprobe.exe"), root);
    var directory = Path.Combine(root, "artifacts", "tests", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(directory);
    var input = Path.Combine(directory, "clip ç (01) & 'demo'.mp4");
    var generated = await MediaProcess.Run(engine.Ffmpeg, ["-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=33", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "2", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", input], CancellationToken.None);
    Check(generated.ExitCode == 0, "generate synthetic Unicode-path fixture");
    var source = await engine.Probe(input, CancellationToken.None);
    var sourceHash = SHA256.HashData(await File.ReadAllBytesAsync(input));
    var caps = await engine.Detect(CancellationToken.None);
    Check(caps.Usable("libx264") && caps.Filters.Contains("scale"), "functional CPU/filter detection");
    Check(caps.Configurations is { Count: > 0 } && caps.FilterTests is { Count: 4 }, "functional diagnostics record encoder combinations and every scaling filter");
    var preflightTarget = Path.Combine(directory, "preflight-only.mp4");
    await engine.VerifyPlan(JobPlanner.Build(source, JobOptions.For(Backend.Cpu) with { Height = 180, Preset = "ultrafast" }, preflightTarget, caps.VulkanDevice), CancellationToken.None);
    Check(!File.Exists(preflightTarget), "one-frame preflight checks the actual input without publishing a file");
    Console.WriteLine("CAPABILITIES: " + string.Join(", ", caps.Encoders.Select(p => p.Key + "=" + (p.Value is null ? "OK" : "unavailable"))));
    Console.WriteLine("FSRCNNX: " + (caps.ShaderError ?? "OK"));
    Check(!caps.Encoders.Values.Any(error => error?.Contains("Frame dimensions are less than the minimum") == true), "encoder probes respect hardware minimum frame dimensions");
    var output = Path.Combine(directory, "result.mp4");
    var progressValues = new List<double>();
    await engine.Encode(source, JobOptions.For(Backend.Cpu) with
    {
        Height = 180,
        Fps = "60",
        Preset = "ultrafast"
    }, output, false, caps, new InlineProgress<EncodeProgress>(p => progressValues.Add(p.Percent)), null, CancellationToken.None);
    var final = await engine.Probe(output, CancellationToken.None);
    Check(final.Video.Width == 320 && final.Video.Height == 180 && Math.Abs(final.SourceFps - 60) < .01, "real encode resolution/FPS");
    Check(Math.Abs(final.Duration - source.Duration) < .1 && final.Streams.Count(s => s.Type == "audio") == 1, "real encode duration/audio preservation");
    Check(progressValues[^1] == 100 && progressValues.Take(progressValues.Count - 1).All(p => p < 100), "100 percent only after output validation");
    foreach (var codec in new[] { "h264", "hevc" })
    {
        var hardwareOptions = JobOptions.For(Backend.Nvidia) with
        {
            Codec = codec,
            Height = 180,
            Fps = "60",
            Filter = caps.ShaderError is null ? "FSRCNNX" : "Lanczos"
        };
        if (caps.Usable(hardwareOptions.Encoder))
        {
            var hardwareOutput = Path.Combine(directory, codec + "-nvenc.mp4");
            await engine.Encode(source, hardwareOptions, hardwareOutput, false, caps, null, null, CancellationToken.None);
            Check((await engine.Probe(hardwareOutput, CancellationToken.None)).Video.Codec == codec, "NVENC " + codec + " + " + hardwareOptions.Filter + "/P7/VBR250M/CQ18");
        }
    }
    if (caps.Usable("h264_nvenc") && caps.ShaderError is null)
    {
        var fullHd = Path.Combine(directory, "1080p.mp4");
        var generation = await MediaProcess.Run(engine.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=33", "-frames:v", "3", "-c:v", "libx264", "-preset", "ultrafast", fullHd], CancellationToken.None);
        Check(generation.ExitCode == 0, "generate short 1080p hardware fixture");
        var fourK = Path.Combine(directory, "4K NVENC.mp4");
        await engine.Encode(await engine.Probe(fullHd, CancellationToken.None), JobOptions.For(Backend.Nvidia) with
        {
            Filter = "FSRCNNX",
            Height = 2160,
            Fps = "60"
        }, fourK, false, caps, null, null, CancellationToken.None);
        var fourKResult = await engine.Probe(fourK, CancellationToken.None);
        Check(fourKResult.Video.Width == 3840 && fourKResult.Video.Height == 2160, "GTX 1060 short 1080p → 4K/60 FSRCNNX/NVENC encode");
    }
    try
    {
        await engine.Encode(source, options, output, false, caps, null, null, CancellationToken.None);
        throw new Exception("Overwrote existing output");
    }
    catch (IOException) { }
    var cancelledOutput = Path.Combine(directory, "cancelled.mp4");
    using (var cancellation = new CancellationTokenSource())
    {
        try
        {
            await engine.Encode(source, JobOptions.For(Backend.Cpu) with
            {
                Height = 360,
                Preset = "veryslow"
            }, cancelledOutput, false, caps, new InlineProgress<EncodeProgress>(_ => cancellation.Cancel()), null, cancellation.Token);
            throw new Exception("Cancellation ignored");
        }
        catch (OperationCanceledException) { }
    }
    Check(!File.Exists(cancelledOutput) && !Directory.GetFiles(directory, "*.partial.*").Any(), "cancellation cleans partial output");
    var finalSourceHash = SHA256.HashData(await File.ReadAllBytesAsync(input));
    Check(sourceHash.SequenceEqual(finalSourceHash), "source file remains unchanged");
    foreach (var filter in new[] { "Point", "HQX", "FSRCNNX" })
    {
        var target = Path.Combine(directory, filter + ".mkv");
        var filterOptions = JobOptions.For(Backend.Cpu) with
        {
            Height = 180,
            Filter = filter,
            Container = "mkv",
            Preset = "ultrafast"
        };
        if (filter == "FSRCNNX" && caps.ShaderError is not null)
        {
            try { await engine.Encode(source, filterOptions, target, false, caps, null, null, CancellationToken.None); throw new Exception("Unavailable FSRCNNX accepted"); }
            catch (InvalidOperationException error) when (error.Message.StartsWith("FSRCNNX unavailable:")) { }
            Check(!File.Exists(target), "FSRCNNX safely refused without Vulkan; no silent filter substitution");
            continue;
        }
        await engine.Encode(source, filterOptions, target, false, caps, null, null, CancellationToken.None);
        Check((await engine.Probe(target, CancellationToken.None)).Video.Width == 320, filter + " real filter chain");
    }
    var subtitle = Path.Combine(directory, "captions.srt");
    await File.WriteAllTextAsync(subtitle, "1\n00:00:00,000 --> 00:00:01,500\nTest caption\n");
    var multi = Path.Combine(directory, "multiple streams.mkv");
    var mux = await MediaProcess.Run(engine.Ffmpeg, ["-v", "error", "-i", input, "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000", "-i", subtitle, "-map", "0:v:0", "-map", "0:a:0", "-map", "1:a:0", "-map", "2:s:0", "-c:v", "copy", "-c:a", "aac", "-c:s", "srt", "-t", "2", multi], CancellationToken.None);
    Check(mux.ExitCode == 0, "generate multi-audio/subtitle fixture");
    var multiSource = await engine.Probe(multi, CancellationToken.None);
    try
    {
        JobPlanner.Build(multiSource, JobOptions.For(Backend.Cpu), "result.mp4");
        throw new Exception("Silently discarded incompatible subtitle");
    }
    catch (ArgumentException) { }
    var multiOutput = Path.Combine(directory, "multiple result.mp4");
    await engine.Encode(multiSource, JobOptions.For(Backend.Cpu) with
    {
        Height = 180,
        StreamPolicy = "Convert",
        Preset = "ultrafast"
    }, multiOutput, false, caps, null, null, CancellationToken.None);
    var multiResult = await engine.Probe(multiOutput, CancellationToken.None);
    Check(multiResult.Streams.Count(s => s.Type == "audio") == 2 && multiResult.Streams.Count(s => s.Type == "subtitle") == 1, "preserve multiple audio tracks and explicitly convert subtitle");
    var vfr = Path.Combine(directory, "variable FPS.mkv");
    var vfrGeneration = await MediaProcess.Run(engine.Ffmpeg, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=160x90:rate=33:duration=2", "-vf", "setpts='if(lt(N,33),N/(33*TB),(1+(N-33)/24)/TB)'", "-fps_mode", "vfr", "-c:v", "libx264", "-preset", "ultrafast", vfr], CancellationToken.None);
    Check(vfrGeneration.ExitCode == 0, "generate VFR/no-audio fixture");
    var vfrSource = await engine.Probe(vfr, CancellationToken.None);
    var vfrOutput = Path.Combine(directory, "variable result.mkv");
    await engine.Encode(vfrSource, JobOptions.For(Backend.Cpu) with
    {
        Height = 180,
        Fps = "Source",
        Container = "mkv",
        Preset = "ultrafast"
    }, vfrOutput, false, caps, null, null, CancellationToken.None);
    async Task<double[]> Timestamps(string path)
    {
        var result = await MediaProcess.Run(engine.Ffprobe, ["-v", "error", "-select_streams", "v:0", "-show_frames", "-show_entries", "frame=best_effort_timestamp_time", "-of", "json", path], CancellationToken.None);
        using var json = System.Text.Json.JsonDocument.Parse(result.Output);
        return json.RootElement.GetProperty("frames").EnumerateArray().Select(f => double.Parse(f.GetProperty("best_effort_timestamp_time").GetString()!, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    }
    var beforeTimes = await Timestamps(vfr);
    var afterTimes = await Timestamps(vfrOutput);
    Check(beforeTimes.Length == afterTimes.Length && beforeTimes.Zip(afterTimes).All(p => Math.Abs(p.First - p.Second) < .002), "VFR source mode preserves frame timestamps");
    var pref = new Preferences(Path.Combine(directory, "preferences"));
    var state = new AppSettings();
    var savedPreset = new SavedPreset("example", "My AMD", Backend.Amd, JobOptions.For(Backend.Amd));
    state.Presets.Add(savedPreset);
    state.SelectedPresets[Backend.Amd] = savedPreset.Id;
    pref.Save(state);
    var roundtrip = pref.Load();
    Check(roundtrip.SelectedPresets[Backend.Amd] == "example" && roundtrip.Presets.Single().ToString() == "My AMD", "preset JSON and selected-name round trip");
    await File.WriteAllTextAsync(pref.SettingsFile, "{bad json");
    Check(pref.Load().SchemaVersion == 1 && Directory.GetFiles(Path.GetDirectoryName(pref.SettingsFile)!, "*.invalid-*").Length == 1, "corrupt settings backed up and recovered");
    Check(!pref.Redact("C:\\Users\\someone\\Private\\clip.mp4").Contains("someone"), "private paths redacted");
    var changedInput = Path.Combine(directory, "changed.mp4");
    File.Copy(input, changedInput);
    var changedInfo = await engine.Probe(changedInput, CancellationToken.None);
    await File.AppendAllTextAsync(changedInput, "changed");
    try
    {
        await engine.Encode(changedInfo, options, Path.Combine(directory, "changed result.mp4"), false, caps, null, null, CancellationToken.None);
        throw new Exception("Changed input accepted");
    }
    catch (IOException) { }
    Check(!File.Exists(Path.Combine(directory, "changed result.mp4")), "changed queued input rejected");
    var blockedDestination = Path.Combine(directory, "blocked.mp4");
    Directory.CreateDirectory(blockedDestination);
    try
    {
        await engine.Encode(source, JobOptions.For(Backend.Cpu) with
        {
            Height = 180,
            Preset = "ultrafast"
        }, blockedDestination, false, caps, null, null, CancellationToken.None);
        throw new Exception("Final move failure ignored");
    }
    catch (IOException) { }
    var retained = Directory.GetFiles(directory, "*.partial.*");
    Check(retained.Length == 1 && (await engine.Probe(retained[0], CancellationToken.None)).Video.Width == 320, "validated output retained after final move failure");
    File.Delete(retained[0]);
    try
    {
        await MediaProcess.Run(Path.Combine(directory, "missing.exe"), [], CancellationToken.None);
        throw new Exception("Missing tool ignored");
    }
    catch (FileNotFoundException) { }
    Console.WriteLine("Integration artifacts: " + directory);
}
catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }

sealed class InlineProgress<T>(Action<T> action) : IProgress<T>
{
    public void Report(T value) => action(value);
}
