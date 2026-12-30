# Changelog

English | [简体中文](CHANGELOG.zh-CN.md)

This project follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and [Semantic Versioning](https://semver.org/).

## [1.1.7] - 2026-12-30

### Fixed

- The single EXE now verifies and extracts native audio libraries on demand to `%LocalAppData%\MiniAec\native\` so clearing the temporary folder no longer breaks AEC3 or denoising.

## [1.1.6] - 2026-12-19

### Fixed

- **Windows Audio Endpoint GUID Migration Recovery**
  - Read Windows Audio Endpoint Builder's replaced endpoint ID history (`{4b416b7d-8501-40c1-acfd-97aa9bdc17c8},1`) when discovering active audio endpoints.
  - Automatically migrate pinned microphone, output reference, and VB-CABLE pair IDs when Windows assigns a new endpoint GUID to the exact same device (for example after a USB audio driver or Windows update) and persist the updated ID to `config.json`, while preserving fail-safe rejection when no unique migration match exists.
  - Resolve `DefaultMicrophone` and `DefaultRender` against the active physical endpoint lists to prevent transient enumeration mismatches.

## [1.1.5] - 2026-12-17

### Fixed

- **Windows `StartupApproved` Detection and Recovery**
  - Check `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run` when determining whether **Start with Windows** is enabled, so startup items disabled in Task Manager, Windows Settings, or startup managers no longer appear enabled in the tray menu.
  - Clear any disabled `StartupApproved\Run` override when re-enabling (or disabling) **Start with Windows** from the tray menu so autostart resumes reliably on next sign-in.

## [1.1.4] - 2026-12-13

### Changed

- The single Windows x64 EXE now uses the installed .NET 10 Runtime. The .NET 10 Desktop Runtime also works. Both DPDFNet models, native audio and inference libraries, and tray icons remain bundled.

## [1.1.3] - 2026-12-13

### Fixed

- When you launch a moved or renamed MiniAEC executable, an existing **Start with Windows** entry now follows the new path. Startup stays off if you never enabled it or turned it off.

## [1.1.2] - 2026-12-11

### Fixed

- **Render Reference Skew Lock-In Under CPU Spikes**
  - Expanded the AEC render loopback ring queue capacity from `8` frames (80 ms) to `32` frames (`RenderRingQueueCapacity = 32`, 320 ms, ~92 KB extra RAM) while keeping the microphone queue bounded at `8` frames (80 ms).
  - Prevents the drop-oldest render queue from overflowing ahead of the microphone timeline during transient OS/CPU scheduling spikes, eliminating the self-sustaining 50% miss/overflow `Degraded` oscillation cycle and enabling immediate alignment recovery.

## [1.1.1] - 2026-12-06

### Fixed & Improved

- **DPDFNet2/8 Memory & GC Efficiency**
  - Explicitly call `Dispose()` on every `SherpaOnnx.DenoisedAudio` returned during warmup and frame processing, immediately releasing native `SherpaOnnxDenoisedAudio*` buffers (~45–50 MB steady-state native heap reduction) and suppressing finalizer-driven Gen1 GC promotions.
  - Copy denoised float samples directly via `ReadOnlySpan<float>` from the validated native handle (with automatic fallback to `denoised.Samples`), eliminating per-frame `float[480]` managed heap allocations (~2 KB/frame) and sawtooth GC spikes.

## [1.1.0] - 2026-12-05

### Added

- **Diagnostic Logging (`Diagnostic Logging` / `Open Log Folder`)**
  - Added a persistent tray toggle for diagnostic logging (zero overhead when off) writing UTF-8 logs to `%LocalAppData%\MiniAec\logs\miniaec-yyyyMMdd-HHmmss.log` with live read sharing.
  - Samples process CPU (`cpuTotal%` / `cpuCore%`), memory (`wsMB` / `privMB` / `gcMB`), GC counts (`Gen0`/`Gen1`/`Gen2`), threads, handles, DSP timings (`aecUs` / `nsUs`), and pipeline stability metrics every 5 seconds off the audio threads, alongside real-time lifecycle, config, hot-plug, and state-change events.
  - Added `Open Log Folder` tray action for quick access to log files.
- **English Primary Documentation**
  - Switched `README.md`, `docs/technical-plan.md`, and `CHANGELOG.md` to English as the primary documentation while keeping full Simplified Chinese counterparts (`*.zh-CN.md`) with cross-links.

### Changed

- **AEC3-Bound Noise Suppression**
  - Bound post-stage neural noise suppression (`DPDFNet2` / `DPDFNet8`) to the `Enable AEC3` switch: disabling AEC3 switches to pure raw Bypass with denoising off and disables the `Noise Suppression` submenu; enabling AEC3 restores the saved preference and allows choosing among `Off`, `DPDFNet2 (48k, Balanced)`, and `DPDFNet8 (48k, High Quality)`.

### Fixed

- **VB-CABLE Endpoint Pairing**
  - Prioritized standard `CABLE Input` over `CABLE In 16ch` variants when ordering detected VB-CABLE pairs.

## [1.0.0] - 2026-12-05

Initial Windows 11 x64 release providing a windowless native system tray utility for real-time acoustic echo cancellation (WebRTC AEC3) with optional 48 kHz neural post-denoise (DPDFNet2 / DPDFNet8).

### Added

- **Real-Time Audio Engine (48 kHz / 10 ms)**
  - Captures physical microphone (mono) and physical playback loopback (stereo with mono fallback) via WASAPI Event-Driven streams on MMCSS `"Pro Audio"` threads, aligns streams by QPC timestamp, and outputs to user-installed VB-CABLE (`CABLE Input` -> `CABLE Output`).
  - Integrates upstream default WebRTC AEC3 (mono near-end + stereo far-end reference) with WebRTC built-in NS/AGC/HPF disabled, non-finite sample detection, silence fallback, and bounded auto-reset protection.
  - Uses 3-period capture buffering, 8 ms QPC alignment tolerance, and 3-frame skew hysteresis while avoiding spurious AEC resets on benign `DataDiscontinuity` flags.
- **Optional 48 kHz Neural Post-Denoise**
  - Integrates single-threaded CPU streaming models via `sherpa-onnx` behind `INoiseSuppressor`: `DPDFNet2 (48k, Balanced)` and `DPDFNet8 (48k, High Quality)`, with zero latency and zero memory overhead when off.
  - Embeds both 48 kHz ONNX models in the single-file binary and extracts them on first use to `%LocalAppData%\MiniAec\models\` with length and SHA-256 verification plus automatic corruption repair.
- **Native Win32 System Tray & Device Safety**
  - Windowless Win32 tray host (`Shell_NotifyIconW` + `TrackPopupMenuEx`) with PerMonitorV2 DPI-aware 9-size light/dark icons and native Windows 11 light/dark menu theming.
  - Tray menu controls for `Enable AEC3`, `Noise Suppression` (`Off` / `DPDFNet2` / `DPDFNet8`), input microphone, output reference (system default vs. pinned exact endpoint ID), VB-CABLE pairs, and Windows startup.
  - Built-in feedback-loop protection (rejects `CABLE Output` as physical mic and `CABLE Input` as render reference), `IMMNotificationClient` 300 ms debounced hot-plug recovery, single-instance `Mutex`, and atomic persistence to `%LocalAppData%\MiniAec\config.json`.
- **Testing & Single-File Distribution**
  - 31 xUnit unit tests covering framing, QPC alignment, anti-loop checks, config backwards compatibility, pipeline fail-safe behavior, and DPDFNet2/8 streaming inference.
  - Self-contained single-file Windows 11 x64 publish support.

[1.1.3]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/dsrkafuu/mini-aec-neon/releases/tag/v1.0.0
