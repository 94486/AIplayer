# AIplayer 模型清单与内存/显存需求

> 适用版本：**AIplayer 3.0.0 / 离线资源包 v1.1.0**（2026-12-22）
> 口径：模型文件大小取自 `dependencies.json` 与模型卡；CPU 内存为进程工作集/峰值 RSS，CUDA 显存为模型会话增量。除特别标注“实测”外，均为按文件体积与运行时开销做的**工程估算**，不是保证值。

## 1. 结论速览

- 当前应用使用的本地 AI 模型共 **5 个 GGUF**：3 个 ASR、1 个强制对齐器、1 个翻译模型；**v1.1.0 离线资源包已全部包含**，导入时可勾选需要的模型（Qwen3-ASR 会自动带上 Q8_0 对齐器）。v1.0.0 旧包只含其中 4 个（不含 `Qwen3-ASR-0.6B`），仍可导入但需按需在线补装 0.6B。
- 没有云端模型，也没有内置 OCR / 摘要 / 向量模型权重。截图 OCR 使用 Windows 自带 `Windows.Media.Ocr`；VLM OCR 与字幕摘要需要用户自行配置外部本地 LLM。
- 显存最紧张的是 **Qwen3-ASR + Q8_0 对齐器** 同驻留：对齐器默认跟随 ASR 的设备选择（Auto），也可在设置页单独指定 CPU / CUDA；`RuntimeResourceGovernor` 会在加载前检查可用显存，紧张时先把对齐器降到 CPU、仍不足再把 ASR 降到 CPU，并记录降级原因。切换 ASR 模型或关闭会话会释放对齐器原生缓存。
- 随包 VoxNexus 是 **CPU 版 CLI**，默认不占显存；2.7.1 起预设与设置摘要会检测运行时目录是否存在 `ggml-cuda*.dll`，无 CUDA 后端时直接推荐并显示 `CPU`，显式 `GPU` / `Auto` 失败也会回退 CPU。只有自行替换为 CUDA 版 CLI 后才需要给 VoxNexus 留显存。

## 2. 模型清单（名称 / 量化 / 大小）

| 用途 | 模型 | 量化（应用显示 / 实际） | 文件名 | 大小 | v1.1.0 离线包 |
|---|---|---|---|---:|---|
| 默认 ASR | Qwen3-ASR 1.7B | 标称 `Q4_K_M`；源文件/模型卡为 `Q4_K` 混合量化 | `Qwen3-ASR-1.7B-Q4_K_M.gguf` | 1,607,208,832 B<br>≈ 1.50 GiB（1.61 GB） | 有 |
| 轻量 ASR | Qwen3-ASR 0.6B | 标称 `Q4_K_M`；源文件 `q4_k`，同 1.7B 混合配方 | `Qwen3-ASR-0.6B-Q4_K_M.gguf` | 669,367,968 B<br>≈ 0.62 GiB（0.67 GB） | 有 |
| 可选 ASR | Parakeet TDT 0.6B v3 | 标称 `Q4_K_M`；源文件/模型卡为 `Q4_K` | `parakeet-tdt-0.6b-v3-Q4_K_M.gguf` | 417,894,912 B<br>≈ 0.39 GiB（0.42 GB） | 有 |
| Qwen3 强制对齐 | Qwen3-ForcedAligner 0.6B | `Q8_0` | `qwen3-forced-aligner-0.6b-q8_0.gguf` | 985,594,624 B<br>≈ 0.92 GiB（0.99 GB） | 有 |
| 默认翻译 | VoxNexus-MT 0.6B | `Q4_0` | `VoxNexus-MT-0.6B-Q4_0.gguf` | 362,850,848 B<br>≈ 0.34 GiB（0.36 GB） | 有 |

> 量化说明：Qwen3-ASR 的 `Q4_K/Q4_K_M` 不是整模统一 4-bit。按 cstr 模型卡的配方，LLM 主体为 Q4_K，`attn_v`/`ffn_down` 等敏感张量为 Q6_K，音频编码器保留 Q8_0，部分音频投影为 F16；Parakeet 源文件与模型卡标注为 Q4_K（应用显示 Q4_K_M）。
> 磁盘总量：v1.1.0 离线包内 5 个模型合计 **4,042,917,184 B ≈ 3.77 GiB（4.04 GB）**（v1.0.0 旧包 4 个模型合计 3,373,549,216 B ≈ 3.14 GiB）。这只是权重文件，`asr-worker` 运行时（CrispASR + CUDA DLL、FFmpeg、VoxNexus CLI）另占磁盘约 1.3 GiB，不会整份常驻内存；资源包 zip 约 4.5 GB。

### 2.1 来源与校验

| 模型 | 来源 | SHA-256 |
|---|---|---|
| Qwen3-ASR 1.7B Q4_K_M | <https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF> | `c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626` |
| Qwen3-ASR 0.6B Q4_K_M | <https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF> | `968e5695eaa8a6cafa2da1e080869072fdba8f3509c4b8dc1f489d519629bc91`（本机下载后复验，与 HF 元数据一致） |
| Parakeet TDT 0.6B v3 Q4_K_M | <https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF> | `addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1` |
| Qwen3-ForcedAligner 0.6B Q8_0 | <https://huggingface.co/cstr/qwen3-forced-aligner-0.6b-GGUF> | `539df5dd0fe1721e378ac13bfac9a26b1260dafb62d892c518c1f21244762636` |
| VoxNexus-MT 0.6B Q4_0 | <https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF> | `8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97` |

## 3. 单模型内存 / 显存占用估算

下表为**模型自身或独立进程**的占用，不含 Windows 桌面、AIplayer UI 与 mpv 播放器。

| 模型 | 使用路径 | CPU 峰值 RAM | CUDA 峰值显存 | 数据口径 |
|---|---|---:|---:|---|
| Qwen3-ASR 1.7B Q4_K_M | Qwen3 路径（默认） | ≈ 2.3 GB | ≈ 4.5–5.0 GB | Q8_0 旧模型实测 CPU 3.21 GB / CUDA 6.1 GB，Q4 按比例与加载行为推算 |
| Qwen3-ASR 0.6B Q4_K_M | Qwen3 路径（轻量） | ≈ 1.0–1.4 GB | ≈ 1.3–1.8 GB | **估算**；未做 0.6B 实机吞吐/峰值测量 |
| Parakeet TDT 0.6B v3 Q4_K_M | Parakeet 路径 | 0.9–1.3 GB<br>（44 s 音频实测峰值 1.31 GB） | 1.2–1.5 GB<br>（44 s 音频推理后实测增量 1.19 GB） | 实测（同机 44 s 英文样本）；11 s 音频 CPU 峰值 0.86 GB |
| Qwen3-ForcedAligner 0.6B Q8_0 | 仅 Qwen3-ASR 路径 | ≈ 1.2–1.6 GB | ≈ 1.6–2.4 GB | **估算**；未单独测量；首次对齐后进程内缓存 |
| VoxNexus-MT 0.6B Q4_0 | 翻译（默认） | 0.75–0.83 GB / worker<br>（实测 WS 748 MB，峰值 828 MB） | 0.8–1.2 GB / worker<br>（**仅 CUDA 版 CLI**） | CPU 实测；随包为 CPU 版，故默认显存为 0；GPU 未实测 |

补充口径：

- **Parakeet** 不需要对齐器；TDT 解码器自带词级时间戳，适合中低内存/低显存机器。
- **Qwen3 强制对齐器** 在 `CrispAsrNative.AlignWords` 中按需调用；CrispASR 内部按模型路径缓存上下文。`AsrWorkerClient` 在切换 ASR 模型、释放会话和退出时会调用 `CrispAsrNative.ReleaseAlignerCache`（原生 `crispasr_aligner_free_cache`），释放 RAM/显存中的对齐器上下文，不再留到进程退出。
- 对齐器设备由 `AsrSettings.AlignerDevice` 控制：`Auto`（默认）跟随 ASR 的 CPU/CUDA 选择，也可单独指定 `Cpu` 或 `Cuda`（原生 `crispasr_set_gpu_backend`）。无 CUDA 时总是走 CPU；显式选择 CUDA 但显存不足时，资源规划器会按降级顺序改走 CPU 并在状态中提示。
- **VoxNexus** 按 `(源语言, 目标语言)` 最多保留 3 个 worker，空闲 12 分钟回收；普通播放通常只有 1 个语言对，即 1 个 worker。多语言对并发时最坏 RAM 约 3 × 0.83 GB ≈ 2.4 GB。
- 1.7B 的 4.5–5.0 GB 是模型会话，不含对齐器、播放器与桌面；所以 8 GB 显存卡同时跑 1.7B CUDA + 对齐器会非常紧。

## 4. 不同场景整机最低内存 / 显存要求

**整机基线假设**：Windows 10/11 + AIplayer（WinUI 3）+ mpv 播放 1080p（硬解优先）；桌面/程序/播放器合计约 **3–4 GB RAM、0.8–1.5 GB 显存**。4K 高码率/多任务请在表值上再留 1–2 GB RAM 与 1–2 GB 显存；“最低”指干净系统、单任务、1080p 能跑起来的下限，不是舒适值。

| 使用场景 | 活跃模型 | AI 侧占用（RAM / 显存） | 整机最低 RAM | 推荐 RAM | 整机最低显存 | 推荐显存 | 说明 |
|---|---|---|---:|---:|---:|---:|---|
| 仅播放，无字幕/翻译 | 无 | 0 / 0 | 4 GB | 8 GB | 0（软解可用） | 1–2 GB（硬解可选） | 4K 建议 8 GB RAM 起 |
| 播放 + Parakeet CPU 字幕，不翻译 | Parakeet | RAM 0.9–1.3 GB / VRAM 0 | 6 GB | 8 GB | 0 | 1–2 GB（硬解可选） | 最省内存的本地字幕方案 |
| 播放 + Parakeet CUDA 字幕，不翻译 | Parakeet | RAM 0.3–0.6 GB（宿主）/ VRAM 1.2–1.5 GB | 6 GB | 8 GB | 3 GB | 4 GB | 预设不会自动选 Parakeet，需手动切换 |
| 纯 CPU 全本地默认：0.6B CPU + Q8 对齐器 CPU + VoxNexus CPU | Qwen3 0.6B + 对齐器 + VoxNexus | RAM 3.0–3.9 GB / VRAM 0 | 8 GB（紧） | 16 GB | 0 | 1–2 GB（硬解可选） | 按 1 个 VoxNexus worker；多语言对每多 1 个 worker 约 +0.8 GB RAM |
| NVIDIA 8 GB 预设：0.6B CUDA + Q8 对齐器跟随 CUDA + VoxNexus CPU | Qwen3 0.6B + 对齐器（GPU，可按需/降级到 CPU）+ VoxNexus | RAM 1.0–1.5 GB / VRAM 2.9–4.2 GB | 8 GB | 16 GB | 6 GB（紧） | 8 GB | 加上桌面/播放器后总显存约 3.7–5.7 GB，8 GB 卡是设计目标；可用显存不足时治理器先把对齐器降到 CPU |
| NVIDIA ≥12 GB 预设：1.7B CUDA + Q8 对齐器跟随 CUDA + VoxNexus CPU | Qwen3 1.7B + 对齐器（GPU，可单独指定/降级）+ VoxNexus | RAM 1.0–1.5 GB / VRAM 6.1–7.4 GB | 8 GB（干净系统） | 16 GB（4K/多任务 32 GB） | 8 GB（紧） | 12 GB（16 GB 更稳） | 加上桌面/播放器后总显存约 6.9–8.9 GB；预设门槛为 12 GB |
| 任一 GPU 场景 + 自行编译 VoxNexus CUDA CLI 并开 GPU | 额外 VoxNexus GPU worker | VRAM +0.8–1.2 GB / worker | 不变 | 16–32 GB | 原场景 +1 GB | 原场景 +2 GB | 8 GB 卡不建议再叠加 GPU 翻译 |
| 任一场景 + Hy-MT3-1.8B Q4_K_M（llama.cpp 外部） | Hy-MT3（未随包） | 权重 1.35 GB；运行时约 +2–3 GB RAM 或 VRAM | 在原场景上 +2 GB | 在原场景上 +4 GB 或 32 GB 档 | 原场景 +2–3 GB（若 GPU） | 原场景 +4 GB | 不随包；8 GB 卡不建议与 ASR + 对齐器同卡常驻 |

### 4.1 设备预设规则（自动选择）

| 硬件档位 | ASR | 对齐器（默认 Auto，跟随 ASR） | VoxNexus | 说明 |
|---|---|---|---|---|
| NVIDIA CUDA ≥ 12 GB 显存 | Qwen3-ASR 1.7B CUDA | Qwen3 Q8_0 CUDA | 检测到 `ggml-cuda*.dll` 用 GPU，否则 CPU | 优先准确率；12 GB 为门槛，16 GB 更舒适 |
| NVIDIA CUDA 8–12 GB 显存 | Qwen3-ASR 0.6B CUDA | Qwen3 Q8_0 CUDA | CPU | 给对齐器、系统与播放器预留显存；紧张时对齐器自动降 CPU |
| NVIDIA CUDA 3–8 GB 显存 | Qwen3-ASR 0.6B CUDA | Qwen3 Q8_0 CUDA | CPU | 显存优先留给轻量 ASR；治理器按可用显存决定是否把对齐器降 CPU |
| 有 CUDA 但显存未识别 | Qwen3-ASR 0.6B CPU | Qwen3 Q8_0 CPU | CPU | 确认显存后再手动启用 CUDA |
| CPU / 无 CUDA | Qwen3-ASR 0.6B CPU | Qwen3 Q8_0 CPU | CPU | 无硬件加速时以轻量模型保证出字幕 |

> 设备预设只写 ASR 与翻译加速；对齐器默认 `Auto` 跟随 ASR，用户可在设置「语音识别」页单独指定。实际加载时仍由 `RuntimeResourceGovernor` 按当时可用显存复核。

### 4.2 注意事项

1. **旧离线资源包 v1.0.0 缺少 0.6B**：`AIplayer-resource-pack-v1.0.0` 不含 `Qwen3-ASR-0.6B-Q4_K_M.gguf`。若 8 GB N 卡用户导入旧包且未在线补装 0.6B，2.7.1 起低显存档位回退顺序为 `Qwen3-ASR 0.6B → Parakeet → Qwen3-ASR 1.7B`：装了 Parakeet 会优先用它；只有 1.7B 可用时仍回退 1.7B。此时 1.7B CUDA + 对齐器 + 播放器的总显存估算约 **6.9–8.9 GB**，8 GB 卡可能紧张或触发溢出/回退。请优先使用 **v1.1.0 资源包**，并在设置页确认 0.6B 已安装。
2. **VoxNexus GPU 需要自备 CUDA 运行时**：随包内是 CPU 版 `voxnexus-mt-cli.exe`，没有 `ggml-cuda*.dll`；2.7.1 起预设与设置页会据此推荐 `VoxNexusAcceleration.Cpu` 并如实显示，不再写入无效的 GPU 预设；手动选择 `GPU/Auto` 且 worker 失败时销毁 worker 池并用 CPU 重试一次。想真正使用 GPU 翻译，需要按 `docs/PERFORMANCE.md` §1.3 自行编译 CUDA 版并替换 `asr-worker/voxnexus`，并额外预留每 worker 约 0.8–1.2 GB 显存。

## 5. 按机器档位的快速建议

| 机器档位 | 建议使用方式 | 不建议 |
|---|---|---|
| 4–8 GB RAM，无独显 | 仅播放；或 Parakeet CPU 字幕不翻译 | 本地翻译；Qwen3 1.7B；GPU 选项 |
| 8 GB RAM，无独显 | Parakeet CPU + VoxNexus CPU（AI 约 2.1 GB）最稳；Qwen3 0.6B CPU + 对齐器 + VoxNexus 约 3–4 GB，接近上限，导入资源包时勾选 Qwen3-ASR 0.6B 会自动带上对齐器 | 同时开多个 VoxNexus 语言对；4K 多任务 |
| 8 GB NVIDIA + 16 GB RAM | 默认预设：0.6B CUDA + 对齐器 + VoxNexus CPU；导入时至少勾选 Qwen3-ASR 0.6B（配套对齐器自动选中） | 1.7B CUDA；对齐器 + GPU 翻译同驻留；Hy-MT3 同卡 |
| 12–16 GB NVIDIA + 16–32 GB RAM | 默认预设：1.7B CUDA + 对齐器 + VoxNexus CPU；12 GB 刚够，16 GB 余量充足；需要 GPU 翻译再换 CUDA CLI | 同时常驻其他大模型；4K 高码率 + 浏览器 + 游戏 |
| 8 GB NVIDIA 想用 Hy-MT3-1.8B | 用 llama.cpp CPU 或部分 offload，并接受速度下降 | 与 ASR + 对齐器一起全量上同一张 8 GB 卡 |

## 6. 不计入内置清单的“模型”

- **Hy-MT3-1.8B Q4_K_M**：可选翻译引擎，通过本机 llama.cpp / `llama-server`（OpenAI 兼容接口）接入；权重约 1.35 GB，运行时约 2–3 GB 内存/显存（取决于上下文长度与 offload），**未随绿色包分发**。
- **通用本地 LLM / VLM**：用于字幕摘要、VLM OCR 或多模态对话，需用户自行通过 llama.cpp、Ollama、LM Studio、Unsloth Desktop 等配置；模型种类、大小与内存需求不固定，**未随包**。
- **OCR**：内置截图 OCR 走 Windows `Windows.Media.Ocr`（系统语言包），没有随包 OCR 权重。
- **VAD**：`SpeechActivityChunker` 是自适应 RMS + 过零率门限算法，不加载独立 VAD 模型文件。

## 7. 未实测项与维护备注

- 本次未在 **8 GB N 卡实机**上测吞吐与显存峰值；8 GB 档为按显存预算做的工程策略。
- Qwen3-ASR 0.6B 与 Qwen3-ForcedAligner 0.6B 的 RAM/显存为估算，尚无同机实测记录；VoxNexus CUDA 版未做 GPU 实测。
- `dependencies.json`、`ModelIntegrity.cs` 与 `THIRD_PARTY_NOTICES.md` 已登记全部 5 个模型（含 `Qwen3-ASR-0.6B-Q4_K_M.gguf`），v1.1.0 离线资源包已将其纳入 `pack.json` 与哈希校验。
- 运行时资源治理的阈值见 `RuntimeResourceGovernor`（Qwen3 1.7B 5000 MiB、0.6B 1800 MiB、Parakeet 1500 MiB、对齐器 2400 MiB、headroom 512 MiB；`nvidia-smi` 查询缓存 4 秒、超时 900 ms）。估算偏保守，用于避免 OOM；实际可用显存与降级原因会显示在播放器统一状态条与设置「诊断」页。
- 本机实测数据与复现命令见 [`docs/PERFORMANCE.md`](PERFORMANCE.md)；发布验证记录见 [`docs/PACKAGE_VERIFICATION.md`](PACKAGE_VERIFICATION.md)。运行时性能遥测写入 `Logs/performance.jsonl`，可在设置「诊断」页查看与导出。

## 8. 本机复核方法

```powershell
# 查看当前各进程内存（AIplayer、VoxNexus CLI）
Get-Process AIplayer, voxnexus-mt-cli -ErrorAction SilentlyContinue |
  Select-Object ProcessName, Id, @{n='WorkingSetMB';e={[math]::Round($_.WorkingSet64/1MB,1)}}, @{n='PeakMB';e={[math]::Round($_.PeakWorkingSet64/1MB,1)}}

# 查看 NVIDIA 显存占用（NVIDIA 驱动可用时）
nvidia-smi --query-compute-apps=pid,process_name,used_memory --format=csv
```