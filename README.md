# MiniAEC Neon

English | [简体中文](README.zh-CN.md)

A native Windows 11 x64 system tray acoustic echo cancellation (AEC) utility built with .NET 10.

```text
Physical Microphone + Physical Playback Loopback -> MiniAEC Neon (WebRTC AEC3 + optional DPDFNet2/8 48 kHz post-denoise) -> CABLE Input -> CABLE Output -> Recording / Conferencing App
```

## Prerequisites

- Windows 11 x64 (22H2 / Build 22621 or later).
- .NET 10 Runtime x64. The .NET 10 Desktop Runtime x64 also works.
- Install and manage VB-CABLE from the [official VB-Audio website](https://vb-audio.com/Cable/) (MiniAEC does not bundle, download, install, or modify drivers, nor trigger system restarts).

## Quick Start

1. Install VB-CABLE, save the single EXE in a permanent folder and launch MiniAEC Neon.
2. Right-click the system tray icon and confirm your devices under `Input Microphone`, `Output Reference`, and `VB-CABLE Pairs` (system defaults and the first valid pair are detected automatically).
3. Check `Enable AEC3` to turn on echo cancellation (unchecking switches to raw Bypass and disables post-stage denoising). While AEC3 is enabled, choose `Off`, `DPDFNet2 (48k, Balanced)`, or `DPDFNet8 (48k, High Quality)` under `Noise Suppression`, and verify the top item shows `Status: ONLINE`.
4. Select `CABLE Output` as the microphone input in your recording or conferencing app (turn off the app's built-in AEC to avoid double processing).

## Scope & Design

- **Audio Processing**: Upstream default WebRTC AEC3 (48 kHz / 10 ms, mono microphone + stereo playback reference, with WebRTC built-in NS/AGC/HPF disabled) paired with AEC3-bound 48 kHz neural noise suppression (`DPDFNet2` / `DPDFNet8`). Denoising turns off with AEC3 and incurs zero latency or overhead when disabled; ONNX models are embedded in the single-file binary and extracted on first use with SHA-256 verification to `%LocalAppData%\MiniAec\models\`.
- **Exact Device Binding**: Persists Windows endpoint IDs and distinguishes between following the system default and pinning a fixed device.
- **Feedback-Loop & Fail-Safe Protection**: Rejects `CABLE Output` as the physical microphone and `CABLE Input` as the playback reference. Stops the pipeline and surfaces an error when an endpoint becomes unavailable or a VB-CABLE pair is missing, avoiding silent fallback to other devices.
- **Diagnostic Logging**: Toggle `Diagnostic Logging` in the tray menu to sample process CPU, memory, GC, threads, handles, and pipeline stability metrics every 5 seconds alongside lifecycle and state-change events. Logs are written to `%LocalAppData%\MiniAec\logs\` with zero overhead when off and can be opened directly via `Open Log Folder`.

## Development & Build

Manage `.NET 10 SDK` via `mise` (e.g. `mise use -g dotnet@10`):

```powershell
# Build and run unit tests
mise exec -- dotnet build MiniAec.slnx
mise exec -- dotnet test MiniAec.slnx

# Publish a single EXE using the installed .NET 10 runtime (win-x64)
./package-release.ps1 -Dotnet (mise which dotnet)

# Regenerate light/dark 9-size crisp tray icons from SVG
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\generate-icons.ps1
```

The release script produces `src/MiniAec/bin/MiniAec-v<version>-win-x64.exe`. It bundles both ONNX models, the tray icons and the native audio and inference libraries. On first use in each session, MiniAEC verifies each DLL in `%LocalAppData%\MiniAec\native\` and restores missing or mismatched files from the EXE.

## Documentation

- [Technical Plan](docs/technical-plan.md) ([简体中文](docs/technical-plan.zh-CN.md))
- [Changelog](CHANGELOG.md) ([简体中文](CHANGELOG.zh-CN.md))
