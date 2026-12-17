using System.Text;
using AIplayer.Asr;
using AIplayer.Subtitle;

namespace AIplayer.Llm;

/// <summary>
/// Dedicated translation-model path (Hy-MT3 and similar): one segment per
/// request, plain-text replies, optional streaming translation for live captions.
/// </summary>
internal sealed class TranslationModelTranslator(
    ILlmProvider provider,
    string model,
    Settings.ThinkingLevel thinkingLevel = Settings.ThinkingLevel.Default)
{
    private static readonly string[] TranslationModelLabelPrefixes = ["译文:", "译文：", "翻译:", "翻译：", "Translation:", "Translation："];

    /// <summary>
    /// Dedicated translation models such as Hy-MT3 translate one segment per request
    /// and return plain text, so each response maps back to its cue id and cue timing
    /// is preserved. Requests run in small parallel slices, while results and the
    /// batch callback are applied in order from the caller's context.
    /// </summary>
    internal async Task<IReadOnlyDictionary<Guid, string>> TranslateWithTranslationModelAsync(
        SubtitleCue[] input,
        string targetLanguage,
        IProgress<TranslationProgress>? progress,
        Func<TranslationBatch, CancellationToken, Task>? batchCompleted,
        CancellationToken cancellationToken)
    {
        const int requestSlice = 4;
        var result = new Dictionary<Guid, string>();
        for (var offset = 0; offset < input.Length; offset += requestSlice)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var slice = input.Skip(offset).Take(requestSlice).ToArray();
            var translations = await Task.WhenAll(slice.Select(cue => TranslateSegmentAsync(cue.Text, targetLanguage, cancellationToken))).ConfigureAwait(false);
            var completed = new Dictionary<Guid, string>();
            for (var index = 0; index < slice.Length; index++)
            {
                if (string.IsNullOrWhiteSpace(translations[index])) continue;
                result[slice[index].Id] = translations[index];
                completed[slice[index].Id] = translations[index];
            }
            var done = Math.Min(offset + slice.Length, input.Length);
            if (completed.Count > 0 && batchCompleted is not null)
                await batchCompleted(new TranslationBatch(completed, done, input.Length), cancellationToken).ConfigureAwait(false);
            progress?.Report(new TranslationProgress(done, input.Length));
        }
        if (result.Count == 0 && input.Length > 0)
            throw new LlmProviderException(provider.Id, "The translation model did not return any usable text.");
        return result;
    }

    private async Task<string> TranslateSegmentAsync(string text, string targetLanguage, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var response = await provider.GenerateAsync(
            model,
            string.Empty,
            BuildTranslationModelPrompt(text, targetLanguage),
            new LlmGenerationOptions(thinkingLevel, 0.7, false, 2_048),
            cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();
        var cleaned = CleanTranslationModelOutput(response);
        InferenceMetrics.RecordMt(stopwatch.ElapsedMilliseconds, cleaned.Length);
        return cleaned;
    }

    internal async Task<string> TranslateLiveWithTranslationModelAsync(
        string stableSourceDelta,
        string targetLanguage,
        IProgress<string>? streamingProgress,
        CancellationToken cancellationToken)
    {
        var prompt = $"将以下文本翻译成{TranslationLanguages.PromptName(targetLanguage)}，只输出译文：\n\n{stableSourceDelta}";
        var builder = new StringBuilder();
        await foreach (var chunk in provider.GenerateStreamingAsync(
            model,
            string.Empty,
            prompt,
            new LlmGenerationOptions(thinkingLevel, 0.3, false, 256),
            cancellationToken).ConfigureAwait(false))
        {
            if (string.IsNullOrEmpty(chunk)) continue;
            builder.Append(chunk);
            streamingProgress?.Report(builder.ToString());
        }
        return builder.ToString().Trim();
    }

    /// <summary>
    /// Instruction used by Hy-MT3 style translation models. The model card prompts
    /// with Chinese language names, so the target is mapped before it is embedded.
    /// </summary>
    internal static string BuildTranslationModelPrompt(string text, string targetLanguage) =>
        $"将以下文本翻译成{TranslationLanguages.PromptName(targetLanguage)}，注意只需要输出翻译后的结果，不要额外解释：\n\n{text}";

    internal static string CleanTranslationModelOutput(string? response)
    {
        var text = response?.Trim() ?? string.Empty;
        if (text.Length == 0) return string.Empty;
        // Unwrap a fenced block when the server added one.
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstBreak = text.IndexOf('\n');
            if (firstBreak >= 0 && text.EndsWith("```", StringComparison.Ordinal))
                text = text[(firstBreak + 1)..^3].Trim();
        }
        foreach (var prefix in TranslationModelLabelPrefixes)
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;
            text = text[prefix.Length..].TrimStart();
            break;
        }
        return text.Trim();
    }

}
