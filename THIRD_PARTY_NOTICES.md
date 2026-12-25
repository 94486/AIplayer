# AIplayer — 第三方组件与模型声明 / Third-Party Notices

AIplayer 由 **略懂的大龙猫** 维护，基于 kirinonakar 的 **AIMediaWorker** 移植并改造（GNU GPL v2.0-or-later）。
本文件汇总绿色版随附或可选下载的第三方运行时、模型权重与依赖；各组件仍受其自身许可证约束。许可原文与声明副本见 [`licenses/`](licenses/README.md) 目录。应用内「关于」对话框分「关于」与「开源鸣谢」两页：「关于」页只展示软件名称、作者（略懂的大龙猫）、开源地址与 MITNC-1.0；「开源鸣谢」页只列出引入的其它开源模块名称与许可协议（含必需的 “Powered by VoxNexus” 署名与 Gemma 必需声明）；完整许可义务、商业使用门槛与注册要求以本文件及 `licenses/` 原文为准，不在界面中展开。

## 随绿色版分发的运行时与二进制

| 组件 | 版本 / 来源 | 用途 | 许可与说明 |
|---|---|---|---|
| **CrispASR** (`crispasr/crispasr.dll`, `ggml*.dll`, CUDA runtime DLLs) | v0.8.29 Windows x86_64 CUDA 构建，<https://github.com/CrispStrobe/CrispASR/releases/tag/v0.8.29> | 进程内语音识别（Qwen3-ASR / Parakeet）与强制对齐 | CrispASR/ggml 为 MIT；其 `crispasr/LICENSE` 与 `THIRD_PARTY_NOTICES.txt` 随目录附上（含 ggml、llamafile、KleidiAI、nlohmann/json、RNNoise、libogg/libopus、OpenBLAS、OpenMP 运行时等 30 余项声明）；CUDA 运行库（`cublas64_12.dll`、`cublasLt64_12.dll`、`cudart64_12.dll`）受 NVIDIA CUDA Toolkit 许可约束。 |
| **FFmpeg / FFprobe** (`ffmpeg/ffmpeg.exe`, `ffprobe.exe`) | Gyan.dev `ffmpeg version 2024-04-04-git-478d97f303-full_build-www.gyan.dev`（`--enable-gpl --enable-version3`），<https://www.gyan.dev/ffmpeg/builds/> | 音频抽取与转码 | **GPL-3.0**（`--enable-gpl --enable-version3` 构建）。见 `licenses/FFmpeg-BUILD-NOTICE.txt`、<https://ffmpeg.org/legal.html> 与下文「GPL / LGPL 组件的源码获取」。 |
| **VoxNexus-MT CLI** (`voxnexus/voxnexus-mt-cli.exe` 及 DLL) | 由 <https://github.com/VoxNexusAI/voxnexus-mt.cpp> v0.1.3 源码以 MSVC 构建的 Windows x64 CPU 版 | 本地字幕翻译 | MIT（Copyright 2023-2026 The ggml authors, 2026 VoxNexus）；`voxnexus/LICENSE` 随附。 |
| **libmpv / mpv** (`mpv-2.dll`) | shinchiro libmpv dev build（2026-12），<https://github.com/shinchiro/mpv-winbuild-cmake/releases> | 媒体播放核心 | GPL-2.0-or-later（以所用构建为准）；分发时须遵守其许可证。 |
| **NAudio** | 3.3.0 NuGet | Windows 音频采集/回放 | MIT（Copyright (c) Mark Heath 2026）；许可原文见 `licenses/MIT-ThirdParty.txt`。 |
| **TagLibSharp** | 2.3.0 NuGet | 音频标签/专辑封面读取 | **LGPL-2.1-only**；声明见 `licenses/TagLibSharp-LGPL-2.1-NOTICE.txt`。 |
| **Microsoft Windows App SDK / WinUI 3** | 2.6.5 / 2.6.5 NuGet | 桌面 UI 与窗口集成 | Microsoft Software License Terms（NuGet 包内 `license.txt` / `NOTICE.txt`）。 |
| **System.Security.Cryptography.ProtectedData** | 11.0.0 NuGet | Windows 凭据保护 | MIT（Copyright (c) Microsoft Corporation）；许可原文见 `licenses/MIT-ThirdParty.txt`。 |

## 随绿色版分发的模型权重

| 模型 | 随包文件 | 来源 | 大小 / SHA-256（完整性校验） | 许可 |
|---|---|---|---|---|
| **Qwen3-ASR 1.7B Q4_K_M**（rebaked，音频编码器保留 Q8_0） | `asr-worker/models/Qwen3-ASR-1.7B-Q4_K_M.gguf` | <https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF>（`qwen3-asr-1.7b-q4_k.gguf`） | 1,607,208,832 B / `c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626` | Apache-2.0（许可原文 `licenses/Apache-2.0.txt`） |
| **Qwen3-ASR 0.6B Q4_K_M**（rebaked，音频编码器保留 Q8_0） | `asr-worker/models/Qwen3-ASR-0.6B-Q4_K_M.gguf` | <https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF>（`qwen3-asr-0.6b-q4_k.gguf`） | 669,367,968 B / `968e5695eaa8a6cafa2da1e080869072fdba8f3509c4b8dc1f489d519629bc91` | Apache-2.0（许可原文 `licenses/Apache-2.0.txt`） |
| **Qwen3-ForcedAligner 0.6B Q8_0** | `asr-worker/models/qwen3-forced-aligner-0.6b-q8_0.gguf` | <https://huggingface.co/cstr/qwen3-forced-aligner-0.6b-GGUF> | 985,594,624 B / `539df5dd0fe1721e378ac13bfac9a26b1260dafb62d892c518c1f21244762636` | Apache-2.0（许可原文 `licenses/Apache-2.0.txt`） |
| **Parakeet TDT 0.6B v3 Q4_K_M** | `asr-worker/models/parakeet-tdt-0.6b-v3-Q4_K_M.gguf` | <https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF>（`parakeet-tdt-0.6b-v3-q4_k.gguf`） | 417,894,912 B / `addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1` | CC-BY-4.0（NVIDIA，署名见 `licenses/CC-BY-4.0-Parakeet.txt`） |
| **VoxNexus-MT 0.6B Q4_0** | `asr-worker/models/VoxNexus-MT-0.6B-Q4_0.gguf` | <https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF> | 362,850,848 B / `8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97` | VoxNexus MT Community License 1.0 + Gemma Terms of Use（原文与声明见 `licenses/VoxNexus-MT/`，要点见下节） |

> 模型权重按其各自许可分发；如许可条款与本节摘要不一致，以官方许可文本为准。Parakeet 需保留 NVIDIA 署名（CC-BY-4.0）。

## VoxNexus-MT 模型许可与使用要求

内置的 **VoxNexus-MT-0.6B**（`VoxNexus-MT-0.6B-Q4_0.gguf`）由 VoxNexus（CYBERNEXUS TECHNOLOGY PTE. LTD.）依据 **VoxNexus MT Community License 1.0** 授权；该模型衍生自 Google **T5Gemma 2**，同时受 **Gemma Terms of Use**（含 Gemma Prohibited Use Policy）约束。许可原文、VoxNexus 提供的 NOTICE 与 Gemma Terms 副本随包附于 `licenses/VoxNexus-MT/`（`LICENSE`、`NOTICE`、`GEMMA_TERMS`）。

- **免费使用**：评估、研究与非商业用途免费且无需注册；组织（含关联方）年营收（Annual Revenue）不超过 **USD 1,000,000** 的商业使用，须在首次商业使用前于 <https://voxnexus.ai/community-license/register>（或 Hugging Face 模型仓库的访问申请表单）完成注册。
- **超过门槛**：年营收超过 USD 1,000,000 的组织需取得 Enterprise License（partner@voxnexus.ai）；超过门槛后 30 天内通知 VoxNexus，并享有 90 天宽限期。
- **供应链**：供应链中每个商业实体须各自满足营收门槛或持有 Enterprise License；解决方案商/集成商须在注册时申报下游客户并告知其义务。
- **署名（第 5.2 条）**：商业使用本模型的产品须在网站、用户界面、产品文档、**「关于」页面**或发布材料之一显著展示 **“Powered by VoxNexus”**。AIplayer 已在应用内「开源鸣谢」页与本文件展示该署名。
- **分发条件（第 5.1 条）**：分发模型时须向接收方提供本许可（集成产品可在法律/开源声明或随附文档中提供原文或链接）与 Gemma Terms 副本，保留 VoxNexus 提供的 `NOTICE` 文件，并告知商业接收方营收门槛与注册要求。
- **衍生模型（第 5.3 条）**：衍生模型名称须包含但不以 “VoxNexus” 开头，保留本许可与 Gemma Terms，在 NOTICE 中注明修改，且不得暗示获得 VoxNexus 或 Google 认可。AIplayer 原样分发官方 GGUF，未修改权重。
- **使用限制**：不得用于 Gemma Prohibited Use Policy 禁止的用途、违法用途或冒充人工翻译等（许可第 8 条）。
- 许可与登记：<https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF> · <https://voxnexus.ai/community-license/register> · Gemma Terms：<https://gemma.ai/resources/terms>

必需声明（随包 NOTICE 与「开源鸣谢」页均已包含）：

> Gemma is provided under and subject to the Gemma Terms of Use found at gemma.ai/resources/terms.

## 第三方许可原文（licenses/ 目录）

| 文件 | 覆盖组件 |
|---|---|
| `licenses/VoxNexus-MT/LICENSE`、`NOTICE`、`GEMMA_TERMS` | VoxNexus-MT-0.6B 模型权重（VoxNexus MT Community License 1.0、VoxNexus NOTICE、Gemma Terms of Use） |
| `licenses/Apache-2.0.txt` | Qwen3-ASR 1.7B / 0.6B、Qwen3-ForcedAligner 0.6B |
| `licenses/CC-BY-4.0-Parakeet.txt` | Parakeet TDT 0.6B v3（NVIDIA 署名） |
| `licenses/FFmpeg-BUILD-NOTICE.txt` | 随包 FFmpeg / FFprobe 构建信息、GPLv3 说明与源码渠道 |
| `licenses/MIT-ThirdParty.txt` | NAudio、System.Security.Cryptography.ProtectedData |
| `licenses/TagLibSharp-LGPL-2.1-NOTICE.txt` | TagLibSharp 2.3.0 |

> CrispASR 与 VoxNexus CLI 的许可原文随运行时目录附带（`asr-worker/crispasr/`、`asr-worker/voxnexus/`）。FFmpeg 的 GPLv3 与 TagLibSharp 的 LGPL-2.1 全文请见各自官方链接；随包二进制再次分发时请一并保留本文件与 `licenses/` 目录。

## 可选本地组件（未随包分发）

- **Hy-MT3-1.8B / 7B / 30B-A3B**（Tencent Hunyuan）——通过用户本机 llama.cpp / vLLM / SGLang 服务接入；模型权重需用户自行从官方渠道获取并遵守其许可。
- **其他本地聊天/多模态 LLM**（llama.cpp / Ollama / LM Studio / Unsloth Desktop）——由用户自行配置。
- **系统 FFmpeg**——若替换随包 FFmpeg，请遵守对应构建许可。

## 上游项目与作者

- **AIMediaWorker**：Copyright (C) 2026 kirinonakar，GNU GPL v2.0-or-later。
- **AIplayer**：Copyright (c) 2026 略懂的大龙猫，开源地址 <https://github.com/94486/AIplayer>，以 **MITNC-1.0**（MIT + NO CLAUDE License，source-available）发布；完整文本见 `LICENSE`。衍生自 AIMediaWorker 的部分仍遵循上游 GPL-2.0-or-later 条件。

## GPL / LGPL 组件的源码获取

AIplayer 源码公开在 <https://github.com/94486/AIplayer>；随包分发的上游与第三方 GPL/LGPL 组件的**对应源码（Corresponding Source）**按下述渠道提供；再分发本绿色包或其中组件时，请保留本节说明或以书面承诺提供等价渠道。

| 组件 | 许可 | 对应源码获取方式 |
|---|---|---|
| **AIplayer**（含 `AIplayer.exe`、`AIplayer.Core.dll` 及全部随包脚本与配置） | MITNC-1.0（上游衍生部分另见 AIMediaWorker 行） | 本仓库发布标签 `v<版本号>`（与 `AIplayer/Package.appxmanifest` 版本一致，如 `v3.2.0`）的完整源码；构建方法见 `README.md`「从源码构建」与 `docs/ARCHITECTURE.md`。 |
| **libmpv / mpv**（`mpv-2.dll`） | GPL-2.0-or-later（以所用构建为准） | 所用构建来源为 shinchiro 的 libmpv Windows 构建：<https://github.com/shinchiro/mpv-winbuild-cmake/releases>（对应 release 的构建脚本与源码补丁）；mpv 上游源码：<https://github.com/mpv-player/mpv>，具体版本以 `dependencies.json` 记录的构建/版本说明为准。 |
| **FFmpeg / FFprobe**（Gyan.dev `2024-04-04-git-478d97f303` full_build） | GPL-3.0（`--enable-gpl --enable-version3`） | FFmpeg 上游源码：<https://git.ffmpeg.org/ffmpeg.git>（提交 `478d97f303`）；Gyan.dev 构建脚本与源码包：<https://www.gyan.dev/ffmpeg/builds/>；许可说明：<https://ffmpeg.org/legal.html>，GPLv3 全文：<https://www.gnu.org/licenses/gpl-3.0.txt>。 |
| **AIMediaWorker**（上游项目） | GPL-2.0-or-later | 上游作者 kirinonakar 的 AIMediaWorker 公开仓库（如上游仓库不可用，AIplayer 仓库历史与衍生源码已覆盖本项目全部修改）。 |

> 本仓库按同版本标签提供完整源码。若以 U 盘/离线介质等方式再分发二进制且无法附带仓库说明，请附上书面承诺：自分发之日起至少三年内，向任何第三方提供对应源码（可收取不超过介质与邮寄成本）。随包 FFmpeg 为 GPLv3 构建、AIMediaWorker 衍生部分为 GPL-2.0-or-later；这两部分仍按各自 GPL 条款履行提供 GPL 文本与对应源码的义务，不因 AIplayer 自身采用 MITNC-1.0 而免除。
