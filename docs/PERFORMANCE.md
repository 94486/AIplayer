# 本机性能实测与 VoxNexus Windows 构建

测试日期：2026-12-17（模型与翻译基准），2026-12-22 更新运行时资源治理与性能遥测说明，2026-12-28 补充 3.5.0 Cohere / Qwen3-ASR 1.7B 实测
适用版本：AIplayer 3.5.2 / 离线资源包 v2.0.0（下文第 1–4 节保留旧版历史实测，仅作参考）
测试设备：Intel Core i7-14650HX（16 核 / 24 线程）、32 GB 内存、NVIDIA Tesla T10 16 GB（CUDA 12.8 运行库可用，无 nvcc）
系统/运行时：Windows x64、CrispASR v0.8.61 CUDA 构建（Cohere 实测）；旧节为 v0.8.29

## 0. 3.5.0 Cohere / Qwen3-ASR 1.7B 实测（2026-12-28）

环境：Tesla T10 16 GB，随包 CrispASR v0.8.61 CUDA 运行时，29.3 s 英文 16 kHz 单声道样本，C ABI 原生探针 4 线程：

| 模型 / 设备 | 转写耗时 | RTF | 输出 |
|---|---:|---:|---|
| Cohere Transcribe 2.0 2B Q4_K / CUDA | 0.749 s | ≈0.026 | 1 段 50 词，含词级时间戳 |
| Qwen3-ASR 1.7B Q4_K_M / CUDA | 1.239 s | ≈0.042 | 1 段，49 词文本；原生词级时间为 -1（仅段级时间戳） |
| Parakeet TDT 0.6B v3 Q4_K_M / CUDA | 0.343 s | ≈0.012 | 1 段，TDT 原生时间戳 |

结论：3.5.0 的两个主模型 CUDA 均可快速完成转写；Cohere 2B 自带词级时间戳，Qwen3-ASR 1.7B 通过应用内 CJK 单字 / 拉丁词均匀分配时间与标点切句生成可读字幕，不依赖独立对齐器。`RuntimeResourceGovernor` 预算为 Cohere 2B 3800 MiB、Qwen3-ASR 1.7B 5200 MiB、Parakeet 1500 MiB（另加 512 MiB 余量）。8 GB 真机与端到端（解码 + ASR + 翻译 + 播放）耗时、Qwen CPU 耗时仍未实测。

> 以下第 1–4 节为 3.0–3.4 历史记录（Qwen3-ASR / v0.8.29），Qwen3 相关数据不再适用于 3.5.0 默认配置。

> 说明：`RTF = 解码耗时 / 音频时长`，越小越好，0.1 表示 10 倍实时。

## 1. VoxNexus-MT-0.6B Windows 构建命令

源码：<https://github.com/VoxNexusAI/voxnexus-mt.cpp>（本次构建基于 v0.1.3 / ggml 8531fe2）
模型：`VoxNexus-MT-0.6B-Q4_0.gguf`（346 MB）

### 1.1 前置条件

- Visual Studio 2022/2026 Build Tools，勾选「使用 C++ 的桌面开发」（MSVC x64 + Windows 10/11 SDK）
- CMake 3.14+、Ninja（VS Build Tools 自带：`...\Common7\IDE\CommonExtensions\Microsoft\CMake\`）
- Git
- GPU 构建额外需要：NVIDIA CUDA Toolkit 12.x（含 `nvcc.exe`）与对应驱动

在「x64 Native Tools Command Prompt for VS」中执行（确认 `cl`、`cmake`、`ninja` 在 PATH；若没有，可把
`<VS>\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin` 与 `...\CMake\Ninja` 加入 PATH）。

### 1.2 CPU 版（本机已验证）

```bat
git clone https://github.com/VoxNexusAI/voxnexus-mt.cpp.git
cd voxnexus-mt.cpp

cmake -S . -B build-win-cpu -G Ninja ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DGGML_NATIVE=ON ^
  -DLLAMA_BUILD_SERVER=OFF ^
  -DLLAMA_BUILD_TESTS=OFF ^
  -DLLAMA_BUILD_EXAMPLES=OFF ^
  -DLLAMA_CURL=OFF ^
  -DLLAMA_BUILD_TOOLS=ON ^
  -DLLAMA_BUILD_COMMON=ON

cmake --build build-win-cpu --target voxnexus-mt-cli --parallel
```

本机实测：配置约 24 s，编译约 85 s（16 核并行），生成：

```text
build-win-cpu\bin\
  voxnexus-mt-cli.exe
  voxnexus-mt.dll
  llama.dll
  ggml.dll
  ggml-base.dll
  ggml-cpu.dll
```

### 1.3 CUDA GPU 版（适用于 Tesla T10 / Turing sm_75）

```bat
cmake -S . -B build-win-cuda -G Ninja ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DGGML_CUDA=ON ^
  -DCMAKE_CUDA_ARCHITECTURES=75 ^
  -DCMAKE_CUDA_COMPILER="C:\Program Files\NVIDIA GPU Computing Toolkit\CUDA\v12.8\bin\nvcc.exe" ^
  -DGGML_NATIVE=ON ^
  -DLLAMA_BUILD_SERVER=OFF ^
  -DLLAMA_BUILD_TESTS=OFF ^
  -DLLAMA_BUILD_EXAMPLES=OFF ^
  -DLLAMA_CURL=OFF ^
  -DLLAMA_BUILD_TOOLS=ON ^
  -DLLAMA_BUILD_COMMON=ON

cmake --build build-win-cuda --target voxnexus-mt-cli --parallel
```

- `CMAKE_CUDA_ARCHITECTURES` 按显卡调整：Turing（Tesla T10/RTX 20 系）= `75`；Ampere = `80;86`；Ada = `89`；多卡可分号写 `75;80;86;89`。
- 本机只安装了 CUDA 头文件/库，没有 `nvcc.exe`，因此 GPU 版命令未在本机执行；CPU 版命令与产物已实际验证。
- CUDA 运行还需 `cudart64_*.dll` / `cublas64_*.dll` / `cublasLt64_*.dll` 与 `ggml-cuda.dll`（构建产物在 `bin\`，或使用 CUDA 运行时 DLL）。应用内 `VoxNexus acceleration = Auto/Gpu` 时会自动追加 `--n-gpu-layers -1`；2.7.1 起预设/设置页按运行时目录是否存在 `ggml-cuda*.dll` 判断 GPU 后端，显式 `GPU` worker 失败也会回退 CPU。

### 1.4 放入播放器

```powershell
# 把 bin 下所有 exe/dll 放到播放器的 asr-worker\voxnexus
Copy-Item .\build-win-cpu\bin\* "<AIplayer>\asr-worker\voxnexus\" -Force
# 模型放到 asr-worker\models\VoxNexus-MT-0.6B-Q4_0.gguf（或设置页单独指定路径）
```

验证：

```bat
build-win-cpu\bin\voxnexus-mt-cli.exe --version
build-win-cpu\bin\voxnexus-mt-cli.exe -m VoxNexus-MT-0.6B-Q4_0.gguf --list-languages
```

## 2. VoxNexus-MT-0.6B Q4_0 实测（Windows CPU，4 线程）

命令参数与播放器一致：`-m model -s src -t tgt --max-input-tokens 512 --max-output-tokens 512 --threads 4 --threads-batch 4`，常驻进程通过 stdin/stdout 逐行请求。

| 项目 | 结果 |
|---|---:|
| 进程启动 + 模型加载 + 首句翻译（zh→en） | 0.82 s |
| 进程启动 + 模型加载 + 首句翻译（en→zh） | 0.70 s |
| 稳态单句延迟（zh→en，5 句典型字幕） | 115 / 160 / 213 / 222 / 799 ms，平均 302 ms |
| 稳态单句延迟（en→zh，4 句典型字幕） | 147 / 152 / 168 / 692 ms，平均 289 ms |
| 8 线程 zh→en 平均（5 句） | 239 ms（4 线程 302 ms，样本较小） |
| 进程内存（工作集 / 峰值） | 748 MB / 828 MB |
| 长句（28 输入 token → 31 输出 token） | 编码 60.8 ms，首 token 74.3 ms，解码 310.8 ms（**99.8 tokens/s**），总计 371.6 ms |

译文示例（均语义正确）：
- 「请问最近的地铁站在哪里？」→ “Where is the nearest subway station?”
- “This movie has a wonderful story and natural performances.” → 「这部电影有着精彩的剧情和出色的表演。」

结论：在本机纯 CPU 下，VoxNexus 0.6B Q4 对普通字幕句可做到约 **0.1–0.3 s/句**（含 IPC 与逐行进程通信），首句冷启动约 0.8 s，常驻 worker 后完全跟得上实时字幕；GPU 版构建完成后预计更低（未在本机实测）。

## 3. Parakeet TDT 0.6B v3 Q4 实测

模型：`parakeet-tdt-0.6b-v3-q4_k.gguf`（CrispASR 兼容版）
- 来源：`https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF`
- 大小：417,894,912 字节（399 MiB）
- SHA-256：`addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1`
- 部署名：`parakeet-tdt-0.6b-v3-Q4_K_M.gguf`
- 调用：CrispASR v0.8.29，backend=`parakeet`，16 kHz 单声道 float PCM

测试音频：JFK 英文公开样本 11.00 s（`jfk.wav`）及循环拼接 44.00 s（`jfk_44s.wav`），识别文本正确（22 词，标点完整）。

| 模式 | 音频 | 加载 | 热态耗时 | RTF | 实时倍速 | 进程内存（WS / 峰值） |
|---|---:|---:|---:|---:|---:|---:|
| CPU 4 线程 | 11.00 s | 0.04 s | **1.014 s**（3 次：1.217 / 1.023 / 1.014） | 0.092 | ≈10.8× | 844 / 856 MB |
| CPU 4 线程 | 44.00 s | 0.04 s | **4.342 s**（3 次：4.515 / 4.358 / 4.342） | 0.099 | ≈10.1× | 1295 / 1312 MB |
| **CUDA GPU**（4 host 线程） | 11.00 s | 0.40 s | **0.119 s**（热态 3 次：0.268 / 0.119 / 0.139） | 0.011 | ≈92× | 500 / 1312 MB |
| **CUDA GPU**（4 host 线程） | 44.00 s | 0.40 s | **0.404 s**（3 次：0.427 / 0.421 / 0.404） | 0.009 | ≈109× | 509 / 1312 MB |

显存占用（nvidia-smi `memory.used` 差值，Tesla T10 16 GB，桌面其他占用约 158 MB）：
- 会话加载后 GPU 总占用 ≈ 719 MB（模型 + CUDA 上下文增量约 561 MB）
- 首次推理后 GPU 总占用 ≈ 1343 MB（含工作缓冲，增量约 1.19 GB）

结论：Parakeet Q4 在 CPU 上就达到约 10 倍实时；启用 CUDA 后约 **0.01 RTF（约 90–110 倍实时）**，44 秒音频 0.4 秒完成；GPU 会话加载 0.4 秒，常驻缓存后几乎无感。

## 4. Qwen3-ASR 1.7B 实测（Q4_K_M 默认模型 + Q8_0 参考）

> 绿色版默认模型为 `Qwen3-ASR-1.7B-Q4_K_M.gguf`（1,607,208,832 B，SHA-256 `c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626`，`architecture=qwen3asr`，音频编码器保留 Q8_0）。Q4 行为 2026-12-17 实际下载该模型后的复测；Q8_0 为同机旧模型参考。

| 模式 | 音频 | 模型加载 | 热态耗时 | RTF | 实时倍速 | 识别结果 |
|---|---:|---:|---:|---:|---:|---|
| **Q4 / CUDA GPU（4 host 线程）** | 22.20 s | 1.53 s | **0.645 s**（首跑 1.838 s 预热） | **0.029** | **≈34.4×** | 中文长句完整、无重复 |
| **Q4 / CPU 4 线程** | 22.20 s | 0.93 s | **8.529 s**（首次 9.25 s） | **0.384** | **≈2.6×** | 同上 |
| Q8 / CUDA GPU（4 host 线程） | 22.20 s | 2.22 s | 0.68 s | 0.031 | ≈33× | 同上；显存增量 ≈ 6.1 GB |
| Q8 / CPU 4 线程 | 22.20 s | — | 7.65 s | 0.345 | ≈2.9× | 同上；RSS 峰值约 3.21 GB |
| Q8 / CPU 8 线程 | 22.20 s | — | 7.47 s | 0.337 | ≈3.0× | — |
| Q8 / CPU 12 线程 | 22.20 s | — | 7.13 s | 0.321 | ≈3.1× | — |

- Q4 模型加载比 Q8 更快（CUDA 1.53 s vs 2.22 s），CPU 4 线程解码速度与 Q8 接近（0.384 vs 0.345 RTF）；GPU 下达到约 **0.03 RTF**（约 34 倍实时）。
- GPU 相对 4 线程 CPU 约 **13 倍** 加速；CPU 4→8 线程几乎没有收益，4 线程是合理默认值。
- 上述 RTF 只含 CrispASR 模型转写，不含 FFmpeg 解码、Qwen3 强制对齐与翻译耗时。

## 5. 推荐显存与内存

以下为「同一时间只运行应用 + 系统」的推荐值；若浏览器/游戏/其他推理服务同时占用 GPU，请选中高档：

| 模型 | 量化/大小 | 运行模式 | 最低 | 推荐 | 备注 |
|---|---|---|---|---:|---:|---|
| **Parakeet TDT 0.6B v3** | Q4_K / 399 MB | CPU | 4 GB 内存 | 8 GB 内存 | 实测峰值 RSS 约 1.3 GB |
| | | CUDA GPU | **2 GB 显存** | **4 GB 显存** | 实测增量约 1.2 GB，含上下文留余量 |
| **Qwen3-ASR 1.7B** | Q4_K_M / 1.50 GiB | CPU | 6 GB 内存 | 8 GB 内存 | Q8 实测峰值 RSS 3.2 GB，Q4 预计 ~2.3 GB |
| | | CUDA GPU | **6 GB 显存** | **8 GB 显存** | Q8 实测峰值 ~6.1 GB；Q4 预计 ~4.5–5 GB |
| **VoxNexus-MT-0.6B** | Q4_0 / 346 MB | CPU | 2 GB 内存 | 4 GB 内存 | 实测峰值 RSS 828 MB |
| | | CUDA GPU | **2 GB 显存** | **4 GB 显存** | 0.6B Q4，按模型体积与上下文估计（本机未测 GPU） |

### 整机配置建议

- **纯 CPU 全本地（ASR + VoxNexus + 播放器，不同时加载多个 ASR 模型）**：最低 8 GB，推荐 **16 GB 内存**；无需独立显卡。
- **GPU 加速全本地**：最低 **8 GB 显存 / 16 GB 内存**；推荐 **12–16 GB 显存 / 32 GB 内存**。
  - 只同时热驻留一个 ASR 模型（应用即如此：Qwen3 与 Parakeet 切换时会释放旧会话）：Parakeet Q4（~1.2 GB）+ VoxNexus（~1–1.5 GB）+ 播放器/桌面 ≈ 3–4 GB 显存，8 GB 显存可用；Qwen3 Q4（~5 GB）+ VoxNexus + 桌面/视频解码 ≈ 7–8 GB，建议 12 GB 以上更稳。
  - 本机 **Tesla T10 16 GB + 32 GB 内存** 对当前默认组合（Qwen3-ASR 1.7B Q4 + VoxNexus 0.6B Q4）余量充足；若只用 Parakeet Q4 + VoxNexus，显存需求更低。
- 若要在 GPU 上同时跑其他大模型（如 Hy-MT3-1.8B Q4 或更大 LLM），建议额外预留 4–8 GB 显存与 8 GB 内存。


## 6. 设备预设与未实测项

- 本机实测：Tesla T10 16 GB，`nvidia-smi` 返回 16384 MB；启动后设备预设写入 `tier=nvidia-12gb-plus`，ASR = Qwen3-ASR 1.7B（CUDA）；翻译加速因随包运行时无 `ggml-cuda*.dll` 写入 `VoxNexus CPU`（日志 `voxGpuBackend=False`），替换 CUDA 版运行时后才推荐 GPU。
- 8 GB NVIDIA 预设：Qwen3-ASR 0.6B（CUDA）+ Qwen3 ForcedAligner Q8_0 + VoxNexus CPU。该档位按显存预算实现并有单元测试覆盖，**未在 8 GB 真机做吞吐/显存峰值实测**。
- 未实测项：Qwen3-ASR 0.6B 的 RAM/显存/吞吐、Qwen3 ForcedAligner 单独占用、VoxNexus CUDA 版 GPU 耗时、整机端到端（解码 + ASR + 对齐 + 翻译 + 播放）分段耗时。
- 完整模型清单、量化与分场景内存/显存估算见 [`MODELS_AND_MEMORY.md`](MODELS_AND_MEMORY.md)。

## 7. 运行时性能遥测（2.8.0）

播放/转写期间的运行数据会异步追加到 `Logs/performance.jsonl`（后台串行写盘，不阻塞推理/UI 线程），不记录媒体名或路径；单文件超过 5 MiB 轮转到 `performance.previous.jsonl`，设置页「诊断」层可查看汇总、最近会话、导出诊断包（`performance.jsonl` + `app.jsonl`），或通过「记录性能历史」开关停止写入（已有日志保留）。

- `asr_sample`：转写耗时、RTF、音频时长、工作集内存（同类采样限频，避免刷盘）。
- `translation_sample`：翻译耗时、字符/秒、工作集内存。
- `session`：一次字幕管线/重译/摘要/批次的模型与设备（`asrModel`、`asrDevice`、`alignerDevice`、`translationProvider`、`translationBackend`）、总耗时、条目数、进程内存、GPU 总量/已用/空闲与降级原因 `fallbackReason`。

模型切换前会经 `RuntimeResourceGovernor` 估算：可用显存不足时先降级对齐器，再降级 ASR，原因同时写入运行状态与 `session.fallbackReason`。性能数据用于对比同一模型/设备在不同版本或不同机器上的表现；当前未在 8 GB N 卡上实测，相关估算与降级阈值仍属工程策略。
