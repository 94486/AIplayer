using System.Text;

namespace AIplayer.Diagnostics;

public sealed record EvaluationCue(long StartMicroseconds, long EndMicroseconds, string Text);

public sealed record SubtitleEvaluationResult(
    int ReferenceCues,
    int HypothesisCues,
    double CharacterErrorRate,
    double TimestampMeanAbsoluteErrorMs)
{
    public bool Meets(double maximumCer = 0.15, double maximumTimestampMaeMs = 250) =>
        CharacterErrorRate <= maximumCer && TimestampMeanAbsoluteErrorMs <= maximumTimestampMaeMs;
}

/// <summary>
/// Small deterministic scorer for the fixed evaluation fixtures. Character error rate
/// works for both CJK and space-delimited languages after removing whitespace and
/// punctuation; timestamps are compared by cue order.
/// </summary>
public static class SubtitleEvaluationMetrics
{
    public static SubtitleEvaluationResult Evaluate(
        IReadOnlyList<EvaluationCue> reference,
        IReadOnlyList<EvaluationCue> hypothesis)
    {
        var referenceText = Normalize(string.Concat(reference.Select(cue => cue.Text)));
        var hypothesisText = Normalize(string.Concat(hypothesis.Select(cue => cue.Text)));
        var distance = Levenshtein(referenceText, hypothesisText);
        var cer = referenceText.Length == 0 ? (hypothesisText.Length == 0 ? 0 : 1) : (double)distance / referenceText.Length;
        var count = Math.Min(reference.Count, hypothesis.Count);
        var timestampError = 0d;
        if (count > 0)
        {
            for (var index = 0; index < count; index++)
            {
                timestampError += Math.Abs(reference[index].StartMicroseconds - hypothesis[index].StartMicroseconds) / 1000d;
                timestampError += Math.Abs(reference[index].EndMicroseconds - hypothesis[index].EndMicroseconds) / 1000d;
            }
            timestampError /= count * 2d;
        }
        else if (reference.Count > 0 || hypothesis.Count > 0)
        {
            timestampError = double.PositiveInfinity;
        }
        return new SubtitleEvaluationResult(reference.Count, hypothesis.Count, Math.Round(cer, 4), Math.Round(timestampError, 1));
    }

    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character)) builder.Append(char.ToLowerInvariant(character));
        }
        return builder.ToString();
    }

    private static int Levenshtein(string left, string right)
    {
        if (left.Length == 0) return right.Length;
        if (right.Length == 0) return left.Length;
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var column = 0; column <= right.Length; column++) previous[column] = column;
        for (var row = 1; row <= left.Length; row++)
        {
            current[0] = row;
            for (var column = 1; column <= right.Length; column++)
            {
                var cost = left[row - 1] == right[column - 1] ? 0 : 1;
                current[column] = Math.Min(
                    Math.Min(current[column - 1] + 1, previous[column] + 1),
                    previous[column - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }
}