# 更新日志

本项目遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 与 [语义化版本](https://semver.org/lang/zh-CN/)。

## [1.0.0] - 2026-12-05

首个面向 Windows 11 x64 的正式版本，提供无窗口原生托盘宿主的实时声学回声消除（WebRTC AEC3）与可选 48 kHz 神经网络后级降噪（DPDFNet2 / DPDFNet8）。

### 新增

- **实时音频引擎（48 kHz / 10 ms）**
  - 基于 WASAPI Event-Driven（MMCSS `"Pro Audio"` 线程优先级）采集物理麦克风（单声道）与物理播放回环（立体声，带单声道回退兼容），经 QPC 时间戳对齐后输出至用户自装的 VB-CABLE（`CABLE Input` -> `CABLE Output`）。
  - 集成上游默认 WebRTC AEC3（单声道近端 + 立体声远端参考），关闭 WebRTC 内置 NS/AGC/HPF，具备非有限值检测、静音兜底与有界自动重建保护。
  - 实现 3 周期采集缓冲、8 ms QPC 对齐容差与 3 帧偏斜迟滞机制，并避免在无害 `DataDiscontinuity` 标志下误重置 AEC 收敛状态。
- **可选 48 kHz 神经网络后级降噪（与 AEC3 独立开关）**
  - 通过 `INoiseSuppressor` 边界集成基于 `sherpa-onnx` 的单线程 CPU 流式模型：`DPDFNet2 (48k, Balanced)` 与 `DPDFNet8 (48k, High Quality)`，在 `AEC3` 与 `Bypass` 模式下均可独立开启，关闭时零延迟、零内存占用。
  - 两份 48 kHz ONNX 模型直接内嵌于单文件应用，首次启用对应档位时按需提取至 `%LocalAppData%\MiniAec\models\`，带文件长度与 SHA-256 完整性校验及损坏自动修复。
- **原生 Win32 系统托盘与设备安全**
  - 无窗口纯原生 Win32 托盘宿主（`Shell_NotifyIconW` + `TrackPopupMenuEx`），支持 PerMonitorV2 DPI 9 尺寸高清浅/深色图标自适应及 Windows 11 浅/深色系统菜单主题。
  - 托盘菜单支持切换 `Enable AEC3`、`Noise Suppression`（`Off` / `DPDFNet2` / `DPDFNet8`）、输入麦克风、输出参考（区分跟随系统默认与固定精确 Endpoint ID）、VB-CABLE Pair 以及开机自启。
  - 内置防回授环路校验（拒绝 `CABLE Output` 作为物理麦克风、拒绝 `CABLE Input` 作为播放参考），支持 `IMMNotificationClient` 300 ms 防抖热插拔恢复、单实例 `Mutex` 保护与 `%LocalAppData%\MiniAec\config.json` 原子持久化。
- **测试与单文件分发**
  - 覆盖切帧、QPC 对齐、设备防环路、配置向后兼容、管线故障安全与 DPDFNet2/8 流式推理的 31 项 xUnit 单元测试。
  - 支持 Self-Contained 单文件独立发布（Windows 11 x64）。

[1.0.0]: https://github.com/dsrkafuu/mini-aec-neon/releases/tag/v1.0.0
