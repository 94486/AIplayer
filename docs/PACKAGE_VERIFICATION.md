# AIplayer 2.0.0 绿色版打包与验证记录

- 打包日期：2026-12-17
- 打包主机：Windows x64、Intel Core i7-14650HX（16 核 / 24 线程）、32 GB 内存、NVIDIA Tesla T10 16 GB（CUDA 12.8 运行库可用）
- 发布路径：
  - 目录：`dist/AIplayer-2.0.0-portable-win-x64/`
  - 压缩包：`dist/AIplayer-2.0.0-portable-win-x64.zip`
- 发布方式：`dotnet publish AIplayer/AIplayer.csproj -c Release -r win-x64 -p:Platform=x64 --self-contained true`（ReadyToRun，自包含 Windows App SDK）

## 1. 包内清单

```text
AIplayer-2.0.0-portable-win-x64/
├─ AIplayer.exe, AIplayer.dll, *.dll, *.pri          # 自包含 .NET 11 / WinUI 3 发布文件
├─ mpv-2.dll                                          # libmpv（123 MB）
├─ Assets/                                            # 新品牌图标、徽标、播放/面板 SVG
├─ asr-worker/
│  ├─ crispasr/   (crispasr.dll, ggml*.dll, cudart/cublas DLL, LICENSE, THIRD_PARTY_NOTICES.txt)
│  ├─ ffmpeg/     (ffmpeg.exe, ffprobe.exe)
│  ├─ voxnexus/   (voxnexus-mt-cli.exe, voxnexus-mt.dll, llama.dll, ggml*.dll, LICENSE)
│  └─ models/     (Qwen3 Q4_K_M、Qwen3 forced aligner Q8_0、Parakeet Q4_K_M、VoxNexus-MT Q4_0)
├─ docs/PERFORMANCE.md, docs/PACKAGE_VERIFICATION.md
├─ README.md, LICENSE, THIRD_PARTY_NOTICES.md, screenshot.png
```

大小：解压后约 4.7 GB（其中模型 3.37 GB / 3.14 GiB）。

### 模型文件校验

| 文件 | 字节 | SHA-256 | GGUF `general.architecture` |
|---|---:|---|---|
| `Qwen3-ASR-1.7B-Q4_K_M.gguf` | 1,607,208,832 | `c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626` | `qwen3asr` |
| `qwen3-forced-aligner-0.6b-q8_0.gguf` | 985,594,624 | `539df5dd0fe1721e378ac13bfac9a26b1260dafb62d892c518c1f21244762636` | `qwen3asr` |
| `parakeet-tdt-0.6b-v3-Q4_K_M.gguf` | 417,894,912 | `addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1` | `parakeet` |
| `VoxNexus-MT-0.6B-Q4_0.gguf` | 362,850,848 | `8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97` | `t5gemma2` |

## 2. 自动化检查

- Debug 构建：`AIplayer.slnx` **0 警告 / 0 错误**。
- Release 发布：**0 警告 / 0 错误**。
- 单元测试：**315 通过 / 0 失败 / 0 跳过**（C# 测试项目，含本次新增：
  - 并发写入设置文件（8 个并发 `SaveAsync`，无临时文件残留）；
  - VoxNexus worker 池在 4 个语言对并发时不驱逐使用中的 worker；
  - `InferenceMetrics` RTF/吞吐/自适应间隔；
  - `AiProgressTracker.IsActive` 与独立翻译完成状态修复相关逻辑；
  - 四语言资源键集合完全一致。
- 自定义静态扫描：
  - 所有 XAML `Grid.Row/Column` 不越界（修复 SettingsWindow 原第 12 行越界）；
  - XAML `x:Uid` 全部存在对应 `.property` 资源键（修复 `LocalOnlyDescription` 资源键后缀）；
  - `x:Name` 无重复（模板内部除外）。

## 3. 运行时验证（使用打包目录内文件）

### 3.1 CrispASR + 打包模型

测试音频：`speech_zh_long.wav`（22.20 s，16 kHz 单声道）；FFmpeg 为包内 `asr-worker\ffmpeg\ffmpeg.exe`，CrispASR 为包内 `asr-worker\crispasr\crispasr.dll`。

| 模型 / 模式 | 模型加载 | 热态解码 | RTF | 实时倍速 | 文本 |
|---|---:|---:|---:|---:|---|
| Qwen3-ASR 1.7B Q4 / CUDA（4 线程） | 1.53 s | 0.645 s（首次 1.838 s 含预热） | **0.029** | ≈34.4× | 正确、无重复 |
| Qwen3-ASR 1.7B Q4 / CPU 4 线程 | 0.93 s | 8.529 s | **0.384** | ≈2.6× | 正确、无重复 |
| Parakeet TDT 0.6B v3 Q4 / CUDA（4 线程，44 s 音频） | 0.40 s | 0.404 s | **0.009** | ≈109× | 正确 |
| Parakeet TDT 0.6B v3 Q4 / CPU 4 线程（44 s 音频） | 0.04 s | 4.342 s | **0.099** | ≈10.1× | 正确 |

Parakeet 使用包内兼容的 `cstr` Q4_K_M 文件（部署名 `parakeet-tdt-0.6b-v3-Q4_K_M.gguf`）；本机旧 HYMP `transcribe.cpp` 导出版已被 CrispASR 拒绝加载，未纳入绿色包。

### 3.2 VoxNexus-MT（包内 CPU CLI + 包内模型）

- 通过 stdin/stdout 行协议调用 `asr-worker\voxnexus\voxnexus-mt-cli.exe`，`-s zh-Hans -t en --threads 4 --threads-batch 4`。
- 22 字中文句子输出：
  > “Artificial intelligence is changing the way we watch videos, as purely local players can perform subtitle recognition and translation without an internet connection.”
- 单句稳态 0.1–0.3 s、长句约 99.8 tokens/s、RSS 峰值约 828 MB（详见 `PERFORMANCE.md` §2）。

### 3.3 最终绿色包端到端（应用内）

从 `dist\AIplayer-2.0.0-portable-win-x64\AIplayer.exe` 直接启动（未安装）：

1. 主窗口正常创建并加载 libmpv，深色新主题/新标题栏/新侧栏/新播放栏显示正常（`screenshot.png` 即该次实测截图）。
2. 命令行传入 `resources\test\speech_zh_long.wav`：应用播放 WAV（状态“正在播放”），时间轴/进度/音量/倍速正常；播放结束后状态显示 **“播放结束”**（修复了原先回退为“未初始化”的状态映射缺陷）。
3. 设置页实测：
   - 「自动语音识别」默认 `Qwen3-ASR 1.7B Q4`、对齐模型 `qwen3-forced-aligner-0.6b-q8_0.gguf`、CrispASR 路径解析到包内 `...\asr-worker\crispasr`；
   - 「AI」默认 Provider `VoxNexus`、模型 `VoxNexus-MT-0.6B-Q4_0`、本地加速 `Auto`；
   - 窗口 1360×900 DIP 在 200% 缩放屏幕上正确按 2× 物理像素打开（2720×1800），无控件重叠/截断。
4. 通过 **AI → 生成字幕** 对 WAV 运行本地 Qwen3-ASR Q4（Auto→CUDA）：生成 2 条空档字幕；状态条显示 `已生成 2 条字幕 · RTF 0.11~0.14 · ASR 约 1.3 s`（首次含 CUDA 预热）。
5. 通过 **AI → 翻译**（VoxNexus Auto）：字幕译为英文并写入译文轨道；实测状态条显示 **`已翻译 2 条字幕 · RTF 0.11 · MT 128 chars/s`**，覆盖层与字幕列表显示 `Artificial intelligence is changing the way we watch videos.` / `I hope you like this completely offline solution.`。
6. 关于对话框显示版本 `2.0.0.0`、开发者 **略懂的大龙猫**、上游 AIMediaWorker 署名与第三方许可。

## 4. 已知限制与提示

- 包内 VoxNexus 为 **CPU** 版 CLI；`Auto` 会检测 CUDA 驱动并尝试 GPU 启动，失败时自动回退 CPU。若需要 GPU 加速翻译，请按 `docs/PERFORMANCE.md` §1.3 自行编译 CUDA 版并替换 `asr-worker\voxnexus`。
- 未附带代码签名证书：首次运行可能触发 Windows SmartScreen，请选择“更多信息 → 仍要运行”或自行签名。
- 在 4K 200% 缩放环境完成 UI/端到端验证；其他 DPI（100%/150%/300%）由同一 DPI 缩放逻辑覆盖，但未逐一实机跑测。
- 字幕摘要、VLM OCR 与通用对话需本地通用 LLM 服务（如 llama.cpp/Ollama 等），绿色包未捆绑此类模型/服务；默认 VoxNexus 仅负责字幕翻译，选中时会给出明确提示。
- 摄像头/实时字幕/录屏/WebDAV/批量字幕等原有功能保留，未在此次绿色包端到端中逐一回归。

## 5. 复现打包

```text
# 1) 在仓库根目录，准备好 asr-worker 素材（crispasr / ffmpeg / voxnexus / models）
pwsh scripts\package-portable.ps1 -WorkerDirectory D:\path\to\asr-worker -Version 2.0.0
```

脚本会执行 Release 发布（`-p:Platform=x64`）、复制运行时与模型/文档、并生成 `dist\AIplayer-2.0.0-portable-win-x64.zip`。也可使用 README 中的手动命令逐项复制。

## 6. 2.1.0 绿色包（2026-12-17）

- 版本：Package.appxmanifest 为 2.1.0.0；发布目录 dist/AIplayer-2.1.0-portable-win-x64/，压缩包 dist/AIplayer-2.1.0-portable-win-x64.zip（4,025.9 MB，543 个条目）。
- 打包命令：pwsh scripts\package-portable.ps1 -WorkerDirectory <2.0.0 包内 asr-worker>（Release、win-x64 自包含、-p:Platform=x64）。
- 校验：erify-deps.ps1 25/25 个文件字节数与 SHA-256 通过；zip SHA-256 为 8e5473d1530dab15baec62e08355309f5a163ef9e653b3851a4a03709279e798，与 .sha256 文件一致。
- 构建与测试：dotnet build AIplayer.slnx -c Debug -warnaserror 0 警告 0 错误；单元测试 337/337 通过。
- 相对 2.0.0 的主要变化见 CHANGELOG.md 2.1.0 节（工程化拆分/CI/文档、网络缓冲提示、seek 目标 OSD、字幕偏移快捷键、首块 5 秒快速出字幕）。

## 7. 2.2.0 分包发布与离线资源包（2026-12-17）

- 版本：Package.appxmanifest 为 2.2.0.0；`dotnet build -c Debug -warnaserror` 0 警告 0 错误；单元测试 351/351 通过（含新增 `OfflinePackServiceTests` 14 个用例）。
- 程序包（lite）：`dist/AIplayer-2.2.0-portable-win-x64-lite/`（不含 `asr-worker`），压缩包 `dist/AIplayer-2.2.0-portable-win-x64-lite.zip`（135.2 MB，141,762,002 字节，519 个条目），SHA-256 为 a63d8eb4059ba422693b7e24036afd9435c209136ce7db53ebc339c7df56ca26，与 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1（mpv-2.dll）通过。
- 离线资源包：`dist/AIplayer-resource-pack-v1.0.0-win-x64.zip`（3,890.8 MB，4,079,760,208 字节），根目录 `pack.json` 列出 24 个 `asr-worker` 文件，解压后合计 4,634,983,531 字节；SHA-256 为 e2e78773c437046a3875a01c8391cd194a38d36533662668f9b64d9e82934e90，与 `.sha256` 一致。
- 打包命令：`pwsh scripts\package-portable.ps1 -SkipWorker`；`pwsh scripts\package-resource-pack.ps1 -WorkerDirectory <2.1.0 包内 asr-worker> -PackVersion 1.0.0`。
- 实包验证：使用打包后的 `AIplayer.Core` 运行 `OfflinePackService` 读取 `pack.json` 成功（kind=asr-worker、version=1.0.0、24 个文件）；首次 `ImportAsync` 向空目录安装 24 个文件、4,634,983,531 字节且逐文件通过 SHA-256 校验，临时目录已清理；二次导入 24 个文件全部跳过（8.8 秒）。导入流程的 GUI 按钮尚未实机点击验证。

## 8. 2.2.1 修复版程序包（2026-12-17）

- 背景：2.2.0 实机导入时资源包已成功写入，但导入成功后保存设置时创建 `%LOCALAPPDATA%\AIplayer` 被拒，被兜底异常处理误报为「离线资源包导入错误」。已把设置保存与导入流程分离：导入成功始终显示完成状态，保存失败改为警告 InfoBar，并写入 `AppLog`；同时补齐 `EXTRACT_FAILED` / `INSTALL_FAILED` 的中文错误提示与日志。
- 版本：Package.appxmanifest 为 2.2.1.0；`dotnet build -c Debug -warnaserror` 0 警告 0 错误；单元测试 351/351 通过。
- 程序包（lite）：`dist/AIplayer-2.2.1-portable-win-x64-lite/`（不含 `asr-worker`），压缩包 `dist/AIplayer-2.2.1-portable-win-x64-lite.zip`（135.2 MB，141,766,447 字节），SHA-256 为 f1322c5315c6ae5cb1371c5ad1c094f460f5b73715c6fbb0cec2020f1c24ee91，与 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1 通过。
- 离线资源包 v1.0.0 未变更，与 2.2.1 程序包直接配套使用。

## 9. 2.2.2 修复版程序包（2026-12-17）

- 背景：2.2.1 实机仍出现「设置保存失败：Access to the path '...\AppData\Local\AIplayer\settings.json.*.tmp' is denied」。绿色包不应依赖 AppData 写入权限：已改为便携版默认将 `settings.json` 保存在程序目录（与 `asr-worker` 同级），程序目录不可写时才回退到 `%LOCALAPPDATA%\AIplayer\settings.json`；读取兼容旧 LocalAppData 设置并在下次保存时迁移。日志同理：优先程序目录 `Logs\`，不可写时回退 `%LOCALAPPDATA%\AIplayer\Logs`。之前手动创建的 `%LOCALAPPDATA%\AIplayer` 空目录已删除。
- 版本：Package.appxmanifest 为 2.2.2.0；`dotnet build -c Debug -warnaserror` 0 警告 0 错误；单元测试 357/357 通过（新增 `SettingsServiceFallbackTests` 6 个用例）。
- 程序包（lite）：`dist/AIplayer-2.2.2-portable-win-x64-lite/`（不含 `asr-worker`），压缩包 `dist/AIplayer-2.2.2-portable-win-x64-lite.zip`（135.2 MB，141,773,432 字节），SHA-256 为 a6394e3778f1db5b70cb5083525b42ae2e66507a901f1f194d2bab269c86d033，与 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1 通过。
- `package-portable.ps1` 新增 `-NoRestore` 开关，可在无网络/离线环境跳过 NuGet restore 直接发布。
- 离线资源包 v1.0.0 未变更，与 2.2.2 程序包直接配套使用。

## 10. 2.3.0 播放体验重做与字幕续跑修复（2026-12-17）

- 背景：修复转写中拖动进度条/跳转后不再生成字幕（布尔完成标记掩盖未覆盖区间），改用 `SubtitleCoverageMap` 微秒区间跟踪；seek 后 350 ms 防抖续跑、首句准备延迟 600 ms；`recent.json` / `favorites.json` 改为程序目录优先，避免写入 AppData 被拒；重做播放界面与双层控制栏。
- 版本：Package.appxmanifest 为 2.3.0.0；发布包 `AIplayer.exe` FileVersion 2.3.0.0；`dotnet build -c Release -warnaserror` 0 警告 0 错误；单元测试 364/364 通过（新增 `SubtitleCoverageTests` 6 个用例与历史记录回退用例）。
- 程序包（lite）：`dist/AIplayer-2.3.0-portable-win-x64-lite/`（不含 `asr-worker`），压缩包 `dist/AIplayer-2.3.0-portable-win-x64-lite.zip`（141,818,256 字节），SHA-256 为 432f05023fdce568fe2bc96f2f3fac1fe336d97c06d36604e60f2517f4589e08，与 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1 通过；`screenshot.png` 已更新为新版界面。
- 实机验证：Debug 指定 asr-worker 测试 55 s 中文 WAV，自动字幕开启，转写中跳到 41 s 再跳回 13 s，日志依次出现 `AI_SEEK_RESTART`、`AI_PIPELINE_START`、`ASR_GENERATION_COVERAGE_ADDED`（41 s 覆盖到 EOF 3 条、13 s 覆盖到 EOF 11 条）；Release 打包程序启动 6 秒无崩溃，`WINDOW_SIZE_APPLIED preferred=1280x820 scale=2 applied=2560x1640`，未创建 `%LOCALAPPDATA%\AIplayer`。
- 已知限制：真实 WinUI Slider 鼠标拖动未由自动化截获（PowerShell 合成鼠标坐标受 DPI 影响），但 Slider 释放与时间线跳转共用 `SeekAndRestartAi` / `ScheduleRestartAfterSeek` 路径，时间线跳转已实机验证。
- 离线资源包 v1.0.0 未变更，与 2.3.0 程序包直接配套使用。

## 11. 2.4.0 识别/翻译质量与设备预设（2026-12-18）

- 内容：自适应 VAD 切块（`SpeechActivityChunker`）、子句标点优先断句、完整句 + 上下文 + 术语表翻译流水线（VoxNexus 默认，TranslationModel/LLM 兼容）、Qwen3-ASR 0.6B 模型、硬件显存探测与按档位预设、设置页重做（卡片分组、硬件与推荐配置卡片、术语表、高级路径折叠）。
- 版本：`AIplayer/Package.appxmanifest` 为 `2.4.0.0`；发布包 `AIplayer.exe` FileVersion `2.4.0.0`；`dotnet build AIplayer.slnx -c Release -warnaserror -p:NuGetAudit=false` 0 警告 0 错误；单元测试 `TOTAL=383 PASSED=383 FAILED=0 SKIPPED=0`（新增 VAD 4、断句、翻译流水线 7、设备预设 7 等用例）。
- 程序包（lite）：`dist/AIplayer-2.4.0-portable-win-x64-lite/`（不含 `asr-worker`），压缩包 `dist/AIplayer-2.4.0-portable-win-x64-lite.zip`（141,901,496 字节），SHA-256 为 `e585bdd34d21930e2ffce6532c2a636481dcc346a9bf4dd9a44d08bf352c6b49`，与本目录 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1 通过。
- 实机 smoke test：便携包复制到 scratch 空目录启动 6 秒存活、未崩溃；自动生成 `settings.json`（SchemaVersion 12），`DevicePreset` 写入 `GpuName=Tesla T10`、`VramMegabytes=16384`、`CudaAvailable=true`、`Tier=nvidia-12gb-plus`，预设为 `Asr.Model=Qwen3Asr17B` / `Asr.Device=Cuda` / `Llm.VoxNexusAcceleration=Gpu`；未写入 `%LOCALAPPDATA%\AIplayer`。
- 说明：本机为 Tesla T10 16 GB，8 GB 档位（Qwen3-ASR 0.6B CUDA + VoxNexus CPU）按显存预算规则实现并有单元测试覆盖，但未在 8 GB N 卡实机做吞吐/显存峰值实测；设置界面通过 XAML 编译、全部 x:Uid 资源存在性校验与启动 smoke test，未完成 GUI 截图级视觉检查（本机桌面接管授权被关闭，未继续打扰用户）。
- 离线资源包：`AIplayer-resource-pack-v1.0.0-win-x64.zip` 未变更，仍含 Qwen3-ASR 1.7B、Q8_0 对齐器、Parakeet、VoxNexus；不含新增的 Qwen3-ASR 0.6B。未手动改选 ASR 时，如果 8 GB/CPU 预设的 0.6B 文件缺失会回退到已安装的 1.7B，可在设置页在线安装补全 0.6B 或等待后续资源包。

## 12. 2.5.0 完整字幕状态、缺口自动补齐与完整 SRT 导出（2026-12-18）

- 内容：`SubtitleCoverageMap` 增加缺失区间/完整覆盖计算（已有 cue 合并计为覆盖）；拖动跳转打断后到达 EOF 自动定位最早缺口，通过 FFmpeg `-ss`/`-t` 有界解码补齐（不重跑后缀），补齐完成自动进入可导出状态；新增 `SubtitleTrackNormalizer` 排序、去重、重叠裁剪并在每次生成/补齐结束与导出时应用；字幕面板显示完整字幕提示条与导出按钮，文件菜单提供「导出完整 SRT…」，四语言资源补齐。
- 版本：`AIplayer/Package.appxmanifest` 为 `2.5.0.0`；发布包 `AIplayer.exe` FileVersion `2.5.0.0`；`dotnet build AIplayer.slnx -c Release -warnaserror -p:NuGetAudit=false` 0 警告 0 错误；单元测试 `TOTAL=397 PASSED=397 FAILED=0 SKIPPED=0`（新增覆盖/缺口 6 个、完整导出与归一化 8 个用例）。
- 程序包（lite）：`dist/AIplayer-2.5.0-portable-win-x64-lite/`（不含 `asr-worker`），压缩包 `dist/AIplayer-2.5.0-portable-win-x64-lite.zip`（141,932,253 字节），SHA-256 为 `7876ca690bed184fa7d21552d2e3089161cb610a0fcdf03cde64b00426aa9497`，与 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1 通过。
- 实机 smoke test：便携包复制到 scratch 空目录启动 6 秒存活、未崩溃；自动生成 `settings.json`（SchemaVersion 12，Tier `nvidia-12gb-plus`，`Asr.Model=Qwen3Asr17B`），未写入 `%LOCALAPPDATA%\AIplayer`。
- 有界解码验证：FFmpeg 对 10 秒单声道 16 kHz 合成音频执行 `-ss 2 -t 3.5` 输出 224,000 字节 f32le PCM（精确 3.5 秒），与单元测试中的 `BuildArguments` 断言一致。
- 说明：本机桌面接管授权仍关闭，未进行 GUI 截图级视觉检查；XAML 编译、四语言资源键一致性、397 项单元测试、GitHub 便携包启动 smoke test 已通过，未在真实拖动场景下做人工端到端验收。

## 13. 2.6.0 离线包 0.6B、选择性导入与 mpv 风格 UI 重做（2026-12-18）

- 内容：Qwen3-ASR 0.6B（`Qwen3-ASR-0.6B-Q4_K_M.gguf`，669,367,968 字节）纳入 `dependencies.json`、`ModelIntegrity`、`THIRD_PARTY_NOTICES.md` 与离线资源包 v1.1.0；新增 `OfflinePackSelectionDialog` 按模型勾选导入（Qwen3-ASR 自动锁定配套 Q8_0 对齐器，运行时文件始终安装），`OfflinePackService.ImportAsync` 支持选择性校验/解压/提交并兼容旧 v1.0.0 包；播放界面参考 mpv 重做为全出血视频区、紧凑 chrome、贴底 docked 播放条与默认收起的侧栏/时间线（schema 13 迁移）；设置页重排为 8 分区并本地化全部枚举选项与 ASR 模型说明；修复空闲时原生视频宿主遮挡空状态。
- 版本：`AIplayer/Package.appxmanifest` 为 `2.6.0.0`；发布包 `AIplayer.exe` FileVersion `2.6.0.0`；Debug 与 Release `-warnaserror` 均 0 警告 0 错误；单元测试 `TOTAL=401 PASSED=401 FAILED=0 SKIPPED=0`（新增离线包选择性导入、空/非法选择、旧包兼容、schema 13 迁移等用例）。
- 程序包（lite）：`dist/AIplayer-2.6.0-portable-win-x64-lite/`（不含 `asr-worker`，含更新后的 `screenshot.png`），压缩包 `dist/AIplayer-2.6.0-portable-win-x64-lite.zip`（142,102,426 字节），SHA-256 为 `e917f3c274a4078d4a66e0451bbc556a352a8af3ecebf02273565128548a2fe2`，与 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1 通过；包内无 `settings.json` / `recent.json` / `Logs`。
- 离线资源包：`dist/AIplayer-resource-pack-v1.1.0-win-x64.zip`（4,721,258,296 字节，约 4.40 GiB），SHA-256 为 `50c4f8d10b7d26e14a0720e275b81ee71dd8f1485efe5331f0a236dbaa31c521`，与 `.sha256` 一致；`pack.json` 版本 `1.1.0`，共 25 个文件（20 个运行时 + 5 个模型），5 个模型权重合计 4,042,917,184 字节。
- 实机 GUI 验证（便携包，Windows 200% DPI 缩放，1810×1000 物理像素 / 905×500 DIP 窗口）：启动后空状态（圆环播放图标 + 标题 + 提示）正确显示；以命令行参数打开 5 秒合成 H.264/AAC 测试视频后原生视频画面正常显示，贴底播放条、时间进度共行、音轨/字幕下拉与遥测单行排列；设置窗口 8 个分区逐页截图检查，枚举下拉显示中文本地化标签（跟随系统 / 深色 / 自动（推荐）/ 关闭），ASR 模型说明显示中文；「导入离线资源包…」选择 v1.1.0 资源包后正确弹出模型选择框（资源包版本 1.1.0 · 25 个文件 · 解压后 4.94 GB；默认勾选 Qwen3-ASR 1.7B + 锁定对齐器 + VoxNexus = 已选 3 项 / 23 个文件 / 3.93 GB；滚动后可见 0.6B、Parakeet 与锁定的 Q8_0 对齐器行），点击取消未执行安装，目标目录未产生 `asr-worker`。
- 说明：本机为 Tesla T10 16 GB，8 GB NVIDIA 实机显存/吞吐仍未实测；离线包选择对话框验证到「选择模型并取消」为止，未在本机真实写入 4.5 GB 模型（选择性导入的校验、提交与错误分支由单元测试覆盖）；旧 `AIplayer-resource-pack-v1.0.0-win-x64.zip` 仍保留在 `dist` 供兼容验证。

## 14. 2.6.1 启动性能优化（2026-12-18）

- 内容：`App` 启动时同步单次读取设置并直接创建主窗口，硬件探测与设备预设移至首帧后的后台任务（AI 流水线启动前通过 `IAiWorkflowHost.StartupPreparation` 等待）；`HardwareCapabilityService` 改为注册表显存优先，`nvidia-smi` 仅在 NVIDIA 显存未知且存在 CUDA 运行时时调用并带 800 ms 硬超时；`SettingsJsonContext` 源生成设置 JSON 元数据；打包脚本移除 PDB 与未支持的 80 个 WinUI 界面语言 MUI 目录。
- 版本与测试：`AIplayer/Package.appxmanifest` 为 `2.6.1.0`，`AIplayer.exe` FileVersion `2.6.1.0`；Debug 与 Release `-warnaserror` 均 0 警告 0 错误；单元测试 `TOTAL=401 PASSED=401 FAILED=0 SKIPPED=0`。
- 程序包（lite）：`dist/AIplayer-2.6.1-portable-win-x64-lite/`（358 个文件、9 个顶层目录、345.1 MiB；无 PDB、保留 5 个语言目录、不含 `asr-worker`），压缩包 `dist/AIplayer-2.6.1-portable-win-x64-lite.zip`（140,242,489 字节），SHA-256 为 `b61c5adad84b449adfef95df053e6ec91d5c2ae430d30281af1dd0ce76a499ab`，与 `.sha256` 一致；`verify-deps.ps1 -ExcludeAsrWorker` 校验 1/1 通过；包内无 `settings.json` / `recent.json` / `Logs`。离线资源包仍为 v1.1.0，未改动模型/运行时，无需重新下载。
- 启动实测（本机 x64 Win11，200% DPI，便携包副本，外部按 `WinUIDesktopWin32WindowClass` 出现且 `DwmGetWindowAttribute(14)==0` 计时）：首次启动 HWND 261 ms / 可见 481 ms / 去 cloak 显示 605 ms；暖启动两次 HWND 204–210 ms / 可见 396 ms / 去 cloak 显示 504–506 ms；显示时工作集约 227–229 MB。`Logs/app.jsonl` 的 `STARTUP_UI_TIMING`：首次 `total=534.6 ms`（`app-constructor=103.6`、`settings-load-end=110.6`、`app-xaml-end=120.6`、`xaml-ready=283.3`、`window-activated=439.2`、`first-ui-frame=533.7`、`window-revealed=534.6`），暖启动 `total=474.8 / 464.5 ms`（`settings=65.0 / 63.2 ms` 含首次设置反序列化 JIT，`MainWindow through XAML=104.3 / 102.0 ms`，`window activation -> first UI frame=89.4 / 91.0 ms`）。2.6.0 基线暖启动 UI 首帧 540.3–547.9 ms / 外部显示 565–588 ms；全新拷贝首启外部 728 ms。
- 瓶颈归因：2.6.0 的启动关键路径依次受 `HardwareCapabilityService.Detect()`（无条件 `nvidia-smi`，最坏 2.5 s 超时且同步 `ReadToEnd` 阻塞）与设置读取（`LoadTheme` + `LoadAsync` 双次解析）拖累；WinUI 应用框架自身的首帧合成（约 89–96 ms）与 XAML 初始化（约 80–87 ms）属正常范围，不是架构不合理。
