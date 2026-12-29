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
                AsrModelChoice.CohereTranscribe2B,
                AsrDevice.Cuda,
                acceleration,
                "nvidia-12gb-plus",
                "NVIDIA 12 GB+",
                voxNexusGpuBackendAvailable
                    ? "Cohere Transcribe 2.0 2B（CUDA）+ VoxNexus（GPU）可同时驻留，优先准确率；词级时间戳由模型内置，无需对齐器。"
                    : "Cohere Transcribe 2.0 2B（CUDA）可驻留；VoxNexus 当前运行时为 CPU 版，翻译走 CPU。",
                voxNexusGpuBackendAvailable
                    ? "可选安装 Hy-MT3-1.8B Q4_K_M + llama.cpp 作为专用翻译引擎，按需分阶段加载。"
                    : "未检测到 VoxNexus 的 CUDA 后端（ggml-cuda*.dll）；需要 GPU 翻译时请换用 CUDA 版运行时，替换后可在翻译页手动切到 GPU。");
        }
        if (hasUsableNvidia && hardware.VramMegabytes >= EightGigabyteThresholdMb)
        {
            return new DevicePreset(
                AsrModelChoice.CohereTranscribe2B,
                AsrDevice.Cuda,
                VoxNexusAcceleration.Cpu,
                "nvidia-8gb",
                "NVIDIA 8 GB",
                "Cohere Transcribe 2.0 2B Q4_K（CUDA）+ VoxNexus（CPU），2B 精度优先并给系统与播放器预留显存；词级时间戳由模型内置。",
                "需要更高翻译质量时，可手动把 VoxNexus 切到 GPU；Hy-MT3 建议 CPU 或部分 offload，不建议与 ASR 常驻同一张 8 GB 显卡。");
        }
        if (hasUsableNvidia && hardware.VramMegabytes >= MinimumAsrGpuVramMb)
        {
            return new DevicePreset(
                AsrModelChoice.CohereTranscribe2B,
                AsrDevice.Cuda,
                VoxNexusAcceleration.Cpu,
                "nvidia-small",
                "NVIDIA <8 GB",
                "Cohere Transcribe 2.0 2B（CUDA）+ VoxNexus（CPU）；若显存不足，资源治理器会在加载前自动降到 CPU。",
                "欧洲语言可手动改用更轻的 Parakeet；也可导入 Qwen3-ASR 1.7B 资源包后切换主模型。");
        }
        if (hardware.Nvidia && hardware.CudaAvailable)
        {
            return new DevicePreset(
                AsrModelChoice.CohereTranscribe2B,
                AsrDevice.Cpu,
                VoxNexusAcceleration.Cpu,
                "cuda-unknown-vram",
                "CUDA（显存未识别）",
                "未读到显存容量，默认 Cohere Transcribe 2.0 2B（CPU）+ VoxNexus（CPU）；可在设置中手动切到 CUDA。",
                "建议先确认显存容量后再启用 GPU；如果只导入了 Qwen3-ASR 资源包，会自动回退到已安装的模型。");
        }
        return new DevicePreset(
            AsrModelChoice.CohereTranscribe2B,
            AsrDevice.Cpu,
            VoxNexusAcceleration.Cpu,
            "cpu",
            "CPU / 无 CUDA",
            "Cohere Transcribe 2.0 2B（CPU）+ VoxNexus（CPU）；如仅导入 Qwen3-ASR 资源包会自动切换到 Qwen3-ASR 1.7B。",
            "CPU 上 2B 模型较慢，可手动改选两种资源包都内置的 Parakeet（欧洲语言）或改用有 CUDA 的设备；Hy-MT3 不推荐在 CPU 上实时运行。");
    }

    /// <summary>
    /// Returns the recommended ASR model when its file exists. If it is not
    /// installed yet but another compatible model is available, keep playback
    /// usable by falling back to the installed model until the pack is updated.
    /// </summary>
    public static AsrModelChoice EffectiveAsrModel(DevicePreset preset, Func<AsrModelChoice, bool>? isInstalled)
    {
        if (isInstalled is null || isInstalled(preset.AsrModel)) return preset.AsrModel;
        // The two full offline packs ship either Cohere 2B or Qwen3 1.7B,
        // both with Parakeet. Prefer the other multilingual main model before
        // falling back to the European-only Parakeet.
        var fallbackOrder = new[]
        {
            AsrModelChoice.Qwen3Asr17B,
            AsrModelChoice.CohereTranscribe2B,
            AsrModelChoice.ParakeetTdt06B
        };
        foreach (var candidate in fallbackOrder)
        {
            if (candidate != preset.AsrModel && isInstalled(candidate)) return candidate;
        }
        return preset.AsrModel;
    }

    /// <summary>
    /// True when saved settings were produced on a different GPU/CUDA environment.
    /// Machine-dependent manual choices must not follow a copied settings.json onto
    /// a machine with different VRAM (for example Cohere 2B CUDA from a 12 GB PC to an 8 GB PC).
    /// </summary>
    public static bool IsHardwareChanged(DevicePresetSettings saved, HardwareProfile hardware)
    {
        ArgumentNullException.ThrowIfNull(saved);
        ArgumentNullException.ThrowIfNull(hardware);
        if (!saved.Applied) return false;
        var savedGpu = string.IsNullOrWhiteSpace(saved.GpuName) ? null : saved.GpuName.Trim();
        var currentGpu = string.IsNullOrWhiteSpace(hardware.GpuName) ? null : hardware.GpuName.Trim();
        return !string.Equals(savedGpu, currentGpu, StringComparison.OrdinalIgnoreCase) ||
               saved.VramMegabytes != hardware.VramMegabytes ||
               saved.CudaAvailable != hardware.CudaAvailable;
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
        // A copied portable folder may carry a manual choice made for different
        // hardware. Re-evaluate against the new GPU instead of keeping an unsafe
        // model/device combination such as Cohere 2B CUDA on a very small card.
        if (IsHardwareChanged(settings.DevicePreset, hardware))
        {
            if (settings.DevicePreset.AsrManuallySet) { settings.DevicePreset.AsrManuallySet = false; changed = true; }
            if (settings.DevicePreset.TranslationManuallySet) { settings.DevicePreset.TranslationManuallySet = false; changed = true; }
        }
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