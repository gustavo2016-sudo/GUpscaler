Windows x64 installer. Download **GUpscaler-Setup.exe** and run it.

### Fixes in 0.2.1

- Add another video or process the same input again after finishing, without restarting the app. Completed output files are retained.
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
