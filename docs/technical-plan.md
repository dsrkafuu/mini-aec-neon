# MiniAEC Neon Technical Plan

English | [简体中文](technical-plan.zh-CN.md)

Target Platform: Windows 11 x64 (minimum `10.0.22621` / 22H2)
Stack: .NET 10, native Win32 system tray and popup menus (`Shell_NotifyIconW` + `TrackPopupMenuEx`), `NAudio.Wasapi`, WebRTC AEC3 (`SoundFlow.Extensions.WebRtc.Apm`)

```text
Physical Microphone + Physical Playback Loopback -> QPC Time Alignment -> WebRTC AEC3 (48 kHz / mono / 10 ms) -> CABLE Input -> CABLE Output -> Conferencing / Recording App
```

## 1. Product Positioning & Boundaries

- **Identity**: Product name `MiniAEC Neon`; solution and assembly identifier `MiniAec`.
- **Target OS**: Windows 11 x64 (`10.0.22621` / 22H2 and later).
- **Application Form**: Windowless native system tray utility plus an `xUnit` test project. Excludes standalone settings windows, WebView shells, CLI sub-tools, and custom Windows audio drivers.
- **Signal Processing Scope**: Pure upstream acoustic echo cancellation (WebRTC AEC3) with WebRTC built-in NS, AGC, and HPF explicitly disabled.
- **Virtual Cable Boundary**: Reuses VB-CABLE installed and managed by the user from [VB-Audio](https://vb-audio.com/Cable/). MiniAEC writes to `CABLE Input`, and recording/conferencing apps read from `CABLE Output`.
- **Core Safety Invariants**:
  - **Exact Endpoint ID Binding**: All device choices persist exact Windows endpoint IDs and distinguish between following the Windows default device and pinning a specific device; friendly names are for menu display.
  - **Feedback-Loop Prevention**: Rejects `CABLE Output` as the physical microphone and `CABLE Input` as the physical render loopback reference; identifies valid VB-CABLE pairs via `VB-Audio` interface metadata.
  - **Fail-Safe Operation**: Stops the active pipeline and enters an error/offline state when an endpoint disappears, has an invalid role, or lacks a valid VB-CABLE pair. Prohibits silent switching to another device or falling back to unprocessed microphone audio on AEC failure.

## 2. Technology Stack

| Layer | Selection | Responsibility |
| --- | --- | --- |
| Runtime & Build | `.NET 10` (`net10.0-windows10.0.22621.0`, `win-x64`) | SDK managed globally via `mise`; distributed as a self-contained single-file executable |
| Tray & Native Menus | Pure Win32 tray (`Shell_NotifyIconW` / `NOTIFYICON_VERSION_4`) + native popup menus (`CreatePopupMenu` / `TrackPopupMenuEx`) + `uxtheme` light/dark theming + `PerMonitorV2` manifest | Zero WPF/WinForms overhead; loads 1:1 DPI-matched light/dark ICO frames with native Windows 11 rounded menu styling |
| WASAPI & Hot-Plug | `NAudio.Wasapi` (low-level COM wrappers) + `[LibraryImport("avrt.dll")]` | Direct access to `MMDeviceEnumerator`, `AudioClient`, `AudioCaptureClient`, `AudioRenderClient`, and `IMMNotificationClient` for raw QPC timestamps and `AudioClientBufferFlags`; registers audio threads with MMCSS `"Pro Audio"` |
| AEC3 Engine | `SoundFlow.Extensions.WebRtc.Apm` (isolated behind `IEchoCanceller`) | Precompiled NuGet WebRTC APM requiring zero C++ toolchain for daily builds; replaceable via the `IEchoCanceller` boundary |
| Config & Testing | `System.Text.Json` + `xUnit` | Atomic persistence to `%LocalAppData%\MiniAec\config.json`; unit tests covering core audio and config logic |

## 3. Solution & Directory Structure

```text
mini-aec-neon/
├─ MiniAec.slnx
├─ assets/
│  └─ speakerphone.svg                 # Source vector icon
├─ tools/
│  └─ generate-icons.ps1               # Generates light/dark 9-size crisp ICOs from SVG
├─ docs/
│  └─ technical-plan.md
├─ src/
│  └─ MiniAec/
│     ├─ MiniAec.csproj
│     ├─ app.manifest                  # PerMonitorV2 DPI-awareness manifest
│     ├─ Program.cs                    # Single-instance Mutex and native message loop entry
│     ├─ AppConfig.cs                  # Versioned JSON config load/validate/atomic save
│     ├─ Assets/
│     │  ├─ icon.ico                   # Dark ink icon for light taskbar (16..256 px)
│     │  └─ tray-dark.ico              # Light icon for dark taskbar (16..256 px)
│     ├─ Audio/
│     │  ├─ DeviceCatalog.cs           # Physical / VB-CABLE pair enumeration, hot-plug watcher, anti-loop checks
│     │  ├─ WasapiCaptureStream.cs     # Capture/loopback stream (Event-driven + AutoConvertPcm + QPC + 10 ms framing)
│     │  ├─ WasapiRenderStream.cs      # CABLE Input render stream (Event-driven + AutoConvertPcm + 2-frame prefill)
│     │  ├─ FrameRingQueue.cs          # Pre-allocated ring queue (cap=8, latest-wins, zero steady-state allocations)
│     │  ├─ FrameAligner.cs            # Pure-logic QPC dual-stream aligner
│     │  ├─ IEchoCanceller.cs          # Minimal AEC boundary (Process / Reset)
│     │  ├─ WebRtcEchoCanceller.cs     # SoundFlow.Extensions.WebRtc.Apm adapter
│     │  ├─ AudioPipeline.cs           # State machine, thread orchestration, and MMCSS lifecycle
│     │  └─ Mmcss.cs                   # avrt.dll "Pro Audio" thread priority wrapper
│     ├─ Tray/
│     │  ├─ IcoFrameLoader.cs          # Extracts exact DPI-matched ICO frame to HICON
│     │  ├─ NativeMenu.cs              # Win32 TrackPopupMenuEx recursive menu builder and command dispatch
│     │  ├─ NativeTrayHost.cs          # Hidden host window, Shell_NotifyIconW, DPI/theme hot-swap, message pump
│     │  ├─ StartupManager.cs          # Windows startup registry management
│     │  └─ TrayController.cs          # State coordination, 300 ms hot-plug debounce, menu generation
│     └─ Diagnostics/
│        └─ PipelineMetrics.cs         # Lock-free Interlocked/Volatile runtime metrics
└─ tests/
   └─ MiniAec.Tests/
      ├─ MiniAec.Tests.csproj
      └─ ...                           # Framing, QPC alignment, anti-loop, config, and synthetic echo tests
```

## 4. Core Audio Pipeline & Real-Time Design

```text
[Mic WASAPI (MMCSS)]      ──► 10 ms float32 ──► Mic RingQueue (cap=8)    ──┐
                                                                            ▼
[Render Loopback (MMCSS)] ──► 10 ms float32 ──► Render RingQueue (cap=8) ──┼─► [Processing + Output Thread (MMCSS)]
                                                                            │     1. FrameAligner (QPC alignment)
                                                                            │     2. AEC3 (ProcessRender -> ProcessCapture)
                                                                            │     3. WasapiRenderStream (CABLE Input)
                                                                            └─► [Atomic Metrics] ──► Tray UI
```

### Real-Time Contracts

- **Unified Internal Format**: 48 kHz, `float32`, 10 ms frames (480 samples/channel), clamped to `[-1.0, 1.0]` with `NaN` and `Infinity` sanitized.
- **Capture & Loopback**: Reads raw `pu64QPCPosition` (100 ns units), `devicePosition`, and `AudioClientBufferFlags` (`Silent`, `DataDiscontinuity`, `TimestampError`) from `IAudioCaptureClient::GetBuffer`. Clears partial frame state and signals epoch resets on timestamp errors or stream breaks.
- **Dual-Stream QPC Alignment**: Pairs capture and render frames within tolerance up to a 100 ms skew window. Supplies silent reference frames while staying `ONLINE` when playback is naturally silent; transitions to `DEGRADED` on sustained skew or rebuilds and enters `ERROR` after exceeding bounded retry limits (50 consecutive unpairable frames or 3 consecutive AEC failures).
- **AEC3 Processing Order**: Submits `ProcessRender` (far-end reference) before `ProcessCapture` (near-end mic) each frame with full AEC3 enabled and WebRTC NS/AGC/HPF disabled. Replaces non-finite output with silence and triggers bounded reset.
- **VB-CABLE Output**: Opens `CABLE Input` in shared mode with `EventCallback | AutoConvertPcm | SrcDefaultQuality` and 2-frame prefill, duplicating mono `float32` to stereo when preferred by the endpoint.
- **Zero-GC Hot Path & Lock-Free Metrics**: Pre-allocates ring queue frame slots with `Span<float>` reuse for zero steady-state heap allocations; updates metrics via `Interlocked`/`Volatile` with zero file I/O or UI waits on audio threads.

## 5. Tray Host, Windows 11 Menu & Lifecycle

### Tray Menu Layout

1. `Status: <STATE>` (disabled status line: `OFFLINE` / `STARTING` / `ONLINE` / `DEGRADED` / `ERROR`)
2. `Enable AEC3` (checkable toggle between Bypass and AEC3)
3. Separator
4. `Input Microphone` (`Default (<Name>)` + active physical microphones)
5. `Output Reference` (`Default (<Name>)` + active physical playback endpoints)
6. `VB-CABLE Pairs` (detected `VB-Audio` pairs)
7. Separator
8. `Start with Windows` (optional startup toggle)
9. `Quit MiniAEC`

### Native Tray Icon & Windows 11 Menu Fidelity

- Declares `PerMonitorV2` DPI awareness in `app.manifest`. Builds light and dark ICOs with 9 tightly cropped pixel sizes (`16/20/24/32/40/48/64/128/256`); `NativeTrayHost` selects the exact 1:1 pixel frame via `GetDpiForWindow`, `GetSystemMetricsForDpi(SM_CXSMICON)`, and `SystemUsesLightTheme`.
- Calls `uxtheme.dll` (`SetPreferredAppMode(AllowDark)` + `FlushMenuThemes`) at startup and on `WM_SETTINGCHANGE`; calls `SetForegroundWindow` before `TrackPopupMenuEx` and posts `WM_NULL` afterward for reliable dismissal and submenu expansion.

### Lifecycle, Hot-Plug & Persistence

- **State Machine**: `Offline`, `Starting`, `Online` (AEC / Bypass), `Degraded`, `Error`. Any device or mode change cleanly stops and releases the active pipeline before validating endpoints and starting a new session.
- **Hot-Plug Recovery**: Listens to `IMMNotificationClient` (`OnDeviceAdded`, `OnDeviceRemoved`, `OnDeviceStateChanged`, `OnDefaultDeviceChanged`), coalescing events with a 300 ms debounce before refreshing and rebuilding.
- **Configuration**: Atomically persisted to `%LocalAppData%\MiniAec\config.json` (write temp + replace) with schema version 1.
- **Single-Instance Guard**: Acquires a named `Mutex` at startup to prevent multiple instances from contending for the same audio endpoints.

## 6. Testing, Verification & Build

### Unit Tests (`tests/MiniAec.Tests/`)

- 10 ms framing, cross-packet accumulation, QPC sample-offset interpolation, and `Silent` / `DataDiscontinuity` / `TimestampError` handling.
- `FrameAligner` pairing tolerance, stale far-end frame discard, 100 ms skew cutoff, and epoch reset coordination.
- `DeviceCatalog` feedback-loop prevention and `VB-Audio` pair matching.
- `AppConfig` version checks, invalid config rejection, and atomic replacement persistence.
- Synthetic delayed-echo convergence and non-finite silence fallback via `IEchoCanceller`.

### End-to-End Hardware Acceptance Matrix

Verified against a real `CABLE Input -> CABLE Output` chain consumed by an audio client:

- **Bypass**: Continuous clean audio with zero stale frames or spurious drops.
- **Far-End / Near-End / Double-Talk**: Convergent echo suppression with natural near-end speech onset/release and intelligible double-talk.
- **Playback Silence & Resume**: Stays `ONLINE` cleanly with silent speakers and resumes echo cancellation immediately when playback restarts.
- **Hot-Plug & Default Device Switching**: Rebuilds cleanly or enters offline/error state after 300 ms debounce without silent rerouting.
- **30-Minute Soak Run**: Stable memory and Gen2 GC with zero queue buildup or clock drift.
- **Visual Tray Inspection**: Sharp 1:1 icons on both light and dark Windows 11 taskbars with adaptive native context menus.

### Build & Publish Commands

Manage `.NET 10 SDK` via `mise` (e.g. `mise use -g dotnet@10`):

```powershell
# Build and unit tests
mise exec -- dotnet build
mise exec -- dotnet test

# Self-contained single-file publish (Windows 11 x64)
mise exec -- dotnet publish src/MiniAec/MiniAec.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## 7. Implementation Roadmap

- **Phase 0**: Environment and technical validation (`.temp/`) — `.NET 10 SDK` via `mise`, WebRTC APM 48 kHz AEC3 validation, single-file native DLL extraction, and `NAudio.Wasapi` stream contracts.
- **Phase 1**: Core audio engine and unit tests (`Audio/`, `AppConfig`, `tests/MiniAec.Tests/`).
- **Phase 2**: Native Win32 tray host, `PerMonitorV2` 9-size icons, native context menus, hot-plug debounce, single-instance `Mutex`, and startup integration.
- **Phase 3**: End-to-end VB-CABLE hardware verification, single-file release packaging, and concise README.
