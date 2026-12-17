using System.Text.Json;
using AIplayer.Settings;

namespace AIplayer.Tests;

public sealed class SettingsServiceTests
{
    [Fact]
    public async Task LoadKeepsCrispAsrRuntimeDirectoryInSyncWithWorkerFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var worker = Path.Combine(root, "custom-asr");
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, $"{{\"SchemaVersion\":7,\"Asr\":{{\"WorkerDirectory\":{JsonSerializer.Serialize(worker)}}}}}");
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal(worker, settings.Asr.WorkerDirectory);
            Assert.Equal(Path.Combine(worker, "crispasr"), settings.Asr.CrispAsrRuntimeDirectory);
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(root, true);
        }
    }


    [Fact]
    public async Task LoadMigratesLegacyQwen8BitModelToQwenQ4Choice()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":9,\"Asr\":{\"ModelPath\":\"Qwen3-ASR-1.7B-Q8_0.gguf\",\"Device\":\"Cpu\"},\"Llm\":{\"Provider\":\"Hy-MT3\",\"Model\":\"tencent/Hy-MT3\"}}");
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal(AIplayer.Asr.AsrModelChoice.Qwen3Asr17B, settings.Asr.Model);
            Assert.Equal(AIplayer.Asr.AsrModels.Qwen3FileName, settings.Asr.ModelPath);
            Assert.Equal(AIplayer.Asr.AsrModels.AlignerFileName, settings.Asr.AlignerPath);
            Assert.Equal(AIplayer.Settings.AsrDevice.Cpu, settings.Asr.Device);
            Assert.Equal(AIplayer.Settings.VoxNexusAcceleration.Auto, settings.Llm.VoxNexusAcceleration);
            Assert.Equal(AIplayer.Settings.AppSettings.CurrentSchemaVersion, settings.SchemaVersion);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LoadClampsSubtitleSyncOffsetToSupportedRange()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":10,\"Subtitle\":{\"SyncOffsetMs\":99999}}");
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal(AIplayer.Settings.SubtitleSettings.MaximumSyncOffsetMs, settings.Subtitle.SyncOffsetMs);
            Assert.Equal(3000, settings.Subtitle.SyncOffsetMs);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LoadKeepsParakeetQ4ChoiceAndVoxNexusProviderDefaults()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":10,\"Asr\":{\"Model\":\"ParakeetTdt06B\",\"Device\":\"Cuda\"},\"Llm\":{\"Provider\":\"VoxNexus\",\"Model\":\"\",\"VoxNexusAcceleration\":\"Gpu\",\"VoxNexusRuntimeDirectory\":\"  \"}}");
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal(AIplayer.Asr.AsrModelChoice.ParakeetTdt06B, settings.Asr.Model);
            Assert.Equal(AIplayer.Asr.AsrModels.ParakeetFileName, settings.Asr.ModelPath);
            Assert.Equal(AIplayer.Settings.AsrDevice.Cuda, settings.Asr.Device);
            Assert.Equal("VoxNexus", settings.Llm.Provider);
            Assert.Equal(AIplayer.Settings.LlmSettings.DefaultVoxNexusModel, settings.Llm.Model);
            Assert.Equal(AIplayer.Settings.VoxNexusAcceleration.Gpu, settings.Llm.VoxNexusAcceleration);
            Assert.Null(settings.Llm.VoxNexusRuntimeDirectory);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task DefaultsArePureLocalWithVoxNexusTranslation()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal("VoxNexus", settings.Llm.Provider);
            Assert.Equal(AIplayer.Settings.LlmSettings.DefaultVoxNexusModel, settings.Llm.Model);
            Assert.Equal(AIplayer.Settings.LiveTranslateMode.LocalLlm, settings.Llm.LiveTranslate);
            Assert.Equal(AIplayer.Asr.AsrModelChoice.Qwen3Asr17B, settings.Asr.Model);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LoadMigratesCloudProviderAndGeminiLiveToLocalDefaults()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":10,\"Llm\":{\"Provider\":\"Google\",\"Model\":\"gemini-2.5-flash\",\"LiveTranslate\":\"GeminiLiveTranslate\",\"GeminiLiveModel\":\"gemini-4-live-translate\"}}");
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal("VoxNexus", settings.Llm.Provider);
            Assert.Equal(AIplayer.Settings.LlmSettings.DefaultVoxNexusModel, settings.Llm.Model);
            Assert.Equal(AIplayer.Settings.LiveTranslateMode.LocalLlm, settings.Llm.LiveTranslate);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LoadKeepsExplicitLocalProviderAndModel()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":10,\"Llm\":{\"Provider\":\"llama.cpp\",\"Model\":\"Qwen3-8B\",\"BaseUrl\":\"http://127.0.0.1:8080/v1/\"}}");
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal("llama.cpp", settings.Llm.Provider);
            Assert.Equal("Qwen3-8B", settings.Llm.Model);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ParallelSavesAreAtomicAndLeaveNoTemporaryFiles()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        try
        {
            var first = new SettingsService(path);
            var second = new SettingsService(path);
            var saves = Enumerable.Range(0, 8).Select(index =>
            {
                var settings = new AppSettings();
                settings.General.RecentMediaCount = index + 1;
                settings.Llm.TranslationLanguage = index % 2 == 0 ? "English" : "Korean";
                return (index % 2 == 0 ? first : second).SaveAsync(settings);
            });
            await Task.WhenAll(saves);

            var loaded = await first.LoadAsync();
            Assert.InRange(loaded.General.RecentMediaCount, 1, 8);
            Assert.Contains(loaded.Llm.TranslationLanguage, new[] { "English", "Korean" });
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
