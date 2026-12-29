using System.Text.Json;
using AIplayer.Asr;
using AIplayer.Diagnostics;
using AIplayer.Hardware;
using AIplayer.Llm;
using AIplayer.Settings;

namespace AIplayer.Tests;

public sealed class PortableStateTests
{
    [Fact]
    public async Task SettingsStoreAppFolderPathsRelativelyAndNeverPersistDerivedCrispPath()
    {
        var portableName = "portable-test-" + Guid.NewGuid().ToString("N");
        var portableRoot = Path.Combine(AppContext.BaseDirectory, portableName);
        var voxRuntime = Path.Combine(portableRoot, "vox-runtime");
        var voxModels = Path.Combine(portableRoot, "custom-models");
        var voxModel = Path.Combine(voxModels, "custom-vox.gguf");
        Directory.CreateDirectory(voxRuntime);
        Directory.CreateDirectory(voxModels);
        await File.WriteAllTextAsync(voxModel, "stub");
        var settingsDir = Path.Combine(Path.GetTempPath(), "aiplayer-portable-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(settingsDir);
        var path = Path.Combine(settingsDir, "settings.json");
        try
        {
            await File.WriteAllTextAsync(path, $$"""
                {
                  "SchemaVersion": 16,
                  "Asr": { "WorkerDirectory": {{JsonSerializer.Serialize(portableRoot)}} },
                  "Llm": {
                    "VoxNexusRuntimeDirectory": {{JsonSerializer.Serialize(voxRuntime)}},
                    "VoxNexusModelPath": {{JsonSerializer.Serialize(voxModel)}}
                  }
                }
                """);
            var service = new SettingsService(path);
            var settings = await service.LoadAsync();

            Assert.Equal(portableName, settings.Asr.WorkerDirectory);
            Assert.Equal(Path.Combine(portableRoot, "crispasr"), settings.Asr.CrispAsrRuntimeDirectory);
            Assert.Equal(Path.Combine(portableName, "vox-runtime"), settings.Llm.VoxNexusRuntimeDirectory);
            Assert.Equal(Path.Combine(portableName, "custom-models", "custom-vox.gguf"), settings.Llm.VoxNexusModelPath);

            await service.SaveAsync(settings);
            var saved = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("CrispAsrRuntimeDirectory", saved);
            using var document = JsonDocument.Parse(saved);
            var asr = document.RootElement.GetProperty("Asr");
            Assert.Equal(portableName, asr.GetProperty("WorkerDirectory").GetString());
            var llm = document.RootElement.GetProperty("Llm");
            Assert.Equal(Path.Combine(portableName, "vox-runtime"), llm.GetProperty("VoxNexusRuntimeDirectory").GetString());
            Assert.Equal(Path.Combine(portableName, "custom-models", "custom-vox.gguf"), llm.GetProperty("VoxNexusModelPath").GetString());
        }
        finally
        {
            if (Directory.Exists(portableRoot)) Directory.Delete(portableRoot, recursive: true);
            if (Directory.Exists(settingsDir)) Directory.Delete(settingsDir, recursive: true);
        }
    }

    [Fact]
    public void ResolveWorkerDirectoryResolvesRelativePathAgainstExecutableDirectory()
    {
        var resolved = AsrRuntimePaths.ResolveWorkerDirectory(Path.Combine("custom", "worker"));

        Assert.Equal(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "custom", "worker")), resolved);
    }

    [Fact]
    public void HardwareChangeReappliesPresetAndClearsMachineDependentManualChoices()
    {
        var twelveGb = new HardwareProfile("NVIDIA RTX 4070", 12288, true, true, 16);
        var eightGb = new HardwareProfile("NVIDIA RTX 4060", 8192, true, true, 16);
        var settings = new AppSettings();
        Assert.True(DevicePresetService.ApplyRecommended(settings, twelveGb, _ => true));
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, settings.Asr.Model);
        Assert.Equal(AsrDevice.Cuda, settings.Asr.Device);

        // Simulate a user who manually chose a different combination on the 12 GB PC.
        settings.DevicePreset.AsrManuallySet = true;
        settings.DevicePreset.TranslationManuallySet = true;
        settings.Llm.VoxNexusAcceleration = VoxNexusAcceleration.Gpu;

        Assert.True(DevicePresetService.IsHardwareChanged(settings.DevicePreset, eightGb));
        Assert.True(DevicePresetService.ApplyRecommended(settings, eightGb, _ => true));

        Assert.Equal(AsrModelChoice.CohereTranscribe2B, settings.Asr.Model);
        Assert.Equal(AsrModels.Cohere2BFileName, settings.Asr.ModelPath);
        Assert.Equal(AsrDevice.Cuda, settings.Asr.Device);
        Assert.Equal(VoxNexusAcceleration.Cpu, settings.Llm.VoxNexusAcceleration);
        Assert.False(settings.DevicePreset.AsrManuallySet);
        Assert.False(settings.DevicePreset.TranslationManuallySet);
        Assert.Equal("nvidia-8gb", settings.DevicePreset.Tier);
        Assert.Equal(8192, settings.DevicePreset.VramMegabytes);
        Assert.False(DevicePresetService.IsHardwareChanged(settings.DevicePreset, eightGb));
    }

    [Fact]
    public void ModelAvailabilityFallsBackBetweenMainModelsBeforeParakeet()
    {
        var root = Path.Combine(Path.GetTempPath(), "aiplayer-model-availability-" + Guid.NewGuid().ToString("N"));
        var models = Path.Combine(root, "models");
        Directory.CreateDirectory(models);
        try
        {
            // A 0-byte file is not a usable model.
            File.WriteAllBytes(Path.Combine(models, AsrModels.Qwen3Asr17BFileName), []);
            Assert.False(AsrModelAvailability.IsInstalled(AsrModelChoice.Qwen3Asr17B, models));

            // Cohere pack only: requesting the Qwen main model falls back to Cohere 2B.
            File.WriteAllText(Path.Combine(models, AsrModels.Cohere2BFileName), "stub");
            Assert.Equal(
                AsrModelChoice.CohereTranscribe2B,
                AsrModelAvailability.ResolveUsableChoice(AsrModelChoice.Qwen3Asr17B, models, preferCompact: true));

            // Parakeet is present in both packs but the other multilingual main model wins.
            File.WriteAllText(Path.Combine(models, AsrModels.ParakeetFileName), "stub");
            Assert.Equal(
                AsrModelChoice.CohereTranscribe2B,
                AsrModelAvailability.ResolveUsableChoice(AsrModelChoice.Qwen3Asr17B, models, preferCompact: true));
            Assert.Equal(
                AsrModelChoice.CohereTranscribe2B,
                AsrModelAvailability.ResolveUsableChoice(AsrModelChoice.Qwen3Asr17B, models, preferCompact: false));

            // Only Parakeet remains: fall back to it rather than failing with MODEL_NOT_FOUND.
            File.Delete(Path.Combine(models, AsrModels.Cohere2BFileName));
            Assert.Equal(
                AsrModelChoice.ParakeetTdt06B,
                AsrModelAvailability.ResolveUsableChoice(AsrModelChoice.Qwen3Asr17B, models, preferCompact: false));

            // Qwen pack only (Qwen + Parakeet): Cohere request resolves to Qwen 1.7B.
            File.Delete(Path.Combine(models, AsrModels.ParakeetFileName));
            File.WriteAllText(Path.Combine(models, AsrModels.Qwen3Asr17BFileName), "stub");
            Assert.Equal(
                AsrModelChoice.Qwen3Asr17B,
                AsrModelAvailability.ResolveUsableChoice(AsrModelChoice.CohereTranscribe2B, models, preferCompact: false));
            Assert.Equal(
                AsrModelChoice.Qwen3Asr17B,
                AsrModelAvailability.ResolveUsableChoice(AsrModelChoice.ParakeetTdt06B, models, preferCompact: true));

            var settings = new AppSettings();
            settings.DevicePreset.VramMegabytes = 8192;
            settings.Asr.Model = AsrModelChoice.ParakeetTdt06B;
            var resolved = AsrModelAvailability.ResolveForSettings(settings, root);
            Assert.True(resolved.FellBack);
            Assert.Equal(AsrModelChoice.Qwen3Asr17B, resolved.Effective);
            Assert.Equal(AsrModels.Qwen3Asr17BFileName, resolved.ModelPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ModelLoadErrorClassifierSeparatesBackendFailureFromMemoryPressure()
    {
        var backend = new InvalidOperationException(
            "GPU session failed (CrispASR could not open the speech recognition session for 'model.gguf' (GPU=True).) and CPU fallback failed (CrispASR could not open the speech recognition session for 'model.gguf' (GPU=False).)");
        Assert.Equal(ModelLoadErrorClassifier.Backend, ModelLoadErrorClassifier.Classify(backend));
        Assert.Equal(ModelLoadErrorClassifier.OutOfMemory, ModelLoadErrorClassifier.Classify(new InvalidOperationException("failed to allocate model buffer")));
        Assert.Equal(ModelLoadErrorClassifier.OutOfMemory, ModelLoadErrorClassifier.Classify(new InvalidOperationException("cudaMalloc failed while allocating model")));
        Assert.Equal(ModelLoadErrorClassifier.Generic, ModelLoadErrorClassifier.Classify(new InvalidOperationException("something unrelated")));

        Assert.Equal("ErrorAsrLoadBackend", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("MODEL_LOAD_BACKEND", "backend")));
        Assert.Equal("ErrorAsrLoad", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("MODEL_LOAD_OOM", "oom")));
        Assert.Equal("ErrorAsrLoad", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("MODEL_LOAD_ERROR", "legacy")));
    }

    [Fact]
    public void PortablePreflightReportsHealthyFolderAndMissingComponents()
    {
        var root = Path.Combine(Path.GetTempPath(), "aiplayer-preflight-" + Guid.NewGuid().ToString("N"));
        var worker = Path.Combine(root, "asr-worker");
        var models = Path.Combine(worker, "models");
        Directory.CreateDirectory(Path.Combine(worker, "crispasr"));
        Directory.CreateDirectory(Path.Combine(worker, "ffmpeg"));
        Directory.CreateDirectory(Path.Combine(worker, "voxnexus"));
        Directory.CreateDirectory(models);
        try
        {
            File.WriteAllText(Path.Combine(worker, "crispasr", "crispasr.dll"), "stub");
            File.WriteAllText(Path.Combine(worker, "ffmpeg", "ffmpeg.exe"), "stub");
            File.WriteAllText(Path.Combine(worker, "voxnexus", VoxNexusRuntimePaths.ExecutableFileName), "stub");
            File.WriteAllText(Path.Combine(models, AsrModels.Qwen3Asr17BFileName), "stub");
            File.WriteAllText(Path.Combine(models, VoxNexusRuntimePaths.ModelFileName), "stub");

            var settings = new AppSettings();
            settings.Asr.WorkerDirectory = worker;
            settings.Asr.Model = AsrModelChoice.Qwen3Asr17B;
            var healthy = PortablePreflight.Check(settings);
            Assert.True(healthy.IsHealthy, healthy.Summary);

            File.Delete(Path.Combine(worker, "ffmpeg", "ffmpeg.exe"));
            var missing = PortablePreflight.Check(settings);
            Assert.False(missing.IsHealthy);
            Assert.Contains(missing.Issues, issue => issue.Component == "ffmpeg");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}