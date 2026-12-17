# Changelog

本项目遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 风格记录重要变更；版本号与 `AIplayer/Package.appxmanifest` 保持一致。

## [2.1.0] - 2026-12-17

### 新增

- **播放反馈**：拖动进度条或使用上一句/下一句之外的方向键快退/快进时，OSD 显示目标时间（进度条拖动按秒节流）；网络流缓冲时状态栏显示「正在缓冲…」，缓冲结束后恢复原状态；网络源启用 `cache-pause`，缓冲不足时暂停等待而非卡顿，本地文件保持原行为。
- **字幕显示偏移快捷调整**：`Alt+Left` / `Alt+Right` 以 50 ms 步进调整字幕显示偏移（±3000 ms 范围），OSD 实时显示并自动保存设置。
- **首句字幕更快出现**：本地文件转写的首个音频块缩短为 5 秒（后续块仍按设置的 5–30 秒长度），在不改变切句与时间戳逻辑的前提下降低首句字幕延迟。

### 测试

- 新增 `AsrStreamingTests` 首块变长短读/跳段/边界校验用例；新增 `PlaybackUxTests` 默认快捷键与手势唯一性用例。

## [2.0.0] - 2026-12-17

首个 Git 基线版本（标签 `v2.0.0`），包含 WinUI 3 重做后的完整功能与一批软件工程/维护性改进。

### 新增

- **工程基线**：Git 仓库与 `.gitattributes`；`global.json` 锁定 .NET SDK 11.0.100；`Directory.Build.props` 与 `.editorconfig`；GitHub Actions CI（`restore → build -warnaserror → test`）。
- **依赖清单与校验**：`dependencies.json`（25 个随包文件的字节数/SHA-256 与下载地址）；`scripts/fetch-deps.ps1`、`scripts/verify-deps.ps1`；`package-portable.ps1` 校验版本与清单并生成 zip 的 `.sha256`。
- **Core 物理拆分**：新增 `AIplayer.Core` 类库，承载 ASR/LLM/字幕/设置/网络/捕获/诊断等无 UI 逻辑；滚动截图纯算法拆为 `ScrollingCaptureStitcher`。
- **大类拆分**：`MpvPlaybackEngine`、`MainWindow`、`AiWorkflowController`、`CaptureRecorderOverlayWindow`、`WindowsCaptionWindow`、`SettingsWindow` 按职责拆为多个 partial 文件。
- **稳健性**：
  - 设置迁移步骤化（`SettingsMigrations`，按版本幂等执行）并新增迁移测试。
  - 模型下载支持断点续传与 SHA-256/GGUF 双重校验（`ModelIntegrity`）。
  - 子进程通过 Job Object 绑定主进程生命周期（`ChildProcessJob`），覆盖 ffmpeg、VoxNexus CLI 与诊断工具。
  - 引入进程级共享 HTTP handler（`SharedHttpClient`）。
  - 未处理的空 `catch` 统一经 `AppLog.Swallow` 记录；WinUI 未处理异常采用有限恢复策略，超限转为致命。
  - 关键静态状态提供重置方法（`CrispAsrNative.ResetState`、`AsrWorkerClient.ResetGpuAutoFallback` 等）。
- **测试**：新增 `ModelIntegrityTests`、`ChildProcessJobTests`、`SharedHttpClientTests`、`SettingsMigrationsTests`；修复 `WebDavCertificateTests` 的偶发超时。
- **文档**：`docs/ARCHITECTURE.md`、`CHANGELOG.md`、README 构建/依赖校验/源码获取说明、`THIRD_PARTY_NOTICES.md` 补充 GPL 源码获取渠道。

### 修复

- `WebDavCertificateTests` 在测试服务器停止时偶发 `ObjectDisposedException` / `SocketException` 导致的失败。

### 已知限制

- 应用内翻译/摘要仍依赖本地 LLM 或 VoxNexus 模型；VoxNexus 随包版本为 CPU 构建。
- `AiWorkflowController` 尚未抽出 UI 接口进入 Core，其深度单元测试留待后续版本。