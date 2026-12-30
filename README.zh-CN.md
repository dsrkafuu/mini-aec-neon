# MiniAEC Neon

[English](README.md) | 简体中文

面向 Windows 11 x64 的原生系统托盘声学回声消除（AEC）工具，基于 .NET 10 实现。

```text
物理麦克风 + 物理播放回环 -> MiniAEC Neon (WebRTC AEC3 + 可选 DPDFNet2/8 48k 后级降噪) -> CABLE Input -> CABLE Output -> 录音或会议客户端
```

## 使用前提

- Windows 11 x64（22H2 / Build 22621 及以上）。
- .NET 10 Runtime x64。已装 .NET 10 Desktop Runtime x64 也可直接运行。
- 从 [VB-Audio 官方页面](https://vb-audio.com/Cable/) 自行安装并管理 VB-CABLE（MiniAEC 不捆绑、下载、安装或修改驱动，也不会发起系统重启）。

## 快速开始

1. 安装官方 VB-CABLE 后，将单文件 EXE 放到固定目录并运行。
2. 右键系统托盘图标，在 `Input Microphone`、`Output Reference` 与 `VB-CABLE Pairs` 中确认设备（默认项和首个有效 Pair 会自动识别）。
3. 勾选 `Enable AEC3` 开启回声消除（取消勾选即为 Bypass 直通，同时关闭后级降噪）；开启 AEC3 后可在 `Noise Suppression` 中选择 `Off`、`DPDFNet2 (48k, Balanced)` 或 `DPDFNet8 (48k, High Quality)`，确认顶部状态显示 `Status: ONLINE`。
4. 在录音或会议客户端中将输入设备设为 `CABLE Output`（建议关闭客户端自带回声消除以避免双重处理）。

## 范围与边界

- 上游默认 WebRTC AEC3（48 kHz / 10 ms，单声道麦克风 + 立体声播放参考，关闭 WebRTC 内置 NS/AGC/HPF），以及绑定于 AEC3 开关的后级 48 kHz 神经降噪（关闭 AEC3 时同步关闭，开启 AEC3 时可在 `Off` / `DPDFNet2` / `DPDFNet8` 间切换，关闭时零延迟零开销；模型内嵌于单文件应用并在首次启用时校验释放至 `%LocalAppData%\MiniAec\models\`）。
- 按 Windows 精确 Endpoint ID 绑定设备，区分「跟随系统默认」与「固定设备」。
- 内置防回授环路校验（拒绝 `CABLE Output` 作为物理麦克风、拒绝 `CABLE Input` 作为播放参考）；端点失效或 Pair 缺失时停止管线并报错，不会静默切换其他设备。
- 托盘菜单支持 `Diagnostic Logging` 诊断日志开关（关闭时零开销，开启后每 5 秒记录进程 CPU/内存/GC/句柄线程与音频管线稳定性指标，并记录状态变更事件，保存至 `%LocalAppData%\MiniAec\logs\`，可通过 `Open Log Folder` 直接打开）。

## 开发与构建

通过 `mise` 管理 `.NET 10 SDK`（如 `mise use -g dotnet@10`）：

```powershell
# 编译与单元测试
mise exec -- dotnet build MiniAec.slnx
mise exec -- dotnet test MiniAec.slnx

# 发布依赖系统 .NET 10 运行时的单文件 EXE (win-x64)
./package-release.ps1 -Dotnet (mise which dotnet)

# 从 SVG 重新生成浅/深色 9 尺寸高清托盘图标
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\generate-icons.ps1
```

发布脚本生成 `src/MiniAec/bin/MiniAec-v<版本号>-win-x64.exe`，内嵌两套 ONNX 模型、托盘图标以及音频处理和推理所需的原生库。每次启动后，MiniAEC 在首次使用各原生库时校验 `%LocalAppData%\MiniAec\native\` 下的 DLL，缺失或内容不匹配时从 EXE 重新释放。

## 技术文档

- [技术方案](docs/technical-plan.zh-CN.md) ([English](docs/technical-plan.md))
- [更新日志](CHANGELOG.zh-CN.md) ([English](CHANGELOG.md))
