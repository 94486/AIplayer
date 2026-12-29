using AIplayer.Asr;
using AIplayer.Hardware;
using AIplayer.Llm;
using AIplayer.Settings;

namespace AIplayer.Tests;

public sealed class DevicePresetTests
{
    [Fact]
    public void EightGbNvidiaPresetUsesCohere2BAndCpuTranslation()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile("NVIDIA GeForce RTX 4060", 8192, true, true, 16));

        Assert.Equal("nvidia-8gb", preset.Tier);
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, preset.AsrModel);
        Assert.Equal(AsrDevice.Cuda, preset.AsrDevice);
        Assert.Equal(VoxNexusAcceleration.Cpu, preset.VoxAcceleration);
    }

    [Fact]
    public void TwelveGbNvidiaPresetUsesCohere2BAndGpuTranslation()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile("NVIDIA GeForce RTX 4070", 12288, true, true, 16));

        Assert.Equal("nvidia-12gb-plus", preset.Tier);
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, preset.AsrModel);
        Assert.Equal(AsrDevice.Cuda, preset.AsrDevice);
        Assert.Equal(VoxNexusAcceleration.Gpu, preset.VoxAcceleration);
    }

    [Fact]
    public void CpuPresetKeepsEverythingOnCpuWithCohere2BModel()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile(null, 0, false, false, 8));

        Assert.Equal("cpu", preset.Tier);
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, preset.AsrModel);
        Assert.Equal(AsrDevice.Cpu, preset.AsrDevice);
        Assert.Equal(VoxNexusAcceleration.Cpu, preset.VoxAcceleration);
    }

    [Fact]
    public void PresetFallsBackToInstalledModelWithoutLosingRecognition()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile("NVIDIA RTX 4060", 8192, true, true, 16));

        Assert.Equal(AsrModelChoice.CohereTranscribe2B,
            DevicePresetService.EffectiveAsrModel(preset, choice => choice == AsrModelChoice.CohereTranscribe2B));
        Assert.Equal(AsrModelChoice.Qwen3Asr17B,
            DevicePresetService.EffectiveAsrModel(preset, choice => choice == AsrModelChoice.Qwen3Asr17B));
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, DevicePresetService.EffectiveAsrModel(preset, null));
    }

    [Fact]
    public void FallbackPrefersOtherMultilingualMainModelBeforeParakeet()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile("NVIDIA RTX 4060", 8192, true, true, 16));

        Assert.Equal(AsrModelChoice.Qwen3Asr17B,
            DevicePresetService.EffectiveAsrModel(preset,
                choice => choice is AsrModelChoice.Qwen3Asr17B or AsrModelChoice.ParakeetTdt06B));
        Assert.Equal(AsrModelChoice.ParakeetTdt06B,
            DevicePresetService.EffectiveAsrModel(preset,
                choice => choice == AsrModelChoice.ParakeetTdt06B));
    }

    [Fact]
    public void TwelveGbPresetUsesCpuTranslationWhenVoxNexusRuntimeHasNoGpuBackend()
    {
        var hardware = new HardwareProfile("NVIDIA RTX 4070", 12288, true, true, 16);
        var preset = DevicePresetService.Recommend(hardware, voxNexusGpuBackendAvailable: false);
        Assert.Equal(VoxNexusAcceleration.Cpu, preset.VoxAcceleration);
        Assert.Contains("CPU", preset.Summary);

        var settings = new AppSettings();
        Assert.True(DevicePresetService.ApplyRecommended(settings, hardware,
            voxNexusGpuBackendAvailable: false));
        Assert.Equal(VoxNexusAcceleration.Cpu, settings.Llm.VoxNexusAcceleration);
        Assert.False(settings.DevicePreset.TranslationManuallySet);

        // A manual GPU choice is preserved on later startups even if the runtime
        // still has no CUDA backend; the user can replace the runtime later.
        settings.Llm.VoxNexusAcceleration = VoxNexusAcceleration.Gpu;
        DevicePresetService.RecordUserChoices(settings, hardware,
            voxNexusGpuBackendAvailable: false);
        Assert.True(settings.DevicePreset.TranslationManuallySet);
        DevicePresetService.ApplyRecommended(settings, hardware,
            voxNexusGpuBackendAvailable: false);
        Assert.Equal(VoxNexusAcceleration.Gpu, settings.Llm.VoxNexusAcceleration);
    }

    [Fact]
    public void VoxNexusGpuBackendDetectionChecksCudaLibrary()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.False(VoxNexusRuntimePaths.HasGpuBackend(directory));
            Directory.CreateDirectory(Path.Combine(directory, "bin"));
            File.WriteAllBytes(Path.Combine(directory, "bin", "ggml-cuda.dll"), [0]);
            Assert.True(VoxNexusRuntimePaths.HasGpuBackend(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ApplyRecommendedSetsDefaultsAndDoesNotOverrideManualChoices()
    {
        var hardware = new HardwareProfile("NVIDIA RTX 4060", 8192, true, true, 16);
        var settings = new AppSettings();
        Assert.True(DevicePresetService.ApplyRecommended(settings, hardware));
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, settings.Asr.Model);
        Assert.Equal(AsrModels.Cohere2BFileName, settings.Asr.ModelPath);
        Assert.Equal(AsrDevice.Cuda, settings.Asr.Device);
        Assert.Equal(VoxNexusAcceleration.Cpu, settings.Llm.VoxNexusAcceleration);
        Assert.True(settings.DevicePreset.Applied);
        Assert.Equal("nvidia-8gb", settings.DevicePreset.Tier);

        settings.Asr.Model = AsrModelChoice.ParakeetTdt06B;
        settings.Asr.ModelPath = AsrModels.ParakeetFileName;
        settings.Asr.Device = AsrDevice.Cpu;
        settings.Llm.VoxNexusAcceleration = VoxNexusAcceleration.Gpu;
        DevicePresetService.RecordUserChoices(settings, hardware);
        Assert.True(settings.DevicePreset.AsrManuallySet);
        Assert.True(settings.DevicePreset.TranslationManuallySet);

        DevicePresetService.ApplyRecommended(settings, hardware);
        Assert.Equal(AsrModelChoice.ParakeetTdt06B, settings.Asr.Model);
        Assert.Equal(AsrDevice.Cpu, settings.Asr.Device);
        Assert.Equal(VoxNexusAcceleration.Gpu, settings.Llm.VoxNexusAcceleration);

        // "Reapply recommended" explicitly resets both categories and manual flags.
        DevicePresetService.ApplyRecommended(settings, hardware, force: true);
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, settings.Asr.Model);
        Assert.Equal(VoxNexusAcceleration.Cpu, settings.Llm.VoxNexusAcceleration);
        Assert.False(settings.DevicePreset.AsrManuallySet);
        Assert.False(settings.DevicePreset.TranslationManuallySet);
    }

    [Fact]
    public void MigrationMarksCustomLegacyChoicesAsManualButLeavesDefaultsAuto()
    {
        var defaults = new AppSettings { SchemaVersion = 11 };
        SettingsMigrations.Migrate(defaults, defaults.SchemaVersion);
        Assert.False(defaults.DevicePreset.AsrManuallySet);
        Assert.False(defaults.DevicePreset.TranslationManuallySet);

        var custom = new AppSettings { SchemaVersion = 11 };
        custom.Asr.Model = AsrModelChoice.ParakeetTdt06B;
        custom.Asr.Device = AsrDevice.Cpu;
        custom.Llm.VoxNexusAcceleration = VoxNexusAcceleration.Gpu;
        SettingsMigrations.Migrate(custom, custom.SchemaVersion);
        Assert.True(custom.DevicePreset.AsrManuallySet);
        Assert.True(custom.DevicePreset.TranslationManuallySet);
    }

    [Fact]
    public void ModelDescriptorsAndLegacyFileNameMapping()
    {
        Assert.Equal("Qwen3-ASR-1.7B-Q4_K_M.gguf", AsrModels.FileNameFor(AsrModelChoice.Qwen3Asr17B));
        Assert.Equal("cohere-transcribe-2-q4_k.gguf", AsrModels.FileNameFor(AsrModelChoice.CohereTranscribe2B));
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, AsrModels.FromFileName("Qwen3-ASR-0.6B-Q4_K_M.gguf"));
        Assert.Equal(AsrModelChoice.Qwen3Asr17B, AsrModels.FromFileName("Qwen3-ASR-1.7B-Q4_K_M.gguf"));
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, AsrModels.FromFileName("cohere-transcribe-2-nano-q4_k.gguf"));
        Assert.Contains("qwen3-asr-1.7b", AsrModels.Qwen3Asr17B.DownloadUrl);
        Assert.Equal(AsrModelKind.CohereTranscribe2, AsrModels.KindOf(AsrModelChoice.CohereTranscribe2B));
        Assert.Equal(AsrModelKind.Qwen3Asr, AsrModels.KindOf(AsrModelChoice.Qwen3Asr17B));
        Assert.Equal(3, AsrModels.All.Count);
    }
}