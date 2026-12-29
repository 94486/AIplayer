using System.Diagnostics;
using AIplayer.Asr;
using AIplayer.Diagnostics;
using AIplayer.Hardware;
using AIplayer.Llm;
using AIplayer.Playback;
using AIplayer.Settings;

namespace AIplayer.Tests;

[Collection("GlobalTelemetry")]
public sealed class RuntimeGovernanceTests
{
    [Fact]
    public void VramEstimatesFollowModelTier()
    {
        Assert.Equal(RuntimeResourceGovernor.Qwen3Asr17BVramMegabytes,
            RuntimeResourceGovernor.EstimateAsrVramMegabytes(AsrModels.Qwen3Asr17BFileName, AsrModelKind.Qwen3Asr));
        Assert.Equal(RuntimeResourceGovernor.Cohere2BVramMegabytes,
            RuntimeResourceGovernor.EstimateAsrVramMegabytes("cohere-transcribe-2-q4_k.gguf", AsrModelKind.CohereTranscribe2));
        Assert.Equal(RuntimeResourceGovernor.ParakeetVramMegabytes,
            RuntimeResourceGovernor.EstimateAsrVramMegabytes("parakeet-tdt-0.6b-v3-Q4_K_M.gguf", AsrModelKind.Parakeet));
    }

    [Fact]
    public void CpuRequestNeverUsesGpuForAsr()
    {
        var gpu = new GpuMemorySnapshot(16384, 1024, 15360, DateTimeOffset.UtcNow);
        var plan = RuntimeResourceGovernor.PlanAsrLoad(AsrModels.Qwen3Asr17BFileName, AsrModelKind.Qwen3Asr,
            requestedUseGpu: false, gpu);
        Assert.False(plan.UseGpu);
        Assert.Equal(0, plan.EstimatedVramMegabytes);
        Assert.Null(plan.FallbackReason);
    }

    [Fact]
    public void LowVramDegradesCohere2BToCpu()
    {
        if (!ThreadBudget.CudaAvailable) return;
        var gpu = new GpuMemorySnapshot(8192, 6000, 2192, DateTimeOffset.UtcNow);
        var plan = RuntimeResourceGovernor.PlanAsrLoad("cohere-transcribe-2-q4_k.gguf", AsrModelKind.CohereTranscribe2,
            requestedUseGpu: true, gpu);
        Assert.False(plan.UseGpu);
        Assert.Contains("free VRAM", plan.FallbackReason);
    }

    [Fact]
    public void TightVramKeepsCohere2BOnGpuButMovesQwen17ToCpu()
    {
        if (!ThreadBudget.CudaAvailable) return;
        // Free 5000 MiB: Cohere 2B (3800 + 512 margin) fits; Qwen 1.7B (5200 + 512) does not.
        var gpu = new GpuMemorySnapshot(16384, 11384, 5000, DateTimeOffset.UtcNow);
        var cohere = RuntimeResourceGovernor.PlanAsrLoad(AsrModels.Cohere2BFileName, AsrModelKind.CohereTranscribe2,
            requestedUseGpu: true, gpu);
        Assert.True(cohere.UseGpu);
        Assert.Equal(RuntimeResourceGovernor.Cohere2BVramMegabytes, cohere.EstimatedVramMegabytes);
        Assert.Null(cohere.FallbackReason);

        var qwen = RuntimeResourceGovernor.PlanAsrLoad(AsrModels.Qwen3Asr17BFileName, AsrModelKind.Qwen3Asr,
            requestedUseGpu: true, gpu);
        Assert.False(qwen.UseGpu);
        Assert.Equal(0, qwen.EstimatedVramMegabytes);
        Assert.Contains("free VRAM", qwen.FallbackReason);
    }

    [Fact]
    public void FittingVramKeepsCohere2BOnGpu()
    {
        if (!ThreadBudget.CudaAvailable) return;
        var gpu = new GpuMemorySnapshot(16384, 1024, 15360, DateTimeOffset.UtcNow);
        var plan = RuntimeResourceGovernor.PlanAsrLoad("cohere-transcribe-2-q4_k.gguf", AsrModelKind.CohereTranscribe2,
            requestedUseGpu: true, gpu);
        Assert.True(plan.UseGpu);
        Assert.Equal(RuntimeResourceGovernor.Cohere2BVramMegabytes, plan.EstimatedVramMegabytes);
        Assert.Null(plan.FallbackReason);
    }

    [Fact]
    public void UnknownGpuMemoryDoesNotTriggerFalseFallback()
    {
        if (!ThreadBudget.CudaAvailable) return;
        var plan = RuntimeResourceGovernor.PlanAsrLoad(AsrModels.Qwen3Asr17BFileName, AsrModelKind.Qwen3Asr,
            requestedUseGpu: true, gpuOverride: null);
        Assert.True(plan.UseGpu);
        Assert.Equal(RuntimeResourceGovernor.Qwen3Asr17BVramMegabytes, plan.EstimatedVramMegabytes);
    }

    [Fact]
    public void ParsesNvidiaSmiOutputAndRejectsMalformedInput()
    {
        var stamp = DateTimeOffset.UtcNow;
        var parsed = RuntimeResourceGovernor.ParseNvidiaSmiLine(" 16384, 2048, 14336\r\n", stamp);
        Assert.NotNull(parsed);
        Assert.Equal(16384, parsed!.TotalMegabytes);
        Assert.Equal(2048, parsed.UsedMegabytes);
        Assert.Equal(14336, parsed.FreeMegabytes);
        Assert.Equal(stamp, parsed.Timestamp);

        Assert.Null(RuntimeResourceGovernor.ParseNvidiaSmiLine("", stamp));
        Assert.Null(RuntimeResourceGovernor.ParseNvidiaSmiLine("not a number", stamp));
        Assert.Null(RuntimeResourceGovernor.ParseNvidiaSmiLine("0, 0, 0", stamp));
    }

    [Fact]
    public void RuntimeStatusReportsActiveBackendAndMemory()
    {
        try
        {
            RuntimeResourceStatus.ResetForTests();
            var gpu = new GpuMemorySnapshot(8192, 1200, 6992, DateTimeOffset.UtcNow);
            RuntimeResourceStatus.ReportAsr("Cohere Transcribe 2.0", useGpu: true,
                "VRAM reservation applied", gpu);
            RuntimeResourceStatus.ReportTranslation("VoxNexus", "GPU", 2);

            var snapshot = RuntimeResourceStatus.Snapshot();

            Assert.Equal("Cohere Transcribe 2.0", snapshot.AsrModel);
            Assert.Equal("CUDA", snapshot.AsrBackend);
            Assert.Equal("VoxNexus", snapshot.TranslationProvider);
            Assert.Equal("GPU", snapshot.TranslationBackend);
            Assert.Equal(2, snapshot.ActiveTranslationWorkers);
            Assert.Equal("VRAM reservation applied", snapshot.FallbackReason);
            Assert.Equal(6992, snapshot.Gpu?.FreeMegabytes);
            Assert.True(snapshot.WorkingSetMegabytes >= 0);
        }
        finally
        {
            RuntimeResourceStatus.ResetForTests();
        }
    }

    [Fact]
    public async Task RuntimeStatusSnapshotNeverQueriesGpuOnCallingThread()
    {
        var gate = new ManualResetEventSlim(false);
        var queryCalls = 0;
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnUpdated() => refreshed.TrySetResult();

        try
        {
            RuntimeResourceStatus.ResetForTests();
            RuntimeResourceGovernor.GpuQueryOverride = _ =>
            {
                Interlocked.Increment(ref queryCalls);
                gate.Wait(TimeSpan.FromSeconds(10));
                return new GpuMemorySnapshot(8192, 1024, 7168, DateTimeOffset.UtcNow);
            };
            RuntimeResourceStatus.GpuMemoryUpdated += OnUpdated;

            // Cache-only reads must never start a GPU query.
            var cached = RuntimeResourceStatus.SnapshotCached();
            Assert.Null(cached.Gpu);
            Assert.Equal(0, Volatile.Read(ref queryCalls));

            // The UI-facing read returns immediately even while the query is blocked.
            var stopwatch = Stopwatch.StartNew();
            var initial = RuntimeResourceStatus.Snapshot();
            stopwatch.Stop();
            Assert.Null(initial.Gpu);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(1), $"Snapshot blocked for {stopwatch.ElapsedMilliseconds} ms");

            // The blocked background query cannot have completed while Snapshot() was running.
            Assert.False(refreshed.Task.IsCompleted);
            gate.Set();
            await refreshed.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, Volatile.Read(ref queryCalls));
            var afterRefresh = RuntimeResourceStatus.SnapshotCached();
            Assert.Equal(7168, afterRefresh.Gpu?.FreeMegabytes);
        }
        finally
        {
            gate.Set();
            RuntimeResourceStatus.GpuMemoryUpdated -= OnUpdated;
            RuntimeResourceStatus.ResetForTests();
            RuntimeResourceGovernor.GpuQueryOverride = null;
        }
    }

    [Fact]
    public void Schema15MigratesAlignerDeviceToAuto()
    {
        var settings = new AppSettings { SchemaVersion = 14 };
        settings.Asr.AlignerDevice = AsrAlignerDevice.Cuda;

        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        Assert.True(AppSettings.CurrentSchemaVersion >= 15);
        Assert.Equal(AsrAlignerDevice.Auto, settings.Asr.AlignerDevice);
    }

    [Fact]
    public void Schema16DefaultsPerformanceHistoryOnAndKeepsExplicitChoice()
    {
        var legacy = new AppSettings { SchemaVersion = 15 };
        legacy.Diagnostics.RecordPerformanceHistory = false;
        SettingsMigrations.Migrate(legacy, legacy.SchemaVersion);
        Assert.True(AppSettings.CurrentSchemaVersion >= 16);
        Assert.True(legacy.Diagnostics.RecordPerformanceHistory);

        var current = new AppSettings();
        current.Diagnostics.RecordPerformanceHistory = false;
        SettingsMigrations.Migrate(current, AppSettings.CurrentSchemaVersion);
        Assert.False(current.Diagnostics.RecordPerformanceHistory);
    }

    [Fact]
    public async Task PerformanceTelemetryDisabledDoesNotWriteLog()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayerTests", Guid.NewGuid().ToString("N"));
        var logDirectory = Path.Combine(root, "logs");
        var previousEnabled = PerformanceTelemetry.Enabled;
        try
        {
            PerformanceTelemetry.Enabled = false;
            PerformanceTelemetry.ResetSamplingForTests();
            PerformanceTelemetry.SetDirectoryForTests(logDirectory);
            PerformanceTelemetry.RecordAsrSample(1200, 6000);
            PerformanceTelemetry.RecordTranslationSample(500, 300);
            PerformanceTelemetry.RecordSession(new PerformanceEvent { SessionId = "disabled", Kind = "subtitle_pipeline" });
            var summary = await PerformanceTelemetry.GetSummaryAsync();
            Assert.Equal(0, summary.SessionCount);
            Assert.Equal(0, summary.AsrSampleCount);
            Assert.False(File.Exists(summary.LogPath));
        }
        finally
        {
            PerformanceTelemetry.Enabled = previousEnabled;
            PerformanceTelemetry.ResetSamplingForTests();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public void UserErrorsMapToLocalizedKeysWithoutLeakingRawCodes()
    {
        Assert.Equal("ErrorAsrModelMissing", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("MODEL_NOT_FOUND", "raw path")));
        Assert.Equal("ErrorAsrModelFormat", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("MODEL_FORMAT_ERROR", "raw")));
        Assert.Equal("ErrorAsrLoad", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("MODEL_LOAD_ERROR", "raw")));
        Assert.Equal("ErrorAsrConfiguration", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("UNSUPPORTED_DEVICE", "raw")));
        Assert.Equal("ErrorAsrTranscribe", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("TRANSCRIBE_ERROR", "raw")));
        Assert.Equal("ErrorAsrGeneric", UserErrorFormatter.AsrStatusKey(new AsrWorkerException("LLM_ERROR", "raw")));
        Assert.Equal("ErrorTranslationProvider", UserErrorFormatter.MessageKey(new LlmProviderException("VoxNexus", "LLM_ERROR")));
        Assert.Equal("ErrorNetworkOrTimeout", UserErrorFormatter.MessageKey(new TaskCanceledException()));
        Assert.Equal("ErrorFileAccess", UserErrorFormatter.MessageKey(new IOException("disk")));
        Assert.Equal("ErrorAiGeneric", UserErrorFormatter.MessageKey(new InvalidOperationException("boom")));
        Assert.Equal("ErrorPlaybackLibraryMissing", UserErrorFormatter.PlaybackStatusKey(PlaybackErrorCodes.LibraryMissing));
        Assert.Equal("ErrorPlaybackLibraryArchitecture", UserErrorFormatter.PlaybackStatusKey(PlaybackErrorCodes.LibraryArchitecture));
        Assert.Equal("ErrorPlaybackNetwork", UserErrorFormatter.PlaybackStatusKey(PlaybackErrorCodes.Network));
        Assert.Equal("ErrorPlaybackGeneric", UserErrorFormatter.PlaybackStatusKey(PlaybackErrorCodes.Playback));
        Assert.Equal("ErrorPlaybackGeneric", UserErrorFormatter.PlaybackStatusKey("SOMETHING_ELSE"));
        Assert.Equal("ErrorPlaybackGeneric", UserErrorFormatter.PlaybackStatusKey(null));
    }

    [Fact]
    public async Task PerformanceTelemetryRecordsSamplesSessionsAndExports()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayerTests", Guid.NewGuid().ToString("N"));
        var logDirectory = Path.Combine(root, "logs");
        var exportDirectory = Path.Combine(root, "export");
        var previousEnabled = PerformanceTelemetry.Enabled;
        try
        {
            PerformanceTelemetry.Enabled = true;
            PerformanceTelemetry.ResetSamplingForTests();
            PerformanceTelemetry.SetDirectoryForTests(logDirectory);

            PerformanceTelemetry.RecordAsrSample(1200, 6000);
            PerformanceTelemetry.RecordTranslationSample(500, 300);
            PerformanceTelemetry.RecordSession(new PerformanceEvent
            {
                SessionId = "test-session",
                Kind = "subtitle_pipeline",
                Success = true,
                DurationMs = 2500,
                MediaDurationSeconds = 6,
                AsrModel = "Cohere Transcribe 2.0",
                AsrDevice = "CUDA",
                AlignerDevice = "CPU",
                AsrRtf = 0.2,
                TranslationProvider = "VoxNexus",
                TranslationBackend = "GPU",
                Cues = 4,
                TranslatedCues = 4,
                WorkingSetMb = 900,
                PrivateMb = 720,
                GpuUsedMb = 2300
            });

            var summary = await PerformanceTelemetry.GetSummaryAsync();
            Assert.Equal(1, summary.SessionCount);
            Assert.Equal(1, summary.AsrSampleCount);
            Assert.Equal(1, summary.TranslationSampleCount);
            Assert.Equal(0.2, summary.AverageAsrRtf);
            Assert.Equal(600, summary.AverageTranslationCharsPerSecond);
            Assert.Equal(900, summary.LatestWorkingSetMb);
            Assert.Equal(2300, summary.LatestGpuUsedMb);
            Assert.Equal(Path.Combine(logDirectory, "performance.jsonl"), summary.LogPath);
            Assert.True(File.Exists(summary.LogPath));

            var recent = await PerformanceTelemetry.ReadRecentAsync(10);
            Assert.Contains(recent, item => item.Event == "session" && item.SessionId == "test-session" && item.Success == true);
            Assert.Contains(recent, item => item.Event == "asr_sample" && item.AsrRtf is > 0);
            Assert.Contains(recent, item => item.Event == "translation_sample" && item.TranslationCharsPerSecond is > 0);

            var exported = await PerformanceTelemetry.ExportDiagnosticsAsync(exportDirectory);
            Assert.NotNull(exported);
            Assert.True(File.Exists(Path.Combine(exported!, "performance.jsonl")));
            var exportedText = await File.ReadAllTextAsync(Path.Combine(exported!, "performance.jsonl"));
            Assert.Contains("test-session", exportedText);
        }
        finally
        {
            PerformanceTelemetry.Enabled = previousEnabled;
            PerformanceTelemetry.ResetSamplingForTests();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }
}
