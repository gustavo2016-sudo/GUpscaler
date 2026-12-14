# GUpscaler

Minimal Windows video upscaler with a black terminal-style WPF interface.

![GUpscaler icon](src/GUpscaler/Assets/GUpscaler.png)

**[Download the Windows installer](https://github.com/gustavo2016-sudo/GUpscaler/releases/latest)**

- NVIDIA NVENC, AMD AMF, CPU x264/x265; Intel QSV when detected.
- FSRCNNX, Lanczos, Point and HQX scaling.
- Source, fixed and custom decimal/rational output FPS.
- Backend-specific presets, sequential queue and validated output files.
- Guided workflow: Videos → Settings → Output, with encoding/audio options in an expandable section.
- GitHub update notification and verified installer download.

Run `GUpscaler-Setup.exe`. The installer creates a Start menu shortcut and an
entry in Windows Apps & Features. It includes the .NET runtime.

FFmpeg defaults to **C:\ffmpeg** (`bin` is recognized). If missing, the app offers
to download the pinned official Gyan release and verifies its SHA-256 before
installing it. FFmpeg binaries are not redistributed in this installer.
Custom paths can be configured in **Misc**.

Preferences and presets: **%LocalAppData%\GUpscaler\Settings**.
They are preserved when updating or uninstalling. Uninstall does not delete
videos or the shared C:\ffmpeg installation.

## Development

Windows x64 and PowerShell 7 (`pwsh`):

```powershell
pwsh -File ./scripts/build.ps1
pwsh -File ./scripts/create-installer.ps1
pwsh -File ./scripts/test-installer.ps1
```

Build dependencies are pinned in `dependencies.lock.json`. The tests are an
executable assertion suite, not `dotnet test`. Installer QA needs a clean user
installation and removes the temporary app when finished.

To release: change the version in `Directory.Build.props`, update
`.github/release-notes.md`, and push to `main`. GitHub Actions builds, tests
installation and uninstallation, then publishes that version once. Existing
release assets are kept unchanged. Friends receive the update through the app.

See [README.txt](README.txt) for encoder behavior and stream policies, and
[test results](docs/test-results.md) for what has actually been checked.

Early testing release. The installer is not code-signed. Physical AMD/Intel
coverage, long conversions and clean Windows 10 coverage are still pending.
