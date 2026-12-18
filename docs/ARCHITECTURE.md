# AIplayer 架构说明

本文档面向后续维护者，说明仓库分层、关键子系统与扩展点。

## 解决方案结构

```text
AIplayer.slnx
├─ AIplayer.Core        # net11.0 类库：无 WinUI 依赖的业务核心（可单元测试）
├─ AIplayer             # WinUI 3 桌面应用（net11.0-windows10.0.26100.0）
└─ tests/AIplayer.Tests # xUnit 测试（引用 AIplayer.Core）
```

- **AIplayer.Core** 通过 `InternalsVisibleTo` 向 `AIplayer` 与 `AIplayer.Tests` 暴露 internal 类型。
- **AIplayer** 只负责窗口、XAML、平台互操作（Win32/WinRT/Windows App SDK）与进程生命周期；核心逻辑应放入 Core。
- 依赖方向单向：`AIplayer → AIplayer.Core`，Core 不引用应用项目。

### Core 目录

| 目录 | 职责 |
|---|---|
| `Asr/` | ASR 模型定义与完整性校验（`ModelIntegrity`）、`AsrWorkerClient`、安装与下载（`AsrInstallationService`）、离线资源包导入（`OfflinePackService` + 嵌入的 `DependencyManifest`）、音频解码与 VAD 切块（`AsrAudioDecoder` / `SpeechActivityChunker`）、分段/时间戳/实时字幕算法 |
| `Llm/` | 本地翻译与 LLM Provider（VoxNexus、OpenAI 兼容、Google/Gemini）、完整句/上下文翻译单元规划与术语表（`SubtitleTranslationUnitPlanner`）、翻译语言与队列 |
| `Hardware/` | `HardwareProfile` 与 `DevicePresetService`：按显存/CPU 推荐 ASR、对齐器与翻译加速档位，保留用户手动选择 |
| `Subtitle/` | 字幕文档模型、SRT/VTT/ASS 读写、编辑命令、文本流处理 |
| `Timeline/`、`History/` | 时间轴布局与撤销/重做栈 |
| `Media/`、`Network/` | 媒体元数据、远程媒体下载（`RemoteMediaDownloadService`）、共享 HTTP 客户端（`SharedHttpClient`）、WebDAV |
| `Settings/` | `AppSettings` 模型、`SettingsService` 持久化、`SettingsMigrations` 版本迁移 |
| `Capture/` | OCR 文本后处理/图像预处理/剪贴板格式化、滚动截图拼接算法（`ScrollingCaptureStitcher`） |
| `Diagnostics/` | `AppLog` 结构化日志与空异常记录（`AppLog.Swallow`）、`ChildProcessJob` 子进程 Job Object 绑定、启动/推理指标 |

### 应用目录（AIplayer）

| 路径 | 职责 |
|---|---|
| `App.xaml.cs` | 应用入口、全局未处理异常策略（60 秒内最多恢复 3 次，超限转为致命） |
| `MainWindow.xaml.cs` | 主窗口字段、构造与初始化、窗口生命周期（拆分自原 1200+ 行大类） |
| `MainWindow.Interactions.cs` | 主窗口 XAML 事件处理器（播放/字幕编辑/面板/AI 操作/设置/字幕覆盖层与音频字幕刷新） |
| `Asr/AiWorkflowController.cs` | AI 流水线编排与命令入口 |
| `Asr/AiWorkflowController.Translation.cs` | 实时/批量翻译、字幕 UI 分发与摘要执行 |
| `Asr/AiWorkflowController.Helpers.cs` | 进度/重试/模型进度/状态格式化与重试请求模型 |
| `Playback/MpvPlaybackEngine*.cs` | libmpv 封装：主文件（初始化/属性/生命周期）、`Events`（事件循环与分发）、`Seeking`（Seek/音量）、`Subtitles`（字幕轨选择与外挂字幕）、`Filters`（RTX VSR 等滤镜） |
| `Views/*.xaml.cs` | 独立窗口；较大的窗口按职责拆为 `*.Dictation.cs`、`*.Gemini.cs`、`*.Translation.cs`、`*.Actions.cs` 等 partial 文件 |
| `Diagnostics/DiagnosticsService.cs` | 诊断（ffmpeg/ffprobe 等外部工具） |
| `Diagnostics/HardwareCapabilityService.cs` | 优先用 `nvidia-smi` 读取 NVIDIA 显卡与真实显存（WMI 32 位显存字段不可靠），注册表 `qwMemorySize` 作为回退；启动时写入设备预设 |

### 大类拆分约定

拆分统一使用 `partial class` + `X.<职责>.cs` 文件命名，命名空间与 using 与主文件一致；同类型私有成员可跨 partial 文件访问。新增功能时优先放入对应职责文件，避免单个文件再次膨胀。

## 设置与迁移

- `AppSettings.SchemaVersion` 为当前 schema 版本。
- `SettingsMigrations` 是按目标版本排序的幂等步骤数组；`SettingsService.Normalize` 先补全 null 子对象，再执行所有待应用步骤，最后做当前版本的默认值/夹取。
- 新增 schema 版本：追加一个 `Step(目标版本, 迁移方法)` 并在 `SettingsMigrationsTests` 中补充对应测试。
- Schema 12（2.4.0）：新增 `DevicePreset`（Applied / AsrManuallySet / TranslationManuallySet 与硬件快照）。旧配置若保持旧默认值，启动时按硬件应用推荐；已自定义的 ASR（模型/设备/精度）或翻译加速则标记为手动并保留。
- Schema 13（2.6.0）：`MigrateToVersion13CompactPlayerLayout` 对旧配置一次性应用紧凑播放布局（隐藏右侧栏与底部时间线、显示状态条、右栏宽度重置为 360）；新配置默认即使用该布局。

## 识别、翻译与设备预设（2.4.0）

- **VAD 切块**：`SpeechActivityChunker` 在 16 kHz 单声道 float PCM 上按 20 ms 帧做自适应噪声底能量 + 过零率 VAD；约 360 ms 静音结束后切段，并在停顿中点切窗；首窗最多 5 s，后续默认 30 s，连续语音在最后 1.5 s 内选择最低能量帧切分；窗口完整覆盖输入样本，绝对采样偏移连续。静音块保留时间轴但 `HasSpeech=false`，`AsrWorkerClient` 跳过静音块不再调用 ASR。
- **断句**：`AsrSubtitleSegmenter` 在字符数/时长硬上限触发时优先在最近子句标点（逗号/分号/冒号等）切分，避免词中截断。
- **翻译流水线**：默认 `VoxNexus`；`LlmService` 对 VoxNexus 与 TranslationModel 路径先通过 `SubtitleTranslationUnitPlanner` 合并完整句（最多 12 cue / 280 字符 / 2.5 s 间隔 / 2 句上下文），翻译后按目标句边界或原文长度权重拆分回原 cue；`TranslationGlossary` 用 `[[T0]]` 占位保护术语并在译后容错还原。LLM JSON 路径保持动态批次与上下文，并同样保护术语占位；术语表为空时请求载荷不变。
- **模型与预设**：ASR 支持 Qwen3-ASR 1.7B、Qwen3-ASR 0.6B（`Qwen3-ASR-0.6B-Q4_K_M.gguf`，需要 Q8_0 对齐器）与 Parakeet TDT 0.6B v3；翻译默认 VoxNexus，可选 Hy-MT3 / llama.cpp 等本地 OpenAI 兼容服务。≥12 GB NVIDIA 预设 1.7B CUDA + VoxNexus GPU；8 GB NVIDIA 预设 0.6B CUDA + VoxNexus CPU（避免与对齐器/播放器争显存）；CPU/无 CUDA 预设 0.6B + VoxNexus CPU。推荐模型文件缺失时回退到已安装的可用模型，避免首次导入旧资源包后无法启动字幕。

## 完整字幕覆盖、自动补齐与导出（2.5.0）

- **覆盖与缺口**：`SubtitleCoverageMap` 在 `[Start, End)` 半开区间上维护已完成转写范围；`GetCoveredRanges / GetMissingRanges / CoversAll` 按媒体时长裁剪，并把现有 cue 区间并入覆盖，使手动补句或已生成句子不会形成假缺口，同时作为“全片完整”的统一判定依据。
- **缺口自动补齐**：`AiWorkflowController` 在一次非 Gemini Live 的字幕/翻译流水线正常完成后，若仍存在缺失区间且字幕生成开启、未被用户取消，则 350 ms 后从最早缺口启动有界补齐。`IAsrEngine.TranscribeFileAsync(..., endMicroseconds)` 与 `AsrAudioDecoder` 将结束时间转成 FFmpeg `-t`，只解码 `[start, end)` 并回填对应绝对时间戳；完成后写入该区间覆盖并继续检查下一个缺口。拖动到未覆盖位置会取消当前任务并优先处理新位置，拖动到已覆盖位置不会打断后台补齐；用户取消会抑制等待中的补齐，同一缺口连续无进展时停止重试并提示可通过「重试 AI 操作」继续补齐。
- **时间轴归一化**：生成/补齐结束及导出前由 `SubtitleTrackNormalizer` 排序并去重：相同文本且重叠的识别片段合并（保留更早起点、更长结尾，并回收重复片段的译文），高度重叠或完全被包含的不同文本片段丢弃，不同文本仅裁掉边界重叠；空 cue 与非法时间被移除。导出使用归一化副本，不改变编辑中的活动字幕对象。
- **界面入口**：主窗口字幕面板在完整字幕就绪后显示导出提示条，文件菜单启用「导出完整 SRT…」，状态栏提示可导出；导出仍遵循当前字幕显示模式（原文/译文/双语），只输出 `.srt`。

## 离线资源包选择性导入、界面重做（2.6.0）

- **资源包内容**：v1.1.0 资源包包含 5 个模型与完整 `asr-worker` 运行时；`OfflinePackService.ImportAsync(packPath, selectedPaths, progress, ct)` 始终安装全部 runtime 文件，只校验/解压/提交选中的模型文件。空白选择抛 `NO_FILES_SELECTED`，包含未知路径抛 `INVALID_SELECTION`；v1.0.0 旧包允许缺 `asr-worker/models/` 下的模型，但 runtime 文件必须齐全且所有提交文件精确匹配 `pack.json` 与钉定清单（`MANIFEST_MISMATCH`）。
- **导入对话框与模型联动**：`OfflinePackSelectionDialog` 展示各模型的「本机推荐 / 已安装 / 将安装 / 当前未包含」状态。勾选 Qwen3-ASR 1.7B 或 0.6B 时自动选中并锁定 Qwen3 ForcedAligner 0.6B Q8_0；取消全部 Qwen3 后对齐器解锁并取消勾选；Parakeet 不依赖对齐器。主按钮实时显示将安装的文件数；导入后若当前 ASR 模型缺失，自动切换到已导入的可用模型（优先本机推荐）。
- **播放界面布局**：`MainWindow.xaml` 采用 mpv 风格：标题栏/菜单栏 `Auto` 行高（全屏隐藏 chrome 后可完全收起），视频区全出血无边框，右侧栏与时间线默认隐藏，状态条为透明细条，底部播放条 docked 到窗口底部。`NativeVideoHost` 初始 `_mediaVisible=false`，打开非本地音频媒体时才显示，`AudioPresentationController.Reset()` 会重新隐藏宿主，确保空闲 XAML 空状态与根 Grid 的拖放接收可用。
- **设置页信息架构**：8 个独立分区（常规、播放、字幕、语音识别、翻译、截图、网络、关联），每页包含卡片标题、说明与统一行布局；`LocalizedEnumConverter` 将枚举值与字幕位置映射到四语言资源键，供 `ItemTemplate` 与下拉选择框使用；ASR 模型说明按 `AsrModelChoice` 读取本地化文案。

## 工作区双模式与字幕覆盖层（2.7.0）

- **双模式状态**：`AppSettings.WindowLayout.WorkspaceMode`（`Player` / `SubtitleEdit`，默认 `Player`），schema 14 迁移在旧配置右侧栏或时间线可见时推断为 `SubtitleEdit`。`MainWindow.Interactions.cs` 的 `SetWorkspaceMode` 每次切换立即保存设置，并同步右上分段按钮、「视图」菜单勾选与 tooltip；`IAiWorkflowHost` 与 `MediaNavigationHost` 的面板打开统一走 `ShowPanelForWorkspace`，播放模式只切换页签、不弹出面板。
- **字幕覆盖层写入**：`SubtitleOverlayController` 每次内容变化生成新的 `AIplayer-{pid}-{guid}-{seq}.ass` 写入独立文件；`MpvPlaybackEngine.UpdateEditorSubtitle` 在新旧路径不同时先 `sub-remove` 旧编辑器轨道再 `sub-add` 新轨道，旧文件由 `ScheduleOverlayCleanup` 重试删除。写入目录由 `ResolveOverlayDirectory` 按 `程序目录\Cache` → `LocalAppData\AIplayer\Cache` → `%TEMP%\AIplayer` 探测回退（避开安全软件拦截桌面程序写用户 Temp），启动时清理已退出进程遗留的覆盖层文件。
- **菜单文案**：顶级菜单 `文件 / 播放 / 字幕 / 转写 / 视图 / 工具 / 设置 / 帮助`，A-B 操作收进 `AbRepeatMenu` 子菜单，`PlayerModeMenuItem` / `SubtitleEditModeMenuItem` 与分段按钮保持双向勾选同步。

## 启动路径与硬件探测（2.6.1）

- **启动关键路径**：`App` 构造函数中同步调用 `SettingsService.Load()` 一次完成主题/语言/全部设置读取；`OnLaunched` 直接创建 `MainWindow`，不再等待硬件探测。`MainWindow` 以 cloak 状态创建并等首帧渲染后 `SetWindowCloak(false)` 显示，同时通过 `IAiWorkflowHost.StartupPreparation` 把后台设备预设任务交给 AI 流水线；`RunPipelineAsync` 在读取 ASR/翻译配置前等待该任务完成。首次 AI 流水线启动前的用户手动设置在 `SettingsWindow` 保存时仍按原逻辑覆盖预设。
- **硬件探测**：`HardwareCapabilityService.DetectCore` 先读 `HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}` 显示适配器注册表（`HardwareInformation.qwMemorySize` 的 64 位显存）；仅当 NVIDIA 适配器显存未知或注册表缺少 NVIDIA 条目且 `ThreadBudget.CudaAvailable` 为真时才调用 `nvidia-smi`，并采用异步读取 + 800 ms 硬超时查杀，防止驱动卡顿拖慢启动。
- **设置序列化**：`SettingsJsonContext`（`JsonSourceGenerationOptions` + `UseStringEnumConverter`）提供 `AppSettings` 的编译期 JSON 元数据，`SettingsService.Load / LoadAsync / SaveAsync` 共用该上下文。
- **打包裁剪**：`package-portable.ps1` 发布后移除 `*.pdb` 及不属于 `en-us / zh-CN / zh-TW / ja-JP / ko-KR` 的框架语言 MUI 目录（2.6.1 lite 包 358 个文件、9 个顶层目录）。
- **启动测量**：`StartupProfiler` 仅在内存中记录各里程碑，首帧完成后写一条 `STARTUP_UI_TIMING` 日志到 `Logs/app.jsonl`（包含 `settings`、`App XAML`、`localization apply`、`MainWindow through XAML`、`XAML InitializeComponent`、`window activation -> first UI frame` 等阶段与里程碑），不把诊断文件 I/O 放到启动关键路径。

## 外部依赖与完整性

- `global.json` 锁定 .NET SDK 11.0.100（`rollForward: latestFeature`，不允许预览版）。
- `dependencies.json`（schemaVersion 1）是随包二进制与模型的单一清单：每个条目的相对路径、字节数、SHA-256，以及模型/压缩包的下载 URL。
- `scripts/fetch-deps.ps1`：从本地目录拷贝或按清单下载并解压运行时/模型，最后调用 `verify-deps.ps1`。
- `scripts/verify-deps.ps1`：按 `dependencies.json` 校验字节数与 SHA-256（`-AllowMissing` 用于仓库根目录检查，缺失只报告不失败；`-ExcludeAsrWorker` 用于校验不含 `asr-worker` 的 lite 包）。
- `scripts/package-portable.ps1`：版本号从 `AIplayer/Package.appxmanifest` 读取（`-Version` 不一致即失败），打包前校验输出目录、复制清单与文档，zip 后生成 `.sha256`；`-SkipWorker` 生成不含 `asr-worker` 的 `...-portable-win-x64-lite.zip` 程序包。
- `scripts/package-resource-pack.ps1`：校验 `asr-worker` 源文件与 `dependencies.json` 一致后，生成根目录含 `pack.json`（`schemaVersion=1`、`kind="asr-worker"`、`version`、`createdAt`、`files[].path/bytes/sha256`）的离线资源包 `dist/AIplayer-resource-pack-v<PackVersion>-win-x64.zip` 及 `.sha256`。
- `AIplayer.Core` 通过 `EmbeddedResource` 嵌入 `dependencies.json`（`DependencyManifest`）；`OfflinePackService` 读取离线资源包 `pack.json` 并与钉定清单逐项比对，解压到 `WorkerDirectory\.offline-import-<guid>` 边写边算 SHA-256，全部通过后 `File.Move(overwrite:true)` 原子提交，异常统一为 `OfflinePackException{Code}`（`INVALID_PACK` / `UNSUPPORTED_PACK` / `MANIFEST_MISMATCH` / `NO_FILES_SELECTED` / `INVALID_SELECTION` / `INSUFFICIENT_SPACE` / `EXTRACT_FAILED` / `INSTALL_FAILED`）。
- 应用内模型下载（`AsrInstallationService.DownloadModelAsync`）使用 `ModelIntegrity` 的钉定大小与 SHA-256：支持 HTTP Range 断点续传（`.download` 临时文件），下载完成后先校验 SHA-256 再跑 GGUF 校验器，通过后才落盘；已存在但哈希不符的模型会被删除重下。

## 进程与网络资源

- `ChildProcessJob` 把 ffmpeg、VoxNexus CLI、诊断工具等子进程绑定到带 `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` 的 Job Object；应用退出或崩溃时由系统终止全部子进程。
- `SharedHttpClient` 提供进程级共享 `SocketsHttpHandler`（连接池、DNS 刷新、自动解压）；需要自定义代理或证书回调的客户端仍使用独立 handler。

## 日志与异常策略

- `AppLog` 写结构化日志到 `%LOCALAPPDATA%\AIplayer\Logs`；`AppLog.Swallow` 记录被吞掉的异常（debug 级，category `swallowed`），避免静默空 `catch`。
- WinUI 未处理异常：60 秒窗口内前 3 次记录 `UNHANDLED_XAML_RECOVERED` 并继续运行，超过阈值写 `UNHANDLED_XAML_FATAL` 并交还系统终止。

## 构建与质量门禁

- `Directory.Build.props`：统一 `LangVersion=latest`、`Nullable=enable`、`Deterministic=true`、.NET Analyzers（`latest-recommended`）；CI 下启用 `ContinuousIntegrationBuild`。
- `.editorconfig`：代码风格与 analyzer 严重级别；暂不阻塞的规则降为 suggestion 并集中列在文件尾部。
- `.github/workflows/ci.yml`：Windows runner 上 `restore → build -warnaserror → test`。
- 本地因执行环境限制无法运行 `dotnet test` 时，可通过反射加载测试程序集的自定义 runner 执行同一批测试。

## 测试布局

- `tests/AIplayer.Tests` 按子系统分文件；新增行为需附带测试。
- 现有覆盖：设置迁移/并发保存、模型完整性、子进程 Job 绑定、共享 HttpClient、GGUF 校验、ASR 设备与线程预算、RTF/吞吐指标、VoxNexus 协议/复用/恢复/并发池、字幕分段与同步、翻译语言、WebDAV 证书、四语言资源键一致等。

## 文档

- `README.md`：用户功能、绿色版结构与源码构建说明。
- `CHANGELOG.md`：版本变更记录。
- `docs/PERFORMANCE.md`：实测性能数据。
- `docs/PACKAGE_VERIFICATION.md`：绿色包验证记录。
- `THIRD_PARTY_NOTICES.md`：第三方组件/模型许可与 GPL 源码获取说明。