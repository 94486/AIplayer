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
        Directory.CreateDirectory(worker);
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
    public async Task LoadFallsBackToPortableDirectoryWhenSavedRuntimePathsAreMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        var missingWorker = Path.Combine(root, "old-machine", "asr-worker");
        var missingVoxRuntime = Path.Combine(root, "old-machine", "voxnexus");
        var missingVoxModel = Path.Combine(root, "old-machine", "models", "VoxNexus-MT-0.6B-Q4_0.gguf");
        await File.WriteAllTextAsync(path, $$"""
            {
              "SchemaVersion": 16,
              "Asr": { "WorkerDirectory": {{JsonSerializer.Serialize(missingWorker)}} },
              "Llm": {
                "VoxNexusRuntimeDirectory": {{JsonSerializer.Serialize(missingVoxRuntime)}},
                "VoxNexusModelPath": {{JsonSerializer.Serialize(missingVoxModel)}}
              }
            }
            """);
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Null(settings.Asr.WorkerDirectory);
            var defaultWorker = AIplayer.Asr.AsrRuntimePaths.DefaultWorkerDirectory;
            Assert.Equal(Path.Combine(defaultWorker, "crispasr"), settings.Asr.CrispAsrRuntimeDirectory);
            Assert.Null(settings.Llm.VoxNexusRuntimeDirectory);
            Assert.Null(settings.Llm.VoxNexusModelPath);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LoadKeepsExistingCustomVoxNexusPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        var voxRuntime = Path.Combine(root, "vox-runtime");
        var voxModel = Path.Combine(root, "custom-vox.gguf");
        Directory.CreateDirectory(voxRuntime);
        await File.WriteAllTextAsync(voxModel, "stub");
        await File.WriteAllTextAsync(path, $$"""
            {
              "SchemaVersion": 16,
              "Llm": {
                "VoxNexusRuntimeDirectory": {{JsonSerializer.Serialize(voxRuntime)}},
                "VoxNexusModelPath": {{JsonSerializer.Serialize(voxModel)}}
              }
            }
            """);
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal(voxRuntime, settings.Llm.VoxNexusRuntimeDirectory);
            Assert.Equal(voxModel, settings.Llm.VoxNexusModelPath);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task LoadMigratesLegacyQwen8BitModelToCohere2BChoice()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, "{\"SchemaVersion\":9,\"Asr\":{\"ModelPath\":\"Qwen3-ASR-1.7B-Q8_0.gguf\",\"Device\":\"Cpu\"},\"Llm\":{\"Provider\":\"Hy-MT3\",\"Model\":\"tencent/Hy-MT3\"}}");
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal(AIplayer.Asr.AsrModelChoice.Qwen3Asr17B, settings.Asr.Model);
            Assert.Equal(AIplayer.Asr.AsrModels.Qwen3Asr17BFileName, settings.Asr.ModelPath);
            Assert.Null(settings.Asr.AlignerPath);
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
    public async Task LoadAcceptsLegacyQwenEnumNamesAndNumbersAndMigratesToDualPackModels()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var cases = new (string ModelJson, string ModelPath, AIplayer.Asr.AsrModelChoice Expected, string ExpectedPath)[]
            {
                ("\"Qwen3Asr17B\"", "Qwen3-ASR-1.7B-Q4_K_M.gguf", AIplayer.Asr.AsrModelChoice.Qwen3Asr17B, AIplayer.Asr.AsrModels.Qwen3Asr17BFileName),
                ("\"Qwen3Asr06B\"", "Qwen3-ASR-0.6B-Q4_K_M.gguf", AIplayer.Asr.AsrModelChoice.CohereTranscribe2B, AIplayer.Asr.AsrModels.Cohere2BFileName),
                ("0", "Qwen3-ASR-1.7B-Q4_K_M.gguf", AIplayer.Asr.AsrModelChoice.Qwen3Asr17B, AIplayer.Asr.AsrModels.Qwen3Asr17BFileName),
                ("2", "Qwen3-ASR-0.6B-Q4_K_M.gguf", AIplayer.Asr.AsrModelChoice.CohereTranscribe2B, AIplayer.Asr.AsrModels.Cohere2BFileName),
                ("1", "parakeet-tdt-0.6b-v3-Q4_K_M.gguf", AIplayer.Asr.AsrModelChoice.ParakeetTdt06B, AIplayer.Asr.AsrModels.ParakeetFileName)
            };
            var index = 0;
            foreach (var item in cases)
            {
                var path = Path.Combine(root, $"settings-{index++}.json");
                await File.WriteAllTextAsync(path,
                    "{\"SchemaVersion\":17,\"Asr\":{\"Model\":" + item.ModelJson +
                    ",\"ModelPath\":\"" + item.ModelPath + "\",\"AlignerPath\":\"qwen3-forced-aligner-0.6b-q8_0.gguf\"}}");
                var settings = await new SettingsService(path).LoadAsync();
                Assert.Equal(item.Expected, settings.Asr.Model);
                Assert.Equal(item.ExpectedPath, settings.Asr.ModelPath);
                Assert.Null(settings.Asr.AlignerPath);
            }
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
    public async Task LoadNormalizesOutOfRangeValuesAndUnknownEnums()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        await File.WriteAllTextAsync(path, """
            {
              "SchemaVersion": 10,
              "General": { "Language": 999, "Theme": 999 },
              "Playback": { "HardwareDecoder": 999, "HdrOutput": 999, "RtxVideoSuperResolution": 999, "DefaultVolume": 999, "PlaybackRate": 0 },
              "Subtitle": {
                "FontSize": 0, "Outline": -5, "BottomMargin": 9999, "Encoding": " ",
                "Segmentation": { "MinimumCueSeconds": 10, "MaximumCueSeconds": 1, "MaximumLines": 0, "TargetCharactersPerLine": 0, "SilenceSplitSeconds": 0, "MaximumCharactersPerSecond": 0 }
              },
              "Asr": { "Device": 999, "PlaybackCaptions": 999, "Language": " " },
              "Capture": { "Width": 1, "Height": 99999, "FrameRate": 0, "CaptionFontSize": 1, "WindowsCaptionFontSize": 1, "CaptionMaximumLines": 99 },
              "Llm": { "ThinkingLevel": 999, "TranslationEngine": 999, "VoxNexusAcceleration": 999 }
            }
            """);
        try
        {
            var settings = await new SettingsService(path).LoadAsync();

            Assert.Equal(AIplayer.Settings.AppLanguage.Default, settings.General.Language);
            Assert.Equal(AIplayer.Settings.GeneralSettings.DefaultTheme, settings.General.Theme);
            Assert.True(Enum.IsDefined(settings.Playback.HardwareDecoder));
            Assert.True(Enum.IsDefined(settings.Playback.HdrOutput));
            Assert.True(Enum.IsDefined(settings.Playback.RtxVideoSuperResolution));
            Assert.Equal(130, settings.Playback.DefaultVolume);
            Assert.Equal(0.25, settings.Playback.PlaybackRate);
            Assert.Equal(8, settings.Subtitle.FontSize);
            Assert.Equal(0, settings.Subtitle.Outline);
            Assert.Equal(500, settings.Subtitle.BottomMargin);
            Assert.Equal("utf-8", settings.Subtitle.Encoding);
            Assert.Equal(10, settings.Subtitle.Segmentation.MinimumCueSeconds);
            Assert.Equal(10, settings.Subtitle.Segmentation.MaximumCueSeconds);
            Assert.Equal(1, settings.Subtitle.Segmentation.MaximumLines);
            Assert.Equal(5, settings.Subtitle.Segmentation.TargetCharactersPerLine);
            Assert.Equal(0.1, settings.Subtitle.Segmentation.SilenceSplitSeconds);
            Assert.Equal(1, settings.Subtitle.Segmentation.MaximumCharactersPerSecond);
            Assert.True(Enum.IsDefined(settings.Asr.Device));
            Assert.True(Enum.IsDefined(settings.Asr.PlaybackCaptions));
            Assert.Equal("auto", settings.Asr.Language);
            Assert.Equal(160, settings.Capture.Width);
            Assert.Equal(4320, settings.Capture.Height);
            Assert.Equal(1, settings.Capture.FrameRate);
            Assert.Equal(8, settings.Capture.CaptionFontSize);
            Assert.Equal(16, settings.Capture.WindowsCaptionFontSize);
            Assert.Equal(6, settings.Capture.CaptionMaximumLines);
            Assert.True(Enum.IsDefined(settings.Llm.ThinkingLevel));
            Assert.True(Enum.IsDefined(settings.Llm.TranslationEngine));
            Assert.True(Enum.IsDefined(settings.Llm.VoxNexusAcceleration));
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
            Assert.Equal(AIplayer.Asr.AsrModelChoice.CohereTranscribe2B, settings.Asr.Model);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("Google")]
    [InlineData("Gemini")]
    [InlineData("OllamaCloud")]
    [InlineData("Ollama Cloud")]
    [InlineData("OpenCodeGo")]
    [InlineData("OpenCode Go")]
    [InlineData("OpenCodeZen")]
    [InlineData("OpenCode Zen")]
    public async Task LoadMigratesLegacyCloudProviderAndDropsRemovedLiveFields(string legacyProvider)
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        var json = "{\"SchemaVersion\":10,\"Llm\":{\"Provider\":\"" + legacyProvider + "\",\"Model\":\"legacy-cloud-model\",\"LiveTranslate\":\"GeminiLiveTranslate\",\"GeminiLiveModel\":\"gemini-4-live-translate\"}}";
        await File.WriteAllTextAsync(path, json);
        try
        {
            var settings = await new SettingsService(path).LoadAsync();
            Assert.Equal("VoxNexus", settings.Llm.Provider);
            Assert.Equal(AIplayer.Settings.LlmSettings.DefaultVoxNexusModel, settings.Llm.Model);

            await new SettingsService(path).SaveAsync(settings);
            var saved = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("LiveTranslate", saved);
            Assert.DoesNotContain("GeminiLiveModel", saved);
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
    public async Task SaveNormalizesUnsafeValuesBeforeWriting()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(root);
        try
        {
            var settings = new AppSettings();
            settings.Playback.DefaultVolume = double.NaN;
            settings.Playback.SeekIntervalSeconds = double.NaN;
            settings.Subtitle.FontSize = 999;
            settings.Subtitle.Segmentation.MinimumCueSeconds = double.NaN;
            settings.Window.RightPanelWidth = double.PositiveInfinity;
            settings.Window.BottomPanelHeight = double.NaN;
            settings.Asr.Device = (AsrDevice)999;
            settings.Llm.Provider = "Google";

            await new SettingsService(path).SaveAsync(settings);
            var loaded = await new SettingsService(path).LoadAsync();

            Assert.Equal(100, loaded.Playback.DefaultVolume);
            Assert.Equal(5, loaded.Playback.SeekIntervalSeconds);
            Assert.Equal(144, loaded.Subtitle.FontSize);
            Assert.Equal(1, loaded.Subtitle.Segmentation.MinimumCueSeconds);
            Assert.Equal(360, loaded.Window.RightPanelWidth);
            Assert.Equal(140, loaded.Window.BottomPanelHeight);
            Assert.Equal(AsrDevice.Auto, loaded.Asr.Device);
            Assert.Equal(LlmSettings.DefaultLocalProvider, loaded.Llm.Provider);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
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
