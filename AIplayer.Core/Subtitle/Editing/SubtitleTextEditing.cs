namespace AIplayer.Subtitle.Editing;

/// <summary>
/// Language-aware text helpers for splitting and merging subtitle cues.
/// </summary>
public static class SubtitleTextEditing
{
    /// <summary>
    /// Finds a natural split point near the position implied by the split time.
    /// Prefers sentence/newline boundaries, then clauses, then whitespace; falls back
    /// to the proportional character position when no boundary is close enough.
    /// </summary>
    public static int FindSplitIndex(string? text, long startMicroseconds, long endMicroseconds, long splitAtMicroseconds)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        if (text.Length == 1) return 1;
        var duration = Math.Max(1, endMicroseconds - startMicroseconds);
        var ratio = Math.Clamp((double)(splitAtMicroseconds - startMicroseconds) / duration, 0d, 1d);
        var target = Math.Clamp((int)Math.Round(text.Length * ratio, MidpointRounding.AwayFromZero), 1, text.Length - 1);
        var maxWindow = Math.Max(4, text.Length / 4);
        var best = -1;
        var bestDistance = int.MaxValue;
        var bestTier = int.MaxValue;
        for (var i = 1; i < text.Length; i++)
        {
            if (IsInsideSurrogatePair(text, i)) continue;
            var tier = BoundaryTier(text, i);
            if (tier > 2) continue;
            var distance = Math.Abs(i - target);
            if (distance > maxWindow) continue;
            if (distance < bestDistance || distance == bestDistance && tier < bestTier)
            {
                best = i;
                bestDistance = distance;
                bestTier = tier;
            }
        }
        if (best >= 0) return best;
        while (target > 1 && IsInsideSurrogatePair(text, target)) target--;
        return target;
    }

    /// <summary>
    /// Joins two subtitle fragments without inserting Latin-style spaces between
    /// CJK/kana fragments or around punctuation, while keeping words separated
    /// for space-delimited languages such as English and Korean.
    /// </summary>
    public static string Join(string? first, string? second)
    {
        var left = (first ?? string.Empty).Trim();
        var right = (second ?? string.Empty).Trim();
        if (left.Length == 0) return right;
        if (right.Length == 0) return left;
        var leftChar = left[^1];
        var rightChar = right[0];
        if (char.IsWhiteSpace(leftChar) || char.IsWhiteSpace(rightChar)) return left + right;
        if (ShouldInsertSpace(leftChar, rightChar)) return $"{left} {right}";
        return left + right;
    }

    private static int BoundaryTier(string text, int index)
    {
        var previous = text[index - 1];
        var next = text[index];
        if (previous is '\n' or '\r' || next is '\n' or '\r') return 0;
        if (IsStrongPunctuation(previous, text, index)) return 0;
        if (IsWeakPunctuation(previous)) return 1;
        if (char.IsWhiteSpace(previous) || char.IsWhiteSpace(next)) return 2;
        return 3;
    }

    private static bool IsStrongPunctuation(char value, string text, int index)
    {
        if (value is '。' or '！' or '？' or '；' or '!' or '?' or ';') return true;
        if (value != '.') return false;
        // Keep decimals such as 3.14 intact when splitting at a proportion.
        if (index >= 2 && index < text.Length &&
            char.IsDigit(text[index - 2]) && char.IsDigit(text[index])) return false;
        return true;
    }

    private static bool IsWeakPunctuation(char value) =>
        value is '，' or ',' or '、' or '：' or ':';

    private static bool IsInsideSurrogatePair(string text, int index) =>
        index > 0 && index < text.Length &&
        char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]);

    private static bool ShouldInsertSpace(char left, char right)
    {
        if (IsCjkOrKana(left) || IsCjkOrKana(right)) return false;
        if (char.IsLetterOrDigit(left) && char.IsLetterOrDigit(right)) return true;
        if (IsAsciiSentencePunctuation(left) && char.IsLetterOrDigit(right)) return true;
        return false;
    }

    private static bool IsAsciiSentencePunctuation(char value) =>
        value is '.' or ',' or '!' or '?' or ';' or ':';

    private static bool IsCjkOrKana(char value) =>
        value is >= '\u2E80' and <= '\u2EFF' or // CJK radicals
                 >= '\u3000' and <= '\u303F' or // CJK symbols and punctuation
                 >= '\u3040' and <= '\u30FF' or // Hiragana and Katakana
                 >= '\u3400' and <= '\u4DBF' or // CJK Extension A
                 >= '\u4E00' and <= '\u9FFF' or // CJK Unified Ideographs
                 >= '\uF900' and <= '\uFAFF' or // CJK Compatibility Ideographs
                 >= '\uFE30' and <= '\uFE4F' or // CJK Compatibility Forms
                 >= '\uFF00' and <= '\uFFEF';   // Halfwidth and Fullwidth Forms
}