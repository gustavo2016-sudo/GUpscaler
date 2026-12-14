# Compatibility of the options exposed by GUpscaler

Reviewed 2026-12-14 against FFmpeg 8.1.1 sources, FFmpeg filter documentation and NVIDIA's encoder guide. This covers the app's current controls, not every feature of every GPU. The installed FFmpeg build, driver, adapter and input file still determine support.

| Control | NVIDIA NVENC | AMD AMF | CPU x264/x265 |
|---|---|---|---|
| Codec | H.264/HEVC only when the encoder and configuration probe pass | H.264/HEVC only when the encoder and configuration probe pass | H.264/x264 and HEVC/x265 only when included and working |
| Encoder preset | P1–P7 candidates, individually tested | quality/balanced/speed candidates, individually tested | x264/x265 speed presets, individually tested |
| Rate control | VBR + CQ, CBR, constant QP | VBR peak, CBR, CQP | CRF, average bitrate |
| Quality controls | CQ for VBR; QP for constant QP | I/P QP; B QP only for H.264, not HEVC | CRF when selected; no NVENC CQ or AMF I/P/B controls |
| Lanczos/Point | Software filter, independent of encoder vendor; functional test required | Same | Same |
| HQX | Software filter; square pixels and exact 2×/3×/4× scaling | Same | Same |
| FSRCNNX | Requires a working Vulkan/libplacebo/shader path, not just NVENC | Requires a working Vulkan/libplacebo/shader path, not just AMF | CPU encoding may use this GPU filter if Vulkan works; it is not a CPU implementation |

Every preset × rate-control pair is tested using the same encoder arguments as the actual job. Unsupported pairs are absent from selectors. These tests verify mode support, not every possible numeric bitrate, output dimension, FPS or available VRAM value. The one-frame job preflight uses the real input and the selected settings to detect additional failures before processing the batch. It does not guarantee sustained stability or compatibility of every media stream/muxer combination.

FSRCNNX is not an NVIDIA-only filter. GUpscaler enumerates Vulkan adapters, tests the shader on them until one works, and reuses that device. A CPU encoder and a GPU filter are independent stages. The bundled shader activates above 1.3× in both pixel dimensions; pixel aspect ratio and rotation are considered before offering it. Equal-size/downscale choices are excluded. HQX is excluded when any pending input does not satisfy its scale factor or pixel-aspect requirements.

H.264 AMF has a `qp_b` option. HEVC AMF in the pinned FFmpeg version exposes `qp_i` and `qp_p`, but not `qp_b`; the latter is no longer sent or displayed for HEVC. NVENC presets and capabilities vary with GPU and driver. Presence in `ffmpeg -h` alone does not prove runtime support, so the app also performs a real encode probe.

The pipeline remains 8-bit YUV 4:2:0. No new AV1, HDR mastering, 10-bit, optical-flow interpolation, RTX-only enhancement, or AMD-only enhancement options were added. Source/fixed/custom FPS are ordinary timestamp preservation or frame duplication/drop, independent of encoder brand.

An RX 9070 XT was reported by the user. The exact FSRCNNX diagnostic was not supplied, so that particular failure is not attributed to a specific driver or hardware defect. These changes must be retested on that PC.

Sources:

- [FFmpeg filters: libplacebo and custom shaders](https://ffmpeg.org/ffmpeg-filters.html#libplacebo)
- [FFmpeg filters: HQX](https://ffmpeg.org/ffmpeg-filters.html#hqx)
- [FFmpeg 8.1.1 AMF H.264 options](https://github.com/FFmpeg/FFmpeg/blob/n8.1.1/libavcodec/amfenc_h264.c)
- [FFmpeg 8.1.1 AMF HEVC options](https://github.com/FFmpeg/FFmpeg/blob/n8.1.1/libavcodec/amfenc_hevc.c)
- [FFmpeg 8.1.1 NVENC options](https://github.com/FFmpeg/FFmpeg/blob/n8.1.1/libavcodec/nvenc_h264.c)
- [FFmpeg 8.1.1 libx264 options](https://github.com/FFmpeg/FFmpeg/blob/n8.1.1/libavcodec/libx264.c)
- [FFmpeg 8.1.1 libx265 options](https://github.com/FFmpeg/FFmpeg/blob/n8.1.1/libavcodec/libx265.c)
- [NVIDIA NVENC encoder programming guide](https://docs.nvidia.com/video-technologies/video-codec-sdk/13.0/nvenc-video-encoder-api-prog-guide/index.html)
