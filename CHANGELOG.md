# Changelog

本项目遵循 [Keep a Changelog](https://keepachangelog.com/zh-CN/1.1.0/) 风格记录重要变更；版本号与 `AIplayer/Package.appxmanifest` 保持一致。

## [3.5.2] - 2026-12-29

### 修复

- **英文→中文等语序重排场景下批量翻译串位**：翻译单元默认在完整句末切分（每个单元一句，同一句的 ASR 碎片仍合并翻译并回填原始 cue 时间），不再把两个完整句合并后按比例硬切；带引述人/引述内容语序变化的两句不再互相串位。新增回归测试，并同步调整单元测试中的默认切分预期。
- **初次生成字幕偶发静音切片幻觉**：新增 `AsrHallucinationFilter`，在 VAD 与非 VAD 两条转写路径上丢弃低语音活动占比的已知静音幻觉短句（如 `Thank you.`、`谢谢观看` 等）以及极短近静音片段，正常短句与有语音能量的片段不受影响；过滤时记录 `ASR_HALLUCINATION_FILTERED`。
- **Parakeet 在中文/日文/韩文下输出乱码且无保护**：当语言明确为 CJK 且已安装 Cohere 2B / Qwen3-ASR 1.7B 时，运行前自动回退到多语言主模型并记录 `ASR_MODEL_FALLBACK`；设置页选中 Parakeet 时显示四语言提示（仅支持欧洲语言，中文/日文/韩文请改用 Cohere 2B 或 Qwen3-ASR 1.7B）。
- 测试总数增至 484（新增幻觉过滤、语言支持/回退与引述句翻译回归测试）；重新打包 lite 程序包并覆盖升级本机便携目录，离线资源包 v2.0.0（Cohere 2B / Qwen3-ASR 1.7B）内容不变，继续配套使用。

## [3.5.1] - 2026-12-28

### 修复

- 整体梳理测试中的一致性修正：关于页“开源鸣谢”补列 Qwen3-ASR 1.7B（Apache-2.0）；ASR 加载状态四语言文案改为通用“语音识别模型”，不再固定显示 Cohere；诊断摘要区分 Cohere/Parakeet 词级时间戳与 Qwen3-ASR 1.7B 段级时间戳；在线下载与实时字幕的兜底模型名改为通用 ASR；`AsrWorkerClient.LoadModelAsync` 将 0 字节模型文件按缺失处理（`MODEL_NOT_FOUND`）而不是进入格式校验。
- 新增回归测试：0 字节模型被可用性检查拒绝；Qwen 风格单字时间戳下长中文段落可按标点/长度拆成多条字幕（测试总数 464）。
- 3.5.1 重新打包 lite 程序包并覆盖升级本机便携目录；离线资源包 v2.0.0（Cohere 2B / Qwen3-ASR 1.7B）内容不变，继续配套使用。

## [3.5.0] - 2026-12-28

### 变更

- **语音识别改为两种可自由选择导入的离线方案**：
  - 最终组合为 **Cohere Transcribe 2.0 2B Q4_K + Parakeet TDT 0.6B v3** 或 **Qwen3-ASR 1.7B Q4_K_M + Parakeet TDT 0.6B v3**；彻底停用 Qwen3-ASR 0.6B 与 Cohere Nano，并继续移除 Qwen3 ForcedAligner 模型、设置项与资源包依赖。CrispASR 运行时升级到 **v0.8.61**（同时支持 `cohere_v2` 与 `qwen3` 后端）。
  - 默认预设：≥8 GB NVIDIA 使用 Cohere 2B CUDA，小显存/CPU 也默认 Cohere 2B（CPU 或由显存治理器降级）；仅导入 Qwen 包时启动时自动切换到 Qwen3-ASR 1.7B，无需手动更改配置。
  - 显存治理更新：Cohere 2B 估算 3800 MiB、Qwen3-ASR 1.7B 估算 5200 MiB、Parakeet 1500 MiB（另加 512 MiB 余量）；可用显存不足时自动把 ASR 降到 CPU 并记录原因。
  - 缺失所选模型时的回退顺序：Cohere 2B ↔ Qwen3-ASR 1.7B 两个多语言主模型优先互备，Parakeet 作为第三级回退；不再因缺模型直接 `MODEL_NOT_FOUND` 无字幕。
  - Qwen3-ASR 1.7B 在 CrispASR 中只提供段级时间戳，字幕分段对无词级时间的段按 CJK 单字 / 拉丁词均匀分配时间并保持标点切句与长度折行，避免整段 30 秒变成一条超长字幕。
  - 旧配置兼容：`AsrModelChoiceJsonConverter` 可读取旧 `Qwen3Asr17B` / `Qwen3Asr06B` 与数字 0/1/2；旧 1.7B 保留为 Qwen3-ASR 1.7B，旧 0.6B 与 Cohere Nano 迁移到 Cohere 2B。schema 仍为 18，迁移时清空对齐器字段、按路径保留 Qwen 1.7B / 重置旧硬件预设标记。
- **两份二选一的离线资源包 v2.0.0（开箱即用）**：
  - `AIplayer-resource-pack-cohere-2b-v2.0.0-win-x64.zip`：CrispASR v0.8.61 CUDA 运行时、FFmpeg、Cohere 2B、Parakeet、VoxNexus。
  - `AIplayer-resource-pack-qwen3-1.7b-v2.0.0-win-x64.zip`：同一运行时与 FFmpeg、Qwen3-ASR 1.7B、Parakeet、VoxNexus。
  - 两份资源包均包含 `pack.json`（含 `variant` 标记）、完整运行时与翻译模型，用户可按需任选其一导入；之后也可再导入另一份并切换主模型。模型选择对话框同步改为 Cohere 2B / Qwen3-ASR 1.7B / Parakeet / VoxNexus，包内没有的主模型标为“缺失”，默认勾选包内可用模型。
  - `dependencies.json`（models 3.1.0）、`ModelIntegrity`、便携预检、在线安装下载流程、打包校验脚本与文档统一更新；旧 v1.x 资源包与旧 Qwen 模型包不适用于 3.5.0。
- **界面与本地化**：
  - 设置页移除对齐器设备/路径/状态项，模型说明与加速摘要改为 Cohere 2B / Qwen3-ASR 1.7B / Parakeet；四语言资源同步（中/英/日/韩），Nano 文案替换为 Qwen3-ASR 1.7B。
  - 「关于 → 开源鸣谢」Cohere Transcribe 2.0 与 Qwen3-ASR 1.7B 条目均为 Apache-2.0。
- **验证**：Debug 全量构建 0 警告 0 错误；全量单元测试 463 项全部通过（含旧枚举 JSON 兼容、schema 18 迁移、Cohere/Qwen/Parakeet GGUF 识别、双主模型回退、VRAM 预算与 Qwen 段级时间戳 CJK 切分测试）。Tesla T10 16 GB 实测：Cohere 2B Q4_K CUDA 对 29.3 s 英文样本 0.749 s（RTF ≈ 0.026，词级时间戳）；Qwen3-ASR 1.7B Q4_K_M CUDA 1.239 s（RTF ≈ 0.042，段级时间戳，50 词文本）；Parakeet CUDA 0.343 s 兼容正常。lite 程序包 UI 冒烟与资源包导入验证见 `docs/PACKAGE_VERIFICATION.md`。

## [3.4.0] - 2026-12-28

### 新增与改进

- **首次使用与自动识别稳定性（P0）**：
  - 启动时若便携预检发现缺失 ASR 模型、对齐器、CrispASR、FFmpeg 或 VoxNexus 资源，显示“首次使用：离线资源未就绪”引导对话框，可直接打开“设置 → 语音 → 导入离线资源包”；选择“仅用播放器”会记住本次缺失组合签名，只有缺失项变化时才再次提醒。
  - 自动字幕触发统一为幂等入口：`Auto` 模式或已打开转写开关时，字幕发现完成（包括暂停状态）与进入播放都会检查并启动；静音/暂停后恢复、同一文件重新打开不再漏触发，重复事件不会重复启动流水线。新增 `TryStartAutomaticSubtitles` 作为 `AiWorkflowController` 唯一自动入口。
  - 新增 `SubtitleRecoveryStore`：识别过程中每 2 秒节流写入媒体旁边的 `<文件名>.aiplayer.partial.json`（原子写入，记录原文/译文/时间轴与媒体指纹）；异常退出或取消后重新打开同一媒体会自动恢复字幕并继续补齐剩余片段，正常保存/导出后自动清理恢复文件。
- **翻译质量与校对（P1）**：
  - 设置页“翻译质量”新增 `快速 / 均衡（默认）/ 高质量` 三档：`快速` 减少上下文（2 句）并增大批次，`高质量` 增加上下文（8 句）并缩小批次，`均衡` 保持 5 句；播放、批量、实时字幕与系统字幕窗口统一读取该设置。
  - 「字幕」菜单新增「检查字幕质量…」，运行 `SubtitleQualityService` 并列出缺译文、无效时间、重叠、语速过快、单行过长与空原文的子句编号、时间与详情（最多显示 12 条并汇总其余数量）。
  - 双语字幕显示/导出沿用现有第一等能力：`原文 / 译文 / 双语` 三模式、双语 SRT/ASS 完整导出与批量翻译保持可用，本次补充文档与回归测试说明。
- **诊断与评测（P2）**：
  - 诊断导出升级为脱敏诊断包：`summary.json` 汇总版本、系统、硬件、ASR/翻译/预检状态；`performance.jsonl` 保留 RTF/内存指标；`app.jsonl` 对盘符绝对路径与 `file:///` 路径做 `<path>` 脱敏；不复制 `settings.json`、API Key 或媒体文件。
  - 新增 `SubtitleEvaluationMetrics`（字符错误率 CER + 时间戳 MAE）与固定回归样本 `tests/fixtures/evaluation/baseline-zh-cn.json`；`scripts/evaluate-quality.ps1` 可运行基线校验，作为后续真实语料评测的固定入口。
  - 保持播放器边界：不引入网盘、在线影视、账号体系或云端翻译。

## [3.3.1] - 2026-12-27

### 变更

- **便携自愈与跨设备适配**：
  - `settings.json` 中的程序目录路径一律存为相对可执行文件的路径；`CrispAsrRuntimeDirectory` 改为运行时派生并停止写入配置，`WorkerDirectory`、`VoxNexusRuntimeDirectory`、`VoxNexusModelPath`、`DefaultFolder`、`CaptureFolder` 的失效绝对路径自动清空并记录 `SETTINGS_STALE_*_FALLBACK`，相对路径统一按 exe 所在目录解析。
  - `DevicePresetService` 检测 GPU 名称/显存/CUDA 可用性快照变化时自动重套新硬件推荐预设并清除旧机器的手动标记（记录 `DEVICE_PRESET_REAPPLIED_ON_HARDWARE_CHANGE`），避免从 12 GB 机器拷贝的 `1.7B + CUDA` 配置在 8 GB 机器上触发显存不足；同一硬件仍保留用户手动选择。
  - 语音识别加载前通过 `AsrModelAvailability` 检查文件与 Qwen3 强制对齐器，缺少所选模型时按显存档位自动回退到已安装且可用的模型（8 GB/CPU 优先 0.6B → Parakeet → 1.7B，12 GB+ 优先 1.7B → 0.6B → Parakeet），记录 `ASR_MODEL_FALLBACK`，避免 `MODEL_NOT_FOUND` 导致无字幕。
  - 启动时运行 `PortablePreflight` 检查 CrispASR、FFmpeg、ASR 模型/对齐器、VoxNexus 运行时与模型，写入 `PORTABLE_PREFLIGHT_OK` / `PORTABLE_PREFLIGHT_WARNING` 日志。
- **错误提示与打包校验**：
  - 新增 `ModelLoadErrorClassifier`，区分显存/内存不足（`MODEL_LOAD_OOM` → `ErrorAsrLoad`）与 GPU/驱动/运行库加载失败（`MODEL_LOAD_BACKEND` → 新增四语言 `ErrorAsrLoadBackend`），不再把所有模型加载失败都提示成“显存或内存不足”。
  - `package-portable.ps1` 在压缩前强制拒绝 `settings.json`、`recent.json`、`Logs/`、`Cache/` 与临时文件，防止个人配置再次混入分发包。
  - 新增 6 项单元测试（设置相对路径与派生字段不落盘、相对 worker 解析、硬件变化重套预设、模型/对齐器回退、错误分类、便携自检），全量单元测试 455/455 通过。

## [3.3.0] - 2026-12-25

### 变更

- **离线资源包拆分 Qwen3-ASR 1.7B 为可选模型包**：
  - `dependencies.json` 为 `Qwen3-ASR-1.7B-Q4_K_M.gguf` 增加 `modelPack: "qwen3-asr-1.7b"` 标记；`scripts/package-resource-pack.ps1` 跳过带标记的条目，默认包版本升至 `1.2.0`（24 个文件：完整运行时 + 4 个模型）。
  - 新增 `scripts/package-model-pack.ps1`，按 `modelPack` 标记单独生成只含模型文件的 `kind="asr-model"` 模型包（`AIplayer-model-pack-qwen3-asr-1.7b-v1.0.0-win-x64.zip`），同样按 `dependencies.json` 校验字节数与 SHA-256 并生成 `.sha256`。
  - `OfflinePackService` 支持导入 `kind="asr-model"` 可选模型包：只允许 `asr-worker/models/` 下的钉定模型文件，只写模型、不触碰运行时；主资源包继续支持缺少模型的旧包，`ImportAsync` 选择导入逻辑不变。
  - 设置页「语音识别」导入入口改为「导入离线资源包 / 模型包…」，模型选择对话框对模型包只列出包内模型并默认全选，四语言文案同步；新增模型包导入/校验单元测试。
- **播放界面翻译语种与已有字幕批量翻译**：
  - 播放控制栏翻译开关右侧新增紧凑的翻译目标语言下拉框，选择后立即生效并持久化，同时与已打开的设置窗口保持同步。
  - 翻译开关会对已有字幕（ASR 生成结果、已加载的字幕文件）直接批量翻译缺失译文，不再被“已加载字幕文件”状态拦截，也不会为翻译而重新识别或替换字幕文档；加载字幕时若翻译开关已开启则自动翻译。
  - 切换翻译目标语言时自动批量重译全部已有字幕（翻译开关开启时同步切换为译文显示），无需逐条手动编辑；「转写」菜单新增「翻译现有字幕」批量入口，补齐缺失译文或已全部翻译时整体重译。四语言文案同步，新增 3 项单元测试。
- **便携目录迁移路径自动回退**：`SettingsService` 加载/保存设置时检查运行时绝对路径，`Asr.WorkerDirectory`、`Llm.VoxNexusRuntimeDirectory` 指向的目录不存在或 `Llm.VoxNexusModelPath` 的绝对模型文件不存在时自动清空并记录警告日志，回退到 exe 同级 `asr-worker` 默认路径，避免绿色目录拷贝到其他目录/设备后仍查找旧机器路径而找不到识别模型；新增 2 项单元测试，全量单元测试 449/449 通过。

## [3.2.0] - 2026-12-25

### 变更

- **关于与开源鸣谢两页重构**：「关于」页只展示软件名称 `AIplayer`、作者 **略懂的大龙猫**、开源地址 <https://github.com/94486/AIplayer> 与开源协议 `MITNC-1.0`；「开源鸣谢」页统一只列出引入的其它开源模块名称与许可协议（含上游 AIMediaWorker 及运行时、模型、依赖），VoxNexus-MT 条目附必需的 “Powered by VoxNexus” 署名与 Gemma 必需声明；四语言资源同步。
- **许可统一为 MITNC-1.0**：`LICENSE` 采用官方 MITNC-1.0（MIT + NO CLAUDE License，source-available）全文并保留项目与上游归属声明；`README.md`、`THIRD_PARTY_NOTICES.md`、`docs/COMPLIANCE_AUDIT.md` 与 `docs/UPSTREAM_AUDIT.md` 同步更新，上游 GPL-2.0-or-later 与第三方组件各自许可义务仍如实保留在文档中。

## [3.1.1] - 2026-12-25

### 文档与合规

- **开源合规审查与许可补全**：
  - 应用内「关于」对话框新增精简的 VoxNexus-MT 归属卡片（四语言）：仅展示模型名称、“Powered by VoxNexus” 署名、许可名称与 Gemma 必需声明（完整许可义务与商业使用要求见 `THIRD_PARTY_NOTICES.md`，不在界面展开）；「第三方许可」列表按实际组件更新（FFmpeg GPLv3 full_build、TagLibSharp LGPL-2.1-only，移除未随包分发的 Silero VAD）；`AboutLicense` 文案改为如实说明对应源码获取渠道。
  - 新增 `licenses/` 目录并随绿色包复制：`licenses/VoxNexus-MT/{LICENSE,NOTICE,GEMMA_TERMS}`（VoxNexus MT Community License 1.0、VoxNexus NOTICE、Gemma Terms of Use 副本）、`Apache-2.0.txt`（Qwen3-ASR / 对齐器）、`CC-BY-4.0-Parakeet.txt`、`FFmpeg-BUILD-NOTICE.txt`、`MIT-ThirdParty.txt`、`TagLibSharp-LGPL-2.1-NOTICE.txt` 与索引 `README.md`。
  - 修正随包 FFmpeg 元数据与文档：实际二进制为 Gyan.dev `2024-04-04-git-478d97f303` full_build（`--enable-gpl --enable-version3`，GPLv3），而非此前记录的 “9.0.1 essentials / LGPL/GPLv2+”；同步更新 `dependencies.json`（移除不匹配的 9.0.1 archiveUrl）、`README.md`、`THIRD_PARTY_NOTICES.md` 与 `scripts/fetch-deps.ps1` 提示。
  - `THIRD_PARTY_NOTICES.md` 新增「VoxNexus-MT 模型许可与使用要求」「第三方许可原文（licenses/ 目录）」两节；TagLibSharp 许可更正为 LGPL-2.1-only；移除未使用的 Silero VAD 条目。
  - `scripts/package-portable.ps1` 打包时把 `licenses/` 复制进 zip 与便携目录。

### 文档与界面整理

- **文档可读性**：`README.md` 拆分功能概览与分包导入长段、修正构建步骤重复编号、统一上游许可表述为 `GPL-2.0-or-later` 并修正 GPL 章节引用；`docs/ARCHITECTURE.md` 将翻译流水线、字幕编辑交互与运行态快照拆为分层条目，更新测试数为 440，发布顺序补充推送 `main` 与版本标签。
- **代码注释**：修正 `RuntimeResourceGovernor.QueryGpuMemory` 中“状态栏刷新”的过时说明（现仅由后台刷新与诊断页调用）、补顺 `MpvPlaybackEngine` 的断句、明确 `AsrInstallationService` 的模型量化与 FFmpeg 下载链接和钉定清单不一致的问题（见 `docs/COMPLIANCE_AUDIT.md` §4）。
- **界面文案与版面**：标题栏作者署名与摄像头语言「自动」补齐四语言资源（各 750 键一致）；关于页宽度改为自适应并修正版本回退值；系统字幕窗口工具栏支持窄窗口横向滚动，摄像头设备下拉缩窄以适应较窄窗口，批量字幕说明改为最多 3 行显示。

## [3.1.0] - 2026-12-24

### 新增

- **剪映式快捷字幕编辑**：
  - **紧凑字幕卡片**：每条字幕用一行 `mm:ss.fff → mm:ss.fff` 时间码替代三个微秒输入框并显示时长；时间支持 `mm:ss.fff`、`hh:mm:ss.fff`、纯秒数（可带小数）以及 `90:00` 这类超过一小时的分钟写法，回车提交、Esc 撤销。
  - **流畅的逐句校对**：字幕列表中按 Enter 直接进入当前句编辑（无选中时自动选播放头所在句或首句），编辑时按 Enter 确认并自动跳到下一句继续输入，Shift+Enter 换行，Esc 放弃修改；双击卡片空白处或时间线字幕块也可进入编辑。字幕编辑模式下 `↑` / `↓` 直接切换上一条 / 下一条字幕。
  - **时间线工具栏**：新增「起点=播放头 (I)」「终点=播放头 (O)」、整句微调 `−0.1 秒` / `+0.1 秒`（支持多选同时平移）、「循环本句」、时间轴缩小 / 放大 / 适应全部；字幕菜单同步新增「起点/终点设为播放位置」。
  - **播放头擦洗与拖动反馈**：点击或拖动时间尺 / 空白轨道可连续擦洗预览（拖动过程不反复重启 AI，松手后再恢复识别管线）；拖动播放头、移动字幕块或拖动左右边缘裁剪时显示对应手型 / 左右裁剪光标、吸附参考线与边界手柄；双击字幕块直接编辑该句文本。
  - **单句循环**：开启后按所选字幕起止时间调用播放器 A/B 循环并自动从该句开头播放，拖动 / 微调 / 改时间会同步更新循环区间；关闭或切换媒体自动清除，与手动 A/B 循环互斥并同步按钮状态。
- **字幕轴选择、拆分合并与缩放**：
  - **多选与快捷编辑**：字幕轴支持单击选择、`Ctrl`/`Shift` 点击多选与范围选择，右键菜单提供「编辑字幕文本 / 拆分 / 合并 / 循环本句 / 删除 / 全选」；工具栏新增「编辑」「拆分」「合并」按钮，编辑直接聚焦当前句原文。多选后可整体拖动同一时间增量，整组移动作为一步撤销；普通单击已选中的多句时先保留群组，松手未拖动再收敛为单选。
  - **时间缩放比例**：时间轴工具栏「− / +」之间新增缩放滑杆与百分比读数（`1%–2000%`，相对默认 100 px/s 对数映射），可任意缩放显示更多或更少字幕；「适应」自动适配全部字幕。缩放、滑杆与百分比在所有缩放路径保持同步，并可在任意缩放比例下点击空白处擦洗定位、添加字幕。
  - **手动选择保持**：暂停时在字幕轴或列表中手动选中的字幕不再被播放头所在句立即覆盖，播放位置变化后恢复自动跟随。
- **字幕快捷键**：新增 `Ctrl+K` 在播放头拆分字幕、`I` / `O` 将所选字幕起点 / 终点设为当前播放位置（均为可自定义快捷键）。

### 优化

- **排序保留选中与拖动连续性**：`SubtitleDocument.Sort` 由清空重填改为原地 `Move` 排序，调整字幕时间时不再重置列表选中项、容器与时间线高亮。
- **选中可见性**：在列表或时间线选中字幕时，时间线自动滚动到该句范围；播放自动跟随字幕时继续居中列表卡片。

### 测试

- 新增紧凑时间码格式化 / 灵活解析、字幕时间文本属性刷新、`SubtitleDocument.Sort` 原地移动事件、时间轴 `FitToRange`、`EnsureRangeVisible` 及对数缩放比例 / `SetPixelsPerSecond` 等单元测试，全量单元测试 440/440 通过；`scripts/ui-smoke.ps1` 与时间线工具栏 / 时间码编辑 / 单句循环 / 字幕轴多选与群组拖动 / 拆分合并 / 缩放滑杆与右键菜单的 UI 自动化验证通过。

## [3.0.1] - 2026-12-23

### 修复

- **状态条显存刷新移出 UI 线程**：`RuntimeResourceStatus.Snapshot()` 改为非阻塞只读缓存，显存快照缺失或超过 5 秒时在后台节流查询 `nvidia-smi`，完成后经 `GpuMemoryUpdated` 事件刷新 AI 状态条；新增 `SnapshotCached()` 供性能遥测使用，`Snapshot(refreshGpu: true)` 仅保留给后台线程（诊断页）；同时释放 `Process.GetCurrentProcess()` 句柄。修复推理过程中状态条刷新可能阻塞 UI 最长约 0.9 秒的问题。
- **播放错误文案本地化**：新增 `PlaybackErrorCodes` 与 `UserErrorFormatter.PlaybackStatusKey`，状态栏不再显示 `PLAYBACK_ERROR: ...` 等原始英文/mpv 文本，改为本地化的 `ErrorPlaybackLibraryMissing` / `ErrorPlaybackLibraryArchitecture` / `ErrorPlaybackNetwork` / `ErrorPlaybackGeneric`（四语言同步）；原始错误仍写入 `app.jsonl`。mpv 库缺失与架构不匹配改用独立错误码 `PLAYBACK_LIBRARY_MISSING` / `PLAYBACK_LIBRARY_ARCHITECTURE`。

### 测试

- 新增 `AiWorkflowControllerTests` 10 项：开关状态同步、缺少媒体/运行时/字幕的守卫提示、seek 命中已覆盖字幕不重启、未覆盖区间防抖重启与运行态复位、seek 重启期间重译忙提示、摘要前置校验、自动重译仅排队已编辑字幕，以及通过本地回环 OpenAI 兼容桩驱动真实翻译链路（译文写回、重译排队去重、在途原文修改后跳过过期译文写回）。
- 新增 `RuntimeGovernanceTests.RuntimeStatusSnapshotNeverQueriesGpuOnCallingThread`（`GpuQueryOverride` 测试缝验证 `Snapshot()` 不阻塞调用线程、由后台线程查询并回填缓存）；全量单元测试 433/433 通过。

## [3.0.0] - 2026-12-22（定版）

### 新增

- **性能记录开关**：设置「诊断」层新增「记录性能历史」（默认开启，`Diagnostics.RecordPerformanceHistory`，schema 16）；关闭后立即停止写入新记录，已有日志保留；启动时从设置同步。

### 优化

- **遥测写盘不阻塞调用线程**：`PerformanceTelemetry` 改为后台串行队列写盘，推理与 UI 线程不再执行文件追加；诊断读取、汇总与导出前先冲刷队列，结果仍确定一致。
- **设置与诊断不再卡 UI**：诊断页刷新把 GPU 显存查询移到后台线程；设置窗口打开时硬件探测与 RTX 检测并行在后台执行。
- **诊断错误文案本地化**：诊断刷新/导出/打开日志失败只展示本地化提示，原始异常写入 `app.jsonl`。
- **统一状态条文案**：去掉未加载项的占位连字符；空闲时显示模型与「对齐器 未加载」，运行后显示实际后端。

### 测试

- 新增 schema 16 迁移用例与关闭性能记录不写日志用例；全量单元测试 422/422 通过；`scripts/ui-smoke.ps1` 覆盖诊断页性能记录开关并输出 `UI_SMOKE=PASS`。

## [2.8.0] - 2026-12-22

### 新增

- **对齐器设备与缓存治理**：新增 `Asr.AlignerDevice`（`Auto` 默认跟随 ASR，可单独指定 `CPU` / `CUDA`），设置页「语音识别」显示对齐器设备下拉；切换 ASR 模型、关闭或释放会话时调用原生 `crispasr_aligner_free_cache` 释放对齐器显存/内存，不再常驻到进程退出。
- **运行时资源治理**：模型/对齐器加载前按可用显存做预算（`nvidia-smi` 结果短时缓存），显存紧张时先降级对齐器到 CPU、仍不足再降级 ASR 到 CPU，避免直接 OOM；降级原因与当前后端记录到运行状态。
- **持久化性能数据**：新增 `PerformanceTelemetry`，异步写入 `Logs/performance.jsonl`（5 MiB 轮转），记录 ASR RTF、翻译字符/秒、会话模型/设备/耗时、进程内存与 GPU 显存快照；不记录媒体名或路径。设置页「诊断」层提供状态刷新、性能汇总、最近会话与日志导出。
- **设置页三层结构**：标题栏切换「常用 / 高级 / 诊断」；常用层隐藏高级卡片与术语表，高级层保留全部选项，诊断层集中运行状态、性能记录与日志入口。
- **统一 AI 运行状态条**：播放器底部的状态按钮显示当前 ASR / 对齐器 / 翻译后端与 RTF / cps，tooltip 含内存、GPU 与降级原因，点击打开语音识别设置；识别/翻译开关与运行状态同步。
- **UI 自动化冒烟**：新增 `scripts/ui-smoke.ps1`，使用临时设置/日志目录验证状态条、设置分层、对齐器下拉、诊断刷新/导出、识别/翻译开关同步与正常退出；新增 `AIPLAYER_SETTINGS_PATH` / `AIPLAYER_LOG_DIR` 环境变量。

### 重构

- **AI 编排下沉 Core**：`AiWorkflowController` 及帮助/翻译分部从 App 迁入 `AIplayer.Core/Asr`，应用通过 `IAiWorkflowHost` 与 `IAiPlayback` 桥接，Core 编排逻辑可直接单元测试。
- **错误文案本地化**：AI 工作流、摄像头实时字幕、Windows 实时字幕与批量字幕错误改用资源键与 `UserErrorFormatter` 映射，不再把 `LLM_ERROR` 等开发字符串直接展示给用户；四语言各新增 54 个资源键。

### 测试

- 新增 `RuntimeGovernanceTests` 12 项（显存估算、CPU 不占 GPU、低显存对齐器/ASR 降级、显存充足同驻留、显式 CUDA 对齐器、未知显存、`nvidia-smi` 解析、运行状态上报/重置、schema 15 迁移、错误映射、性能遥测读写/汇总/导出）；全量单元测试 420/420 通过；`scripts/ui-smoke.ps1` 输出 `UI_SMOKE=PASS`。

## [2.7.3] - 2026-12-22

### 新增

- **清除播放记录**：「文件 → 最近打开」子菜单底部新增「清除播放记录」（无记录时禁用）；「设置 → 常规 → 最近项目」旁也新增同名按钮。清除会同时清空最近打开列表、续播位置以及 `recent.json` 及回退目录中的历史文件；若正在播放媒体，清除后退出程序不会把当前媒体重新写回历史，只有重新打开媒体才会恢复记录。状态栏与设置页均给出成功或失败反馈。

### 测试

- 新增清除播放记录及清除全部候选历史文件回归用例；全量单元测试 408/408 通过。

## [2.7.2] - 2026-12-22

### 新增

- **手动修改字幕后重新翻译**：字幕编辑模式下修改原文会清除已过期译文并保留撤销恢复能力；该字幕卡片出现「重新翻译」按钮，点击后按当前完整句、上下文与术语表重新调用本地翻译引擎，仅更新目标字幕。翻译结果写回前校验原文快照，在途请求不会覆盖后续编辑；取消后可重试同一字幕。
- **原文修改后自动重新翻译**：单条字幕失焦提交原文修改后，若翻译开关开启或该条原有译文，会自动调用重译；其他 AI 任务占用时按字幕 ID 排队去重，当前任务结束后自动续跑。连续编辑同一字幕只保留最新原文快照；翻译关闭且原本无译文时仅显示卡片上的「重新翻译」按钮，不擅自调用翻译模型。
- **播放界面识别 / 翻译状态开关**：控制栏提供两个紧凑开关，显示功能名称、状态点与「关 / 开 / 识别中 / 翻译中」，点击即可启停识别或翻译；勾选状态与「转写」菜单双向同步，设置保存不会覆盖运行时开关，Auto 模式也可手动调整。
- **断句编辑优化（拆分 / 合并）**：拆分按播放头在字幕内的位置比例寻找自然切分点，优先句末 / 换行、再子句标点、再空白，中文无空格文本按比例字符切分并避开代理对；合并支持多选连续字幕并忽略非连续选择，英文 / 韩文等空格语言自动补空格，CJK 与标点不插入多余空格。拆分与合并都会清除受影响字幕的过期译文、标记可重译，撤销可完整恢复原文、译文与原时间；右侧字幕工具栏新增合并按钮，缺选择 / 非连续 / 无下一条时给出状态提示。

### 移除

- **清理 Gemini Live 云端链路**：删除 Gemini Live 客户端、字幕组装/播放控制器、`GeminiLiveSubtitleService`、`SpeechRegionTiming`、摄像头 Gemini 控制器及相关测试；移除 `LiveTranslateMode`、`LiveTranslate`、`GeminiLiveModel` 设置字段与保存/规范化逻辑；移除工作流、主窗口、字幕覆盖层、Windows 实时字幕、摄像头字幕和四语言资源中的 Gemini Live 分支与文案。本地 ASR + 本地翻译（VoxNexus / llama.cpp 等）链路保持不变，旧设置中的遗留字段加载时忽略、保存时丢弃。
- **移除不可达云端 Provider 与死代码**：删除 `GoogleProvider`、`OllamaCloudProvider`、`OpenCodeGoProvider`、`OpenCodeZenProvider` 及其测试；`LlmProviderFactory` 只接受本地 Provider，遇到云 Provider 名称即使提供了密钥也直接拒绝，旧配置仍由 `SettingsService` 迁移到 VoxNexus。删除生产代码已无调用的 `SpeechRegionDetector` 及其测试；将 `LiveTranslateLanguages` 重命名为 `TranslationLanguageCodes`。

### 优化

- **资源与本地化门禁**：新增 `LocalizationTests` 校验所有 XAML `x:Uid` 在四种语言中都有对应资源键，且每个资源键都被 XAML 或代码引用（动态拼接的 Batch 状态键走显式白名单）；清理四语言资源中 57 个孤立键，新增自动重译 / 状态开关 / 断句提示等 14 个键后每语言 647 个键，保持四语言一致。
- **稳定测试入口**：新增 `scripts/test.ps1`，优先标准 `dotnet test`，在本机 VSTest testhost 不可用时自动回退 `tools/AIplayer.TestRunner` 进程内 runner；`-Runner inprocess` 可强制使用回退路径，`-DotnetPath` 可指定 SDK。

- **在线下载与运行时完整性**：新增 `ResumableFileDownloader` 统一模型/运行时下载，校验 `Content-Range` 起点与钉定大小，增加 60 秒无数据超时，损坏续传自动删除并从零重试一次，可复用已完成但未能发布的临时文件；CrispASR / FFmpeg 压缩包先解压到暂存目录并按 `dependencies.json` 校验哈希后再发布，已有不匹配运行时会自动修复。
- **设置、历史与批量字幕边界**：`SettingsService.SaveAsync` 写入前统一执行 `Normalize`，补齐 `SeekIntervalSeconds`、右侧栏与底部面板宽高的有限值处理；异常历史路径不再导致收藏/最近记录操作崩溃，重复收藏项重排不再抛异常；批量字幕请求翻译但未提供翻译器时在启动引擎前明确报错。

### 修复

- **离线包导入事务化**：多文件提交改为备份旧文件、记录 journal 后替换，任一文件失败反向回滚；保留回滚不完整时的备份目录提示，并拒绝 Windows 非法/保留文件名。
- **设置读取规范化**：损坏配置回退也执行规范化，补齐播放、字幕、分段、ASR、采集、翻译及常规设置的范围夹取与枚举校验。
- **字幕编辑与翻译一致性**：修复手动修改原文后旧译文仍显示、无法重新翻译的问题；修复独立开启翻译时播放位置之前的缺失字幕不会被补齐的问题；翻译批次应用时校验字幕仍属于当前轨道且原文快照一致，避免在途结果写入已删除或已改写字幕。
- **并发与数据安全**：修复播放历史、字幕覆盖层、工作流 UI 线程读取、ASR 会话并发加载等竞态；字幕保存改为原子替换，UTF-8 BOM 非法内容正确回退编码，同起点长字幕保留已有译文；远程媒体下载增加响应体空闲超时，术语表英文术语匹配增加词边界保护。

### 测试

- 全量单元测试 406/406 通过；新增原文编辑清除旧译文、撤销/重做恢复原文与旧译文、无变化编辑保留译文、按时间比例与中文标点断句、拆分译文失效与撤销恢复、多字幕合并语言感知连接、多选合并撤销恢复全部译文等回归用例；原有下载续传、范围重试、暂存复用、运行时哈希校验、设置保存规范化、异常历史路径容错、批量翻译缺少翻译器、离线包回滚与非法路径等用例保持通过；设置迁移测试覆盖全部旧云端 Provider 名称及遗留 `LiveTranslate` / `GeminiLiveModel` 字段加载忽略且保存丢弃；补充不可达云端/未知 Provider 拒绝、本地 Provider 无密钥创建与 XAML/资源引用静态校验用例。

## [2.7.1] - 2026-12-21

### 优化

- **硬件预设如实反映 VoxNexus 实际后端**：`VoxNexusRuntimePaths.HasGpuBackend` 检查运行时根目录与 `bin` 下是否存在 `ggml-cuda*.dll`。12 GB+ NVIDIA 档在随包 CPU 运行时下推荐 `VoxNexus CPU` 并如实显示说明，不再写入无效的 GPU 预设；替换 CUDA 版运行时后自动识别并恢复 GPU 推荐与显示。
- **设置页可读性**：硬件卡片新增「当前配置：与本机推荐一致 / 自定义（重启后保留）」；ASR 模型选择处显示「模型已就绪 / 未找到模型文件」；加速摘要补充对齐器 CUDA/CPU 状态，VoxNexus 无 CUDA 后端时显示「GPU（不可用，回退 CPU）」；运行时路径变更会即时刷新推荐与摘要。
- **低显存档位回退顺序**：8 GB / 小显存 / 未识别显存 / 纯 CPU 档推荐模型缺失时按 `Qwen3-ASR 0.6B → Parakeet → Qwen3-ASR 1.7B` 回退，避免已安装 1.7B 抢占轻量档位；12 GB+ 保持 `Parakeet → 0.6B → 1.7B`。

### 修复

- **显式 GPU 翻译失败回退 CPU**：`VoxNexusTranslationEngine` 在 `Auto` 或显式 `Gpu` 模式下若 GPU worker 失败，均销毁 worker 池并改用 CPU 重试一次；`AccelerationLabel` 区分 `CPU (GPU unavailable)` 与 `CPU (auto fallback)`。
- **ASR Auto 设备遵循 CUDA 探测**：`CrispAsrNative.ResolveUseGpu("auto")` 改为依据 `ThreadBudget.CudaAvailable`，无 CUDA 机器手动选 Auto 时不再尝试打开 GPU 会话。
- **强制应用推荐配置清除手动标记**：点击「应用推荐配置」并保存后会重置 `AsrManuallySet` / `TranslationManuallySet`，重新回到与本机推荐一致；手动修改任意选项仍会记录为自定义并在重启后保留。

### 测试

- 全量单元测试 406/406 通过；新增低显存回退优先级、12 GB 无 GPU 后端选 CPU 且保留手动 GPU 选择、CUDA DLL 探测、强制应用推荐清除手动标记、ASR Auto 依 CUDA 探测、显式 GPU worker 失败回退 CPU 等用例。
- Debug 构建 0 警告 0 错误；本机实测手动把 ASR 设备改为 CPU 后状态变为「自定义」、保存并重启后保持；点击「应用推荐配置」保存后恢复 CUDA 并清除手动标记。

## [2.7.0] - 2026-12-18

### 新增

- **播放模式 / 字幕编辑模式双模式**：右上角新增分段切换按钮（播放模式 / 字幕编辑），「视图」菜单同步提供两项勾选菜单；模式选择立即保存到设置并在重启后恢复。播放模式只保留全宽视频与播放条，侧栏、字幕列表与时间线收起，加载 sidecar 字幕或从命令/资源管理器打开媒体时不再强制弹出侧栏（仅切换到字幕编辑模式才自动显示面板）；字幕编辑模式展开右侧字幕列表与底部时间线，便于逐句校对。
- **设置 schema 14 迁移**：旧配置若右侧栏或时间线可见则推断为字幕编辑模式，否则为播放模式；`SettingsWindow` 保存设置前从磁盘合并最新窗口布局与模式，避免覆盖主窗口刚切换的模式。

### 优化

- **菜单栏与文案重排**：「AI」顶级菜单改为「转写」，整理为「生成字幕 / 翻译字幕 / 摘要 / 批量生成字幕 / 重试 / 取消」；播放菜单把 A-B 操作收进「A-B 循环」子菜单；视图菜单加入双模式项并保留全屏、时间轴、状态栏、侧边栏；精简右侧栏副标题、空状态与未补齐提示文案，四语言资源同步更新。

### 修复

- **字幕覆盖层更新失败**：ASS 覆盖层改为每次更新写入独立文件并移除 mpv 中的旧轨道，旧文件异步清理；写入目录按「程序目录 `Cache` → `LocalAppData\AIplayer\Cache` → 系统临时目录」探测回退，避开安全软件对桌面程序写 `%TEMP%` 的拦截；启动时清理已退出进程遗留的覆盖层文件，退出后不再向状态栏报 `Access to the path ... is denied`。

### 测试

- 全量单元测试 402/402 通过（新增 schema 13→14 模式推断用例）。
- Debug 构建 0 警告 0 错误；本机实测播放模式全宽 + sidecar ASS 字幕显示、字幕编辑模式修改/添加字幕后覆盖层切换为新文件且旧文件清理、重启后模式与勾选状态保持。

## [2.6.1] - 2026-12-18

### 性能

- **启动关键路径移除硬件探测**：`OnLaunched` 不再等待 `HardwareCapabilityService.Detect()` 与设备预设应用完成。窗口在第一帧后立即可交互，硬件探测与预设写入移到后台；首个 AI 字幕流水线通过 `IAiWorkflowHost.StartupPreparation` 等待其完成后才读取 ASR / 翻译加速配置，用户可随时手动切回并保留选择。
- **显卡探测改为注册表优先、子进程硬超时**：先读取显示适配器注册表中的 64 位显存（本机 Tesla T10 可 <5 ms 得到 16384 MB），仅当 NVIDIA 显存未知且检测到 CUDA 运行时存在时才调用 `nvidia-smi`；`nvidia-smi` 输出改为异步读取 + 800 ms 硬超时并查杀进程，避免驱动卡顿或输出管道阻塞拖住启动数秒。
- **设置读取单次同步 + 源生成序列化**：新增 `SettingsService.Load()` 一次读取完成主题、语言和全部设置，去掉 `LoadTheme` + `LoadAsync` 的重复反序列化；`SettingsJsonContext` 为 `AppSettings` 提供编译期生成的 System.Text.Json 元数据。
- **便携包裁剪**：打包脚本移除调试 PDB 与 80 个未支持的 WinUI 界面语言 MUI 目录（保留 `en-us` / `zh-CN` / `zh-TW` / `ja-JP` / `ko-KR`），减少约 170 个文件与约 3.3 MB。

### 测试

- 全量单元测试 401/401 通过；2.6.1 便携包本机实测窗口去 cloak 显示耗时：暖启动 504–506 ms（2.6.0 为 565–588 ms），首次启动 605 ms；日志 `STARTUP_UI_TIMING` 记录 UI 首帧 464–535 ms（2.6.0 为 540–648 ms），暖启动工作集约 227–229 MB。
- Debug 与 Release `-warnaserror` 均为 0 警告 0 错误。

## [2.6.0] - 2026-12-18

### 新增

- **Qwen3-ASR 0.6B 纳入离线资源包**：`Qwen3-ASR-0.6B-Q4_K_M.gguf`（669,367,968 B，SHA-256 已本机复验）登记到 `dependencies.json`、`ModelIntegrity`、`THIRD_PARTY_NOTICES.md` 与 `fetch-deps` / 打包脚本；资源包 v1.1.0 共含 5 个模型（4.04 GB 权重）。
- **离线包按模型勾选导入**：新增 `OfflinePackSelectionDialog`，导入前可勾选要安装的 ASR / 对齐器 / 翻译模型；勾选任一 Qwen3-ASR 会自动选中并锁定配套的 Qwen3 ForcedAligner 0.6B Q8_0，Parakeet 无需对齐器；运行时文件始终完整安装。`OfflinePackService.ImportAsync` 只校验、解压并提交所选模型，旧 v1.0.0 包缺少的 0.6B 在对话框中显示为「未包含」且不可选；空选择或未知路径分别返回 `NO_FILES_SELECTED` / `INVALID_SELECTION`。导入后若当前配置的 ASR 模型缺失，自动切到已导入的可用模型并同步推荐状态。
- **mpv 风格播放界面**：标题栏 36 DIP、菜单栏 32 DIP、视频区全出血无圆角纯黑、空状态使用细圆环图标与精简引导；右侧字幕面板改为无外边距的紧凑列表；状态条透明贴底；底部播放条改为 docked 布局，时间与进度共用一行，控制按钮缩小为 34×32 圆角按钮（播放键 38×34），音量与倍速控件收紧。深/浅色调色板整体降噪，品牌紫只保留在关键操作与选中态。
- **紧凑布局默认值与 schema 13 迁移**：新用户默认隐藏右侧栏与底部时间线、保留状态条；旧配置升级到 schema 13 时一次性应用同样布局，之后仍可手动开启。
- **设置页 8 分区重排**：导航拆为 常规 / 播放 / 字幕 / 语音识别 / 翻译 / 截图 / 网络 / 关联；原 AI 页中的翻译设置独立为「翻译」分区（VoxNexus 默认、目标语言、加速、路径折叠区、术语表）；每个分区增加说明文案，三处高级折叠区标题本地化；所有枚举下拉选项（主题、硬件解码、HDR、RTX 超分、ASR 设备/精度、VoxNexus 加速、思考等级、字幕位置）与 ASR 模型说明均提供四语言本地化。

### 修复

- 修复无媒体时 XAML 空状态被黑色原生视频宿主遮挡的问题：原生视频窗口在启动时及 `Reset()` 后隐藏，仅在打开非本地音频媒体时显示；空闲状态可正常展示空状态与接收文件拖放。
- 标题栏与菜单栏行高改为 `Auto`，全屏隐藏窗口化 chrome 时不再留下顶部空白行。

### 测试

- 全量单元测试 401/401 通过（新增离线包选择性导入、空/非法选择、旧包兼容、schema 13 迁移等用例）。
- Debug 与 Release `-warnaserror` 均为 0 警告 0 错误；便携包实机启动并在 200% DPI / 905×500 DIP 窗口下逐页检查播放界面与 8 个设置分区截图。

## [2.5.0] - 2026-12-18

### 新增

- **完整字幕状态与导出**：新增 `SubtitleCoverageMap.GetMissingRanges / CoversAll`，按媒体时长检查全片覆盖情况（同时把已有字幕 cue 计入覆盖，避免手动补句或已生成句子留下假缺口）。整片覆盖完成后，字幕面板显示「完整字幕已生成 · 可导出 SRT」提示，文件菜单和提示条均可导出 `.srt`；状态栏同步提示可导出。
- **拖动打断后的缺失区间自动补齐**：某次生成到达文件结尾后若仍有因拖动跳转留下的缺口，自动定位最早的缺失区间并在 350 ms 防抖后启动补齐；补齐任务通过 FFmpeg `-ss`/`-t` 只解码该区间，不再从缺口起点重跑到文件结尾。全部缺口补齐后自动进入可导出状态；用户取消、重试、继续拖动到未覆盖区域等操作均按最新意图接管，拖动到已覆盖区域不会打断后台补齐。
- **完整 SRT 时间轴归一化**：新增 `SubtitleTrackNormalizer`，统一排序、清除空/非法 cue、合并重复识别片段（相同文本或高度重叠）、裁掉不同文本之间的边界重叠；每次生成/补齐结束及导出前执行（导出使用副本，不破坏当前编辑对象），保证导出结果不错序、不重叠、不重复。

### 测试

- 新增 `SubtitleCoverageTests` 缺失区间/已有 cue 覆盖/拖动缺口补齐用例 6 个，新增 `CompleteSubtitleExportTests` 8 个（排序、去重、边界重叠、副本隔离、SRT 往返、有界解码参数）；全量 397/397 通过。
- `dotnet build -c Release -warnaserror` 0 警告 0 错误。

## [2.4.0] - 2026-12-18

### 新增

- **自适应 VAD 切块与断句优化**：新增 `SpeechActivityChunker`，按 20 ms 帧做能量+过零率自适应 VAD；约 360 ms 静音后切段，并在停顿中点切窗；首窗最多 5 s（含语音前），后续默认 30 s，连续语音在最后 1.5 s 选择最低能量帧切分。静音窗口直接跳过不再送给 ASR；`AsrSubtitleSegmenter` 触发硬上限时优先在逗号/分号/冒号等子句标点处断句，避免词中截断。
- **完整句 + 上下文 + 术语表翻译流水线**：新增 `SubtitleTranslationUnitPlanner` 与 `TranslationGlossary`。VoxNexus 与 TranslationModel 路径先把字幕片段合并成完整句（最多 2 句上下文，超长/大间隔/超句数自动切分），翻译后再按目标句边界或原文长度权重回填到原 cue 时间轴；术语表支持 `原文=译文` / `原文=>译文`，翻译前以 `[[T0]]` 占位、译后容错还原。LLM JSON 路径同样支持术语占位保护；术语表为空时保持原有请求结构不变。
- **Qwen3-ASR 0.6B 模型**：新增 `Qwen3Asr06B`（`Qwen3-ASR-0.6B-Q4_K_M.gguf`），与 Qwen3-ASR 1.7B、Parakeet TDT 0.6B v3 共存；在设置中可手动选择，在线安装器同步补全 0.6B 模型。
- **按硬件预设最佳配置**：新增 `HardwareCapabilityService`（优先 `nvidia-smi` 读取真实显存，注册表回退）与 `DevicePresetService`。≥12 GB NVIDIA：ASR 1.7B（CUDA）+ VoxNexus GPU；8 GB NVIDIA：ASR 0.6B（CUDA）+ VoxNexus CPU，给 Q8_0 对齐器与系统预留显存；CPU/无 CUDA：ASR 0.6B + VoxNexus CPU。设置保存后记录手动选择，后续启动不再覆盖用户选择；推荐模型缺失时回退到已安装的可用模型。
- **设置页重做**：导航重排为 常规 / 播放 / 字幕 / AI / 录制 / 网络 / 文件关联；卡片式分组与统一行布局；AI 页新增「硬件与推荐配置」卡片与一键应用推荐配置；VoxNexus 为默认翻译引擎，Hy-MT3（可选 llama.cpp / llama-server 接入说明）、llama.cpp 等外部本地选项按需展开，隐藏无关 API Key / Thinking 字段；新增术语表编辑框；模型路径、资源目录与 VoxNexus 路径收纳进高级折叠区。

### 测试

- 新增 `SpeechActivityChunkerTests`（4 个用例）、`ClauseAwareSegmentationTests`、`TranslationPipelineTests`（7 个用例）与 `DevicePresetTests`（7 个用例）；全量 383/383 通过。
- `dotnet build -c Release -warnaserror` 0 警告 0 错误。

## [2.3.0] - 2026-12-17

### 修复

- **拖动进度条/跳转后字幕停止生成**：引入字幕生成区间覆盖跟踪（`SubtitleCoverageMap`）。之前从起点转写到中间被 seek 打断后，从新位置转写到结尾就会被误判为“全文件已完成”，再往回拖到未生成区间就不会再启动 ASR。现在按实际已转写区间判断缺口，seek 后立即取消旧位置识别任务、350 ms 防抖后从新位置续跑；取消等待不再被旧任务异常阻塞，生成/翻译完成标记不会再掩盖未覆盖区间。
- **首句更快开始**：自动字幕准备延迟由 2 s 缩短到 600 ms，配合首块 5 s，seek 后字幕恢复明显更快。
- **绿色版历史记录不再写 AppData**：`recent.json` / `favorites.json` 优先保存在程序目录，只在目录不可写时回退到 `%LOCALAPPDATA%\AIplayer`，打开媒体不再因权限错误刷 `HISTORY_SAVE_AFTER_OPEN_ERROR`。
- **高 DPI 窗口尺寸**：保存的窗口物理尺寸会按当前显示器 DPI 强制最小 DIP 尺寸，并在首帧显示前重新校正一次，避免 150%–200% 缩放下窗口过小、布局挤压。

### 界面

- **播放界面重做**：顶部标题栏/菜单栏压扁，主区域改圆角画布与更清晰的侧栏层级；状态条收成一条包含播放状态、AI 进度、音轨/字幕轨与性能指标的信息栏；底部时间线独立成卡片。
- **新的双层控制栏**：进度条独占一行并显示时间；播放控制、截图、静音/音量、倍速、循环、全屏分组排布，关闭按钮移出控制栏（保留窗口关闭与快捷键）。字幕列表改为卡片式条目并在新字幕生成时即时刷新当前字幕叠加层。

### 测试

- 新增 `SubtitleCoverageTests`（6 个用例）与历史记录回退测试；全量 364/364 通过；实机验证在转写进行中跳到 75% 再拖回 25% 均触发 `AI_SEEK_RESTART` 并写入新的覆盖区间。

## [2.2.2] - 2026-12-17

### 修复

- **绿色版设置不再依赖 AppData 写入权限**：绿色包/便携版默认把 `settings.json` 保存在程序所在目录（与 `asr-worker` 同级）；仅当程序目录不可写（如 MSIX 安装到 Program Files）时才回退到 `%LOCALAPPDATA%\AIplayer\settings.json`。读取时若程序目录没有设置文件，会兼容读取旧的 LocalAppData 设置并在下次保存时迁移到程序目录；保存时按候选路径依次尝试，避免因某一目录无权限（如安全软件拦截 AppData）导致「设置保存失败」。
- **便携版日志改写到程序目录 `Logs\`**：程序目录不可写时才使用 `%LOCALAPPDATA%\AIplayer\Logs`，与设置目录策略一致。
- 新增 `SettingsServiceFallbackTests` 覆盖程序目录优先、回退旧路径读取与迁移、保存回退及全部不可写报错。

## [2.2.1] - 2026-12-17

### 修复

- **离线资源包导入误报失败**：资源包文件已经导入完成后，如果保存设置（写入 `%LOCALAPPDATA%\AIplayer\settings.json`）失败，不再把整个导入标记为「导入错误」，而是保留「离线资源包导入完成」状态并用警告 InfoBar 说明设置未能保存，本次会话仍可直接使用。
- **导入错误提示与诊断**：`EXTRACT_FAILED` / `INSTALL_FAILED` 改为本地化中文提示（保留详细原因）；所有导入失败与设置保存异常写入 `AppLog`（`offline-pack` / `settings` 类别），便于日志排查。在线安装 ASR 运行时遇到设置保存失败时同样改为成功 + 警告提示。

## [2.2.0] - 2026-12-17

### 新增

- **离线资源包导入**：设置页「自动语音识别」安装卡新增「导入离线资源包…」按钮。选择与程序分开发布的 `asr-worker` 离线资源包（zip 根目录含 `pack.json`）后，程序会先核对包清单与内置 `dependencies.json` 钉定的大小/SHA-256，再把运行时、FFmpeg、VoxNexus 与模型解压到临时目录并逐文件校验；已存在且校验通过的文件跳过，全部通过后才原子替换旧文件，失败或取消自动清理临时目录并保留原安装。
- **分包发布**：`scripts/package-portable.ps1 -SkipWorker` 生成不含 `asr-worker` 的程序包（`*-portable-win-x64-lite.zip`，约 135 MB）；`scripts/package-resource-pack.ps1` 将完整 `asr-worker`（4 个 GGUF 模型 + crispasr + ffmpeg + voxnexus）打成独立离线资源包（`AIplayer-resource-pack-v1.0.0-win-x64.zip` + `.sha256`）。`verify-deps.ps1 -ExcludeAsrWorker` 支持 lite 包校验；`AIplayer.Core` 嵌入 `dependencies.json` 供离线包校验使用。

### 测试

- 新增 `OfflinePackServiceTests`：覆盖包信息读取、安装与重复导入跳过、损坏文件重装、清单不匹配、路径穿越、解压内容哈希不符、额外条目、schema/kind 校验、取消清理与进度回调。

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

- **工程基线**：Git 仓库与 `.gitattributes`；`global.json` 锁定 .NET SDK 11.0.100；`Directory.Build.props` 与 `.editorconfig`。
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