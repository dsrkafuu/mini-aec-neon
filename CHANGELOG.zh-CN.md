# 更新日志

[English](CHANGELOG.md) | 简体中文

本项目遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 与 [语义化版本](https://semver.org/lang/zh-CN/)。

## [1.1.7] - 2026-12-30

### 修复

- 单文件 EXE 按需将音频原生库校验并释放到 `%LocalAppData%\MiniAec\native\`，避免清理临时目录后开启 AEC3 或降噪时出现 DLL 加载错误。

## [1.1.6] - 2026-12-19

### 修复

- **自动跟随 Windows 音频端点 GUID 迁移**
  - 枚举活跃音频端点时读取 Windows Audio Endpoint Builder 记录的替换端点历史（`{4b416b7d-8501-40c1-acfd-97aa9bdc17c8},1`）。
  - 当系统更新或驱动刷新导致已固定的麦克风、输出参考或 VB-CABLE 配对生成新端点 GUID 时，在唯一匹配同一设备的前提下自动迁移并持久化新 ID 到 `config.json`，修复状态变为 `ERROR` 且输入设备未选中的问题；无唯一匹配时仍保持 fail-safe 报错、不静默切换设备。
  - 从活跃物理端点列表中解析 `DefaultMicrophone` 与 `DefaultRender`，消除枚举瞬间的默认设备不一致。

## [1.1.5] - 2026-12-17

### 修复

- **识别并清理 Windows `StartupApproved` 启动项禁用状态**
  - 检查开机自启状态时同步读取 `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run`，避免在任务管理器、Windows 设置或启动项管理工具中被禁用后，托盘仍误显示为已开启。
  - 在托盘重新开启（或关闭）开机自启时同步清除对应的 `StartupApproved\Run` 禁用标记，确保下次登录能正常自动启动。

## [1.1.4] - 2026-12-13

### 变更

- Windows x64 单文件 EXE 改用系统安装的 .NET 10 Runtime。已安装 .NET 10 Desktop Runtime 也可直接运行。两套 DPDFNet 模型、音频和推理原生库及托盘图标仍随 EXE 提供。

## [1.1.3] - 2026-12-13

### 修复

- 移动目录或更新带版本号的 EXE 后，从新位置启动一次即可更新已开启的开机自启路径。未开启或已关闭自启的用户保持原设置。

## [1.1.2] - 2026-12-11

### 修复

- **修复高负载卡顿后的参考流偏斜锁死振荡**
  - 将 AEC 播放参考环形队列容量由 `8` 帧（80 ms）扩大至 `32` 帧（`RenderRingQueueCapacity = 32`，320 ms，约多占 92 KB 内存），同时保持麦克风采集队列为 `8` 帧（80 ms）以控制端到端延迟上限。
  - 确保系统突发高负载或调度抖动期间，参考队列不会因满队丢旧帧反超麦克风时间线，彻底消除 `Degraded` 状态下 50% 配对/溢出自维持振荡循环，恢复后立即精准重新对齐。

## [1.1.1] - 2026-12-06

### 修复与优化

- **DPDFNet2/8 内存与 GC 效率优化**
  - 在预热和每帧推理中显式调用 `SherpaOnnx.DenoisedAudio.Dispose()`，立即释放原生 `SherpaOnnxDenoisedAudio*` 缓冲（稳态原生堆降低约 45~50 MB）并消除终结器队列导致的 Gen1 GC 晋升。
  - 校验原生句柄后通过 `ReadOnlySpan<float>` 直接拷贝限幅（异常时自动回退 `denoised.Samples`），消除每帧 `float[480]` 托管数组分配（约 2 KB/帧）与 48 MB 锯齿式 `gcMB` 波动。

## [1.1.0] - 2026-12-05

### 新增

- **全程诊断日志开关（`Diagnostic Logging` / `Open Log Folder`）**
  - 托盘菜单新增持久化诊断日志开关（关闭时零开销），开启后实时追加写入 `%LocalAppData%\MiniAec\logs\miniaec-yyyyMMdd-HHmmss.log`（支持运行中直接读取）。
  - 独立定时线程每 5 秒采样进程 CPU（`cpuTotal%` / `cpuCore%`）、内存（`wsMB` / `privMB` / `gcMB`）、GC（`Gen0`/`Gen1`/`Gen2`）、线程与句柄数、DSP 单帧耗时及音频管线稳定性指标，并实时记录生命周期、配置变更、热插拔与状态迁移事件。
  - 新增 `Open Log Folder` 托盘项一键打开日志目录。
- **英文主文档与双语互链**
  - 将 `README.md`、`docs/technical-plan.md` 与 `CHANGELOG.md` 切换为英文主文档，并保留对应的简体中文版（`*.zh-CN.md`）互链。

### 变更

- **降噪绑定 AEC3 开关**
  - 后级神经网络降噪（`DPDFNet2` / `DPDFNet8`）改为绑定于 `Enable AEC3` 开关：关闭 AEC3 时同步关闭降噪进入纯 Bypass 直通并置灰 `Noise Suppression` 子菜单；开启 AEC3 时恢复上次选择并可在 `Off`、`DPDFNet2 (48k, Balanced)`、`DPDFNet8 (48k, High Quality)` 间切换。

### 修复

- **VB-CABLE 端点配对排序**
  - 优先匹配标准 `CABLE Input`，避免 `CABLE In 16ch` 变体排在标准端点之前。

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

[1.1.3]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.1.2...v1.1.3
[1.1.2]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/dsrkafuu/mini-aec-neon/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/dsrkafuu/mini-aec-neon/releases/tag/v1.0.0
