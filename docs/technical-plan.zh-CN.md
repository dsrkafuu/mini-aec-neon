# MiniAEC Neon 技术方案

[English](technical-plan.md) | 简体中文

目标平台：Windows 11 x64（最低 `10.0.22621` / 22H2）
技术栈：.NET 10、原生 Win32 托盘与右键菜单（`Shell_NotifyIconW` + `TrackPopupMenuEx`）、`NAudio.Wasapi`、WebRTC AEC3（`SoundFlow.Extensions.WebRtc.Apm`）

```text
物理麦克风 + 物理播放回环 -> QPC 时间对齐 -> WebRTC AEC3 (48 kHz / mono / 10 ms) -> CABLE Input -> CABLE Output -> 会议或录音客户端
```

## 1. 项目定位与产品边界

- **产品标识**：产品名为 `MiniAEC Neon`，解决方案与程序集标识统一使用 `MiniAec`。
- **目标平台**：仅支持 Windows 11 x64（最低版本 `10.0.22621` / 22H2）。
- **形态范围**：纯无窗口系统托盘应用与 `xUnit` 单元测试项目；不包含 CLI 调试子工具、独立设置窗口、WebView 或自研 Windows 音频驱动。
- **信号处理边界**：只做声学回声消除（AEC3），显式关闭 NS、AGC、HPF 及其他语音增强。
- **虚拟线缆边界**：复用用户从 [VB-Audio 官方来源](https://vb-audio.com/Cable/) 自行安装管理的 VB-CABLE；MiniAEC 写入 `CABLE Input`，会议与录音客户端读取 `CABLE Output`。
- **核心安全约束**：
  - **精确 Endpoint ID 绑定**：所有设备选择均持久化 Windows 精确 Endpoint ID，并区分「跟随 Windows 默认设备」与「固定指定设备」两种意图；友好名称仅用于菜单展示。
  - **防回授环路**：拒绝将 `CABLE Output` 作为物理麦克风、拒绝将 `CABLE Input` 作为物理播放回环参考；通过设备接口元数据（`VB-Audio`）交叉识别合法的 VB-CABLE Pair。
  - **故障安全**：端点失效、角色错误或 VB-CABLE Pair 缺失时，立即停止当前管线并呈现错误或离线状态；禁止静默切换到其他设备，也禁止在 AEC 故障时自动退回未处理麦克风。

## 2. 技术栈选型

| 层级 | 选型 | 职责与说明 |
| --- | --- | --- |
| 运行时与构建 | `.NET 10`（`net10.0-windows10.0.22621.0`，`win-x64`） | 通过 `mise` 全局管理 SDK；发布采用 Self-Contained 单文件独立分发 |
| 托盘与原生菜单 | 纯原生 Win32 托盘（`Shell_NotifyIconW` / `NOTIFYICON_VERSION_4`）+ 原生弹出菜单（`CreatePopupMenu` / `TrackPopupMenuEx`）+ `uxtheme` 浅/深色自适应 + `PerMonitorV2` 清单 | 零 WPF/WinForms 窗口层开销；按任务栏真实 DPI 像素尺寸 1:1 加载浅/深色矢量渲染 ICO，右键菜单采用 Windows 11 原生系统菜单样式与圆角 |
| WASAPI 与热插拔 | `NAudio.Wasapi`（底层 COM 封装）+ `[LibraryImport("avrt.dll")]` | 直接调用 `MMDeviceEnumerator`、`AudioClient`、`AudioCaptureClient`、`AudioRenderClient` 与 `IMMNotificationClient`，获取原始 QPC 时间戳与 `AudioClientBufferFlags`；音频线程注册 MMCSS `"Pro Audio"` 优先级 |
| AEC3 引擎 | `SoundFlow.Extensions.WebRtc.Apm`（通过 `IEchoCanceller` 隔离） | NuGet 预编译 WebRTC APM，日常构建零 C++ 工具链；Phase 0 优先验证帧级直接调用能力与 48 kHz 纯 AEC3 效果，若遇接口或版本阻塞可无缝替换为预编译 5 函数 C-ABI DLL，不影响上层引擎与 UI |
| 配置与测试 | `System.Text.Json` + `xUnit` | 配置原子写入 `%LocalAppData%\MiniAec\config.json`；核心音频与配置逻辑由单元测试覆盖 |

## 3. 解决方案与目录结构

```text
mini-aec-neon/
├─ MiniAec.slnx
├─ assets/
│  └─ speakerphone.svg                 # 矢量图标源
├─ tools/
│  └─ generate-icons.ps1               # 从 SVG 生成浅/深色 9 尺寸高清 ICO
├─ docs/
│  └─ technical-plan.md
├─ src/
│  └─ MiniAec/
│     ├─ MiniAec.csproj
│     ├─ app.manifest                  # PerMonitorV2 DPI 感知清单
│     ├─ Program.cs                    # 单实例 Mutex 与原生消息循环入口
│     ├─ AppConfig.cs                  # 版本化 JSON 配置读写、校验与原子替换
│     ├─ Assets/
│     │  ├─ icon.ico                   # 浅色任务栏深墨图标 (16..256 px)
│     │  └─ tray-dark.ico              # 深色任务栏浅色图标 (16..256 px)
│     ├─ Audio/
│     │  ├─ DeviceCatalog.cs           # 物理设备 / VB-CABLE Pair 枚举、热插拔监听、防环路校验
│     │  ├─ WasapiCaptureStream.cs     # 通用采集/回环流 (Event-driven + AutoConvertPcm + QPC + 10 ms 切帧)
│     │  ├─ WasapiRenderStream.cs      # CABLE Input 渲染流 (Event-driven + AutoConvertPcm + 2 帧预填充)
│     │  ├─ FrameRingQueue.cs          # 预分配固定容量环形队列 (cap=8，latest-wins，稳态零堆分配)
│     │  ├─ FrameAligner.cs            # 纯逻辑 QPC 双流对齐器 (5 ms 容差，100 ms 偏斜上限)
│     │  ├─ IEchoCanceller.cs          # 极简 AEC 接口 (ProcessRender / ProcessCapture / Reset)
│     │  ├─ WebRtcEchoCanceller.cs     # SoundFlow.Extensions.WebRtc.Apm 适配器
│     │  ├─ AudioPipeline.cs           # 状态机、线程编排与 MMCSS 生命周期管理
│     │  └─ Mmcss.cs                   # avrt.dll "Pro Audio" 线程优先级封装
│     ├─ Tray/
│     │  ├─ IcoFrameLoader.cs          # 按任务栏 DPI 精确提取 ICO 帧并创建 HICON
│     │  ├─ NativeMenu.cs              # 原生 Win32 TrackPopupMenuEx 递归菜单构建与命令分发
│     │  ├─ NativeTrayHost.cs          # 隐藏宿主窗口、Shell_NotifyIconW、DPI/主题热切换与消息泵
│     │  ├─ StartupManager.cs          # 开机自启注册表管理
│     │  └─ TrayController.cs          # 状态协调、300 ms 热插拔防抖与菜单结构生成
│     └─ Diagnostics/
│        └─ PipelineMetrics.cs         # Interlocked/Volatile 轻量运行指标（仅元数据）
└─ tests/
   └─ MiniAec.Tests/
      ├─ MiniAec.Tests.csproj
      └─ ...                           # 切帧、QPC 对齐、防环路、配置与合成回声收敛测试
```

## 4. 核心音频管线与实时设计

```text
[Mic WASAPI (MMCSS)]     ──► 10 ms float32 ──► Mic RingQueue (cap=8)    ──┐
                                                                           ▼
[Render Loopback (MMCSS)] ──► 10 ms float32 ──► Render RingQueue (cap=8) ──┼─► [Processing + Output Thread (MMCSS)]
                                                                           │     1. FrameAligner (QPC 对齐)
                                                                           │     2. AEC3 (ProcessRender -> ProcessCapture)
                                                                           │     3. WasapiRenderStream (CABLE Input)
                                                                           └─► [Atomic Metrics] ──► Tray UI
```

### 关键实时契约

- **统一内部格式**：全链路采用 48 kHz、mono、`float32`、10 ms 帧长（每帧 480 samples），采样值钳位至 `[-1.0, 1.0]`，过滤 `NaN` 与 `Infinity`。
- **采集与回环**：读取 `IAudioCaptureClient::GetBuffer` 原始 `pu64QPCPosition`（100 ns 单位）、`devicePosition` 与 `AudioClientBufferFlags`（`Silent`、`DataDiscontinuity`、`TimestampError`）。遇到断流或时间戳异常时清空残留半帧并标记 epoch 重置。
- **双流 QPC 对齐**：配对容差为 5 ms，最大偏斜窗口为 100 ms。当系统无声音播放导致 loopback 处于自然静默时，对齐器提供零帧参考并保持 `ONLINE`；持续偏斜或异常重建时进入 `DEGRADED`，超过有界重试上限（连续 50 帧无法配对或连续 3 次 AEC 重建失败）转入 `ERROR` 并停止输出。
- **AEC3 处理顺序**：每帧按先 `ProcessRender`（远端参考）再 `ProcessCapture`（近端麦）的顺序提交；仅启用完整 AEC3，关闭 NS、AGC 与 HPF。若出现非有限输出，立即替换为静音帧并触发有界重建。
- **VB-CABLE 输出**：`CABLE Input` 采用 shared-mode `EventCallback | AutoConvertPcm | SrcDefaultQuality`，写入 2 帧预填充后启动；若设备偏好双声道，直接将 mono 复制到左右声道 `float32`，省去手写重采样与中间 `i16` 量化。
- **零 GC 热路径与无锁监控**：音频队列在启动时预分配 `float[480]` 槽位并配合 `Span<float>` 复用，稳态运行零堆分配；计数与状态全部通过 `Interlocked`/`Volatile` 读写，音频线程禁止写文件或等待 UI 调度器。

## 5. 托盘宿主、Win11 菜单与生命周期

### 托盘菜单布局

右键（及按需左键）弹出菜单按序包含：
1. `Status: <STATE>`（禁用展示项，显示 `OFFLINE` / `STARTING` / `ONLINE` / `DEGRADED` / `ERROR`）
2. `Enable AEC3`（勾选切换 Bypass 与 AEC3 模式）
3. 分隔线
4. `Input Microphone`（首项 `Default (<Name>)` + 活跃物理麦克风列表）
5. `Output Reference`（首项 `Default (<Name>)` + 活跃物理播放设备列表）
6. `VB-CABLE Pairs`（已识别的 `VB-Audio` Pair 列表）
7. 分隔线
8. `Start with Windows`（可选开机自启）
9. `Quit MiniAEC`

### 原生托盘图标与 Win11 菜单保障

- 应用清单声明 `PerMonitorV2` DPI 感知；生成包含 `16/20/24/32/40/48/64/128/256` 九档像素尺寸的浅/深色两套紧密裁剪 ICO，`NativeTrayHost` 通过 `GetDpiForWindow` + `GetSystemMetricsForDpi(SM_CXSMICON)` 与 `SystemUsesLightTheme` 精确提取 1:1 像素帧创建 `HICON`，杜绝缩放发虚。
- 启动及 `WM_SETTINGCHANGE` 时通过 `uxtheme.dll`（`SetPreferredAppMode(AllowDark)` + `FlushMenuThemes`）同步系统浅/深色菜单主题；弹出前调用 `SetForegroundWindow` 并在 `TrackPopupMenuEx` 后投递 `WM_NULL`，保证点击外部即刻收起与子菜单稳定展开。

### 生命周期、热插拔与配置

- **状态机**：`Offline`、`Starting`、`Online`（AEC / Bypass）、`Degraded`、`Error`。任意设备选择或 AEC 开关变更均先有序停止并释放旧管线，再校验端点并启动新会话。
- **热插拔恢复**：注册 `IMMNotificationClient` 监听 `OnDeviceAdded`、`OnDeviceRemoved`、`OnDeviceStateChanged` 与 `OnDefaultDeviceChanged`，经 300 ms 防抖合并后刷新菜单并按当前意图重建管线。
- **配置持久化**：保存至 `%LocalAppData%\MiniAec\config.json`（临时文件写完后原子替换），包含 `version: 1`、`mode`（`Bypass` / `Aec`）、`microphoneEndpointId`、`microphoneFollowsDefault`、`renderEndpointId`、`renderFollowsDefault`、`cableInputEndpointId`、`cableOutputEndpointId`。
- **单实例保护**：进程启动时申请命名 `Mutex`，防止多开实例同时抢占同一套物理设备与 VB-CABLE 端点。

## 6. 测试、实机验收与构建发布

### 单元测试（`tests/MiniAec.Tests/`）

- 10 ms 帧切分、跨包拼接、QPC 样本偏移推导与 `Silent` / `DataDiscontinuity` / `TimestampError` 残留清空。
- `FrameAligner` 的 5 ms 配对容差、过期远端帧丢弃、100 ms 偏斜超限及 epoch 重置联动。
- `DeviceCatalog` 防回授环路校验（拒绝 `CABLE Output` 作麦、`CABLE Input` 作参考）与 `VB-Audio` Pair 配对识别。
- `AppConfig` 版本校验、非法配置拦截与原子替换持久化。
- 通过 `IEchoCanceller` 验证合成延迟回声收敛与非有限输出静音兜底策略。

### 实机端到端验收矩阵

所有实机验收均以真实 `CABLE Input -> CABLE Output` 被普通客户端持续消费为标准：

- **Bypass 直通**：音频连续清晰、无旧帧残留或无故中断。
- **远端单讲 / 近端单讲 / 双讲**：远端回声收敛消噪，近端字首字尾自然完整，双讲下近端可读。
- **播放静默与恢复**：扬声器无播放时安静保持 `ONLINE` 且不损坏近端语音，恢复播放后正常消除回声。
- **设备热插拔与默认设备切换**：300 ms 防抖后准确重建或干净进入离线/错误态，不发生静默换线。
- **30 分钟长时运行**：内存与 Gen2 GC 稳定、无队列持续堆积或系统级时钟偏斜漂移。
- **托盘与图标视觉检查**：Windows 11 浅色与深色任务栏下图标边缘锐利且对比度清晰，原生右键一级菜单及二级子菜单自适应系统浅/深色样式。

### 构建与发布命令

通过 `mise` 全局管理 `.NET 10 SDK`（如 `mise use -g dotnet@10`）：

```powershell
# 编译与单元测试
mise exec -- dotnet build
mise exec -- dotnet test

# Self-Contained 单文件发布 (Windows 11 x64)
mise exec -- dotnet publish src/MiniAec/MiniAec.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

> Phase 0 将同步验证单文件自包含发布模式下 `SoundFlow.Extensions.WebRtc.Apm` 内置原生 WebRTC DLL 的解包与加载行为。

## 7. 分阶段实施路线图

- **Phase 0：环境与关键技术点验证（`.temp/` 内完成）**
  1. 通过 `mise` 安装 `.NET 10 SDK`。
  2. 验证 `SoundFlow.Extensions.WebRtc.Apm` 的帧级 API 暴露方式、48 kHz 纯 AEC3 收敛效果，以及 Self-Contained 单文件下的原生 DLL 加载。
  3. 验证 `NAudio.Wasapi` 底层采集与渲染接口契约。
- **Phase 1：核心音频引擎与单元测试**
  实现 `Audio/` 全套管线组件、`AppConfig` 与 `tests/MiniAec.Tests/`，并通过合成回声与管线测试。
- **Phase 2：原生 Win32 托盘宿主与高清图标**
  实现 `PerMonitorV2` 多尺寸浅/深色图标生成与 1:1 `HICON` 加载、`Shell_NotifyIconW` 托盘、`TrackPopupMenuEx` 原生菜单、`MMDeviceNotificationClient` 热插拔防抖重连、单实例 `Mutex` 与开机自启。
- **Phase 3：实机端到端验收与 Self-Contained 发布配置**
  完成 VB-CABLE 实机验收矩阵、`dotnet publish` 单文件打包流程及精简 README。
