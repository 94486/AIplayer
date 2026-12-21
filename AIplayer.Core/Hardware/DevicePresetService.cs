using AIplayer.Asr;
using AIplayer.Settings;

namespace AIplayer.Hardware;

/// <summary>Detected compute capabilities used to choose local AI presets.</summary>
public sealed record HardwareProfile(
    string? GpuName,
    long VramMegabytes,
    bool Nvidia,
    bool CudaAvailable,
    int LogicalCores = 0)
{
    public static HardwareProfile CpuOnly { get; } = new(null, 0, false, false, Environment.ProcessorCount);

    public string VramLabel => VramMegabytes > 0
        ? $"{VramMegabytes / 1024d:0.#} GB"
        : "unknown";
}

public sealed record DevicePreset(
    AsrModelChoice AsrModel,
    AsrDevice AsrDevice,
    VoxNexusAcceleration VoxAcceleration,
    string Tier,
    string Label,
    string Summary,
    string OptionalTranslationNote);

/// <summary>
/// Chooses sensible defaults for the actual GPU instead of requiring every user
/// to understand VRAM budgets. Manual selections are never overwritten once the
/// user changes them in Settings.
/// </summary>
public static class DevicePresetService
{
    public const long EightGigabyteThresholdMb = 8 * 1024;
    public const long TwelveGigabyteThresholdMb = 12 * 1024;
    public const long MinimumAsrGpuVramMb = 3 * 1024;

    public static DevicePreset Recommend(HardwareProfile hardware, bool voxNexusGpuBackendAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        var hasUsableNvidia = hardware.Nvidia && hardware.CudaAvailable;
        if (hasUsableNvidia && hardware.VramMegabytes >= TwelveGigabyteThresholdMb)
        {
            var acceleration = voxNexusGpuBackendAvailable ? VoxNexusAcceleration.Gpu : VoxNexusAcceleration.Cpu;
            return new DevicePreset(
                AsrModelChoice.Qwen3Asr17B,
                AsrDevice.Cuda,
                acceleration,
                "nvidia-12gb-plus",
                "NVIDIA 12 GB+",
                voxNexusGpuBackendAvailable
                    ? "Qwen3-ASR 1.7B（CUDA）+ Q8_0 对齐器 + VoxNexus（GPU）可同时驻留，优先准确率。"
                    : "Qwen3-ASR 1.7B（CUDA）+ Q8_0 对齐器可同时驻留；VoxNexus 当前运行时为 CPU 版，翻译走 CPU。",
                voxNexusGpuBackendAvailable
                    ? "可选安装 Hy-MT3-1.8B Q4_K_M + llama.cpp 作为专用翻译引擎，按需分阶段加载。"
                    : "未检测到 VoxNexus 的 CUDA 后端（ggml-cuda*.dll）；需要 GPU 翻译时请换用 CUDA 版运行时，替换后可在翻译页手动切到 GPU。");
        }
        if (hasUsableNvidia && hardware.VramMegabytes >= EightGigabyteThresholdMb)
        {
            return new DevicePreset(
                AsrModelChoice.Qwen3Asr06B,
                AsrDevice.Cuda,
                VoxNexusAcceleration.Cpu,
                "nvidia-8gb",
                "NVIDIA 8 GB",
                "Qwen3-ASR 0.6B（CUDA）+ VoxNexus（CPU），给 Q8_0 对齐器、系统与播放器预留显存。",
                "需要更高翻译质量时，可手动把 VoxNexus 切到 GPU；Hy-MT3 建议 CPU 或部分 offload，不建议与 ASR 常驻同一张 8 GB 显卡。");
        }
        if (hasUsableNvidia && hardware.VramMegabytes >= MinimumAsrGpuVramMb)
        {
            return new DevicePreset(
                AsrModelChoice.Qwen3Asr06B,
                AsrDevice.Cuda,
                VoxNexusAcceleration.Cpu,
                "nvidia-small",
                "NVIDIA <8 GB",
                "Qwen3-ASR 0.6B（CUDA）+ VoxNexus（CPU），显存优先留给轻量 ASR。",
                "建议使用 CPU 翻译，避免显存不足导致回退或卡顿。");
        }
        if (hardware.Nvidia && hardware.CudaAvailable)
        {
            return new DevicePreset(
                AsrModelChoice.Qwen3Asr06B,
                AsrDevice.Cpu,
                VoxNexusAcceleration.Cpu,
                "cuda-unknown-vram",
                "CUDA（显存未识别）",
                "未读到显存容量，默认 Qwen3-ASR 0.6B（CPU）+ VoxNexus（CPU）；可在设置中手动切到 CUDA。",
                "建议先确认显存容量后再启用 GPU；Hy-MT3 仅在显存充足或 CPU offload 时使用。");
        }
        return new DevicePreset(
            AsrModelChoice.Qwen3Asr06B,
            AsrDevice.Cpu,
            VoxNexusAcceleration.Cpu,
            "cpu",
            "CPU / 无 CUDA",
            "Qwen3-ASR 0.6B（CPU）+ VoxNexus（CPU），以能稳定出字幕为优先。",
            "无硬件加速时 CPU 上大模型追不上实时，建议使用轻量 0.6B 或 Parakeet；HY-MT3 不推荐在 CPU 上实时运行。");
    }

    /// <summary>
    /// Returns the recommended ASR model when its file exists. If it is not
    /// installed yet but another compatible model is available, keep playback
    /// usable by falling back to the installed model until the pack is updated.
    /// </summary>
    public static AsrModelChoice EffectiveAsrModel(DevicePreset preset, Func<AsrModelChoice, bool>? isInstalled)
    {
        if (isInstalled is null || isInstalled(preset.AsrModel)) return preset.AsrModel;
        // Small-VRAM and CPU tiers must not fall back to the 1.7B model just
        // because it happens to be installed; prefer the lightweight Parakeet or
        // 0.6B options first. The 12 GB+ tier keeps the higher-quality model as
        // its preferred replacement.
        var fallbackOrder = preset.Tier is "nvidia-8gb" or "nvidia-small" or "cuda-unknown-vram" or "cpu"
            ? new[] { AsrModelChoice.Qwen3Asr06B, AsrModelChoice.ParakeetTdt06B, AsrModelChoice.Qwen3Asr17B }
            : new[] { AsrModelChoice.ParakeetTdt06B, AsrModelChoice.Qwen3Asr06B, AsrModelChoice.Qwen3Asr17B };
        foreach (var candidate in fallbackOrder)
        {
            if (candidate != preset.AsrModel && isInstalled(candidate)) return candidate;
        }
        return preset.AsrModel;
    }

    /// <summary>
    /// Applies the hardware preset unless the user has manually selected the
    /// corresponding category. Returns true when persisted values changed.
    /// </summary>
    public static bool ApplyRecommended(
        AppSettings settings,
        HardwareProfile hardware,
        Func<AsrModelChoice, bool>? isInstalled = null,
        bool force = false,
        bool voxNexusGpuBackendAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var preset = Recommend(hardware, voxNexusGpuBackendAvailable);
        var changed = false;
        if (force)
        {
            if (settings.DevicePreset.AsrManuallySet) { settings.DevicePreset.AsrManuallySet = false; changed = true; }
            if (settings.DevicePreset.TranslationManuallySet) { settings.DevicePreset.TranslationManuallySet = false; changed = true; }
        }
        if (force || !settings.DevicePreset.AsrManuallySet)
        {
            var model = EffectiveAsrModel(preset, isInstalled);
            if (settings.Asr.Model != model) { settings.Asr.Model = model; changed = true; }
            if (!string.Equals(settings.Asr.ModelPath, AsrModels.FileNameFor(model), StringComparison.Ordinal))
            {
                settings.Asr.ModelPath = AsrModels.FileNameFor(model);
                changed = true;
            }
            if (settings.Asr.Device != preset.AsrDevice) { settings.Asr.Device = preset.AsrDevice; changed = true; }
            if (settings.Asr.Precision != AsrPrecision.Auto) { settings.Asr.Precision = AsrPrecision.Auto; changed = true; }
        }

        if ((force || !settings.DevicePreset.TranslationManuallySet) &&
            settings.Llm.Provider.Equals(LlmSettings.DefaultLocalProvider, StringComparison.OrdinalIgnoreCase) &&
            settings.Llm.VoxNexusAcceleration != preset.VoxAcceleration)
        {
            settings.Llm.VoxNexusAcceleration = preset.VoxAcceleration;
            changed = true;
        }

        changed |= UpdateSnapshot(settings, hardware, preset);
        return changed;
    }

    /// <summary>
    /// Records whether the current values match the hardware recommendation so
    /// later startups do not overwrite explicit user choices.
    /// </summary>
    public static void RecordUserChoices(
        AppSettings settings,
        HardwareProfile hardware,
        Func<AsrModelChoice, bool>? isInstalled = null,
        bool voxNexusGpuBackendAvailable = true)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var preset = Recommend(hardware, voxNexusGpuBackendAvailable);
        var effectiveAsr = EffectiveAsrModel(preset, isInstalled);
        settings.DevicePreset.AsrManuallySet =
            settings.Asr.Model != effectiveAsr || settings.Asr.Device != preset.AsrDevice;
        settings.DevicePreset.TranslationManuallySet =
            !settings.Llm.Provider.Equals(LlmSettings.DefaultLocalProvider, StringComparison.OrdinalIgnoreCase) ||
            settings.Llm.VoxNexusAcceleration != preset.VoxAcceleration;
        UpdateSnapshot(settings, hardware, preset);
    }

    private static bool UpdateSnapshot(AppSettings settings, HardwareProfile hardware, DevicePreset preset)
    {
        var changed = false;
        var gpu = string.IsNullOrWhiteSpace(hardware.GpuName) ? null : hardware.GpuName.Trim();
        if (!settings.DevicePreset.Applied) { settings.DevicePreset.Applied = true; changed = true; }
        if (!string.Equals(settings.DevicePreset.GpuName, gpu, StringComparison.Ordinal)) { settings.DevicePreset.GpuName = gpu; changed = true; }
        if (settings.DevicePreset.VramMegabytes != hardware.VramMegabytes) { settings.DevicePreset.VramMegabytes = hardware.VramMegabytes; changed = true; }
        if (settings.DevicePreset.CudaAvailable != hardware.CudaAvailable) { settings.DevicePreset.CudaAvailable = hardware.CudaAvailable; changed = true; }
        if (!string.Equals(settings.DevicePreset.Tier, preset.Tier, StringComparison.Ordinal)) { settings.DevicePreset.Tier = preset.Tier; changed = true; }
        return changed;
    }
}