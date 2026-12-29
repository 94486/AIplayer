using System.Text.Json;
using AIplayer.Diagnostics;
using AIplayer.Llm;
using AIplayer.Settings;
using AIplayer.Subtitle;

namespace AIplayer.Tests;

[Collection("GlobalTelemetry")]
public sealed class FeatureCompletionTests
{
    private static readonly JsonSerializerOptions FixtureJsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task RecoverySnapshotRoundTripsCuesTranslationAndRejectsStaleMedia()
    {
        var directory = Path.Combine(Path.GetTempPath(), "aiplayer-recovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var media = Path.Combine(directory, "movie.mp4");
            await File.WriteAllTextAsync(media, "media-bytes");
            var track = new SubtitleTrack { Name = "Qwen3-ASR" };
            track.Cues.Add(new SubtitleCue
            {
                StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "你好",
                TranslatedText = "Hello", Source = SubtitleCueSource.AutomaticSpeechRecognition
            });
            await SubtitleRecoveryStore.SaveAsync(media, track);

            var recovered = SubtitleRecoveryStore.TryLoad(media);
            Assert.NotNull(recovered);
            Assert.True(recovered.IsRecovered);
            Assert.True(recovered.IsDirty);
            Assert.False(recovered.IsLoadedFromFile);
            var cue = Assert.Single(recovered.ActiveTrack!.Cues);
            Assert.Equal("你好", cue.Text);
            Assert.Equal("Hello", cue.TranslatedText);
            recovered.MarkSaved(Path.Combine(directory, "movie.srt"));
            Assert.False(recovered.IsRecovered);

            // Replacing the media invalidates the old snapshot instead of mixing timings.
            await File.WriteAllTextAsync(media, "replaced-media-with-different-size");
            File.SetLastWriteTimeUtc(media, DateTime.UtcNow.AddMinutes(5));
            Assert.Null(SubtitleRecoveryStore.TryLoad(media));
            Assert.False(File.Exists(SubtitleRecoveryStore.GetPath(media)));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void QualityCheckFindsMissingTranslationOverlapAndDenseText()
    {
        var track = new SubtitleTrack();
        track.Cues.Add(new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Hello" });
        track.Cues.Add(new SubtitleCue
        {
            StartMicroseconds = 900_000, EndMicroseconds = 2_000_000, Text = new string('a', 50),
            TranslatedText = "translated"
        });
        var report = SubtitleQualityService.Check(track, requireTranslation: true);
        Assert.False(report.IsClean);
        Assert.Equal(1, report.MissingTranslationCount);
        Assert.Equal(1, report.OverlapCount);
        Assert.True(report.TextCount >= 1);
        Assert.True(report.TimingCount >= 1);

        var cleanTrack = new SubtitleTrack();
        cleanTrack.Cues.Add(new SubtitleCue
        {
            StartMicroseconds = 0, EndMicroseconds = 2_000_000, Text = "Hello world",
            TranslatedText = "你好，世界"
        });
        Assert.True(SubtitleQualityService.Check(cleanTrack, requireTranslation: true).IsClean);
    }

    [Fact]
    public void Schema17AddsTranslationQualityAndGuidesMigrationDefaults()
    {
        var legacy = new AppSettings { SchemaVersion = 16 };
        SettingsMigrations.Migrate(legacy, legacy.SchemaVersion);
        Assert.Equal(TranslationQualityMode.Balanced, legacy.Llm.TranslationQuality);
        Assert.Null(legacy.General.SetupGuideDismissedSignature);

        var current = new AppSettings
        {
            SchemaVersion = AppSettings.CurrentSchemaVersion,
            Llm = new LlmSettings { TranslationQuality = TranslationQualityMode.Quality },
            General = new GeneralSettings { SetupGuideDismissedSignature = "asr-model:x" }
        };
        SettingsMigrations.Migrate(current, AppSettings.CurrentSchemaVersion);
        Assert.Equal(TranslationQualityMode.Quality, current.Llm.TranslationQuality);
        Assert.Equal("asr-model:x", current.General.SetupGuideDismissedSignature);
    }

    [Fact]
    public async Task LlmServiceQualityPresetChangesContextWindow()
    {
        var prompts = new List<string>();
        var provider = new CaptureProvider(prompt =>
        {
            prompts.Add(prompt);
            return "{\"items\":[{\"index\":0,\"text\":\"译文\"}]}";
        });
        var context = Enumerable.Range(0, 12).Select(index => new SubtitleCue
        {
            StartMicroseconds = index * 1_000_000, EndMicroseconds = (index + 1) * 1_000_000,
            Text = $"line-{index}"
        }).ToArray();
        var target = context[6];
        await new LlmService(provider, "fake", qualityMode: TranslationQualityMode.Fast)
            .TranslateAsync([target], "Chinese", contextCues: context);
        await new LlmService(provider, "fake", qualityMode: TranslationQualityMode.Quality)
            .TranslateAsync([target], "Chinese", contextCues: context);

        var fastPayload = ExtractPayload(prompts[0]);
        var qualityPayload = ExtractPayload(prompts[1]);
        Assert.True(fastPayload.GetProperty("contextBefore").GetArrayLength() <
                    qualityPayload.GetProperty("contextBefore").GetArrayLength());
        Assert.True(fastPayload.GetProperty("contextAfter").GetArrayLength() <
                    qualityPayload.GetProperty("contextAfter").GetArrayLength());
    }

    [Fact]
    public void QualityEvaluationBaselineMeetsFixedThresholds()
    {
        var fixturePath = Path.Combine(FindRepositoryRoot(), "tests", "fixtures", "evaluation", "baseline-zh-cn.json");
        var fixture = JsonSerializer.Deserialize<EvaluationFixture>(File.ReadAllText(fixturePath), FixtureJsonOptions);
        Assert.NotNull(fixture);
        var result = SubtitleEvaluationMetrics.Evaluate(fixture.Reference, fixture.Hypothesis);
        Assert.True(result.Meets(fixture.MaximumCharacterErrorRate, fixture.MaximumTimestampMaeMs), result.ToString());
        Assert.Equal(fixture.Reference.Count, result.ReferenceCues);
    }

    [Fact]
    public async Task DiagnosticsBundleSummarizesRuntimeAndRedactsLocalPaths()
    {
        var destination = Path.Combine(Path.GetTempPath(), "aiplayer-diagnostics-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(destination);
        try
        {
            await AppLog.WriteAsync("info", "test", "DIAG_PATH_REDACTION", @"C:\Users\secret\Movies\private-video.mp4");
            var exported = await PerformanceTelemetry.ExportDiagnosticsAsync(destination);
            Assert.NotNull(exported);
            Assert.True(File.Exists(Path.Combine(exported, "summary.json")));
            Assert.True(File.Exists(Path.Combine(exported, "README.txt")));
            var summary = await File.ReadAllTextAsync(Path.Combine(exported, "summary.json"));
            Assert.Contains("Translation", summary);
            Assert.DoesNotContain("ApiKey", summary);
            var logPath = Path.Combine(exported, "app.jsonl");
            if (File.Exists(logPath))
            {
                var log = await File.ReadAllTextAsync(logPath);
                Assert.DoesNotContain(@"C:\Users\secret", log);
            }
        }
        finally
        {
            if (Directory.Exists(destination)) Directory.Delete(destination, recursive: true);
        }
    }

    private static JsonElement ExtractPayload(string prompt)
    {
        prompt = prompt.Replace("\r\n", "\n");
        const string marker = "Payload:\n";
        var start = prompt.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0);
        using var document = JsonDocument.Parse(prompt[(start + marker.Length)..]);
        return document.RootElement.Clone();
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AIplayer.slnx")))
            directory = directory.Parent;
        return directory?.FullName ?? AppContext.BaseDirectory;
    }

    private sealed class CaptureProvider(Func<string, string> generate) : ILlmProvider
    {
        public string Id => "capture";
        public string DisplayName => "Capture";
        public LlmProviderCapabilities Capabilities => new(false, false, false, false, true, true);
        public Task<IReadOnlyList<LlmModel>> GetModelsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<LlmModel>>([]);
        public Task<string> GenerateAsync(string model, string systemPrompt, string userPrompt,
            LlmGenerationOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult(generate(userPrompt));
    }

    private sealed class EvaluationFixture
    {
        public List<EvaluationCue> Reference { get; set; } = [];
        public List<EvaluationCue> Hypothesis { get; set; } = [];
        public double MaximumCharacterErrorRate { get; set; }
        public double MaximumTimestampMaeMs { get; set; }
    }
}