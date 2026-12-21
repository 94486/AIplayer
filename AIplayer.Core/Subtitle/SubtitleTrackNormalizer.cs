namespace AIplayer.Subtitle;

public sealed record SubtitleNormalizationResult(
    int InputCues, int OutputCues, int RemovedCues, int AdjustedCues, bool Reordered)
{
    public bool Changed => RemovedCues > 0 || AdjustedCues > 0 || Reordered;
}

/// <summary>
/// Produces a deterministic, export-ready subtitle timeline: chronological order,
/// no overlapping cues, no empty/invalid timestamps, and no duplicated recognition
/// fragments left behind by seek restarts or overlapping gap fills.
/// </summary>
public static class SubtitleTrackNormalizer
{
    private const long MinimumCueDurationMicroseconds = 1_000;

    public static SubtitleNormalizationResult NormalizeInPlace(SubtitleTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        var input = track.Cues.ToList();
        var ordered = input
            .Select((cue, index) => (cue, index))
            .OrderBy(item => item.cue.StartMicroseconds)
            .ThenBy(item => item.cue.EndMicroseconds)
            .ThenBy(item => item.index)
            .ToList();
        var accepted = new List<(SubtitleCue Cue, int SourceIndex)>(ordered.Count);
        var removed = 0;
        var adjusted = 0;

        foreach (var (cue, sourceIndex) in ordered)
        {
            var start = Math.Max(0, cue.StartMicroseconds);
            var end = cue.EndMicroseconds;
            if ((string.IsNullOrWhiteSpace(cue.Text) && string.IsNullOrWhiteSpace(cue.TranslatedText)) || end <= start)
            {
                removed++;
                continue;
            }

            if (accepted.Count > 0)
            {
                var previous = accepted[^1].Cue;
                if (start < previous.EndMicroseconds)
                {
                    var overlap = previous.EndMicroseconds - start;
                    var duration = end - start;
                    var previousDuration = previous.EndMicroseconds - previous.StartMicroseconds;
                    var minimumDuration = Math.Max(1, Math.Min(duration, previousDuration));
                    var overlapRatio = (double)overlap / minimumDuration;
                    var sameContent = SameContent(previous, cue);
                    if (sameContent)
                    {
                        // The same ASR phrase was recognized twice across a restart.
                        // Prefer the earlier start, keep the longer end, and salvage a
                        // translation when only the duplicate carried one.
                        if (string.IsNullOrWhiteSpace(previous.TranslatedText) &&
                            !string.IsNullOrWhiteSpace(cue.TranslatedText))
                            previous.TranslatedText = cue.TranslatedText;
                        if (end > previous.EndMicroseconds)
                            previous.EndMicroseconds = end;
                        removed++;
                        continue;
                    }

                    if (start == previous.StartMicroseconds && end > previous.EndMicroseconds)
                    {
                        // Same start but the later recognition spans more audio; keep the
                        // longer version instead of discarding its tail, but don't drop a
                        // translation that only the earlier cue had.
                        if (string.IsNullOrWhiteSpace(cue.TranslatedText) &&
                            !string.IsNullOrWhiteSpace(previous.TranslatedText))
                            cue.TranslatedText = previous.TranslatedText;
                        accepted[^1] = (cue, sourceIndex);
                        removed++;
                        continue;
                    }

                    if (overlapRatio >= 0.6 || IsContained(start, end, previous))
                    {
                        removed++;
                        continue;
                    }

                    // A small boundary overlap with distinct text: keep both lines,
                    // trim only the overlapping edge so the timeline never double-displays.
                    start = previous.EndMicroseconds;
                    adjusted++;
                    if (end - start < MinimumCueDurationMicroseconds)
                    {
                        removed++;
                        continue;
                    }
                }
            }

            cue.StartMicroseconds = start;
            cue.EndMicroseconds = end;
            accepted.Add((cue, sourceIndex));
        }

        var reordered = false;
        for (var index = 1; index < accepted.Count; index++)
        {
            if (accepted[index].SourceIndex < accepted[index - 1].SourceIndex)
            {
                reordered = true;
                break;
            }
        }

        track.Cues.Clear();
        foreach (var item in accepted) track.Cues.Add(item.Cue);
        return new SubtitleNormalizationResult(input.Count, accepted.Count, removed, adjusted, reordered);
    }

    public static SubtitleTrack CreateNormalizedCopy(SubtitleTrack source) => CreateNormalizedCopy(source, out _);

    public static SubtitleTrack CreateNormalizedCopy(SubtitleTrack source, out SubtitleNormalizationResult result)
    {
        ArgumentNullException.ThrowIfNull(source);
        var copy = new SubtitleTrack
        {
            Id = source.Id,
            Name = source.Name,
            Language = source.Language,
            Format = source.Format,
            NativeHeader = source.NativeHeader
        };
        foreach (var cue in source.Cues) copy.Cues.Add(cue.Clone(preserveId: true));
        result = NormalizeInPlace(copy);
        return copy;
    }

    private static bool IsContained(long start, long end, SubtitleCue previous) =>
        start >= previous.StartMicroseconds && end <= previous.EndMicroseconds;

    private static bool SameContent(SubtitleCue left, SubtitleCue right) =>
        string.Equals(NormalizeText(left.Text), NormalizeText(right.Text), StringComparison.OrdinalIgnoreCase);

    private static string NormalizeText(string? text) =>
        string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}