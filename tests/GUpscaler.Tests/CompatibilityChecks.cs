using GUpscaler;

static class CompatibilityChecks
{
    public static void Run()
    {
        static void Check(bool value, string name) { if (!value) throw new Exception(name); Console.WriteLine("PASS " + name); }
        var configurations = new Dictionary<string, string?> { [Capabilities.Key(JobOptions.For(Backend.Cpu))] = null, [Capabilities.Key(JobOptions.For(Backend.Amd) with { Codec = "hevc" })] = null };
        var caps = new Capabilities("test", ["scale", "hqx", "libplacebo"], new() { ["libx264"] = null, ["hevc_amf"] = null, ["h264_amf"] = "Unsupported", ["h264_nvenc"] = "No hardware" }, [], "No working Vulkan shader", Configurations: configurations, FilterTests: new() { ["Lanczos"] = null, ["Point"] = "Probe failed", ["HQX"] = null, ["FSRCNNX"] = "No working Vulkan shader" });
        Check(caps.Codecs(Backend.Amd).SequenceEqual(["hevc"]) && !caps.Codecs(Backend.Nvidia).Any(), "only tested codecs appear for each backend");
        Check(caps.Presets(JobOptions.For(Backend.Amd) with { Codec = "hevc" }).SequenceEqual(["quality"]), "untested encoder preset combinations are hidden");
        Check(caps.Modes(JobOptions.For(Backend.Amd) with { Codec = "hevc" }).SequenceEqual(["cqp"]), "untested rate-control combinations are hidden");
        Check(caps.AvailableFilters().SequenceEqual(["Lanczos", "HQX"]), "failed filters are hidden independently of GPU vendor");
        var media = MediaInfo.Parse("test.mp4", """{"streams":[{"index":0,"codec_type":"video","codec_name":"h264","width":1920,"height":1080,"sample_aspect_ratio":"1:1"}],"format":{}}""");
        Check(!JobPlanner.CanScale(media, "HQX", 1440) && JobPlanner.CanScale(media, "HQX", 2160), "HQX is offered only for exact supported integer scaling");
        Check(!JobPlanner.CanScale(media, "FSRCNNX", 1080) && JobPlanner.CanScale(media, "FSRCNNX", 2160), "FSRCNNX requires a shader activation ratio above 1.3x");
        var anamorphic = media with { Streams = media.Streams.Select(s => s with { Sar = .5 }).ToArray() };
        Check(!JobPlanner.CanScale(anamorphic, "FSRCNNX", 2160), "FSRCNNX requires activation in both dimensions, including anamorphic input");
        Check(MediaEngine.VulkanDevices("[Vulkan @ 1] GPU listing:\n[Vulkan @ 1]     0: Integrated GPU\n[Vulkan @ 1]     1: AMD Radeon RX 9070 XT").SequenceEqual(["0", "1"]), "Vulkan diagnostic enumerates multiple adapters");
    }
}
