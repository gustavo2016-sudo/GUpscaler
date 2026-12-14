GUpscaler 0.3.0 — Windows x64 installer

INSTALL / RUN
Download GUpscaler-Setup.exe from:
https://github.com/gustavo2016-sudo/GUpscaler/releases/latest
Run the installer. It installs for the current Windows user, creates a Start
menu shortcut, and registers an uninstaller in Windows Apps & Features.
The default app directory is %LocalAppData%\Programs\GUpscaler.
The .NET runtime is included. No Scoop, Python, Node or separate .NET is needed.

FFmpeg is external. The default is C:\ffmpeg\bin\ffmpeg.exe and ffprobe.exe;
executables directly in C:\ffmpeg are also recognized. When missing, the app
asks before downloading pinned Gyan 8.1.1 directly from its official GitHub
release, verifies SHA-256 for the archive and both executables, and installs
them to C:\ffmpeg\bin using Windows tar. Existing tools are reused. Misc can
set custom executable paths. If Windows denies access to C:\ffmpeg, create
that folder with suitable permissions or install FFmpeg there manually.
No driver changes, telemetry or log uploads are performed.

UPDATES
The app checks the public GitHub repository for the latest stable release on
startup (optional in Misc). Check for updates also runs manually. Updates ask
before downloading or installing and cannot install during active processing.
The installer download is limited to GitHub HTTPS/CDN hosts, verified against
GitHub's SHA-256 digest and checked for the expected file version. Failed or
cancelled verification leaves the installed app unchanged. Installation waits
for the app to close; it does not force-close an encode or restart Windows.
Presets, preferences and logs live outside the app directory and are preserved.
After a successful update the installer restarts the app. A queue is not saved
across restarts. Release authenticity relies on the publisher's GitHub account;
the installer is not Authenticode-signed yet.

WORKFLOW
1. Videos: Add Video, Add Folder, or drop files on the window. Select a row to inspect
   FFprobe metadata in Details / log. Corrupt inputs are marked Failed.
2. Choose NVIDIA, AMD or CPU. Each tab retains its profile and preset selection.
   An Intel tab appears when a functional QSV encoder is detected. Unsupported
   hardware encoders show their diagnostic reason; no backend changes silently.
3. Settings: choose resolution, source/custom FPS, scaling and codec. Expand
   Encoding & audio for encoder quality, audio and stream options. Original
   resolution skips scaling. Save presets here; each backend keeps its selection.
4. Output: choose a destination and review the settings. Back and Next preserve
   your choices. Start Queue shows exact resolution/FPS and stream warnings for each job.
   Confirm to process sequentially. Cancel Current proceeds to the next job;
   Cancel Queue prevents new jobs. Closing asks to cancel the active operation.
   Progress and cancellation remain visible while the page scrolls.
5. A completed output is first written to a unique temporary file, probed and
   validated, then promoted to the final name. Inputs are never overwritten.
   Use unique names is enabled by default. Disabling it asks before replacement.

FPS AND FILTERS
Source FPS preserves frame timestamps, including VFR. Fixed/custom FPS duplicates
or drops existing frames using the FFmpeg fps filter; no optical flow, frame
blending, interpolation or intentional speed change is performed. Decimal rates
and rational rates such as 60000/1001 are accepted. The 4K preset selects 60 FPS;
the general defaults preserve source FPS.

Lanczos and Point use scale. HQX supports exact 2x/3x/4x integer scaling with
square pixels; choose another filter for other heights. FSRCNNX uses the bundled
x2_16-0-4-1 shader, Vulkan and libplacebo; it is enabled only after an actual
short shader/device diagnostic. This shader activates above 1.3x scaling. It is
not silently replaced by Lanczos. Driver and GPU differences matter.

NVENC: H.264/HEVC; P1-P7 when supported; VBR/CQ, CBR and constant QP.
AMF: H.264/HEVC; quality/balanced/speed; VBR, CBR and I/P/B quantizers.
CPU: libx264/libx265; CRF or bitrate, with encoder presets.
QSV: H.264/HEVC where detected; global quality or bitrate modes.
Codecs, filters and preset/rate-control pairs are shown only after functional
probes pass on this PC. A one-frame check validates each actual queued input
before processing. See docs/compatibility.md in the source repository.
These modes have different meanings. P7/VBR 250 Mbps/CQ18 is the requested
starting NVENC preset, not a guaranteed output bitrate or universal best setting.

AUDIO / STREAMS
Copy audio is the default. Explicit AAC conversion offers bitrate/sample rate.
All audio and compatible subtitles, chapters and metadata are mapped explicitly.
Preserve blocks a job with incompatible streams. Convert converts supported text
subtitles/audio explicitly; Omit drops incompatible streams and lists warnings.
MKV generally carries more stream types than MP4/MOV. Additional video/data
streams are blocked unless explicit omission is selected.

SETTINGS / PRESETS
Save Preset creates a named, backend-specific preset. Manage supports rename,
duplicate, JSON import and export. Built-ins are protected. JSON preferences and
window geometry live in %LocalAppData%\GUpscaler\Settings; logs live in its
Logs folder. Legacy settings beside the EXE are copied on first launch when no
user settings exist. Misc shows the active data location.
Invalid/unsupported settings are backed up before defaults are loaded.
Misc also selects custom FFmpeg/FFprobe executables, queue error behavior, logs
and overwrite policy. Redetection is manual after changing tools or drivers.
Private directory paths are redacted by default in logs and copied diagnostics.
Include private paths is opt-in. Diagnostics are local, never uploaded.

LIMITATIONS / VALIDATION
This is a development build. Actual CPU encodes, FPS, VFR timestamps, audio and
subtitle mapping, all four filter chains, cancellation and output protection
were exercised in the available environment. Native WPF controls were rendered
and checked without showing a window. See docs/test-results.md in the sources.
Short GTX 1060 H.264/HEVC NVENC + FSRCNNX encodes passed, including 1080p to 4K/60. AMD/Intel hardware and Windows 10/11 clean-
machine coverage are not homologated. Runtime probes must pass on your PC.
4K/FSRCNNX may be slow or use substantial VRAM. No real-time speed is promised.
The initial pipeline outputs 8-bit YUV420p. High bit-depth input raises a
preflight warning; HDR/color-managed mastering has not been homologated.
Duration and starting A/V offsets are validated; perceptual sync and aesthetic
comparison against the original CTT input still need the corresponding original.
A validated temporary file is retained when the final move fails. It has a
.partial extension component in the chosen output directory. No resume or pause
is offered. Very long paths depend on the OS and the bundled FFmpeg build.

BUILD FROM SOURCE
The pinned SDK is .NET 10.0.405 (runtime 10.0.16); WPF net10.0-windows x64.
PowerShell scripts can download build dependencies with exact hashes. Extraction
of the pinned FFmpeg 7z uses 7-Zip when available, or Windows tar. The app dependency
download uses the same pinned archive and hashes. Official Microsoft dotnet-public
NuGet is configured for the exact matching runtime packages.

  powershell -ExecutionPolicy Bypass -File .\scripts\build.ps1
  pwsh -File .\scripts\create-installer.ps1
  pwsh -File .\scripts\test-installer.ps1

Equivalent commands with the prepared local SDK:
  .\.tools\dotnet\dotnet.exe restore GUpscaler.sln
  .\.tools\dotnet\dotnet.exe build GUpscaler.sln -c Release
  .\.tools\dotnet\dotnet.exe run --project tests/GUpscaler.Tests -c Release
  .\.tools\dotnet\dotnet.exe publish src/GUpscaler/GUpscaler.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:PublishTrimmed=false -o artifacts/app

The test project is a dependency-free executable assertion suite. The build
script runs it; dotnet test is not the test runner for this project.
--render-ui <png-path> is a build verification mode: it renders a native WPF
window off-screen and writes UI checks beside the PNG. If synthetic fixtures
exist in tests/ beside the PNG, it also exercises a real two-job CPU queue.

DEPENDENCIES / NOTICES
FFmpeg/FFprobe: Gyan full release 8.1.1, --enable-gpl --enable-version3, static.
Source/build origin: https://github.com/GyanD/codexffmpeg/releases/tag/8.1.1
FFmpeg upstream: https://ffmpeg.org/releases/ffmpeg-8.1.1.tar.xz
Shader: https://github.com/igv/FSRCNN-TensorFlow/releases/tag/1.1
.NET: https://dotnet.microsoft.com/ ; https://github.com/dotnet/runtime
Exact URLs and binary hashes are in dependencies.lock.json. License texts and
third-party notices are in LICENSES. The shader is LGPL-3.0-or-later according to
its own header; the training repository's MIT file is not the shader license.
CTT source was inspected as reference and was not copied into this application.
Local developer Tools/ copies are not part of the public installer:
before public distribution, provide the corresponding FFmpeg/dependency sources
or another license-compliant source availability mechanism for the exact build.
The public installer does not bundle those binaries: users download the
unmodified official archive directly from Gyan on request instead.


COMPATIBILITY CHOICE
FFmpeg 8.1.1 is pinned because it passed with the installed GTX 1060 driver.
The tested 9.1 build required NVENC API 13.1 / driver 610; the installed driver
reported API 13.0. No driver was updated or modified. Do not replace default
tools with a newer build without running diagnostics again.

