Windows x64 installer. Download **GUpscaler-Setup.exe** and run it.

### Guided interface in 0.3.0

- Three steps: **Videos → Settings → Output**, with animated transitions.
- Resolution, output FPS, scaling and codec stay visible in Settings. Expand **Encoding & audio** for the other controls.
- Review the queued video count and output settings before starting.
- Progress, cancellation and navigation stay visible while the page content scrolls.
- NVIDIA/AMD/CPU/Misc tabs, saved presets, Custom FPS and runtime compatibility checks are preserved.
- Process another queue or re-add completed inputs without restarting. Completed files are retained.

### Compatibility and installation

- Hide codecs, filters, presets and rate-control combinations that did not pass functional diagnostics on the current PC.
- Test available Vulkan adapters for FSRCNNX instead of assuming device 0 works. The successful device is also used when encoding.
- Remove unsupported B-frame QP from AMD HEVC encoding.
- Filter HQX/FSRCNNX choices using the queued input dimensions, and run a one-frame compatibility preflight before starting a batch.
- Keep unsupported saved presets on disk; hide them until their required capabilities are available. If a saved profile needs adjustment, the app reports the change.

- New black, white and blue app icon.
- Installs for the current Windows user, with Start menu shortcut and uninstaller.
- Uses **C:\ffmpeg** by default (also recognizes C:\ffmpeg\bin).
- If FFmpeg is missing, the app offers to download and verify the pinned official Gyan release.
- Presets and preferences are kept in **%LocalAppData%\GUpscaler**.
- Checks GitHub for stable updates; asks before downloading and installing.

Early testing release. Hardware support is checked on each PC. AMD/Intel hardware and long conversions still need wider testing. This installer is not code-signed yet.
