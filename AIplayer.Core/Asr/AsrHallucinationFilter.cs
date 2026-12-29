namespace AIplayer.Asr;

/// <summary>
/// Drops short ASR segments that sit on near-silent audio and are known model
/// hallucinations (for example Cohere/Qwen emitting "Thank you." for a VAD tail
/// or a leading silence inside a speech window). Genuine short utterances over
/// speech energy are preserved.
/// </summary>
internal static class AsrHallucinationFilter
{
    private const int SampleRate = 16_000;
    private const double MinimumSpeechRms = 0.004;
    private const double KnownHallucinationMaxSpeechRatio = 0.35;
    private const double ShortLowEnergyMaxSpeechRatio = 0.08;
    private const long KnownHallucinationMaxMicroseconds = 2_000_000;
    private const long ShortLowEnergyMaxMicroseconds = 800_000;

    private static readonly HashSet<string> KnownHallucinations = new(StringComparer.Ordinal)
    {
        "thankyou",
        "thanks",
        "thanksforwatching",
        "thankyouforwatching",
        "thankyouverymuch",
        "goodbye",
        "bye",
        "谢谢观看",
        "感谢观看",
        "谢谢大家的观看",
        "请不吝点赞订阅转发打赏支持明镜与点点栏目",
        "字幕由amaraorg社区提供"
    };

    internal static IReadOnlyList<AsrSegment> Filter(
        IReadOnlyList<AsrSegment> segments,
        float[] samples,
        long chunkStartMicroseconds)
    {
        if (segments.Count == 0 || samples.Length == 0) return segments;
        List<AsrSegment>? kept = null;
        for (var index = 0; index < segments.Count; index++)
        {
            var segment = segments[index];
            if (IsSilenceHallucination(segment, samples, chunkStartMicroseconds))
            {
                kept ??= segments.Take(index).ToList();
                continue;
            }
            kept?.Add(segment);
        }
        return kept ?? segments;
    }

    internal static bool IsSilenceHallucination(
        AsrSegment segment,
        IReadOnlyList<float> samples,
        long chunkStartMicroseconds)
    {
        var duration = Math.Max(0, segment.EndMicroseconds - segment.StartMicroseconds);
        if (duration == 0 || samples.Count == 0) return false;
        var normalized = Normalize(segment.Text);
        if (normalized.Length == 0) return true;
        var isKnown = KnownHallucinations.Contains(normalized);

        var startSample = (long)Math.Round(
            (segment.StartMicroseconds - chunkStartMicroseconds) * (double)SampleRate / 1_000_000d);
        var endSample = (long)Math.Round(
            (segment.EndMicroseconds - chunkStartMicroseconds) * (double)SampleRate / 1_000_000d);
        startSample = Math.Clamp(startSample, 0, samples.Count);
        endSample = Math.Clamp(endSample, 0, samples.Count);
        if (endSample <= startSample) return false;

        var speechRatio = ComputeSpeechRatio(samples, (int)startSample, (int)endSample);
        if (isKnown && duration <= KnownHallucinationMaxMicroseconds &&
            speechRatio < KnownHallucinationMaxSpeechRatio)
            return true;
        return duration <= ShortLowEnergyMaxMicroseconds && speechRatio < ShortLowEnergyMaxSpeechRatio;
    }

    private static double ComputeSpeechRatio(IReadOnlyList<float> samples, int start, int end)
    {
        var totalFrames = 0;
        var speechFrames = 0;
        for (var offset = start; offset < end; offset += SpeechActivityChunker.FrameSamples)
        {
            var count = Math.Min(SpeechActivityChunker.FrameSamples, end - offset);
            if (count <= 0) continue;
            totalFrames++;
            if (ComputeRms(samples, offset, count) >= MinimumSpeechRms) speechFrames++;
        }
        return totalFrames == 0 ? 0 : (double)speechFrames / totalFrames;
    }

    private static double ComputeRms(IReadOnlyList<float> samples, int start, int count)
    {
        double sum = 0;
        for (var index = start; index < start + count; index++)
        {
            var value = samples[index];
            sum += value * value;
        }
        return Math.Sqrt(sum / Math.Max(1, count));
    }

    private static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var builder = new System.Text.StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character) || char.IsPunctuation(character) || char.IsSymbol(character)) continue;
            builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }
}
