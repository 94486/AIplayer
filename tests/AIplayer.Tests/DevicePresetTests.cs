using AIplayer.Asr;
using AIplayer.Hardware;
using AIplayer.Settings;

namespace AIplayer.Tests;

public sealed class DevicePresetTests
{
    [Fact]
    public void EightGbNvidiaPresetUsesLightweightAsrAndCpuTranslation()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile("NVIDIA GeForce RTX 4060", 8192, true, true, 16));

        Assert.Equal("nvidia-8gb", preset.Tier);
        Assert.Equal(AsrModelChoice.Qwen3Asr06B, preset.AsrModel);
        Assert.Equal(AsrDevice.Cuda, preset.AsrDevice);
        Assert.Equal(VoxNexusAcceleration.Cpu, preset.VoxAcceleration);
    }

    [Fact]
    public void TwelveGbNvidiaPresetUsesFullModelAndGpuTranslation()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile("NVIDIA GeForce RTX 4070", 12288, true, true, 16));

        Assert.Equal("nvidia-12gb-plus", preset.Tier);
        Assert.Equal(AsrModelChoice.Qwen3Asr17B, preset.AsrModel);
        Assert.Equal(AsrDevice.Cuda, preset.AsrDevice);
        Assert.Equal(VoxNexusAcceleration.Gpu, preset.VoxAcceleration);
    }

    [Fact]
    public void CpuPresetKeepsEverythingOnCpuWithLiteModel()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile(null, 0, false, false, 8));

        Assert.Equal("cpu", preset.Tier);
        Assert.Equal(AsrModelChoice.Qwen3Asr06B, preset.AsrModel);
        Assert.Equal(AsrDevice.Cpu, preset.AsrDevice);
        Assert.Equal(VoxNexusAcceleration.Cpu, preset.VoxAcceleration);
    }

    [Fact]
    public void PresetFallsBackToInstalledModelWithoutLosingRecognition()
    {
        var preset = DevicePresetService.Recommend(new HardwareProfile("NVIDIA RTX 4060", 8192, true, true, 16));

        Assert.Equal(AsrModelChoice.Qwen3Asr17B,
            DevicePresetService.EffectiveAsrModel(preset, choice => choice == AsrModelChoice.Qwen3Asr17B));
        Assert.Equal(AsrModelChoice.Qwen3Asr06B,
            DevicePresetService.EffectiveAsrModel(preset, choice => choice == AsrModelChoice.Qwen3Asr06B));
        Assert.Equal(AsrModelChoice.Qwen3Asr06B, DevicePresetService.EffectiveAsrModel(preset, null));
    }

    [Fact]
    public void ApplyRecommendedSetsDefaultsAndDoesNotOverrideManualChoices()
    {
        var hardware = new HardwareProfile("NVIDIA RTX 4060", 8192, true, true, 16);
        var settings = new AppSettings();
        Assert.True(DevicePresetService.ApplyRecommended(settings, hardware));
        Assert.Equal(AsrModelChoice.Qwen3Asr06B, settings.Asr.Model);
        Assert.Equal(AsrModels.Qwen3LiteFileName, settings.Asr.ModelPath);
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

        // "Reapply recommended" explicitly resets both categories.
        DevicePresetService.ApplyRecommended(settings, hardware, force: true);
        Assert.Equal(AsrModelChoice.Qwen3Asr06B, settings.Asr.Model);
        Assert.Equal(VoxNexusAcceleration.Cpu, settings.Llm.VoxNexusAcceleration);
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
    public void Qwen3LiteModelDescriptorAndFileNameMapping()
    {
        Assert.Equal("Qwen3-ASR-0.6B-Q4_K_M.gguf", AsrModels.FileNameFor(AsrModelChoice.Qwen3Asr06B));
        Assert.Equal(AsrModelChoice.Qwen3Asr06B, AsrModels.FromFileName("Qwen3-ASR-0.6B-Q4_K_M.gguf"));
        Assert.Equal(AsrModelChoice.Qwen3Asr17B, AsrModels.FromFileName("Qwen3-ASR-1.7B-Q4_K_M.gguf"));
        Assert.True(AsrModels.Qwen3Lite.UsesForcedAligner);
        Assert.Contains("0.6b", AsrModels.Qwen3Lite.DownloadUrl);
        Assert.Equal(3, AsrModels.All.Count);
    }
}