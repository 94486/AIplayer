# AIplayer 发布验证记录

记录当前版本的发布物与验证结果；历史版本验证细节见 `CHANGELOG.md` 与对应 Git 标签。

## 3.2.0（2026-12-25）

- **程序包（lite）**：`dist/AIplayer-3.2.0-portable-win-x64-lite.zip`（140,310,714 字节，约 133.80 MiB）
  - SHA-256：`195938c25e11335e183a551500fdd6648da16eafc163b5de4034898dcbedb8b2`（与 `.sha256` 文件一致）
  - 打包后 `AIplayer.exe` `ProductVersion = 3.2.0.0+cf4a1b6eff7882042a194bae8ac1fc6453a6c69c`；369 个条目，含 `licenses/` 下 9 个许可/声明文件，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
  - 根 `LICENSE` 为官方 MITNC-1.0（MIT + NO CLAUDE License，source-available）全文并附项目与上游归属声明
- **本机便携目录（覆盖升级）**：`dist/AIplayer-3.2.0-portable-win-x64-lite/` 由 `3.1.1` 便携目录就地覆盖全部程序/文档文件，保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`；`verify-deps.ps1 -ExcludeAsrWorker` 1 / 1 通过
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动；`dependencies.json` 与 `asr-worker` 运行时未变化，无需重新下载）
- **包含的内容**：关于对话框拆为「关于」（软件名称、作者、开源地址、MITNC-1.0）与「开源鸣谢」（其它开源模块名称与许可协议，附必需的 VoxNexus 署名与 Gemma 声明）两页；许可全面切换为 MITNC-1.0 并同步文档，详见 `CHANGELOG.md` 的 3.2.0 条目、`docs/COMPLIANCE_AUDIT.md` 与 `docs/UPSTREAM_AUDIT.md`。

### 构建与自动化检查

- Debug / Release `dotnet build AIplayer.slnx -warnaserror`：均 0 警告 / 0 错误；全量单元测试 440 / 440 通过（含四语言资源键一致性与引用检查）。
- `scripts/ui-smoke.ps1 -ExePath dist/AIplayer-3.2.0-portable-win-x64-lite/AIplayer.exe`：`UI_SMOKE=PASS`。
- 关于/开源鸣谢两页实机 UI 自动化验证：两个页签切换正常，关于页显示软件名/版本/作者/开源地址/MITNC-1.0，鸣谢页按名称与许可协议列出 11 项及其它必需声明。
- `verify-deps.ps1 -ExcludeAsrWorker`：1 / 1 通过；zip 内 `mpv-2.dll` 字节数与 SHA-256 `514c4f764d24c5c9633b8a90300c29da00e14aa4ecf19cce54decb2c7ff5326e` 与 `dependencies.json` 一致。

## 3.1.1（2026-12-25）

- **程序包（lite）**：`dist/AIplayer-3.1.1-portable-win-x64-lite.zip`（140,312,843 字节，约 133.80 MiB）
  - SHA-256：`3e64c2e225402507b45b4f5171b38f22f17ae3fc1399d2f7efbfd44876441ebe`（与 `.sha256` 文件一致）
  - 打包后 `AIplayer.exe` `ProductVersion = 3.1.1.0+fd4d372063e6f67a2220b76aa2dab19ce1e53326`；369 个条目，含 `licenses/` 下 9 个许可/声明文件，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **本机便携目录（覆盖升级）**：`dist/AIplayer-3.1.1-portable-win-x64-lite/` 由 `3.1.0` 便携目录改名后就地覆盖全部程序/文档文件，保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`，并同步了 `settings.json` 中的旧目录路径；`verify-deps.ps1 -ExcludeAsrWorker` 1 / 1 通过
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动；`dependencies.json` 与 `asr-worker` 运行时未变化，无需重新下载）
- **包含的内容**：开源合规审查修复（关于页精简 VoxNexus 署名与 Gemma 必需声明、`licenses/` 许可原文随包、FFmpeg GPLv3 full_build 与 TagLibSharp LGPL-2.1-only 声明更正）、文档与代码注释可读性优化、四语言界面文案与版面整理，详见 `CHANGELOG.md` 的 3.1.1 条目与 `docs/COMPLIANCE_AUDIT.md`。

### 构建与自动化检查

- Debug / Release `dotnet build AIplayer.slnx -warnaserror`：均 0 警告 / 0 错误；全量单元测试 440 / 440 通过。
- `scripts/ui-smoke.ps1 -ExePath dist/AIplayer-3.1.1-portable-win-x64-lite/AIplayer.exe`：`UI_SMOKE=PASS`（主窗口 AI 状态条、设置窗口语音页与诊断页、分层切换、识别/翻译开关、主程序正常退出）。
- `verify-deps.ps1 -ExcludeAsrWorker`：1 / 1 通过；zip 内 `mpv-2.dll` 字节数与 SHA-256 `514c4f764d24c5c9633b8a90300c29da00e14aa4ecf19cce54decb2c7ff5326e` 与 `dependencies.json` 一致。

## 3.1.0（2026-12-24）

- **程序包（lite）**：`dist/AIplayer-3.1.0-portable-win-x64-lite.zip`（140,280,810 字节，约 133.78 MiB）
  - SHA-256：`d9e32c2cf1f2565b21e7bb7633187bfad7a7ff8ff3cfa10b5153954bd4739044`
  - 打包后 `AIplayer.exe` `ProductVersion = 3.1.0.0+571d189d`；359 个条目，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **本机便携目录（覆盖升级）**：`dist/AIplayer-3.1.0-portable-win-x64-lite/` 由 `3.0.1` 便携目录改名后就地覆盖全部 359 个程序/文档文件（逐文件 SHA-256 与发布暂存目录一致，无差异），保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`，并同步了 `settings.json` 中的旧目录路径；`verify-deps.ps1` 全量校验通过（26 个文件匹配 `dependencies.json`）
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动；`dependencies.json` 与 `asr-worker` 运行时未变化，无需重新下载）
- **包含的功能**：剪映式快捷字幕编辑（紧凑时间码卡片、Enter 逐句校对、时间线擦洗/裁剪/吸附、±0.1s 微调、单句 A/B 循环、缩放/适应）与字幕轴选择编辑增强（单击选择、`Ctrl`/`Shift` 多选、右键菜单、工具栏编辑/拆分/合并、多选群组拖动一步撤销、1%–2000% 对数缩放滑杆与百分比、暂停时手动选择不被播放头覆盖），详见 `CHANGELOG.md` 的 3.1.0 条目。

### 构建与自动化检查

- Debug / Release `dotnet build AIplayer.slnx -warnaserror`：均 0 警告 / 0 错误；全量单元测试 440 / 440 通过（新增时间轴对数缩放比例 / `SetPixelsPerSecond` 测试）。
- `scripts/ui-smoke.ps1`：`UI_SMOKE=PASS`；实机 UI 自动化通过：缩放滑杆 100%→437%→45%→适应 132%、缩放按钮点击、右键菜单全选、`Ctrl`/`Shift` 多选、拆分与合并、群组拖动 B+C 同移约 +1 秒且 A 不动、单步 `Ctrl+Z` 复原、编辑按钮聚焦原文框。
- `verify-deps.ps1 -ExcludeAsrWorker`：1 / 1 通过（`mpv-2.dll` 字节数与 SHA-256 `514c4f764d24c5c9633b8a90300c29da00e14aa4ecf19cce54decb2c7ff5326e`）；zip 旁 `.sha256` 与 zip 实际 SHA-256 一致，包内 359 个条目且无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`。
- `package-portable.ps1` 调整为「压缩包从干净暂存目录全新打包、便携目录默认覆盖升级」：`-SkipWorker` 默认自动沿用 `dist` 中上一版本目录（保留 asr-worker 与用户数据并同步 `settings.json` 路径），`-FreshFolder` 可强制全新目录；已在临时目录验证覆盖升级保留 `asr-worker`、`Logs`、`settings.json` 且路径同步正确。

## 3.0.1（2026-12-23）

- **程序包（lite）**：`dist/AIplayer-3.0.1-portable-win-x64-lite.zip`（140,240,361 字节，约 133.74 MiB）
  - SHA-256：`600cfc93c0e5a41b51b29b040ebfdb16918985879a1c1d5b3a070db2528bcb3f`
  - 打包后 `AIplayer.exe` `ProductVersion = 3.0.1.0+d28f4e04`；359 个条目，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **本机便携目录（就地覆盖升级）**：`dist/AIplayer-3.0.1-portable-win-x64-lite/`
  - 将 `3.0.0` 便携目录重命名为 `3.0.1` 后覆盖全部 359 个 3.0.1 程序/文档文件（逐文件 SHA-256 与发布目录一致，无新增或删除文件），保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`；`settings.json` 中 `CrispAsrRuntimeDirectory` 已同步到新目录路径
  - `verify-deps.ps1` 全量校验通过（26 个文件匹配 `dependencies.json`，含全部模型与运行时）
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动；`dependencies.json` 与 `asr-worker` 运行时未变化，无需重新下载）
- **包含的修复**：AI 状态条显存刷新移出 UI 线程（`RuntimeResourceStatus.Snapshot()` 非阻塞 + 后台节流刷新）、播放错误状态栏文案本地化（四语言），详见 `CHANGELOG.md` 的 3.0.1 条目。

### 构建与自动化检查

- Debug / Release `dotnet build AIplayer.slnx -warnaserror`：均 0 警告 / 0 错误；全量单元测试 433 / 433 通过（新增 `AiWorkflowControllerTests` 10 项与 `RuntimeStatusSnapshotNeverQueriesGpuOnCallingThread` 1 项）。
- `verify-deps.ps1 -ExcludeAsrWorker`：1 / 1 通过（`mpv-2.dll` 字节数与 SHA-256）；另行核对 zip 内 `mpv-2.dll` 与 `dependencies.json` 逐字节/SHA-256 一致，zip SHA-256 与 `.sha256` 文件一致，359 个条目且无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`。
- 未执行 `scripts/ui-smoke.ps1`（当前环境无交互桌面）；本版本界面改动仅为状态条显存刷新改为事件驱动与播放错误提示文案本地化，已由单元测试覆盖核心逻辑。

## 3.0.0（2026-12-22，定版）

- **程序包（lite）**：`dist/AIplayer-3.0.0-portable-win-x64-lite.zip`（140,236,996 字节，约 133.74 MiB）
  - SHA-256：`d64e2ba9444c192362408121cdd5e4bcfa29fe25f6f57c4849b402a6f6ae7cb8`
  - 打包后 `AIplayer.exe` `ProductVersion = 3.0.0.0+6061b613`；359 个条目，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **本机便携目录（就地覆盖升级）**：`dist/AIplayer-3.0.0-portable-win-x64-lite/`
  - 在 `2.8.0` 目录上覆盖程序文件后重命名为 `3.0.0`，保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`；`settings.json` 中 `CrispAsrRuntimeDirectory` 已同步到新目录路径
  - `verify-deps.ps1` 全量校验通过（26 个文件匹配 `dependencies.json`，含全部模型与运行时）
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动，无需重新下载）

### 构建与自动化检查

- Debug / Release `dotnet build AIplayer.slnx -warnaserror`：均 0 警告 / 0 错误；全量单元测试 422 / 422 通过（新增 schema 16 迁移与关闭性能记录不写日志用例）。
- `scripts/ui-smoke.ps1` 输出 `UI_SMOKE=PASS`：覆盖统一 AI 状态条（空闲文案无占位连字符）、设置窗口语音页对齐器下拉、诊断页刷新/导出与性能记录开关、常用/高级/诊断分层、识别/翻译开关切换及主程序正常退出。
- 程序包 zip SHA-256 与 `.sha256` 文件核对一致；包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`；便携目录升级后 `asr-worker` 文件数与字节数覆盖前后一致。
- 使用临时设置/日志目录对 `AIplayer-3.0.0-portable-win-x64-lite/AIplayer.exe` 复跑 UI 冒烟通过。

## 2.8.0（2026-12-22）

- **程序包（lite）**：`dist/AIplayer-2.8.0-portable-win-x64-lite.zip`（140,230,166 字节，约 133.73 MiB）
  - SHA-256：`5d730c4dcd7f493d3352a5b2c11e9f2083df7fc5490ee246b224472781a87b63`
  - 打包后 `AIplayer.exe` `ProductVersion = 2.8.0.0+e223a46f`；359 个条目，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **本机便携目录（就地覆盖升级）**：`dist/AIplayer-2.8.0-portable-win-x64-lite/`
  - 在 `2.7.3` 目录上覆盖程序文件后重命名为 `2.8.0`，保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`；`settings.json` 中 `CrispAsrRuntimeDirectory` 已同步到新目录路径
  - `verify-deps.ps1` 全量校验通过（26 个文件匹配 `dependencies.json`，含全部模型与运行时）
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动，无需重新下载）

### 构建与自动化检查

- Debug / Release `dotnet build AIplayer.slnx -warnaserror`：均 0 警告 / 0 错误；全量单元测试 420 / 420 通过（新增 `RuntimeGovernanceTests` 12 项）。
- `scripts/ui-smoke.ps1` 输出 `UI_SMOKE=PASS`：验证统一 AI 状态条、设置窗口语音页对齐器下拉、诊断页刷新/导出、常用/高级/诊断分层、识别/翻译开关切换及主程序正常退出。
- 程序包 zip SHA-256 与 `.sha256` 文件核对一致；包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`；便携目录升级后 `asr-worker` 文件数与字节数覆盖前后一致。

## 2.7.3（2026-12-22）

- **程序包（lite）**：`dist/AIplayer-2.7.3-portable-win-x64-lite.zip`（140,150,018 字节，约 133.66 MiB）
  - SHA-256：`b98c627c9b58807d21ac98933a1f413cfb9e432a1537ec7da7308512fd44ca7e`
  - 打包后 `AIplayer.exe` `ProductVersion = 2.7.3.0`；359 个条目，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **本机便携目录（就地覆盖升级）**：`dist/AIplayer-2.7.3-portable-win-x64-lite/`
  - 在 `2.7.2` 目录上覆盖程序文件后重命名为 `2.7.3`，保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`；`settings.json` 中 `CrispAsrRuntimeDirectory` 已同步到新目录路径
  - `verify-deps.ps1` 全量校验通过（26 个文件匹配 `dependencies.json`，含全部模型与运行时）
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动，无需重新下载）

### 构建与自动化检查

- Release `dotnet build AIplayer.slnx -warnaserror`：0 警告 / 0 错误；全量单元测试 408 / 408 通过（含清除播放记录与候选历史文件用例）。
- 程序包 zip SHA-256 与 `.sha256` 文件核对一致；Debug 版通过 UI Automation 实测「文件 → 最近打开 → 清除播放记录」清空 `recent.json`，菜单随即显示「暂无最近媒体」且清除项禁用。

## 2.7.2（2026-12-22）

- **程序包（lite）**：`dist/AIplayer-2.7.2-portable-win-x64-lite.zip`（140,140,921 字节，约 133.65 MiB）
  - SHA-256：`bf56cc6cdf9fb53d1fe2755511a575ed07684f2b6f6da9be88c908f5dde9dbd1`
  - 打包后 `AIplayer.exe` `ProductVersion = 2.7.2.0`；359 个条目，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **本机便携目录（就地覆盖升级）**：`dist/AIplayer-2.7.2-portable-win-x64-lite/`
  - 先在原 `2.7.1` 目录上覆盖程序文件，再重命名为 `2.7.2`，保留 `asr-worker/`（25 个文件，5,304,351,499 字节）、`settings.json`、`recent.json`、`Logs/` 与 `Cache/`；`settings.json` 中 `CrispAsrRuntimeDirectory` 已同步到新目录路径
  - `verify-deps.ps1` 全量校验通过（26 个文件匹配 `dependencies.json`，含全部模型与运行时）
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动，无需重新下载）

### 构建与自动化检查

- Release `dotnet build AIplayer.slnx -warnaserror`：0 警告 / 0 错误；全量单元测试 406 / 406 通过。
- 程序包 zip SHA-256 与 `.sha256` 文件核对一致；便携目录中保留的 `asr-worker` 文件数与字节数覆盖前后一致。

## 2.7.1（2026-12-21）

- **标签**：`v2.7.1`
- **程序包（lite）**：`dist/AIplayer-2.7.1-portable-win-x64-lite.zip`（140,248,046 字节，约 133.75 MiB）
  - SHA-256：`244ab81987423e57d4b3030a640dd03481bd8b7af2d9f71242a67d81893ce67d`
  - 打包后 `AIplayer.exe` `ProductVersion = 2.7.1.0`；358 个条目，包内无 `asr-worker/`、`settings.json`、`Logs/`、`Cache/`
- **离线资源包**：`AIplayer-resource-pack-v1.1.0-win-x64.zip`（未改动，无需重新下载）
  - 4,721,258,296 字节；SHA-256：`50c4f8d10b7d26e14a0720e275b81ee71dd8f1485efe5331f0a236dbaa31c521`
  - 含 5 个模型（Qwen3-ASR 1.7B / 0.6B、Qwen3-ForcedAligner Q8_0、Parakeet TDT 0.6B v3、VoxNexus-MT 0.6B）与完整 `asr-worker` 运行时。

### 构建与自动化检查

- Debug 与 Release `dotnet build AIplayer.slnx -warnaserror`：均 **0 警告 / 0 错误**。
- 单元测试：**406 / 406 通过**，0 失败 0 跳过；覆盖 VoxNexus 后端探测、低显存回退顺序、ASR Auto CUDA 探测、显式 GPU 失败回退 CPU、强制应用推荐清除手动标记等。
- `verify-deps.ps1 -ExcludeAsrWorker`：1 / 1 通过（`mpv-2.dll` 字节数与 SHA-256）。
- 程序包 zip SHA-256 与 `.sha256` 文件核对一致。

### 运行与界面实测

使用项目自带 5 秒 H.264/AAC 测试视频、sidecar SRT 与 Debug 设置窗口（200% DPI）验证：

- **打包程序启动**：解压 zip 到空目录启动，日志 `DEVICE_PRESET_APPLIED` 记录 `tier=nvidia-12gb-plus asr=Qwen3Asr17B device=Cuda vox=Cpu voxGpuBackend=False`；`settings.json` 为 schema 14，无手动覆盖标记。本机首次解压启动 `STARTUP_UI_TIMING total=861.2 ms`。
- **设置页（语音识别）**：硬件卡片显示本机推荐 `Qwen3-ASR 1.7B Q4（CUDA）+ VoxNexus（CPU）`；状态文案显示「当前配置：与本机推荐一致（以下选项仍可自由修改，修改后下次启动会保留）」；模型下拉说明标注「未找到模型文件，请安装或导入离线资源包」；加速摘要显示 `ASR: 4 线程（CUDA）· 对齐器 CUDA（自动）· 翻译: VoxNexus CPU`。
- **手动覆盖与持久化**：在设置页把 ASR 设备从 CUDA 改为 CPU，状态立即变为「当前配置：自定义（重启后保留）」；保存后 `settings.json` 记录 `Asr.Device=Cpu`、`AsrManuallySet=true`；重启后保持 CPU 与手动标记。
- **恢复推荐**：点击「应用推荐配置」并保存后状态回到「与本机推荐一致」，`Asr.Device=Cuda`、`AsrManuallySet=false`、`TranslationManuallySet=false`。

### 已知限制

- 本机为 Tesla T10 16 GB；8 GB NVIDIA 显存/吞吐仍为预算估算，未在 8 GB 真机实测。
- Qwen3-ASR 0.6B 与 Qwen3 ForcedAligner 0.6B 未做同机峰值实测；端到端 AI 流水线速度/内存/显存快照尚未按批次落盘。
- 包未签名，首次运行可能触发 SmartScreen。
- VoxNexus 随包为 CPU CLI；GPU 翻译需按 `docs/PERFORMANCE.md` 编译 CUDA 版并替换；对齐器由 CrispASR 原生 ABI 自动决定设备，无独立开关。