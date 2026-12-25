# 开源合规审查记录（2026-12-25）

审查对象：AIplayer 3.1.0 仓库、`dist/AIplayer-3.1.0-portable-win-x64-lite/` 便携目录与 lite zip、`AIplayer-resource-pack-v1.1.0-win-x64.zip`、关于对话框与随包声明文件。

## 1. 组件许可清单与状态

| 组件 | 实际版本 / 构建 | 许可 | 随包许可文件 | 状态 |
|---|---|---|---|---|
| AIplayer 源码与二进制 | 3.1.0 | GPL-2.0-or-later（衍生自 AIMediaWorker，见 `docs/UPSTREAM_AUDIT.md`） | 根目录 `LICENSE`（GPLv2 全文 + 衍生声明）、`README.md` 源码获取说明 | 基本合规；**待办：v3.1.0 提交与标签尚未推送到远端**（见 §4） |
| VoxNexus-MT-0.6B 模型权重 | `VoxNexus-MT-0.6B-Q4_0.gguf` | VoxNexus MT Community License 1.0 + Gemma Terms of Use | 原包缺失 → 本次新增 `licenses/VoxNexus-MT/{LICENSE,NOTICE,GEMMA_TERMS}` | **已修复**：关于页仅展示 “Powered by VoxNexus” 署名、许可名称与 Gemma 必需声明；完整义务写入 `THIRD_PARTY_NOTICES.md` 专节与本文件 |
| VoxNexus-MT CLI | v0.1.3（CPU 构建） | MIT | `asr-worker/voxnexus/LICENSE` | 合规 |
| CrispASR / ggml / CUDA 运行库 | v0.8.29 CUDA 包 | MIT 等 | `asr-worker/crispasr/LICENSE`、`THIRD_PARTY_NOTICES.txt`（34 节） | 合规（CUDA DLL 受 NVIDIA 许可约束，已注明） |
| FFmpeg / FFprobe | **2024-04-04-git-478d97f303 full_build**（Gyan.dev，`--enable-gpl --enable-version3`） | **GPL-3.0** | 原包缺失 → 新增 `licenses/FFmpeg-BUILD-NOTICE.txt` | **已修复文档**：原 `dependencies.json`/README/声明误记为 “9.0.1 essentials / LGPL-2.1+ 或 GPLv2+”；GPLv3 与 GPL-2.0-or-later 兼容，但需提供 GPLv3 文本（待办）与源码渠道 |
| Qwen3-ASR 1.7B / 0.6B、Qwen3-ForcedAligner 0.6B | cstr GGUF 重打包 | Apache-2.0 | 原包缺失 → 新增 `licenses/Apache-2.0.txt` | **已修复**（许可原文随包；模型 NOTICE 待确认） |
| Parakeet TDT 0.6B v3 | cstr GGUF 量化 | CC-BY-4.0（NVIDIA） | 原包缺失 → 新增 `licenses/CC-BY-4.0-Parakeet.txt` | **已修复**（署名、来源、改动说明） |
| libmpv / mpv | shinchiro dev build（2026-12） | GPL-2.0-or-later（以构建为准） | 根 `LICENSE`（GPLv2）+ 声明源码渠道 | 合规 |
| NAudio 3.3.0 | NuGet | MIT | 原包缺失 → 新增 `licenses/MIT-ThirdParty.txt` | **已修复** |
| TagLibSharp 2.3.0 | NuGet | **LGPL-2.1-only**（NuGet 元数据；原声明误写 “LGPL-2.1 / MPL-2.0”） | 新增 `licenses/TagLibSharp-LGPL-2.1-NOTICE.txt`（含链接） | **已修复声明**；LGPL-2.1 全文待补（见 §4） |
| System.Security.Cryptography.ProtectedData 11.0.0 | NuGet | MIT | `licenses/MIT-ThirdParty.txt` | **已修复** |
| Microsoft Windows App SDK / WinUI 3 2.6.5 | NuGet | Microsoft Software License Terms | NuGet 包内 `license.txt` / `NOTICE.txt`（未随绿色包复制） | 已注明；建议下一版复制进 `licenses/`（低风险） |
| Silero VAD | 未随包分发、代码未引用 | — | — | **已移除**错误条目（声明/关于页/README） |

## 2. 界面展示与文档分工原则

开源合规的落地分两层，**不把许可说明堆进应用界面**：

- **应用内「关于」对话框（最低限度、许可要求的内容）**：
  - 作者、上游项目与 AIplayer 自身的 GPL-2.0-or-later 说明（`AboutLicense` 只指向随包 `README.md` / `THIRD_PARTY_NOTICES.md` 获取对应源码）；
  - VoxNexus-MT 卡片：模型名称、**“Powered by VoxNexus”**（社区许可第 5.2 条允许放在关于页）与许可名称，以及 Gemma Terms 要求逐字附带的必需声明（`Gemma is provided under and subject to the Gemma Terms of Use found at gemma.ai/resources/terms.`）；
  - 「第三方许可」折叠列表：各组件名称、版本、许可标识、来源链接与 `licenses/` 目录位置，保持纯文本清单。
- **开发文档与随包许可文件（完整说明）**：
  - `THIRD_PARTY_NOTICES.md`：各组件许可与来源、VoxNexus-MT 完整使用要求（营收门槛、注册流程、供应链、衍生模型命名、使用限制、分发条件）与 GPL/LGPL 对应源码获取渠道；
  - `docs/COMPLIANCE_AUDIT.md`（本文件）：审查结论、待办与维护要求；
  - `licenses/`：VoxNexus-MT 的 `LICENSE` / `NOTICE` / `GEMMA_TERMS` 原文、Apache-2.0、CC-BY-4.0 署名、FFmpeg 构建说明、MIT 与 TagLibSharp 声明，随绿色包分发。

## 3. 本轮修复内容

- **关于对话框**（`AboutDialogService.cs` + 四语言 `Resources.resw`）：新增精简的 VoxNexus-MT 归属卡片（模型名称、“Powered by VoxNexus”、许可名称与 Gemma 必需声明，**不含**营收门槛/注册/供应链等条款展开）；第三方许可列表按实际组件更新；`AboutLicense` 改为如实说明对应源码获取渠道（原文案称“完整源码随绿色版提供”不准确）。
- **许可原文目录** `licenses/`：`VoxNexus-MT/{LICENSE,NOTICE,GEMMA_TERMS}`、`Apache-2.0.txt`、`CC-BY-4.0-Parakeet.txt`、`FFmpeg-BUILD-NOTICE.txt`、`MIT-ThirdParty.txt`、`TagLibSharp-LGPL-2.1-NOTICE.txt`、`README.md` 索引；`scripts/package-portable.ps1` 打包时复制进 zip 与便携目录。
- **FFmpeg 元数据更正**：`dependencies.json`（组件版本/说明，移除与实际二进制不匹配的 9.0.1 essentials `archiveUrl`）、`README.md`、`THIRD_PARTY_NOTICES.md`、`scripts/fetch-deps.ps1` 提示。
- **`THIRD_PARTY_NOTICES.md`**：新增「VoxNexus-MT 模型许可与使用要求」「第三方许可原文（licenses/ 目录）」两节（完整义务只在这里与 `licenses/` 原文中展开），修正 TagLibSharp 许可，移除 Silero VAD，源码获取表更新 FFmpeg 实际构建与 GPLv3 说明。

## 4. 未决事项与建议

1. **推送 v3.1.0 源码与标签**：本地 `main` 领先 `origin/main` 7 个提交（v3.1.0 发布提交 `571d189` 起），`v3.1.0` 标签尚未推送；3.1.0 二进制已分发，GPL 要求对应源码可获取。网络恢复后执行 `git push origin main v3.1.0`。
2. **GPLv3 与 LGPL-2.1 许可全文**：建议把 `https://www.gnu.org/licenses/gpl-3.0.txt` 与 `https://www.gnu.org/licenses/old-licenses/lgpl-2.1.txt` 保存为 `licenses/GPL-3.0.txt`、`licenses/LGPL-2.1.txt`（本环境网络受限未逐字获取）。
3. **资源包与便携目录**：模型许可/声明文件位于程序包 `licenses/`；已发布的 `AIplayer-resource-pack-v1.1.0` 压缩包内未包含这些文件，建议下次重建资源包（v1.2.0）时把 `licenses/VoxNexus-MT/`、`Apache-2.0.txt`、`CC-BY-4.0-Parakeet.txt` 一并放入 `asr-worker/models/` 并纳入 `dependencies.json`。
4. **重新打包**：`scripts/package-portable.ps1` 已更新为复制 `licenses/`；下次发布（覆盖升级模式）会把 `licenses/` 写入 zip 与便携目录，并同步新的 FFmpeg 元数据。
5. **商业使用提示**：若以商业方式分发/使用内置的 VoxNexus-MT 模型，需先完成 VoxNexus 社区许可注册并展示 “Powered by VoxNexus”（关于页已内置）；超过年营收 100 万美元需 Enterprise License。
6. **关于页验证**：新增的 VoxNexus-MT 卡片未纳入 `scripts/ui-smoke.ps1` 自动化；建议在可交互桌面下人工检查四种语言下的换行与显示，必要时补充 UI 自动化断言。
7. **应用内 FFmpeg 下载链接与钉定清单不一致**：`AsrInstallationService.FfmpegArchiveUrl` 仍指向 `ffmpeg-9.0.1-essentials_build.zip`，而 `dependencies.json` 钉定的是 `2024-04-04-git-478d97f303 full_build` 的哈希，应用内「下载所需组件」的 FFmpeg 步骤必然校验失败。建议改为随离线资源包（v1.1.0）提供，或更新为与清单一致的构建并同步哈希。
8. **后续版本**：每次新增模型/运行时，按 `licenses/README.md` 同步补充原文、署名与 `THIRD_PARTY_NOTICES.md`；发布前核对 `dependencies.json` 的组件版本/构建信息与实际二进制一致。
