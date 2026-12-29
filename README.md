# AIplayer

![AIplayer](screenshot.png)

**AIplayer** 是一个本地优先（local-first）的 Windows AI 影音播放器与字幕工作站：基于 WinUI 3 / .NET 11、libmpv、FFmpeg 与 CrispASR 原生运行时构建。全部语音识别与字幕翻译都可以在本机离线完成，不依赖任何云端 API。

- 开发者 / 维护者：**略懂的大龙猫**
- 移植自：AIMediaWorker（原作者 kirinonakar，原项目 GPL-2.0-or-later）
- 许可证：MITNC-1.0（MIT + NO CLAUDE License，source-available，见 [LICENSE](LICENSE)）

## 功能概览

### 播放与媒体库
- 支持本地文件、HTTP/HTTPS 直链、HLS/DASH、WebDAV 媒体；文件选择、拖放、播放列表、最近记录、收藏夹、资源管理器浏览。
- libmpv `gpu-next` 渲染（D3D11）、硬件解码（`auto-safe`）、HDR 输出、RTX Video Super Resolution、A-B 循环、逐帧、截图、音量/倍速记忆。
- SRT / WebVTT / ASS / SAMI 字幕导入、时间轴编辑、字幕样式设置与**仅显示用字幕同步偏移**（±3000 ms，不改写字幕时间戳）。

### 本地 AI 能力
- **语音识别**：提供两种可自由选择导入的完整离线方案——**Cohere Transcribe 2.0 2B + Parakeet** 或 **Qwen3-ASR 1.7B + Parakeet**。Cohere 2B（CrispASR `cohere_v2`，14 种语言，自带词级时间戳）为≥8 GB 显存 NVIDIA 显卡的默认预设；Qwen3-ASR 1.7B（30 种语言与中文方言，段级时间戳并自动切句）适合需要更广语种/中文方言的场景；两者都不需要独立对齐模型，且均内置 `Parakeet TDT 0.6B v3 Q4_K_M`（25 种欧洲语言，原生词级时间戳）作为欧洲语言回退。已停用 Qwen3-ASR 0.6B 与 Cohere Nano。
- **翻译**：默认 `VoxNexus-MT-0.6B Q4_0` 专用离线翻译模型（33 种语言，常驻 CLI worker，按语言对复用，空闲自动回收）；也支持通过本机 llama.cpp / vLLM / SGLang 接入 Hy-MT3-1.8B Q4 等专用翻译模型，或本地通用 LLM。翻译目标语言可在设置页或播放条翻译开关旁直接切换；已有字幕（识别结果或导入字幕）支持批量翻译，切换语种后自动全量重译，也可从「转写 → 翻译现有字幕」手动触发。
- **实时字幕与同声翻译**：Windows 实时字幕、摄像头实时字幕、播放中实时字幕；支持语音活动检测（VAD）和自适应解码节流。
- **批量字幕 / OCR / 摘要**：批量生成并翻译字幕；VLM OCR 与字幕摘要需在设置中配置本地通用 LLM 服务（VoxNexus 为专用翻译模型，不承担这些任务）。
- **首次引导与自动识别**：启动时预检离线资源缺失并弹出首次使用引导，可直接跳到“设置 → 语音”导入资源包；`Auto` 或已开转写开关时在字幕发现完成/开始播放时自动启动识别，暂停恢复或同一文件重开不漏触发；识别中每 2 秒写入恢复快照，异常退出后重新打开可恢复并续跑剩余片段。
- **翻译质量与校对**：翻译质量支持 `快速 / 均衡 / 高质量`（控制上下文句数与批大小）；「字幕 → 检查字幕质量…」可汇总缺译文、时间轴异常、重叠、语速过快与超长行；双语字幕支持原文/译文/双语显示及双语 SRT/ASS 导出。
- **脱敏诊断与评测**：诊断导出包含 `summary.json`、性能指标与路径脱敏日志，不打包设置/密钥/媒体；仓库内置 CER + 时间戳 MAE 基线样本与 `scripts/evaluate-quality.ps1`。
- **纯本地策略**：设置页和 `LlmProviderFactory` 只接受本地 Provider（VoxNexus / Hy-MT3 / Unsloth Desktop / llama.cpp / Ollama / LM Studio），云 Provider 名称会在工厂层被直接拒绝；旧配置中的 Google / OllamaCloud / OpenCodeGo / OpenCodeZen 等云端 Provider 在加载时迁移为 VoxNexus，已移除的 Gemini Live 字段在加载时忽略、保存时丢弃。

### 硬件加速与性能
- CrispASR 使用 Windows CUDA 运行时：`Auto` 仅在检测到 CUDA 可用时启用 GPU，打开失败时透明回退 CPU；`Cuda` 保持严格，`Cpu` 强制 CPU。
- VoxNexus 使用 `--n-gpu-layers -1` 启用 GPU（需 CUDA 版 CLI）；当前绿色包内置 CPU 版 CLI，应用按运行时目录是否存在 `ggml-cuda*.dll` 识别 GPU 后端，随包环境预设与设置摘要如实显示 CPU，`Auto`/显式 `GPU` 启动失败都会回退 CPU。
- `ThreadBudget` 统一协调 ASR 与翻译线程，为 mpv 解码/渲染和 UI 保留 CPU 余量。
- `InferenceMetrics` 以 EWMA 统计 ASR 延迟、RTF（实时因子）、翻译字符/秒，并驱动自适应实时解码间隔（600 ms / 1.2 s 起步，上限 3 s）。
- `RuntimeResourceGovernor` 在模型加载前按可用显存做预算：可用显存不足（Cohere 2B 需约 3.8 GB、Qwen3-ASR 1.7B 约 5.2 GB、Parakeet 约 1.5 GB，另加 512 MB 余量）时自动把 ASR 降到 CPU，并记录原因；各模型均自包含，不再有独立对齐器进程或模型。
- 播放器底部的 AI 状态条实时显示当前 ASR / 翻译后端、RTF 与 cps，点击可打开语音识别设置。
- 性能遥测异步写入 `Logs/performance.jsonl`（后台队列落盘，按 5 MiB 轮转，可在设置「诊断」层查看摘要、开关记录或导出）；模型与设备不变时可直接对照历史 RTF/延迟。
- 实测数据（RTF、显存/内存占用、推荐配置）见 [`docs/PERFORMANCE.md`](docs/PERFORMANCE.md)；当前模型清单、量化格式、文件大小与分场景内存/显存估算见 [`docs/MODELS_AND_MEMORY.md`](docs/MODELS_AND_MEMORY.md)；本次绿色包的完整验证记录见 [`docs/PACKAGE_VERIFICATION.md`](docs/PACKAGE_VERIFICATION.md)。

| 本机示例（i7-14650HX + Tesla T10 16 GB） | 结果 |
|---|---:|
| Parakeet Q4 / CUDA | 44 s 音频 0.40 s，RTF ≈ 0.009（≈109× 实时） |
| Cohere Transcribe 2.0 2B Q4_K / CUDA（实测） | 29.3 s 音频 0.75 s，RTF ≈ 0.026（≈39× 实时） |
| Qwen3-ASR 1.7B Q4_K_M / CUDA（实测） | 29.3 s 音频 1.24 s，RTF ≈ 0.042（≈24× 实时），段级时间戳 |
| VoxNexus 0.6B Q4 / CPU（4 线程） | 普通字幕句 0.1–0.3 s/句，~100 tokens/s |

### 界面（双模式播放 / 字幕编辑）
- **双模式**：右上角分段按钮在「播放模式」与「字幕编辑」之间切换，也可从「视图」菜单切换；选择自动保存。播放模式收起侧栏与时间线，只保留全宽视频和贴底播放条；字幕编辑模式展开右侧字幕列表与底部时间线，用于逐句校对、增删与翻译对照。
- **译文与拆分合并**：修改原文后旧译文自动失效；翻译开启或原本有译文时失焦即自动重译（连续编辑会排队去重），卡片上的「重新翻译」按钮可手动重试，撤销可同时恢复原文与旧译文。拆分按播放头位置在标点 / 空白处自然切分，合并支持多选连续字幕并按语言处理连接空格；二者都会清除失效译文并支持撤销恢复。
- **快捷字幕编辑（剪映式操作）**：字幕卡片用 `mm:ss.fff → mm:ss.fff` 双时间码显示并可直接输入（支持时间码、纯秒数），回车提交、Esc 撤销；在列表中按 `Enter` 进入当前句、编辑中按 `Enter` 确认并跳到下一句，双击列表空白处或时间线字幕块也可编辑，`↑` / `↓` 切换上下句。
- **时间线与字幕轴**：工具栏提供「编辑」「拆分」「合并」「起点=播放头」「终点=播放头」「±0.1 秒」「循环本句」与缩放 / 适应；点击或拖动时间尺 / 空白轨道可连续擦洗播放头，拖动字幕块移动、拖动左右边缘裁剪，带手型 / 裁剪光标、边界手柄与吸附参考线。字幕轴支持单击选择、`Ctrl`/`Shift` 多选与右键菜单（编辑 / 拆分 / 合并 / 循环 / 删除 / 全选），多选后可整体拖动并一步撤销；缩放滑杆与百分比（1%–2000%）可缩小显示更多字幕或放大精细定位。单句循环按所选字幕起止时间循环播放，修改时间会实时同步。
- **主窗口**：参考 mpv 的克制布局——紧凑自定义标题栏（图标、`AIplayer`、媒体名、`by 略懂的大龙猫`）、36 DIP 标题栏 + 32 DIP 菜单栏、全出血无圆角视频区与细圆环空状态；空闲时原生视频窗口隐藏，空状态与文件拖放正常显示。
- **播放条**：贴底 docked 布局，顶部 1px 发丝线；时间与进度共用一行，控制按钮 34×32 圆角，播放键 38×34；音量、倍速、全屏等常用操作单行排开；识别 / 翻译开关直接显示「关 / 开 / 识别中 / 翻译中」状态点，与「转写」菜单勾选双向同步。
- **菜单栏**：文件 / 播放 / 字幕 / 转写 / 视图 / 工具 / 设置 / 帮助；A-B 循环收进子菜单，转写操作按生成 → 翻译 → 摘要 → 批量 → 重试 → 取消排列，去掉机械的 AI 术语与冗长提示。
- **状态条**：透明细条，左侧状态文本、右侧音轨/字幕轨下拉与紧凑遥测（RTF / ASR / MT）。
- **设置页**：8 个独立分区（常规 / 播放 / 字幕 / 语音识别 / 翻译 / 截图 / 网络 / 关联），每页带说明与卡片分组；枚举下拉选项、ASR 模型说明与高级折叠区全部本地化（中/英/日/韩）；术语表、硬件推荐配置与离线包模型勾选导入集中在对应分区。
- **关于对话框（关于 / 开源鸣谢两页）**：「关于」页展示软件名称、版本、作者 **略懂的大龙猫**、开源地址 <https://github.com/94486/AIplayer> 与协议 **MITNC-1.0**；「开源鸣谢」页只列出引入的其它开源模块名称与许可协议（含必需的 “Powered by VoxNexus” 署名与 Gemma 声明）；完整许可义务见 `THIRD_PARTY_NOTICES.md`、`licenses/`。
- **高 DPI 适配**：初始窗口与设置窗口按显示器 DPI 缩放，在 150%–300% 缩放的屏幕上保持完整可用。
- **应用图标**：靛蓝→紫→青渐变圆角方块 + 播放/声波/星芒图形，同步生成全部 Windows 磁贴、启动画面与 `.ico`。

## 绿色版结构（portable / green）

发布包解压即用，无需安装，不写注册表（文件关联需在设置中手动登记）。提供两种分发方式：

- **完整绿色包**（`AIplayer-<版本>-portable-win-x64.zip`）：已包含 `asr-worker/`，解压即用。
- **分包下载**：由**程序包**（`AIplayer-<版本>-portable-win-x64-lite.zip`，不含 `asr-worker`，约 135 MB）与**两份二选一的离线资源包**组成：`AIplayer-resource-pack-cohere-2b-v2.0.0-win-x64.zip`（CrispASR v0.8.61 CUDA 运行时、Cohere 2B、Parakeet、VoxNexus、FFmpeg）或 `AIplayer-resource-pack-qwen3-1.7b-v2.0.0-win-x64.zip`（同运行时，主 ASR 换成 Qwen3-ASR 1.7B）；每份都开箱即用，可按需任选其一导入，之后也可再导入另一份以切换/保留双主模型。
  1. 先解压程序包，再在设置页「语音识别」→ **导入离线资源包…** 选择任一份资源包 zip。
  2. 在模型选择对话框中确认模型（Cohere 2B / Qwen3-ASR 1.7B / Parakeet / VoxNexus）；包内没有的主模型会标为“缺失”，只勾选包内实际文件，运行时文件始终完整安装。
  3. 程序按 `pack.json` 与 `dependencies.json` 钉定的字节数和 SHA-256 逐文件校验，全部通过后才替换旧文件。资源包 `v2.0.0` 与 3.5.x 的 CrispASR v0.8.61 配套；旧 v1.2.0（Qwen3 0.6B/1.7B 混装）资源包不适用于 3.5.x。
  4. 资源包结构为 zip 根目录的 `pack.json` + `asr-worker/...`：两份资源包 `kind="asr-worker"` 均由 `scripts/package-resource-pack.ps1 -Variant cohere|qwen3` 生成，`pack.json` 中的 `variant` 标明主模型。

完整绿色包 / 导入离线资源包后的目录结构：

```text
AIplayer/
├─ AIplayer.exe
├─ Assets/                          # 图标、播放与面板 SVG、启动画面
├─ asr-worker/
│  ├─ crispasr/                     # CrispASR v0.8.61 + CUDA / ggml 运行时 DLL
│  ├─ ffmpeg/                       # ffmpeg.exe / ffprobe.exe
│  ├─ voxnexus/                     # voxnexus-mt-cli.exe + DLL（CPU 版）
│  └─ models/
│     ├─ cohere-transcribe-2-q4_k.gguf           # Cohere 包主 ASR，Cohere 2B（~1.25 GB）
│     ├─ Qwen3-ASR-1.7B-Q4_K_M.gguf              # Qwen 包主 ASR，Qwen3-ASR 1.7B（~1.61 GB），按包二选一
│     ├─ parakeet-tdt-0.6b-v3-Q4_K_M.gguf        # 两包均内置的欧洲语言回退（~418 MB）
│     └─ VoxNexus-MT-0.6B-Q4_0.gguf              # 默认翻译（~363 MB）
├─ docs/PERFORMANCE.md, docs/PACKAGE_VERIFICATION.md
├─ licenses/                        # 第三方许可原文与声明（VoxNexus-MT、Apache-2.0、FFmpeg、Parakeet 等）
├─ LICENSE                          # MITNC-1.0（MIT + NO CLAUDE License）
├─ THIRD_PARTY_NOTICES.md           # 第三方组件与模型许可/来源
└─ README.md
```

使用说明：
1. 解压到任意目录，双击 `AIplayer.exe`。首次启动按显卡自动预设 ASR 与翻译（导入资源包后启用），可在设置页「语音识别」与「翻译」中手动切换任意引擎、模型或加速设备；设置页「硬件与推荐配置」会标明当前与本机推荐一致还是自定义，手动修改重启后保留，「应用推荐配置」可恢复推荐并清除手动覆盖。
2. 用户设置保存在绿色包程序目录的 `settings.json`（若程序目录不可写则回退到 `%LOCALAPPDATA%\AIplayer\settings.json`，删除即可恢复默认）；日志在程序目录 `Logs`（不可写时回退到 `%LOCALAPPDATA%\AIplayer\Logs`）。旧版放在 `%LOCALAPPDATA%\AIplayer\settings.json` 的设置会被自动读取并在下次保存时迁移。程序目录内的运行时/模型路径以相对路径保存，`settings.json` 不含 `CrispAsrRuntimeDirectory` 等派生绝对路径；拷贝到其他目录/设备后失效绝对路径会自动回退，硬件变化自动重套预设，缺失所选模型时自动回退到已安装可用模型。
3. 升级绿色版：先退出程序，再用新版本压缩包覆盖解压到旧目录（保留原 `asr-worker/`、`settings.json`、`recent.json`、`Logs/`、`Cache/`），模型与用户设置无需重新导入；`scripts/package-portable.ps1` 的便携目录覆盖升级同样保留这些数据。
4. 若移动/改名了 `asr-worker`，在设置页指定 `asr-worker 文件夹`、`CrispASR 运行时目录`、`VoxNexus 运行目录` 即可；模型路径会自动解析到 `<asr-worker>\models`。
5. 包内 `voxnexus` 为官方仓库源码（v0.1.3）的 Windows **CPU** 构建；需要 GPU 推理时按 [`docs/PERFORMANCE.md`](docs/PERFORMANCE.md) 的 CUDA 构建命令自行编译并替换 `asr-worker\voxnexus`。
6. `asr-worker\ffmpeg` 内为 Gyan.dev FFmpeg full_build（`2024-04-04-git-478d97f303`，`--enable-gpl --enable-version3`，GPLv3 构建）；若希望使用系统 FFmpeg，可删除 `asr-worker\ffmpeg` 并将 `ffmpeg.exe` 加入 `PATH`。

## 隐私与数据
- 纯本地模式不会上传媒体、音频或字幕；网络访问仅发生在用户主动打开的媒体/WebDAV 地址，以及设置页「安装」按钮下载运行时与模型时。
- VoxNexus、Cohere Transcribe 2.0、Qwen3-ASR 1.7B、Parakeet、CrispASR 等模型/运行时的许可与署名见 `THIRD_PARTY_NOTICES.md` 与 `licenses/` 目录；应用内「开源鸣谢」页只展示其它开源模块名称与许可协议（含必需的 VoxNexus 署名与 Gemma 声明）。

## 从源码构建

要求：Windows 10 1809+ / Windows 11 x64、.NET 11 SDK（由仓库根 `global.json` 锁定为 11.0.100，`rollForward: latestFeature`）、Windows App SDK 2.6.5（NuGet 还原）、`Libs\mpv-2.dll`（来自 [shinchiro 的 libmpv dev 构建](https://github.com/shinchiro/mpv-winbuild-cmake/releases)，重命名为 `mpv-2.dll`，大小与 SHA-256 见 `dependencies.json`）。

```powershell
# 1. 还原与构建（Directory.Build.props + .editorconfig 统一分析器与代码风格）
dotnet restore AIplayer.slnx
dotnet build AIplayer.slnx -c Debug -warnaserror

# 2. 运行单元测试（优先 dotnet test，受限环境自动回退进程内 runner）
pwsh .\scripts\test.ps1

# 3. UI 自动化冒烟（先构建 Debug；使用临时设置/日志目录，不触碰真实数据）
pwsh .\scripts\ui-smoke.ps1

# 4. 准备运行时与模型（二选一：从已有目录拷贝，或按 dependencies.json 下载）
.\scripts\fetch-deps.ps1 -FromDirectory D:\path\to\asr-worker-parent
# .\scripts\fetch-deps.ps1 -Download

# 5. 校验依赖完整性（字节数 + SHA-256）
.\scripts\verify-deps.ps1 -RootDirectory <包含 asr-worker 与 mpv-2.dll 的目录>

# 6. 发布并打包完整绿色版（版本号从 Package.appxmanifest 读取，zip 旁生成 .sha256）
#    zip 始终从干净暂存目录全新打包；dist 中的便携目录默认采用覆盖升级（自动沿用上一版本目录，只覆盖程序/文档，
#    保留 asr-worker、settings.json、recent.json、Logs、Cache；需要全新目录时加 -FreshFolder）
.\scripts\package-portable.ps1 -WorkerDirectory <asr-worker 目录>

# 7. 分包发布（任选其一或同时进行；-NoRestore 可用于离线构建）
#    7a. 程序包（不含 asr-worker，约 134 MiB）；目录同样对已有便携目录覆盖升级
.\scripts\package-portable.ps1 -SkipWorker
#    7b. 两份二选一的离线资源包（zip 内 pack.json + asr-worker/...，均含 Parakeet、VoxNexus、FFmpeg 与 CrispASR 运行时，并生成 .sha256）
.\scripts\package-resource-pack.ps1 -WorkerDirectory <包含两个主 ASR 模型的 asr-worker 目录> -Variant cohere -PackVersion 2.0.0
.\scripts\package-resource-pack.ps1 -WorkerDirectory <包含两个主 ASR 模型的 asr-worker 目录> -Variant qwen3 -PackVersion 2.0.0
```

解决方案结构：`AIplayer.Core`（无 UI 业务核心与测试目标）、`AIplayer`（WinUI 3 应用）、`tests/AIplayer.Tests`（xUnit）。开发与架构指南（分层、关键运行流程、设置迁移、依赖与离线包校验、日志与异常策略、发布检查清单）见 [`docs/ARCHITECTURE.md`](docs/ARCHITECTURE.md)，版本变更见 [`CHANGELOG.md`](CHANGELOG.md)，当前版本验证记录见 [`docs/PACKAGE_VERIFICATION.md`](docs/PACKAGE_VERIFICATION.md)。

测试覆盖：设置迁移与并发保存、纯本地 Provider Factory 边界、模型完整性（字节数/SHA-256）、子进程 Job 绑定、共享 HttpClient、GGUF 模型校验、Cohere/Qwen/Parakeet 设备与线程预算、VRAM 预算/降级、三种 GGUF 识别与双离线包配置迁移、性能遥测、错误文案映射、RTF/吞吐指标、AI 工作流编排（开关状态同步、seek 重启、翻译/重译排队与原文快照校验）、VoxNexus 协议/复用/异常恢复/并发池、字幕分段与同步、四语言资源键一致性、XAML `x:Uid` 资源匹配与未引用资源键检查等。

## 字体与界面
- 默认界面字体 `Noto Sans CJK JP`（可在设置页更换）；默认字幕字体同为 `Noto Sans CJK JP`。
- 主题：`系统 / 浅色 / 深色`，默认深色。界面语言：跟随系统 / English / 日本語 / 한국어 / 简体中文。

## 快捷键
- 空格：播放/暂停；`Ctrl+B` / `Ctrl+F`：上一个/下一个媒体；`Ctrl+1/2/3`：切换时间轴/状态栏/侧栏显示。
- `Left` / `Right`：按设置间隔后退/前进；`Up` / `Down`：音量 ±5；`M`：静音；`V`：显示/隐藏字幕。
- `Ctrl+Left/Right`：上一条/下一条字幕；`Alt+Left/Right`：以 50 ms 步进调整字幕显示偏移（OSD 提示并自动保存）；`Ctrl+S` / `Ctrl+Shift+S`：保存/另存字幕；`Ctrl+Z` / `Ctrl+Y`：撤销/重做；`Delete`：删除选中字幕；`Ctrl+K`：在播放头位置拆分所选字幕。
- 字幕编辑模式：`Enter` 编辑选中字幕（无选中时取播放头所在句或首句），编辑中 `Enter` 确认并跳到下一句、`Shift+Enter` 换行、`Esc` 放弃修改；列表聚焦时 `↑` / `↓` 切换上一条/下一条；`I` / `O` 将所选字幕起点/终点设为当前播放位置。
- `Ctrl+W`：关闭应用；`Enter` / `F` / `F11`：切换全屏；`Esc`：退出全屏；`Home` / `End`：跳到开头/结尾。
- `[` / `]`：设置 A/B 循环起止点；`\`：清除 A/B 循环；`Backspace`：从 A 点（未设置则从头）播放；`Ctrl+Shift+N`：从头播放当前媒体。

## 致谢与许可
- 本项目 **AIplayer** 由 **略懂的大龙猫** 开发与维护，开源地址 <https://github.com/94486/AIplayer>，采用 **MITNC-1.0**（MIT + NO CLAUDE License，source-available，非 OSI 开源许可）；完整许可文本见 [`LICENSE`](LICENSE)。
- 上游项目：AIMediaWorker，Copyright (C) 2026 kirinonakar，GPL-2.0-or-later；衍生部分继续遵守上游许可条件，详见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) 与 [`docs/UPSTREAM_AUDIT.md`](docs/UPSTREAM_AUDIT.md)。
- 其它开源模块（AIMediaWorker、CrispASR、Cohere Transcribe 2.0、Qwen3-ASR 1.7B、Parakeet TDT 0.6B v3、VoxNexus-MT、libmpv / mpv、FFmpeg、NAudio、TagLibSharp、Windows App SDK / WinUI 3 等）的名称与许可协议统一在应用内「开源鸣谢」页展示；各组件仍受其自身许可证约束，许可原文见 `licenses/`，汇总见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。

## 第三方 GPL / LGPL 组件说明
随绿色版分发的 libmpv / mpv、FFmpeg 等第三方 GPL/LGPL 组件仍受其各自许可证约束；其来源、构建信息与对应源码获取方式见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) 末尾「GPL / LGPL 组件的源码获取」。再分发二进制时请保留相应声明与源码获取渠道。

## 源码获取

AIplayer 以 MITNC-1.0 发布并公开源码。若你通过绿色版 zip 或其它二进制形式获得本软件，**对应源码**指本仓库同一版本标签（例如 `v3.3.0`，版本号与 `AIplayer/Package.appxmanifest` 及发布 zip 名一致）下的完整源码，包含：

- `AIplayer/`、`AIplayer.Core/`、`tests/` 全部源代码与 XAML/资源；
- `licenses/` 第三方许可原文与声明；
- `scripts/` 构建、依赖获取/校验与绿色包打包脚本；
- `global.json`、`dependencies.json`、`Directory.Build.props`、`.editorconfig` 等构建配置；
- 生成安装包/绿色包所需的说明（见上文「从源码构建」与 `docs/ARCHITECTURE.md`）。

再分发时请保留 `LICENSE`（含 MITNC-1.0 全文与第 2 节排除条款）及上述版权/许可声明；随包分发的上游 GPL 与第三方 GPL/LGPL 组件（AIMediaWorker、libmpv/mpv、FFmpeg 等）仍须按各自许可证履行源码提供义务，获取方式见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md) 末尾「GPL / LGPL 组件的源码获取」。