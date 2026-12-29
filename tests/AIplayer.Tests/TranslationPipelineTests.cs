using AIplayer.Llm;
using AIplayer.Settings;
using AIplayer.Subtitle;

namespace AIplayer.Tests;

public sealed class TranslationPipelineTests
{
    [Fact]
    public void PlannerMergesFragmentsIntoOneCompleteSentenceUnit()
    {
        var first = Cue(0, 1, "Hello");
        var second = Cue(1, 2, "world, this");
        var third = Cue(2, 3, "is fine.");
        var fourth = Cue(4, 5, "Next sentence.");
        var fifth = Cue(5, 6, "Third sentence.");

        var units = SubtitleTranslationUnitPlanner.BuildUnits([first, second, third, fourth, fifth]);

        Assert.Equal(3, units.Count);
        Assert.Equal("Hello world, this is fine.", units[0].SourceText);
        Assert.Equal(3, units[0].Cues.Count);
        Assert.Equal("Next sentence.", units[1].SourceText);
        Assert.Equal("Third sentence.", units[2].SourceText);
    }

    [Fact]
    public void PlannerStopsAtSentenceBoundaryByDefault()
    {
        var cues = new[]
        {
            Cue(0, 1, "First"),
            Cue(1, 2, "sentence."),
            Cue(2, 3, "Second"),
            Cue(3, 4, "sentence."),
            Cue(4, 5, "Third"),
            Cue(5, 6, "sentence.")
        };

        var units = SubtitleTranslationUnitPlanner.BuildUnits(cues);

        Assert.Equal(3, units.Count);
        Assert.Equal("First sentence.", units[0].SourceText);
        Assert.Equal(2, units[0].Cues.Count);
        Assert.Equal("Second sentence.", units[1].SourceText);
        Assert.Equal("Third sentence.", units[2].SourceText);
    }

    [Fact]
    public async Task CompleteSentenceCuesTranslateIndependentlyWhenTargetReordersClauses()
    {
        var first = Cue(0, 1, "But it is consistent with these being deep holes in the bedrock.");
        var second = Cue(1, 2, "Said Glenn Cushing of the USGS, these holes are in fact deep in the ground.");
        var expected = new Dictionary<string, string>
        {
            [first.Text] = "但这些洞穴确实位于基岩深处。",
            [second.Text] = "美国地质调查局的格伦·库欣表示，这些洞穴确实位于地面深处。"
        };
        var calls = new List<(string Text, string Target)>();
        var provider = new VoxNexusProvider(new FakeVoxTranslator(text => expected[text], calls));
        var service = new LlmService(provider, LlmSettings.DefaultVoxNexusModel);

        var result = await service.TranslateAsync([first, second], "Chinese");

        Assert.Equal(2, calls.Count);
        Assert.Equal(expected[first.Text], result[first.Id]);
        Assert.Equal(expected[second.Text], result[second.Id]);
        Assert.NotEqual(result[first.Id], result[second.Id]);
    }

    [Fact]
    public void PlannerSplitsOnLargeGapAndLongText()
    {
        var cues = new[]
        {
            Cue(0, 1, "One"),
            Cue(5, 6, "Two"),
            Cue(6, 7, new string('a', 40)),
            Cue(7, 8, new string('b', 40))
        };
        var options = new TranslationUnitOptions(MaxCharacters: 60, MaxCues: 7, MaxGapSeconds: 2, MaxSentencesPerUnit: 2);

        var units = SubtitleTranslationUnitPlanner.BuildUnits(cues, options);

        Assert.Equal(3, units.Count);
        Assert.Equal("One", units[0].SourceText);
        Assert.StartsWith("Two ", units[1].SourceText, StringComparison.Ordinal);
        Assert.Equal(new string('b', 40), units[2].SourceText);
    }

    [Fact]
    public void GlossaryParsesProtectsAndRestoresTolerantly()
    {
        var entries = TranslationGlossary.Parse("# comment\n大龙猫=龙猫\nAIplayer=>AI Player\nbadline");

        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, entry => entry.Source == "大龙猫" && entry.Target == "龙猫");
        Assert.Contains(entries, entry => entry.Source == "AIplayer" && entry.Target == "AI Player");

        var protection = TranslationGlossary.Protect("大龙猫在 AIplayer 里", entries);
        Assert.DoesNotContain("大龙猫", protection.Text);
        Assert.DoesNotContain("AIplayer", protection.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[[T0]]", protection.Text);
        Assert.Contains("[[T1]]", protection.Text);

        var restored = TranslationGlossary.Restore("[[ T0 ]] and [[t1]]", protection);
        Assert.Equal("龙猫 and AI Player", restored);
        var empty = TranslationGlossary.Protect("原文", []);
        Assert.Equal("原文", empty.Text);
        Assert.Equal("原文", TranslationGlossary.Restore("原文", empty));
    }

    [Fact]
    public void GlossaryDoesNotProtectAsciiTermsInsideLargerWords()
    {
        var entries = TranslationGlossary.Parse("AI=人工智能\n模型=model");

        var protection = TranslationGlossary.Protect("chair said AI 这个模型", entries);

        Assert.Equal("chair said [[T0]] 这个[[T1]]", protection.Text);
        Assert.Equal("chair said 人工智能 这个model",
            TranslationGlossary.Restore(protection.Text, protection));
    }

    [Fact]
    public async Task VoxNexusTranslatesCompleteSentenceAndMapsBackToCueTiming()
    {
        var calls = new List<(string Text, string Target)>();
        var provider = new VoxNexusProvider(new FakeVoxTranslator(_ => "你好，[[ T0 ]]。", calls));
        var service = new LlmService(provider, LlmSettings.DefaultVoxNexusModel,
            glossary: TranslationGlossary.Parse("世界=World"));
        var first = Cue(0, 1, "你好，");
        var second = Cue(1, 2, "世界。");
        var batches = new List<TranslationBatch>();
        var progress = new List<TranslationProgress>();

        var result = await service.TranslateAsync([first, second], "Korean",
            new SimpleProgress<TranslationProgress>(progress.Add),
            (batch, _) => { batches.Add(batch); return Task.CompletedTask; });

        var call = Assert.Single(calls);
        Assert.Equal("Korean", call.Target);
        Assert.Equal("你好，[[T0]]。", call.Text);
        Assert.Equal("你好，", result[first.Id]);
        Assert.Equal("World。", result[second.Id]);
        Assert.Equal(0, first.StartMicroseconds);
        Assert.Equal(2_000_000, second.EndMicroseconds);
        var batch = Assert.Single(batches);
        Assert.Equal(2, batch.Completed);
        Assert.Equal(2, batch.Total);
        Assert.Equal(2, batch.Items.Count);
        Assert.Equal(2, progress[^1].Completed);
        Assert.Equal(2, progress[^1].Total);
    }

    [Fact]
    public async Task TranslationModelGetsSentenceContextAndRestoresGlossary()
    {
        string? lastPrompt = null;
        var provider = new RecordingProvider(prompt =>
        {
            lastPrompt = prompt;
            if (prompt.Contains("[[T0]]", StringComparison.Ordinal))
                return "Hello, [[ T0 ]].";
            return "你好，世界。";
        });
        var service = new LlmService(provider, "Hy-MT3-1.8B", translationEngine: Settings.TranslationEngine.TranslationModel,
            glossary: TranslationGlossary.Parse("大龙猫=DragonCat"));
        var first = Cue(0, 1, "Hello,");
        var second = Cue(1, 2, "大龙猫.");

        var result = await service.TranslateAsync([first, second], "English");

        Assert.Contains("Hello,[[T0]].", lastPrompt!, StringComparison.Ordinal);
        Assert.DoesNotContain("大龙猫", lastPrompt!, StringComparison.Ordinal);
        Assert.Equal("Hello,", result[first.Id]);
        Assert.Equal("DragonCat.", result[second.Id]);
    }

    [Fact]
    public void SplitTranslationUsesTargetSentenceBoundariesWhenCountsMatch()
    {
        var first = Cue(0, 1, "First part.");
        var second = Cue(1, 2, "Second part.");
        var unit = new SubtitleTranslationUnit([first, second], "First part. Second part.");

        var result = SubtitleTranslationUnitPlanner.SplitTranslation(unit, "첫 번째 부분. 두 번째 부분.");

        Assert.Equal("첫 번째 부분.", result[first.Id]);
        Assert.Equal("두 번째 부분.", result[second.Id]);
    }

    private static SubtitleCue Cue(long startSeconds, long endSeconds, string text) => new()
    {
        StartMicroseconds = startSeconds * 1_000_000,
        EndMicroseconds = endSeconds * 1_000_000,
        Text = text
    };

    private sealed class FakeVoxTranslator(Func<string, string> map, List<(string Text, string Target)> calls) : IVoxNexusTranslator
    {
        public string AccelerationLabel => "CPU";
        public Task<string> TranslateAsync(string text, string? sourceLanguage, string targetLanguage, Action<string>? onDelta, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            calls.Add((text, targetLanguage));
            var result = map(text);
            onDelta?.Invoke(result);
            return Task.FromResult(result);
        }
    }

    private sealed class SimpleProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class RecordingProvider(Func<string, string> generate) : ILlmProvider
    {
        public string Id => "recording";
        public string DisplayName => "Recording";
        public LlmProviderCapabilities Capabilities => new(false, false, false, false, true, true);
        public Task<IReadOnlyList<LlmModel>> GetModelsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<LlmModel>>([]);
        public Task<string> GenerateAsync(string model, string systemPrompt, string userPrompt, LlmGenerationOptions options, CancellationToken cancellationToken = default) => Task.FromResult(generate(userPrompt));
    }
}