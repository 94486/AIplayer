# AIplayer — 第三方组件与模型声明 / Third-Party Notices

AIplayer 由 **略懂的大龙猫** 维护，基于 kirinonakar 的 **AIMediaWorker** 移植并改造（GNU GPL v2.0-or-later）。
本文件汇总绿色版随附或可选下载的第三方运行时、模型权重与依赖；各组件仍受其自身许可证约束。

## 随绿色版分发的运行时与二进制

| 组件 | 版本 / 来源 | 用途 | 许可与说明 |
|---|---|---|---|
| **CrispASR** (`crispasr/crispasr.dll`, `ggml*.dll`, CUDA runtime DLLs) | v0.8.29 Windows x86_64 CUDA 构建，<https://github.com/CrispStrobe/CrispASR/releases/tag/v0.8.29> | 进程内语音识别（Qwen3-ASR / Parakeet）与强制对齐 | CrispASR/ggml 为 MIT；其 `crispasr/LICENSE` 与 `THIRD_PARTY_NOTICES.txt` 随目录附上；CUDA 运行库受 NVIDIA 许可约束。 |
| **FFmpeg / FFprobe** (`ffmpeg/ffmpeg.exe`, `ffprobe.exe`) | Gyan.dev FFmpeg 9.0.1 essentials build，<https://www.gyan.dev/ffmpeg/builds/> | 音频抽取与转码 | LGPL v2.1+ / GPL v2+（以所下载构建为准），见 FFmpeg 法律页面 <https://ffmpeg.org/legal.html>。 |
| **VoxNexus-MT CLI** (`voxnexus/voxnexus-mt-cli.exe` 及 DLL) | 由 <https://github.com/VoxNexusAI/voxnexus-mt.cpp> v0.1.3 源码以 MSVC 构建的 Windows x64 CPU 版 | 本地字幕翻译 | MIT（Copyright 2023-2026 The ggml authors, 2026 VoxNexus）；`voxnexus/LICENSE` 随附。 |
| **libmpv / mpv** (`mpv-2.dll`) | 用户/构建者提供的 libmpv dev 构建 | 媒体播放核心 | GPL v2.0+（或构建所选 LGPL 版本）；分发时须遵守其许可证。 |
| **Silero VAD** | <https://github.com/snakers4/silero-vad> | 语音活动检测（集成于运行时/可选资源） | MIT。 |
| **NAudio** | 3.3.0 NuGet | Windows 音频采集/回放 | MIT。 |
| **TagLibSharp** | 2.3.0 NuGet | 音频标签/专辑封面读取 | LGPL-2.1 / MPL-2.0。 |
| **Microsoft Windows App SDK / WinUI 3** | 2.6.5 / 2.6.5 NuGet | 桌面 UI 与窗口集成 | Microsoft Software License Terms；随包 DLL 的 `license.txt` / `NOTICE.txt` 约定适用。 |
| **System.Security.Cryptography.ProtectedData** | 11.0.0 NuGet | Windows 凭据保护 | MIT。 |

## 随绿色版分发的模型权重

| 模型 | 随包文件 | 来源 | 大小 / SHA-256（完整性校验） | 许可 |
|---|---|---|---|---|
| **Qwen3-ASR 1.7B Q4_K_M**（rebaked，音频编码器保留 Q8_0） | `asr-worker/models/Qwen3-ASR-1.7B-Q4_K_M.gguf` | <https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF>（`qwen3-asr-1.7b-q4_k.gguf`） | 1,607,208,832 B / `c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626` | Apache-2.0（以模型卡为准） |
| **Qwen3-ASR 0.6B Q4_K_M**（rebaked，音频编码器保留 Q8_0） | `asr-worker/models/Qwen3-ASR-0.6B-Q4_K_M.gguf` | <https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF>（`qwen3-asr-0.6b-q4_k.gguf`） | 669,367,968 B / `968e5695eaa8a6cafa2da1e080869072fdba8f3509c4b8dc1f489d519629bc91` | Apache-2.0（以模型卡为准） |
| **Qwen3-ForcedAligner 0.6B Q8_0** | `asr-worker/models/qwen3-forced-aligner-0.6b-q8_0.gguf` | <https://huggingface.co/cstr/qwen3-forced-aligner-0.6b-GGUF> | 985,594,624 B / `539df5dd0fe1721e378ac13bfac9a26b1260dafb62d892c518c1f21244762636` | Apache-2.0（以模型卡为准） |
| **Parakeet TDT 0.6B v3 Q4_K_M** | `asr-worker/models/parakeet-tdt-0.6b-v3-Q4_K_M.gguf` | <https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF>（`parakeet-tdt-0.6b-v3-q4_k.gguf`） | 417,894,912 B / `addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1` | CC-BY-4.0（NVIDIA，需署名；以模型卡为准） |
| **VoxNexus-MT 0.6B Q4_0** | `asr-worker/models/VoxNexus-MT-0.6B-Q4_0.gguf` | <https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF> | 362,850,848 B / `8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97` | VoxNexus MT Community License 1.0 + Gemma Terms of Use（以模型卡为准） |

> 模型权重按其各自许可分发；如许可条款与本节摘要不一致，以模型卡/官方许可文本为准。Parakeet 需保留 NVIDIA 署名（CC-BY-4.0）。

## 可选本地组件（未随包分发）

- **Hy-MT3-1.8B / 7B / 30B-A3B**（Tencent Hunyuan）——通过用户本机 llama.cpp / vLLM / SGLang 服务接入；模型权重需用户自行从官方渠道获取并遵守其许可。
- **其他本地聊天/多模态 LLM**（llama.cpp / Ollama / LM Studio / Unsloth Desktop）——由用户自行配置。
- **系统 FFmpeg**——若替换随包 FFmpeg，请遵守对应构建许可。

## 上游项目与作者

- **AIMediaWorker**：Copyright (C) 2026 kirinonakar，GNU GPL v2.0-or-later。
- **AIplayer**：Copyright (C) 2026 略懂的大龙猫（移植、界面重做、运行时修复与绿色打包），亦以 GNU GPL v2.0-or-later 发布。完整 GPL 文本见 `LICENSE`。

## GPL / LGPL 组件的源码获取

AIplayer 自身及其随包分发的 GPL/LGPL 组件的**对应源码（Corresponding Source）**按下述渠道提供；再分发本绿色包或其中组件时，请保留本节说明或以书面承诺提供等价渠道。

| 组件 | 许可 | 对应源码获取方式 |
|---|---|---|
| **AIplayer**（含 `AIplayer.exe`、`AIplayer.Core.dll` 及全部随包脚本与配置） | GPL-2.0-or-later | 本仓库发布标签 `v<版本号>`（与 `AIplayer/Package.appxmanifest` 版本一致，如 `v2.0.0`）的完整源码；构建方法见 `README.md`「从源码构建」与 `docs/ARCHITECTURE.md`。 |
| **libmpv / mpv**（`mpv-2.dll`） | GPL-2.0-or-later（以所用构建为准） | 所用构建来源为 shinchiro 的 libmpv Windows 构建：<https://github.com/shinchiro/mpv-winbuild-cmake/releases>（对应 release 的构建脚本与源码补丁）；mpv 上游源码：<https://github.com/mpv-player/mpv>，具体版本以 `dependencies.json` 记录的构建/版本说明为准。 |
| **FFmpeg / FFprobe**（Gyan.dev 9.0.1 essentials 构建） | LGPL-2.1+ / GPL-2.0+（以该构建启用的配置为准） | 构建与源码包：<https://www.gyan.dev/ffmpeg/builds/>（同版本 source 下载与构建脚本）；FFmpeg 上游源码：<https://git.ffmpeg.org/ffmpeg.git>，许可说明：<https://ffmpeg.org/legal.html>。 |
| **AIMediaWorker**（上游项目） | GPL-2.0-or-later | 上游作者 kirinonakar 的 AIMediaWorker 公开仓库（如上游仓库不可用，AIplayer 仓库历史与衍生源码已覆盖本项目全部修改）。 |

> 本仓库遵循 GPL-2.0 的「对应源码」定义提供同版本完整源码；若以 U 盘/离线介质等方式再分发二进制且无法附带仓库说明，请附上书面承诺：自分发之日起至少三年内，向任何第三方提供对应源码（可收取不超过介质与邮寄成本的费用）。
