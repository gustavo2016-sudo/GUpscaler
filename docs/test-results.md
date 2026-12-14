# GUpscaler 0.3.0 — validation on 2026-12-14

Status: an installable, self-contained WPF Windows app is available. This is not a claim of complete release qualification.

## 0.3.0 Guided checks

- The approved Guided layout is applied to the native WPF app: Videos → Settings → Output. Encoding/audio controls are expandable; progress and workflow actions remain outside the scrolling page.
- The native regression checks step visibility, an Output review matching Custom FPS, preserved settings after visiting Misc, stable preset selection, invalid FPS blocking advancement and disabled navigation while busy.
- The existing real queue regression still passes: two jobs, a repeated input with a unique output, then a new video without restarting.
- Offscreen native captures cover all three pages at 1000×900, expanded settings and Output at 760×650. Assertions check that navigation, progress and the primary action fit the viewport. Captures are in `artifacts/guided*.png`; no app window was shown.

## 0.2.1 regression checks

- The assertion suite covers the runtime compatibility matrix, AMF HEVC argument planning, filter constraints (including anamorphic input) and multiple Vulkan adapter parsing, in addition to the existing real encode tests.
- Every encoder preset/rate-control pair and scaling filter now has a functional probe. The selectors use these results. An actual one-frame preflight reads each queued source and checks the selected settings without publishing an output file.
- Native WPF regression: process a two-video queue, re-add a completed input, process it again with a unique output, then add and process another video without closing the app. All completed outputs were preserved; the app returned to idle.
- The user's RX 9070 XT and NVIDIA tests are useful field reports. The RX diagnostic text was not provided, so the particular FSRCNNX failure has not been reproduced locally. Retest 0.2.1 on that PC before claiming the driver-specific failure is resolved.
- The native UI redesign was deferred until the user approved Guided for 0.3.0.

## Installer and updates

- The 0.3.0 assertion suite passed 59 checks with zero build warnings/errors, including actual CPU/NVENC conversions.
- The multi-resolution ICO contains 16, 20, 24, 32, 40, 48, 64, 128 and 256 px frames. It is embedded in the app, WPF window and installer.
- Inno Setup 7.1.1 was downloaded from the official release; its SHA-256 and valid Pyrsys B.V. Authenticode signature were verified before use.
- The real installer was run in a workspace folder with spaces, Unicode and parentheses. Windows Apps & Features registration, the native WPF UI, installation over an existing copy and uninstallation all passed.
- The installed native app completed a two-job CPU queue using the existing C:\ffmpeg installation. The test did not replace those shared tools.
- User settings/presets now live in %LocalAppData%\GUpscaler. Legacy settings beside the EXE can be imported when no user settings exist. Render checks use isolated temporary settings.
- GitHub stable-release selection, current/newer version comparison, malformed tags, unexpected URLs and hashes, offline/not-found responses, successful verified download, corrupt download cleanup and foreign CDN redirect rejection passed assertion checks.
- The pinned official FFmpeg archive was extracted with Windows tar in a temporary folder; archive and both executable hashes passed. Public installers exclude FFmpeg binaries; the app offers a direct verified download to C:\ffmpeg\bin when needed.
- Installer QA output is in artifacts/installer-test.log; the installed native screenshot is artifacts/installed-ui.png. These are local QA artifacts, not distributed videos or private logs.
- A live upgrade from a previously published release requires a second version; initial publication alone does not prove that full remote upgrade path.
- Dependency files with pinned hashes are checked out without Git line-ending conversion. Without a Vulkan adapter, the filter test verifies that FSRCNNX is refused without creating an output or silently substituting a different filter; on the local GTX machine the real shader path was also exercised. NVENC can independently be tested with explicitly selected Lanczos when Vulkan is absent.

## Environment and dependency decision

- .NET SDK 10.0.405 and Windows desktop runtime 10.0.16, located in the workspace.
- Registry detection identified AMD Ryzen 5 5500 and NVIDIA GeForce GTX 1060 6GB.
- FFmpeg/FFprobe 8.1.1 Gyan full build, pinned in `dependencies.lock.json`.
- The official 8.1.1 archive passed its published SHA-256; both executables matched the extracted official archive byte for byte.
- FFmpeg 9.1 was tried first. NVENC failed because it required API 13.1 / NVIDIA driver 610 while the installed driver exposed API 13.0. The existing 8.1.1 workflow passed; that compatible build remains the pinned dependency download. No driver was modified.
- A 64×64 probe was too small for HEVC NVENC. Functional encoder detection now uses 256×256, preventing a false unsupported result.
- NuGet's default feed did not have runtime 10.0.16. The matching packages were obtained from Microsoft's official dotnet-public feed, configured in `NuGet.config`.

## Executed checks

The earlier 0.1.0 engine verification printed 38 PASS checks. The current installer build adds the update/dependency tests described above. The table records actual engine and UI evidence, including historical relocation checks.

| Area | Actual evidence |
|---|---|
| FPS validation | Rational/decimal FPS accepted; zero, negative, division by zero, NaN and command-like text rejected |
| Command planning | Both codecs across CPU, NVENC, AMF and QSV; aspect ratio, separate output path, audio copy, no interpolation filter |
| CPU encoding | Real synthetic MP4 with audio, spaces, Unicode, parentheses, ampersand and apostrophe in its path |
| Resolution / cadence | Actual 33→60 FPS conversion, dimensions and duration verified with FFprobe |
| Progress | 100% is emitted only after output validation and publication |
| NVIDIA | Actual H.264 and HEVC NVENC with FSRCNNX, P7, VBR 250 Mbps and CQ18 |
| 4K | Actual short 1920×1080→3840×2160 / 60 FPS FSRCNNX/NVENC encode on the detected GTX 1060 |
| Filters | Actual Lanczos, Point, HQX and Vulkan/libplacebo/FSRCNNX chains |
| Streams | Two audio tracks preserved; SRT explicitly converted to MP4 mov_text; default preservation blocks incompatible subtitle copying |
| VFR | A synthetic variable-cadence/no-audio MKV was re-encoded in Source mode; frame count and individual timestamps matched within 2 ms |
| Cancellation | Process cancellation prevented a final output and cleaned incomplete temporary files |
| Input protection | Source SHA-256 unchanged; changed queued input rejected; existing output not overwritten without authorization |
| Publication failure | An actual failed final move retained a validated recoverable temporary file |
| Settings | Preset/selected-name JSON round trip; corrupt settings backed up and defaults loaded |
| Privacy | Private Windows path redaction checked |
| Missing tool | Nonexistent executable rejected before process startup |
| Native UI | WPF initialization, NVIDIA/AMD/CPU tab transitions, backend-stable preset selection and names, rational Custom FPS and actual media import |
| UI pipeline | Two real jobs converted sequentially through the native window's orchestration; both reached Completed, final progress 100% |
| Portable app | The published folder was copied to a different path containing spaces, Unicode and parentheses; the EXE ran from an unrelated working directory with DOTNET_ROOT pointing to a missing folder and PATH containing only Windows system directories |
| Silent verification | Native UI rendered through a hidden presentation source; no app window was shown for these checks |
| Test sensitivity | Temporarily allowing zero FPS caused the suite to fail immediately; the validation was restored and the final suite passed |

The animated design preview also passed its DOM-state assertion suite, including a full 0→100 progression and cancellation stopping its timer. Those checks do not substitute for native WPF tests.

## Artifacts

- `artifacts/release/GUpscaler-Setup.exe`: current installer.
- `artifacts/installer-build.log`: current build/integration output.
- `artifacts/portable-native-ui.png` and `.checks.txt`: relocated native UI verification.
- `docs/diagnostics-example.txt`: local redacted historical diagnostics; excluded from publication.
- `artifacts/tests/`: generated synthetic inputs and validated outputs; reference media were not modified.
- `Presets/*.example.json`: examples generated from the application's own built-in preset definitions.

## Not yet qualified

- Physical AMD AMF and Intel QSV encodes: no compatible hardware/runtime was available. The corresponding command plans were tested; runtime diagnostics correctly marked those encoders unavailable.
- A separate clean Windows 10 and clean Windows 11 machine. Relocation/self-contained checks are evidence for portability, not a substitute for those machines.
- Long clips, sustained GPU/VRAM/temperature measurements, perceptual lip sync, original CTT visual comparisons, HDR/color-managed mastering, screen reader use, high-DPI/keyboard manual walkthroughs, read-only fallback under a genuinely restricted Windows account, exhaustive long-path/corrupt-media/codec combinations.
- Authenticode signing of the app/installer and wider release qualification. FFmpeg binaries are intentionally absent from the public installer; local developer Tools/ copies must not be uploaded separately without corresponding-source compliance.

These limitations do not hide unfinished buttons: exposed controls have implementations, while unsupported hardware/filter combinations fail visibly and do not silently choose another encoder or filter.

