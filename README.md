# MiniAEC Neon

面向 Windows 11 x64 的原生系统托盘声学回声消除（AEC）工具，基于 .NET 10 实现。

```text
物理麦克风 + 物理播放回环 -> MiniAEC Neon (WebRTC AEC3) -> CABLE Input -> CABLE Output -> 录音或会议客户端
```

## 使用前提

- Windows 11 x64（22H2 / Build 22621 及以上）。
- 从 [VB-Audio 官方页面](https://vb-audio.com/Cable/) 自行安装并管理 VB-CABLE（MiniAEC 不捆绑、下载、安装或修改驱动，也不会发起系统重启）。

## 快速开始

1. 安装官方 VB-CABLE 后启动 MiniAEC Neon。
2. 右键系统托盘图标，在 `Input Microphone`、`Output Reference` 与 `VB-CABLE Pairs` 中确认设备（默认项和首个有效 Pair 会自动识别）。
3. 勾选 `Enable AEC3` 开启回声消除（取消勾选即为 Bypass 直通），确认顶部状态显示 `Status: ONLINE`。
4. 在录音或会议客户端中将输入设备设为 `CABLE Output`（建议关闭客户端自带回声消除以避免双重处理）。

## 范围与边界

- 纯 WebRTC 上游默认 AEC3（48 kHz / 10 ms，单声道麦克风 + 立体声播放参考），关闭 NS、AGC、HPF 及其他语音增强。
- 按 Windows 精确 Endpoint ID 绑定设备，区分「跟随系统默认」与「固定设备」。
- 内置防回授环路校验（拒绝 `CABLE Output` 作为物理麦克风、拒绝 `CABLE Input` 作为播放参考）；端点失效或 Pair 缺失时停止管线并报错，不会静默切换其他设备。

## 开发与构建

通过 `mise` 管理 `.NET 10 SDK`（如 `mise use -g dotnet@10`）：

```powershell
# 编译与单元测试
mise exec -- dotnet build MiniAec.slnx
mise exec -- dotnet test MiniAec.slnx

# Self-Contained 单文件发布 (win-x64)
mise exec -- dotnet publish src/MiniAec/MiniAec.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true

# 从 SVG 重新生成浅/深色 9 尺寸高清托盘图标
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\generate-icons.ps1
```

## 技术文档

- [技术方案](docs/technical-plan.md)
