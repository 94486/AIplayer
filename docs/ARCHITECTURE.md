# AIplayer 开发与架构指南

面向维护者：说明代码怎么分层、关键流程怎么走、改代码时必须守住哪些约束。版本历史见 [`../CHANGELOG.md`](../CHANGELOG.md)，实测数据见 [`PERFORMANCE.md`](PERFORMANCE.md) 与 [`MODELS_AND_MEMORY.md`](MODELS_AND_MEMORY.md)。

## 1. 仓库结构

```text
AIplayer.slnx
├─ AIplayer.Core         # 无 WinUI 依赖的业务核心，xUnit 测试目标
├─ AIplayer              # WinUI 3 应用（窗口、XAML、平台互操作、进程生命周期）
└─ tests/AIplayer.Tests  # xUnit 测试（引用 AIplayer.Core）
```

依赖方向单向：`AIplayer → AIplayer.Core`，Core 不引用应用项目。Core 通过 `InternalsVisibleTo` 向应用和测试暴露 internal 类型。应用里的大类统一用 `partial class` + `X.职责.cs` 拆分，命名空间与 using 保持一致。

| Core 目录 | 职责 |
|---|---|
| `Asr/` | ASR 模型目录/校验、`AsrWorkerClient`（模型会话缓存）、`AiWorkflowController`（识别/翻译/补齐编排）、音频解码与 VAD、断句与时间戳、离线包导入、安装下载、`AsrModelAvailability`（模型可用性回退）、`ModelLoadErrorClassifier`、`UserErrorFormatter` |
| `Llm/` | 本地 Provider（VoxNexus / OpenAI 兼容的本地服务）、`LlmService`、完整句与上下文规划、术语表、VoxNexus worker 池；旧云端 Provider 名称只在设置规范化时迁移到 VoxNexus |
| `Hardware/` | 硬件档案、`DevicePresetService`（按显存/CPU 推荐配置；硬件指纹变化时自动重套预设，同机保留手动选择）、`RuntimeResourceGovernor`（显存预算、ASR 降级与运行态快照） |
| `Subtitle/` | 字幕文档/轨道/Cue、SRT/VTT/ASS 读写、编辑命令、归一化与覆盖分析、ASS 生成 |
| `Playback/`、`Media/`、`Network/`、`Timeline/`、`History/` | 播放状态/轨道模型、媒体元数据与远程下载、共享 HttpClient/WebDAV、时间轴与撤销栈 |
| `Settings/` | `AppSettings`、`SettingsService`、`SettingsMigrations` |
| `Capture/`、`Diagnostics/` | OCR/截图后处理、`AppLog`、`PerformanceTelemetry`、`PortablePreflight`（便携运行文件自检）、`ChildProcessJob`、启动与推理指标 |

| 应用路径 | 职责 |
|---|---|
| `App.xaml.cs` | 启动入口、设置加载、全局未处理异常策略（60 秒内最多恢复 3 次） |
| `MainWindow.xaml(.cs)` / `MainWindow.Interactions.cs` | 主窗口初始化、事件分发、工作区模式、AI 宿主桥接（实现 `IAiWorkflowHost`）、统一 AI 运行状态条 |
| `Playback/MpvPlaybackEngine*.cs` | libmpv 封装：属性/事件循环/Seek/字幕轨/滤镜，实现 `IAiPlayback` |
| `Subtitle/SubtitleOverlayController.cs` | 可编辑字幕文档与 mpv ASS 覆盖层、实时 OSD 的同步 |
| `Views/`、`Controllers/`、`Playback/` | 设置页与辅助窗口、播放控制、原生视频宿主 |

## 2. 构建、测试与发布

```powershell
# 构建（Debug / Release 均以 0 警告为门禁）
dotnet build AIplayer.slnx -c Debug -warnaserror -p:NuGetAudit=false
dotnet build AIplayer.slnx -c Release -warnaserror -p:NuGetAudit=false

# 测试（优先标准 dotnet test，VSTest 受限时自动回退进程内 runner）
.\scripts\test.ps1

# UI 自动化冒烟（需先构建 Debug；脚本强制使用临时设置/日志目录）
.\scripts\ui-smoke.ps1

# 依赖校验（完整包 / lite 包）
.\scripts\verify-deps.ps1 -RootDirectory <目录>
.\scripts\verify-deps.ps1 -RootDirectory <目录> -ExcludeAsrWorker

# 打包：lite 程序包 / 离线资源包 / 可选模型包 / 完整包
.\scripts\package-portable.ps1 -SkipWorker
.\scripts\package-resource-pack.ps1 -WorkerDirectory <asr-worker> -PackVersion 2.0.0
.\scripts\package-portable.ps1 -WorkerDirectory <asr-worker>
```

- **版本号单一来源**：`AIplayer/Package.appxmanifest` 的 `Identity.Version`，`AIplayer.csproj` 自动同步到程序集与文件版本；打包脚本拒绝与清单不一致的 `-Version`。
- **本地测试入口**：`scripts/test.ps1` 默认 `-Runner auto`：先走标准 `dotnet test`，若本机 VSTest testhost 不可用则构建 `tools/AIplayer.TestRunner` 进程内执行 xUnit 测试；`-Runner inprocess` 可强制回退，`-DotnetPath` 可指定 SDK。脚本构建时用 `-p:NuGetAudit=false` 兼容离线环境，在线环境可去掉该参数以启用 NuGet 漏洞审计。
- **UI 冒烟**：`scripts/ui-smoke.ps1` 以 `AIPLAYER_SETTINGS_PATH` / `AIPLAYER_LOG_DIR` 指向临时目录启动 Debug 版，验证统一 AI 状态条、设置窗口语音页模型下拉、诊断页刷新与导出、常用/高级/诊断分层、识别/翻译开关同步以及正常退出；退出码非 0 或输出不含 `UI_SMOKE=PASS` 视为失败。`-KeepOpen` 保留临时目录便于排查。
- **发布顺序**：改版本号与 CHANGELOG → Debug/Release 构建与测试 → 提交 → 打包（zip 旁生成 `.sha256`）→ 打版本标签 → 推送 `main` 与版本标签（GPL 要求对应源码可获取）。发布包含版本提交时程序版本会附带该提交哈希。
- **目录覆盖升级 / 压缩包全新打包**：`package-portable.ps1` 始终在干净的暂存目录完成 publish 与裁剪，压缩包只从该暂存目录生成（全新、不含用户数据；压缩前强制拒绝 `settings.json`、`recent.json`、`Logs/`、`Cache/` 与临时文件）；便携目录默认采用覆盖升级：若目标目录已存在则直接覆盖程序/文档文件，否则自动沿用 `dist` 中上一版本的便携目录（也可用 `-UpgradeFrom` 指定）重命名为新版本后覆盖，保留 `asr-worker/`、`settings.json`、`recent.json`、`Logs/`、`Cache/` 等用户数据，并同步 `settings.json` 中的旧目录路径；确需全新目录时显式传 `-FreshFolder`。绿色版升级可直接用新压缩包覆盖解压到旧目录（先退出程序），无需重新导入模型/资源包；`package-resource-pack.ps1` 的资源包仍按独立版本号打包。
- 便携包构建为自包含 win-x64；`package-portable.ps1` 会移除 PDB 与未支持的界面语言 MUI 目录。`bin/`、`obj/`、`dist/` 以及运行时生成的 `settings.json`、`Logs/`、`Cache/` 不应提交。

## 3. 关键运行流程

### 启动与硬件预设

1. `App` 构造函数同步调用 `SettingsService.Load()` 一次完成主题、语言与设置读取。
2. `MainWindow` 以 cloak 状态创建，等首帧渲染后 `SetWindowCloak(false)` 显示；窗口可见后再初始化播放引擎并后台预热 libmpv（`MpvPlaybackEngine.PreloadAsync`）。
3. 硬件探测与设备预设作为 `IAiWorkflowHost.StartupPreparation` 后台执行：先读显示适配器注册表 64 位显存，仅 NVIDIA 显存未知且存在 CUDA 运行时才调用 `nvidia-smi`（800 ms 硬超时）。首次 AI 流水线在 `RunPipelineAsync` 读取 ASR/翻译配置前等待该任务。
4. `StartupProfiler` 只在内存累积阶段耗时，首帧后写 `STARTUP_UI_TIMING` 日志，不在启动关键路径做诊断文件 I/O。
5. 启动时 `PortablePreflight.Check` 检查当前 `asr-worker` 的 CrispASR、FFmpeg、ASR 模型与 VoxNexus 运行时/模型，缺失项写入 `PORTABLE_PREFLIGHT_WARNING`；`MainWindow` 据此显示首次使用引导对话框（`General.SetupGuideDismissedSignature` 记住已跳过的缺失组合，组合变化才再次提醒，自动化测试环境 `AIPLAYER_SETTINGS_PATH` 下跳过弹窗）；硬件指纹（GPU 名称/显存/CUDA 可用性）与 `settings.json` 快照不一致时，`DevicePresetService.ApplyRecommended` 自动清除旧机器手动标记并重套预设（日志 `DEVICE_PRESET_REAPPLIED_ON_HARDWARE_CHANGE`）。
6. 识别前 `AsrModelAvailability.ResolveForSettings` 检查所选模型文件；所选模型缺失时按显存档位回退到已安装可用模型（日志 `ASR_MODEL_FALLBACK`），避免拷贝不完整目录后直接 `MODEL_NOT_FOUND`。

### 播放与工作区模式

- `WorkspaceMode`：`Player`（默认）/ `SubtitleEdit`，保存在 `WindowLayout.WorkspaceMode`，schema 14 迁移按旧配置右侧栏/时间线可见性推断。
- 右上分段按钮、视图菜单项与设置窗口共享同一状态；切换立即保存并同步勾选/提示。`SettingsWindow` 保存前会从磁盘合并最新 `Window` 布局，避免覆盖主窗口刚写入的模式。
- 打开面板统一走 `ShowPanelForWorkspace(section)`：播放模式只切页签、不弹出面板；字幕编辑模式才显示右侧栏/时间线。加载 sidecar 字幕、命令行打开媒体、WebDAV 下载都走这条路径。
- 识别 / 翻译开关由 `AiWorkflowController` 持有单一状态并通过 `IAiWorkflowHost.SetAiFeatureState` 同时刷新「转写」菜单勾选、播放条状态开关与运行态；菜单点击与开关点击都回到 `RequestSubtitleGeneration` / `RequestTranslation`，设置窗口保存后以运行时状态为准，避免覆盖。翻译目标语言在设置窗口与播放条翻译开关旁的下拉框双向同步，修改后持久化并通知工作流。
- `NativeVideoHost` 初始隐藏，打开非本地音频媒体才显示；`AudioPresentationController.Reset()` 会重新隐藏，保证空闲 XAML 空状态和拖放可用。

### 字幕渲染与 ASS 覆盖层

- 普通外挂/内嵌字幕轨由 `MpvPlaybackEngine.Subtitles.cs` 管理；可编辑字幕文档通过 `SubtitleOverlayController` 生成完整 ASS 覆盖层。
- **每次内容变化必须写新文件**（`AIplayer-{pid}-{guid}-{seq}.ass`）：Windows 下 mpv 加载轨道后会锁住文件，覆盖同一路径会 `UnauthorizedAccessException`。`MpvPlaybackEngine.UpdateEditorSubtitle` 在路径变化时先 `sub-remove` 旧轨道再 `sub-add` 新轨道，旧文件由 `ScheduleOverlayCleanup` 重试删除。
- 覆盖层目录由 `ResolveOverlayDirectory` 按 `程序目录\Cache` → `LocalAppData\AIplayer\Cache` → `%TEMP%\AIplayer` 探测回退；部分安全软件会拦截桌面程序写 `%TEMP%`，不要改回直接写用户 Temp。启动时 `CleanupStaleOverlayFiles` 会删除已退出进程遗留的覆盖层文件。
- 实时生成字幕阶段使用 mpv OSD 文本（`ShowSubtitleOsdText` / `ConfigureGeneratedSubtitleOsd`），停止生成后切回 ASS 覆盖层。

### AI 字幕流水线

- 开关：`Asr.GenerateSubtitles` / `Llm.TranslateSubtitles`（默认关闭）；`PlaybackCaptionMode.Manual` 由用户点「生成字幕」，`Auto` 自动开启并启动一次。`MainWindow.TryStartAutomaticCaptions` 在进入播放、字幕发现完成（含暂停状态）时统一判断 `Auto` 或已开转写开关并调用 `AiWorkflowController.TryStartAutomaticSubtitles`；按媒体源去重，暂停恢复可补触发、重复事件不会重复启动，同一文件重新打开因 `ResetForMedia` 清除记录而可再次触发。
- 断点恢复：`AiWorkflowController` 在加入 ASR 句、写回翻译批次与流水线结束时调用 `QueueRecoverySave`，节流（2 秒，结束时强制）把当前生成字幕快照原子写入媒体旁边的 `<文件名>.aiplayer.partial.json`；`MediaNavigationController` 查找 sidecar 失败后读取该文件，`SubtitleSessionController.BindRecovered` 绑定并标记 `SubtitleDocument.IsRecovered`，流水线以 `preserveExisting` 从最后一条已有字幕继续补齐。媒体长度/修改时间与快照不一致时自动丢弃旧快照；正常保存、加载字幕或完整导出后删除恢复文件。
- 识别：`AiWorkflowController.GenerateSubtitlesAsync` 从起点（或 seek 位置）调用 `AsrWorkerClient.TranscribeFileAsync`；解码/分块/VAD 产出 segment 后立即加入活动字幕轨并刷新 UI/OSD，同时写入翻译队列。`AsrWorkerClient` 按模型/设备/线程数缓存原生会话，seek、重试、补齐不会重复加载模型。
- 进度与完整性：`SubtitleCoverageMap` 在 `[Start, End)` 半开区间记录已转写范围；已有 cue 也计入覆盖。seek 时取消旧管线、350 ms 防抖后从新位置续跑；到文件结尾后若仍有缺口，自动以 `FFmpeg -ss/-t` 有界解码补齐最早缺口。每次生成/补齐结束与导出前执行 `SubtitleTrackNormalizer`（排序、去重、裁剪重叠）。
- 翻译批处理：`TranslateGeneratedCuesRealtimeAsync` 与识别并行，最多攒 10 条或等 750 ms，并向前延伸到句末（最多 12 条）再提交；`LlmService` 再经 `SubtitleTranslationUnitPlanner` 合并完整句，按 `Llm.TranslationQuality` 选择上下文预算（`Fast` 2 句 / `Balanced` 5 句 / `Quality` 8 句）与有效批次大小，`TranslationGlossary` 用 `[[T0]]` 占位保护术语，译文按批次写回 cue。VoxNexus worker 按语言对复用，空闲 12 分钟回收。
- 字幕质检：`SubtitleQualityService.Check` 在 `字幕 → 检查字幕质量…` 中检查缺译文、无效时间、重叠、语速过快、单行过长与空原文，返回带子句编号/时间的 `SubtitleQualityReport`，不直接修改字幕。
  - 自动重译：手动编辑原文会由 `EditSubtitleTextCommand` 清除旧译文并标记可重译；字幕失焦提交后，若翻译开关开启或原译文曾存在，`RequestAutoRetranslation` 自动排队重译，其他 AI 任务占用时按字幕 ID 去重，当前操作结束后在 `RefreshOperationMenus` 中续跑。卡片按钮调用 `RetranslateCuesAsync` 作为失败 / 关闭翻译时的后备。
  - 写回与补齐：所有翻译批次写回前都校验原文快照与轨道归属，避免在途结果覆盖新编辑或已删除字幕。独立翻译开关会补齐轨道内全部缺失译文，不受当前播放位置限制；对已有字幕（ASR 输出或导入文件）使用仅翻译流水线，不重跑识别、不替换文档，已加载字幕文件同样适用；取消重译后可重试原目标字幕。
  - 批量翻译与语种切换：切换翻译目标语言时 `OnTranslationLanguageChanged` 将现有译文视为过期并批量重译全部字幕（翻译开关开启时切换为译文显示；忙时排队到当前操作结束）；「转写 → 翻译现有字幕」经 `TranslateAllCuesAsync` 补齐缺失译文，已全部翻译时整体重译。加载字幕时若翻译开关已开启则自动开始翻译。
- 断句编辑：`SplitSubtitleCommand` 与 `MergeSubtitleCommand` 在 Core 中清除受影响字幕的旧译文并标记 `WasSourceEdited`，撤销快照恢复原文、译文、时间与原编辑标记。`SubtitleTextEditing.FindSplitIndex` 按切分时间比例在句末 / 换行、子句标点、空白中找最近边界（无边界时按字符比例并避开代理对）；`SubtitleTextEditing.Join` 对 CJK / 假名与标点不插空格，对英文 / 韩文等空格语言补空格。`SubtitleEditorController.MergeSelectedCues` 只接受单条（自动合并下一条）或连续多选，结果同样交给自动重译队列。
- 字幕编辑交互（由 `SubtitleEditorController` 统一协调）：
  - 时间码与卡片编辑：`SubtitleTime.FormatCompact` / `TryParseFlexible` 负责卡片上的 `mm:ss.fff` 时间码显示与灵活解析（时间码、纯秒数），`SubtitleCue` 派生 `StartTimeText` / `EndTimeText` / `DurationText` 供绑定；编辑流支持 Enter 确认并跳下一句、Esc 撤销、双击进入编辑。`SubtitleDocument.Sort` 使用原地 `Move` 保持选中项与列表容器。
  - 多选与群组拖动：`SelectSingleCue` / `ToggleCueSelection` / `SelectCueRange` + 锚点，`BeginCueDrag` 快照 `_dragGroup`，松手用 `MoveSubtitleCommand` 或 `CompositeSubtitleCommand` 一次撤销；`TrySelectTimelineCueAt` 供右键菜单命中；手动选择按播放位置固定 `_manualSelectionPosition`，避免暂停时被自动跟随覆盖。
  - 时间线与缩放：拖动播放头擦洗经 `scrubSeek` 预览而不重启 AI，松手才走正式 seek；字幕块移动 / 左右边缘裁剪 + 吸附参考线 + 光标反馈；`TimelineCanvasControl` 暴露 `ProtectedCursor` 与 `FrameworkElementAutomationPeer`。`TimelineTransform` 对数映射 `PixelsPerSecondToZoomFraction` / `ZoomFractionToPixelsPerSecond` 与保持锚点的 `SetPixelsPerSecond`，工具栏滑杆与百分比经 `timelineZoomChanged` 回调双向同步。
  - 工具栏与单句循环：起点 / 终点设为播放头、多选 ±0.1s 微调、缩放 / 适应；单句循环由 `PlaybackController.SetCueLoop` / `ClearCueLoop` 复用 mpv A-B 循环实现，手动 A/B 操作或切换媒体时触发 `CueLoopCleared` 让按钮同步复位。
- 模型选择：ASR 支持两个可自由选择导入的多语言主模型——Cohere Transcribe 2.0 2B Q4_K（CrispASR `cohere_v2`，自带词级时间戳）与 Qwen3-ASR 1.7B Q4_K_M（`qwen3` 后端，段级时间戳；无词级时间时按 CJK 单字 / 拉丁词均匀分配并保留标点切句与折行），两者都不需要独立对齐器；每个离线包还内置 Parakeet TDT 0.6B v3 作为欧洲语言回退。翻译默认 VoxNexus，可接 Hy-MT3 / llama.cpp 等本地 OpenAI 兼容服务。预设档位与显存预算见 [`MODELS_AND_MEMORY.md`](MODELS_AND_MEMORY.md)；推荐模型缺失时先尝试另一个主模型，再回退 Parakeet。
- 资源治理：`AsrWorkerClient` 在加载前调用 `RuntimeResourceGovernor.PlanAsrLoad` 估算 VRAM（Cohere 2B 3800 MiB、Qwen3-ASR 1.7B 5200 MiB、Parakeet 1500 MiB，另加 512 MiB 余量）：可用显存不足时自动把 ASR 降到 CPU，并把降级原因写入运行态供统一状态条与诊断页展示。各模型均自包含，已移除独立对齐器模型、设备设置和资源包依赖；`Asr.AlignerPath/AlignerDevice` 仅保留为旧 settings.json 字段兼容，规范化时清空。

### 离线资源包与依赖完整性

- `dependencies.json` 是随包二进制/模型的单一清单（路径、字节数、SHA-256、下载地址），通过 `EmbeddedResource` 嵌入 Core 为 `DependencyManifest`。
- 资源包结构：zip 根目录 `pack.json`（`schemaVersion=1`、`kind`、`version`、`variant`、`files[]`）+ `asr-worker/...`。`kind="asr-worker"` 的离线资源包 v2.0.0 有两个变体、用户二选一导入：`cohere` 含 CrispASR v0.8.61 运行时、FFmpeg、Cohere 2B、Parakeet、VoxNexus；`qwen3` 同运行时与 FFmpeg，主 ASR 换成 Qwen3-ASR 1.7B，同样含 Parakeet 与 VoxNexus。两份均由 `scripts/package-resource-pack.ps1 -Variant cohere|qwen3` 生成并各自开箱即用；`scripts/package-model-pack.ps1` 保留给后续可选模型包（`kind="asr-model"`，`modelPack` 标记）。
- 导入：`OfflinePackService.ImportAsync(packPath, selectedPaths, ...)` 对主资源包始终安装全部运行时、只校验/解压/提交选中的模型；对可选模型包只安装所选模型、绝不触碰运行时（模型包内出现非模型路径会以 `INVALID_PACK` 拒绝）。先解压到 `WorkerDirectory\.offline-import-<guid>` 边写边算 SHA-256，全部通过后备份旧文件并记录 journal 再 `File.Move(overwrite:true)` 提交，中途失败按 journal 反向回滚；回滚不完整时保留备份目录并在异常中提示路径。任何失败返回 `OfflinePackException{Code}`（`INVALID_PACK` / `UNSUPPORTED_PACK` / `MANIFEST_MISMATCH` / `NO_FILES_SELECTED` / `INVALID_SELECTION` / `INSUFFICIENT_SPACE` / `EXTRACT_FAILED` / `INSTALL_FAILED`）。v1.x（Qwen3）旧资源包与 3.5.0 的运行时/模型不兼容，应使用 v2.0.0 主资源包；运行时与提交文件必须与钉定清单一致。
- 模型勾选：对话框列出 Cohere 2B / Qwen3-ASR 1.7B / Parakeet / VoxNexus，包内没有的主模型标为“缺失”，默认自动选中包内实际可用的主模型 + Parakeet + VoxNexus；所有模型均不需要独立对齐器。导入后当前 ASR 模型缺失会切到已导入的可用模型；同一目录先后导入两份资源包会保留两个主模型供手动切换。
- 应用内下载 `AsrInstallationService` 统一经 `ResumableFileDownloader`：校验 `Content-Range` 起点与钉定总大小，支持 `.download` 断点续传、60 秒无数据超时、损坏续传自动从零重试一次，并复用已下载完成但上次未能发布的临时文件；校验通过才落盘。运行时压缩包先解压到暂存目录，按 `dependencies.json` 校验 CrispASR / FFmpeg 文件哈希后才复制到正式目录，已有不匹配运行时会被修复。

### 设置、日志与运行数据

- `AppSettings.CurrentSchemaVersion = 18`（15 新增 `Asr.AlignerDevice`，16 新增 `Diagnostics.RecordPerformanceHistory`，17 新增 `Llm.TranslationQuality` 与 `General.SetupGuideDismissedSignature`，18 将旧 Qwen3-ASR 配置迁移到双主模型集合：Qwen 1.7B 保留为 Qwen3-ASR 1.7B、0.6B / Cohere Nano 映射到 Cohere 2B，清空对齐器并重置硬件预设标记）。`AsrModelChoice` 使用自定义 JSON 转换器兼容旧枚举名 `Qwen3Asr17B`/`Qwen3Asr06B` 与数字 0/1/2（0=Qwen 1.7B、1=Parakeet、2=Cohere 2B），避免旧 settings.json 反序列化失败。新增字段：提升版本号，在 `SettingsMigrations` 追加 `Step(目标版本, 迁移方法)`，并在 `SettingsMigrationsTests` 补迁移测试；`SettingsService.Normalize` 负责 null 子对象、非法枚举回退与范围夹取，读取与保存前都会执行，避免异常值写入磁盘。
- 数据目录优先级：程序目录 `settings.json` / `Logs\` / `Cache\`；不可写时回退 `%LOCALAPPDATA%\AIplayer\`。不要随意申请文件夹权限或强制写 AppData。自动化测试可用 `AIPLAYER_SETTINGS_PATH`、`AIPLAYER_LOG_DIR` 覆盖设置与日志位置，避免触碰真实数据。`settings.json` 中程序目录内的 `Asr.WorkerDirectory`、`Llm.VoxNexusRuntimeDirectory`、`Llm.VoxNexusModelPath` 存相对 exe 的路径；`CrispAsrRuntimeDirectory` 由 `WorkerDirectory` 运行时派生，不写入配置；不存在的旧绝对路径自动清空并记 `SETTINGS_STALE_*_FALLBACK`。
- 设置页分「常用 / 高级 / 诊断」三层：常用层只显示日常项（隐藏 `Tag="Advanced"` 的卡片、Expander 与术语表）；高级层展开全部可调项；诊断层提供运行状态、性能汇总、最近会话、性能记录开关、刷新/导出日志与打开日志目录。打开设置窗口时硬件与 RTX 能力探测在后台线程执行，诊断刷新也在后台查询 GPU。
- 性能遥测：`PerformanceTelemetry` 异步写入 `Logs/performance.jsonl`（5 MiB 轮转至 `performance.previous.jsonl`），事件类型为 `asr_sample` / `translation_sample` / `session`；写入经后台队列串行落盘，读取/汇总/导出前先冲刷队列，写入失败不影响播放。设置「诊断」层的「记录性能历史」对应 `Diagnostics.RecordPerformanceHistory`，启动与保存时同步到 `PerformanceTelemetry.Enabled`；关闭后不再写入新记录，已有日志保留。诊断导出生成 `AIplayer-diagnostics-<时间>` 目录，包含 `summary.json`（版本/系统/硬件/ASR/翻译/预检摘要）、`performance.jsonl`、对盘符与 `file:///` 绝对路径脱敏的 `app.jsonl` 及 `README.txt`，不包含 `settings.json`、API Key 或媒体文件。
- 质量评测：`SubtitleEvaluationMetrics` 计算字符错误率（CER）与时间戳平均绝对误差（MAE），固定基线样本位于 `tests/fixtures/evaluation/baseline-zh-cn.json`，由 `FeatureCompletionTests` 与 `scripts/evaluate-quality.ps1` 运行；真实语料只在本地对照，不上传媒体。
- 运行态快照与 GPU 查询：`RuntimeResourceStatus` 保存当前 ASR/翻译后端、显存预算、降级原因与最近采样，供统一状态条和诊断页读取。`Snapshot()` 为非阻塞读：只返回缓存，显存快照缺失或超过 5 秒时在后台节流刷新并在完成后触发 `GpuMemoryUpdated`；`SnapshotCached()` 供遥测等热路径使用（不触发任何进程）；`Snapshot(refreshGpu: true)` 会同步查询 `nvidia-smi`，只允许在后台线程（诊断页）调用，UI 线程不得使用。
- AI 工作流、摄像头/Windows 实时字幕与批量字幕的错误统一经资源键与 `UserErrorFormatter` 映射为本地化提示，不把 `exception.Message` / `LLM_ERROR` 等开发字符串直接展示给用户。ASR 模型加载失败由 `ModelLoadErrorClassifier` 区分内存压力（`MODEL_LOAD_OOM` → `ErrorAsrLoad`）与 GPU/驱动/运行库失败（`MODEL_LOAD_BACKEND` → `ErrorAsrLoadBackend`），原始详情保留在 `Logs\app.jsonl`。
- `AppLog` 写结构化 JSONL；空 `catch` 必须用 `AppLog.Swallow(exception)` 留痕。UI 异常 60 秒内前 3 次记录并恢复，超限记录致命日志交还系统。
- `ChildProcessJob` 将所有外部进程（ffmpeg、VoxNexus、诊断工具）绑定到 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` Job，应用退出/崩溃不遗留子进程。`SharedHttpClient` 提供进程级连接池与 DNS 刷新；需要自定义代理/证书时用独立 handler。

## 4. 修改时必须守住的约束

- **ASS 覆盖层不复用路径**：每次更新新文件，旧轨道先移除再添加；不要直接写 `%TEMP%` 根目录或覆盖正在被 mpv 加载的 ASS。
- **面板打开走 `ShowPanelForWorkspace`**：否则播放模式会被强制弹出侧栏。
- **seek/补齐不破坏覆盖统计**：任何取消、跳转、补缺口路径都要保证 `SubtitleCoverageMap` 与实际 cue 一致，最终结果归一化。
- **离线导入先完整校验后原子提交**：校验失败绝不覆盖已有模型/运行时。
- **设置迁移只追加、不修改旧步骤**：补对应测试；新增界面枚举文本需同步四语言 `Strings/*/Resources.resw` 并保持 XAML `x:Uid` 键一致。
- **不把长任务放回启动关键路径**：硬件探测、模型加载、日志诊断都不得同步阻塞窗口首帧。
- **模型会话受显存预算约束**：任何新建/切换 ASR 会话前先经 `RuntimeResourceGovernor.PlanAsrLoad` 规划；切换或关闭会话必须释放旧会话。

## 5. 测试与文档索引

- 测试按子系统分文件于 `tests/AIplayer.Tests/`（当前 461 项），覆盖设置迁移/回退/并发保存、恢复快照与过期媒体拒绝、字幕质量检查、翻译质量上下文/批次、CER 评测基线、诊断包路径脱敏、纯本地 Provider Factory 边界、模型完整性与 GGUF 校验、离线包选择导入、设备预设、ASR 分段/VAD/时间戳、翻译流水线与术语表、AI 工作流编排（开关状态同步、seek 重启、翻译/重译排队与原文快照校验）、字幕覆盖/归一化/导出、VoxNexus 协议与并发池、子进程 Job、VRAM 预算与 ASR 降级、Cohere 模型目录与旧 Qwen 配置迁移、性能遥测与导出、错误文案映射、四语言资源键一致性、XAML `x:Uid` 资源匹配以及未引用资源键检查等。涉及 Core 行为的改动必须补测试；改界面文案后先跑 `LocalizationTests`，孤立资源键或缺失的 `x:Uid` 会直接列出失败项。界面交互与设置分层改动另跑 `scripts/ui-smoke.ps1`。
- `README.md`：功能、使用、源码构建与许可说明。
- `CHANGELOG.md`：版本变更；`docs/PACKAGE_VERIFICATION.md`：当前发布包验证记录；`docs/PERFORMANCE.md`：实测性能；`docs/MODELS_AND_MEMORY.md`：模型清单与内存/显存；`THIRD_PARTY_NOTICES.md`：第三方许可、VoxNexus-MT 使用要求与源码获取；`licenses/`：第三方许可原文与声明（由 `package-portable.ps1` 复制进发布包）。