# AIplayer 模型清单与内存/显存需求

> 适用版本：**AIplayer 3.5.1 / 离线资源包 v2.0.0 / CrispASR v0.8.61**（2026-12-28）
> 口径：文件大小与 SHA-256 来自 `dependencies.json`；CUDA 耗时为 Tesla T10 16 GB 上 29.3 s 英文样本的原生探针实测。除标注“实测”外，显存/内存为工程估算，不是保证值。

## 1. 结论速览

- 3.5.x 提供两种可自由选择导入的完整离线 ASR 方案：**Cohere Transcribe 2.0 2B + Parakeet** 或 **Qwen3-ASR 1.7B + Parakeet**。两者都无需独立对齐模型；Qwen3-ASR 0.6B、Cohere Nano 与 Qwen3 ForcedAligner 已停用。
- **两份资源包各自开箱即用**：`AIplayer-resource-pack-cohere-2b-v2.0.0-win-x64.zip` 与 `AIplayer-resource-pack-qwen3-1.7b-v2.0.0-win-x64.zip`，每份都内含 CrispASR v0.8.61、FFmpeg、Parakeet、VoxNexus 以及对应的主 ASR 模型。程序同一目录也可同时保留两个主模型，导入另一份后即可手动切换。
- 默认预设：**NVIDIA ≥8 GB 显存** → Cohere 2B CUDA + VoxNexus（12 GB+ 有 GPU 后端时用 GPU，否则 CPU；8 GB 档用 CPU）；**<8 GB / CUDA 显存未知 / CPU** → Cohere 2B CPU（或按显存治理器降级）。只导入 Qwen 包时，启动自动切换到已安装的 Qwen3-ASR 1.7B。
- 缺失所选模型时的回退：**Cohere 2B ↔ Qwen3-ASR 1.7B 优先互备 → Parakeet**；回退只要求模型文件自身存在且非 0 字节。
- Qwen3-ASR 1.7B 只返回段级时间戳（CrispASR 中词级时间为 -1）；应用在没有词级时间时按 CJK 单字 / 拉丁词均匀分配时间并配合标点切句与长度折行，不依赖独立对齐器。
- 随包 VoxNexus 是 CPU 版 CLI，默认不占显存；只有自行替换 CUDA 版 CLI 才需为翻译预留显存。

## 2. 模型清单

| 用途 | 模型 | 量化 | 文件名 | 大小 | 所属资源包 |
|---|---|---|---|---|---:|---|
| 主 ASR（Cohere 包） | Cohere Transcribe 2.0 2B | `Q4_K` | `cohere-transcribe-2-q4_k.gguf` | 1,251,917,792 B（≈1.17 GiB） | cohere-2b |
| 主 ASR（Qwen 包） | Qwen3-ASR 1.7B | `Q4_K_M` | `Qwen3-ASR-1.7B-Q4_K_M.gguf` | 1,607,208,832 B（≈1.50 GiB） | qwen3-1.7b |
| 回退 ASR（两包共有） | Parakeet TDT 0.6B v3 | `Q4_K_M`（源文件为 Q4_K） | `parakeet-tdt-0.6b-v3-Q4_K_M.gguf` | 417,894,912 B（≈399 MiB） | 两包均有 |
| 默认翻译（两包共有） | VoxNexus-MT 0.6B | `Q4_0` | `VoxNexus-MT-0.6B-Q4_0.gguf` | 362,850,848 B（≈346 MiB） | 两包均有 |

- Cohere 包 3 个 GGUF 合计 **2,032,663,552 B ≈ 1.89 GiB**。
- Qwen 包 3 个 GGUF 合计 **2,387,954,592 B ≈ 2.22 GiB**。
- `asr-worker` 运行时（CrispASR v0.8.61 + CUDA DLL、FFmpeg、VoxNexus）约 1.29 GiB；对应 Cohere 包解压约 3.2 GiB、Qwen 包约 3.5 GiB（zip 实际字节与 SHA-256 见 `docs/PACKAGE_VERIFICATION.md`）。
- 若同一目录先后导入两份资源包，会同时保留两个主模型（模型合计约 2.83 GiB），运行时、Parakeet 与 VoxNexus 复用旧文件。

### 2.1 来源与校验

| 模型 | 来源 | SHA-256 |
|---|---|---|
| Cohere Transcribe 2.0 2B Q4_K | <https://huggingface.co/cstr/cohere-transcribe-2.0-GGUF> | `1d20179c4e6a1025b88be8b688e0fd3889064d81e78ba035c5dc9d1e1a722960` |
| Qwen3-ASR 1.7B Q4_K_M | <https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF> | `c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626` |
| Parakeet TDT 0.6B v3 Q4_K_M | <https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF> | `addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1` |
| VoxNexus-MT 0.6B Q4_0 | <https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF> | `8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97` |

运行时：CrispASR `v0.8.61` Windows x86_64 CUDA 包（<https://github.com/CrispStrobe/CrispASR/releases/tag/v0.8.61>），压缩包 SHA-256 `efffe428d98c290e8883c8ab164d810645530b1c8c43f6f84d4d4eb1484cfb14`。

## 3. 本机实测与显存/内存预算

实测环境：Tesla T10 16 GB、CUDA 可用、29.3 s 英文 16 kHz 单声道样本，使用随包 CrispASR v0.8.61 与原生 C ABI 探针：

| 模型 / 设备 | 转写耗时 | RTF | 时间戳 |
|---|---:|---:|---|
| Cohere 2B Q4_K / CUDA（4 线程） | 0.749 s | ≈0.026（≈39× 实时） | 词级（50 词） |
| Qwen3-ASR 1.7B Q4_K_M / CUDA | 1.239 s | ≈0.042（≈24× 实时） | 段级（49 词文本，词时间为 -1） |
| Parakeet TDT 0.6B v3 / CUDA | 0.343 s | ≈0.012（≈85× 实时） | 词级（TDT 原生） |

资源治理预算（`RuntimeResourceGovernor`，另加 512 MiB 余量）：

| 模型 | 估算 CUDA 显存 | 估算 CPU 内存 | 说明 |
|---|---:|---:|---|
| Cohere 2B | 3,800 MiB | ≈2.0–2.5 GB（估算） | 8 GB 显卡配播放器/桌面可跑；不足时自动降 CPU |
| Qwen3-ASR 1.7B | 5,200 MiB | ≈2.5–3.2 GB（估算） | 8 GB 显卡需关闭占用显存较多的程序；不足时自动降 CPU |
| Parakeet | 1,500 MiB | 0.9–1.3 GB（旧版实测） | 欧洲语言回退 |
| VoxNexus-MT 0.6B CPU | 0 | 0.75–0.83 GB / worker | 随包 CPU 版；按语言对最多 3 个 worker |

## 4. 设备预设规则

| 硬件档位 | ASR | 设备 | VoxNexus | 说明 |
|---|---|---|---|---|
| NVIDIA CUDA ≥ 12 GB | Cohere 2B | CUDA | 有 GPU 后端用 GPU，否则 CPU | 优先准确率 |
| NVIDIA CUDA 8–12 GB | Cohere 2B | CUDA | CPU | 为系统/播放器/翻译留显存；可用显存不足时 ASR 自动降 CPU |
| NVIDIA CUDA 3–8 GB | Cohere 2B | CUDA（不足时自动 CPU） | CPU | 仅导入 Qwen 包时自动改选 Qwen 1.7B；可手动切 Parakeet |
| 有 CUDA 但显存未识别 | Cohere 2B | CPU | CPU | 确认显存后可手动开 CUDA，或切到已安装的 Qwen 1.7B |
| CPU / 无 CUDA | Cohere 2B | CPU | CPU | 只导入 Qwen 包时自动切到 Qwen 1.7B；欧洲语言可手动切 Parakeet |

## 5. 按机器档位的快速建议

| 机器档位 | 建议使用方式 | 不建议 |
|---|---|---|
| 4–8 GB RAM，无独显 | 仅播放；或 Parakeet CPU 字幕不翻译 | 本地翻译；2B 类主模型；GPU 选项 |
| 8 GB RAM，无独显 | Cohere 2B CPU 或 Qwen 1.7B CPU + VoxNexus CPU（内存较紧，建议单任务） | 同时开多个 VoxNexus 语言对；4K 多任务 |
| 8 GB NVIDIA + 16 GB RAM | 默认 Cohere 2B CUDA + VoxNexus CPU；显存紧张可切 Parakeet，或用 Qwen 包（显存治理器不足时自动降 CPU） | 再给 VoxNexus 叠加 CUDA 版 |
| 12–16 GB NVIDIA + 16–32 GB RAM | 默认 Cohere 2B CUDA + VoxNexus CPU；需要 30 语种/中文方言可手动切 Qwen3-ASR 1.7B | 同时常驻其他大模型；4K 高码率 + 浏览器 + 游戏 |

## 6. 兼容性说明

- **旧 Qwen3 配置**：`AsrModelChoice` JSON 转换器可读取旧 `Qwen3Asr17B` / `Qwen3Asr06B` 与数字 0/1/2；旧 1.7B 保留为 Qwen3-ASR 1.7B，0.6B 与 Cohere Nano 映射到 Cohere 2B。schema 18 迁移会清空旧对齐器字段、保留旧 Qwen 1.7B 路径或把 0.6B 切到 Cohere 2B，并重置旧硬件预设标记。
- **旧资源包**：v1.2.0 及更早（CrispASR v0.8.29 + Qwen3 0.6B/1.7B 混装 + 强制对齐器）不适用于 3.5.0；3.5.0 必须使用 **资源包 v2.0.0** 的 `cohere-2b` 或 `qwen3-1.7b` 变体。旧 `AIplayer-model-pack-qwen3-asr-1.7b-*` 已不再作为主路径，其模型文件字节与 SHA-256 已被新 Qwen 包复用，但运行时必须为 CrispASR v0.8.61。
- **未实测项**：8 GB NVIDIA 真机上的 Cohere 2B / Qwen 1.7B CUDA 峰值显存与整机端到端（解码 + ASR + 翻译 + 播放）耗时；Qwen 1.7B / Parakeet 的 CPU 转写耗时与长音频（>30 s 分段）准确率需在真实语料上补测。
