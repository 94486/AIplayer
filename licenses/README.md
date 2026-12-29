# AIplayer 第三方许可原文与声明索引

本目录随绿色版程序包（zip 与便携目录）一起分发，收集随包运行时与模型所需的许可原文、声明与署名。
`scripts/package-portable.ps1` 会把整个 `licenses/` 目录复制进发布包。

| 组件 | 许可 | 文件 | 来源 |
|---|---|---|---|
| VoxNexus-MT-0.6B（GGUF 模型权重） | VoxNexus MT Community License 1.0 + Gemma Terms of Use | `VoxNexus-MT/LICENSE`、`VoxNexus-MT/NOTICE`、`VoxNexus-MT/GEMMA_TERMS` | <https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF> |
| Cohere Transcribe 2.0 2B、Qwen3-ASR 1.7B（cstr GGUF 量化） | Apache License 2.0 | `Apache-2.0.txt` | <https://huggingface.co/cstr/cohere-transcribe-2.0-GGUF> · <https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF> |
| Parakeet TDT 0.6B v3（GGUF 模型权重） | CC-BY-4.0（NVIDIA 署名） | `CC-BY-4.0-Parakeet.txt` | <https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF> |
| FFmpeg / FFprobe（Gyan.dev full_build，GPLv3） | GPL-3.0 | `FFmpeg-BUILD-NOTICE.txt`（许可原文见 <https://www.gnu.org/licenses/gpl-3.0.txt>） | <https://www.gyan.dev/ffmpeg/builds/> |
| NAudio 3.3.0、System.Security.Cryptography.ProtectedData 11.0.0 | MIT | `MIT-ThirdParty.txt` | NuGet |
| TagLibSharp 2.3.0 | LGPL-2.1-only | `TagLibSharp-LGPL-2.1-NOTICE.txt`（许可原文见 <https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt>） | NuGet |
| CrispASR / ggml / CUDA 运行库 | MIT 等 | 随运行时附带：`asr-worker/crispasr/LICENSE`、`asr-worker/crispasr/THIRD_PARTY_NOTICES.txt` | <https://github.com/CrispStrobe/CrispASR> |
| VoxNexus-MT CLI（voxnexus-mt.cpp） | MIT | 随运行时附带：`asr-worker/voxnexus/LICENSE` | <https://github.com/VoxNexusAI/voxnexus-mt.cpp> |

AIplayer 自身以 MITNC-1.0（MIT + NO CLAUDE License，source-available）发布，完整许可文本见仓库根目录 `LICENSE`；上游与第三方组件汇总、GPL/LGPL 源码获取渠道见根目录 `THIRD_PARTY_NOTICES.md`。

## VoxNexus-MT 要点（摘要，以 `VoxNexus-MT/LICENSE` 为准）

- 评估、研究与非商业用途免费；商业用途在组织（含关联方）年营收不超过 100 万美元时，须在首次商业使用前于 <https://voxnexus.ai/community-license/register> 注册；超过门槛需申请 Enterprise License（partner@voxnexus.ai）。
- 商业使用本模型的产品须显著展示 “Powered by VoxNexus”（网站、用户界面、产品文档、关于页/开源鸣谢页或发布材料之一即可）。
- 分发模型时须随附 VoxNexus MT Community License 1.0 与 Gemma Terms of Use，保留 VoxNexus 提供的 `NOTICE` 文件，并告知商业接收方营收门槛与注册要求。
- 使用须遵守 Gemma Terms of Use（含 Gemma Prohibited Use Policy）；衍生模型须保留本许可与 Gemma Terms，名称须包含但不以 “VoxNexus” 开头。
- 应用内「开源鸣谢」页展示该模块名称与许可协议，并附 “Powered by VoxNexus” 与 Gemma 声明；完整义务只在本文件与 `THIRD_PARTY_NOTICES.md` 展开。
