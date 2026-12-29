namespace AIplayer.Subtitle;

public enum SubtitleQualityIssueKind
{
    EmptyOriginal,
    MissingTranslation,
    InvalidTiming,
    Overlap,
    TooFast,
    TooLong
}

public sealed record SubtitleQualityIssue(
    SubtitleQualityIssueKind Kind,
    int CueIndex,
    long StartMicroseconds,
    long EndMicroseconds,
    string Detail);

public sealed record SubtitleQualityReport(IReadOnlyList<SubtitleQualityIssue> Issues)
{
    public bool IsClean => Issues.Count == 0;
    public int Count(SubtitleQualityIssueKind kind) => Issues.Count(issue => issue.Kind == kind);
    public int OverlapCount => Count(SubtitleQualityIssueKind.Overlap);
    public int MissingTranslationCount => Count(SubtitleQualityIssueKind.MissingTranslation);
    public int TimingCount => Count(SubtitleQualityIssueKind.InvalidTiming) + Count(SubtitleQualityIssueKind.TooFast);
    public int TextCount => Count(SubtitleQualityIssueKind.EmptyOriginal) + Count(SubtitleQualityIssueKind.TooLong);
}

/// <summary>
/// Deterministic proofreading checks shared by the editor dialog and tests. It never
/// changes cues; it reports concrete cue indexes so the user can jump to and fix them.
/// </summary>
public static class SubtitleQualityService
{
    public const int DefaultMaximumLineCharacters = 42;
    public const int DefaultMaximumCharactersPerSecond = 25;

    public static SubtitleQualityReport Check(SubtitleTrack? track, bool requireTranslation = false,
        int maximumLineCharacters = DefaultMaximumLineCharacters,
        double maximumCharactersPerSecond = DefaultMaximumCharactersPerSecond)
    {
        var issues = new List<SubtitleQualityIssue>();
        if (track is null || track.Cues.Count == 0) return new SubtitleQualityReport(issues);
        var cues = track.Cues.OrderBy(cue => cue.StartMicroseconds).ThenBy(cue => cue.EndMicroseconds).ToArray();
        SubtitleCue? previous = null;
        for (var index = 0; index < cues.Length; index++)
        {
            var cue = cues[index];
            if (cue.StartMicroseconds < 0 || cue.EndMicroseconds <= cue.StartMicroseconds)
                issues.Add(new(SubtitleQualityIssueKind.InvalidTiming, index + 1,
                    cue.StartMicroseconds, cue.EndMicroseconds, "end<=start-or-negative"));
            if (string.IsNullOrWhiteSpace(cue.Text))
                issues.Add(new(SubtitleQualityIssueKind.EmptyOriginal, index + 1,
                    cue.StartMicroseconds, cue.EndMicroseconds, "empty-source"));
            if (requireTranslation && !string.IsNullOrWhiteSpace(cue.Text) && string.IsNullOrWhiteSpace(cue.TranslatedText))
                issues.Add(new(SubtitleQualityIssueKind.MissingTranslation, index + 1,
                    cue.StartMicroseconds, cue.EndMicroseconds, "missing-translation"));
            var durationSeconds = Math.Max(0.001, (cue.EndMicroseconds - cue.StartMicroseconds) / 1_000_000d);
            var characters = cue.Text.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim().Length;
            var cps = characters / durationSeconds;
            if (characters > 0 && cue.EndMicroseconds > cue.StartMicroseconds && cps > maximumCharactersPerSecond)
                issues.Add(new(SubtitleQualityIssueKind.TooFast, index + 1,
                    cue.StartMicroseconds, cue.EndMicroseconds,
                    FormattableString.Invariant($"cps={cps:0.0}")));
            var longestLine = cue.Text.Split(['\r', '\n']).Select(line => line.Trim().Length).DefaultIfEmpty(0).Max();
            if (longestLine > maximumLineCharacters)
                issues.Add(new(SubtitleQualityIssueKind.TooLong, index + 1,
                    cue.StartMicroseconds, cue.EndMicroseconds,
                    FormattableString.Invariant($"line={longestLine}")));
            if (previous is not null && cue.StartMicroseconds < previous.EndMicroseconds)
                issues.Add(new(SubtitleQualityIssueKind.Overlap, index + 1,
                    cue.StartMicroseconds, cue.EndMicroseconds,
                    FormattableString.Invariant($"prevEnd={previous.EndMicroseconds}us")));
            previous = cue;
        }
        return new SubtitleQualityReport(issues);
    }
}