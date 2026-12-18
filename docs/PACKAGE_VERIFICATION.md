# AIplayer 发布验证记录

记录当前版本的发布物与验证结果；历史版本验证细节见 `CHANGELOG.md` 与对应 Git 标签。

## 2.7.0（2026-12-18）

- **提交 / 标签**：`20e00f1` / `v2.7.0`
- **程序包（lite）**：`dist/AIplayer-2.7.0-portable-win-x64-lite.zip`（140,256,002 字节，约 133.8 MiB）
  - SHA-256：`72dd9a0dd08abc3bfc3230a45a0f16e226e7b25d691f4451bbbe7d1abf664587`
  - 打包后 `AIplayer.exe` `ProductVersion = 2.7.0.0+20e00f1...`；包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动，无需重新下载）
  - 4,721,258,296 字节；SHA-256：`50c4f8d10b7d26e14a0720e275b81ee71dd8f1485efe5331f0a236dbaa31c521`
  - 含 5 个模型（Qwen3-ASR 1.7B / 0.6B、Qwen3-ForcedAligner Q8_0、Parakeet TDT 0.6B v3、VoxNexus-MT 0.6B）与完整 `asr-worker` 运行时。

### 构建与自动化检查

- Debug 与 Release `dotnet build AIplayer.slnx -warnaserror`：均 **0 警告 / 0 错误**。
- 单元测试：**402 / 402 通过**，0 失败 0 跳过（新增 schema 13→14 工作区模式推断测试）。
- `verify-deps.ps1 -ExcludeAsrWorker`：1 / 1 通过（`mpv-2.dll` 字节数与 SHA-256）。
- 程序包 zip SHA-256 与 `.sha256` 文件核对一致。

### 运行与界面实测

使用项目自带 5 秒 H.264/AAC 测试视频与 sidecar SRT，200% DPI 环境，Debug 与 2.7.0 打包程序分别验证：

- **启动**：打包程序启动日志 `STARTUP_UI_TIMING total=420.5 ms`；2.6.1 基线外部窗口显示耗时为暖启动 504–506 ms、首次 605 ms，暖启动工作集 227–229 MB（2.7.0 未重复测外部显示耗时）。
- **播放模式**：全宽视频、无右侧栏/时间线；打开命令行媒体不会强制弹出侧栏；sidecar 字幕经 ASS 覆盖层正常显示。
- **字幕编辑模式**：切换后显示右侧字幕列表与底部时间线；添加字幕后覆盖层由 `-1.ass` 切换到 `-2.ass`，旧文件自动清理，状态栏无报错。
- **覆盖层目录**：写入程序目录 `Cache/`，不再写用户 `%TEMP%`（本机火绒拦截桌面程序写 Temp）；启动时清理已退出进程遗留的覆盖层文件。
- **设置持久化**：模式切换立即写入 `settings.json`（schema 14），重启后恢复播放模式与面板状态。

### 已知限制

- 本机为 Tesla T10 16 GB；8 GB NVIDIA 显存/吞吐仍为预算估算，未在 8 GB 真机实测。
- 端到端 AI 流水线的速度、峰值内存与显存快照尚未按运行批次落盘；已有实测数据见 `docs/PERFORMANCE.md`。
- 包未签名，首次运行可能触发 SmartScreen。
- VoxNexus 随包为 CPU CLI；GPU 翻译需按 `docs/PERFORMANCE.md` 自行编译替换。