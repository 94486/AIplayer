using System.Text;
using System.Text.RegularExpressions;
using AIplayer.Subtitle;

namespace AIplayer.Llm;

public sealed record TranslationGlossaryEntry(string Source, string Target);

/// <summary>Result of replacing glossary source terms with stable placeholder tokens.</summary>
public sealed record GlossaryProtection(string Text, IReadOnlyDictionary<int, string> Replacements);

/// <summary>
/// Loads and applies a user-defined terminology table. Terms are protected with
/// placeholder tokens so dedicated sentence translators and small LLMs do not
/// paraphrase or translate proper nouns differently between subtitle cues.
/// </summary>
public static class TranslationGlossary
{
    private static readonly Regex PlaceholderPattern = new(@"\[\[\s*T\s*(\d+)\s*\]\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static IReadOnlyList<TranslationGlossaryEntry> Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var result = new List<TranslationGlossaryEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal)) continue;
            string? source = null, target = null;
            var arrow = line.IndexOf("=>", StringComparison.Ordinal);
            if (arrow > 0)
            {
                source = line[..arrow];
                target = line[(arrow + 2)..];
            }
            else if (line.Contains('\t'))
            {
                var parts = line.Split('\t', 2);
                source = parts[0];
                target = parts[1];
            }
            else
            {
                var equals = line.IndexOf('=');
                if (equals > 0)
                {
                    source = line[..equals];
                    target = line[(equals + 1)..];
                }
            }
            source = source?.Trim();
            target = target?.Trim();
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target)) continue;
            if (!seen.Add(source)) continue;
            result.Add(new TranslationGlossaryEntry(source, target));
        }
        return result.OrderByDescending(entry => entry.Source.Length).ToArray();
    }

    public static GlossaryProtection Protect(string text, IReadOnlyList<TranslationGlossaryEntry>? entries)
    {
        if (string.IsNullOrEmpty(text) || entries is null || entries.Count == 0)
            return new GlossaryProtection(text, new Dictionary<int, string>());

        var replacements = new Dictionary<int, string>();
        var builder = new StringBuilder(text.Length);
        var cursor = 0;
        var index = 0;
        while (cursor < text.Length)
        {
            var bestIndex = -1;
            TranslationGlossaryEntry? bestEntry = null;
            foreach (var entry in entries)
            {
                if (string.IsNullOrEmpty(entry.Source)) continue;
                var found = FindNextMatch(text, entry.Source, cursor);
                if (found < 0) continue;
                if (bestIndex < 0 || found < bestIndex ||
                    (found == bestIndex && bestEntry is not null && entry.Source.Length > bestEntry.Source.Length))
                {
                    bestIndex = found;
                    bestEntry = entry;
                }
            }
            if (bestEntry is null || bestIndex < 0)
            {
                builder.Append(text, cursor, text.Length - cursor);
                break;
            }
            builder.Append(text, cursor, bestIndex - cursor);
            builder.Append("[[T").Append(index).Append("]]");
            replacements[index] = bestEntry.Target;
            index++;
            cursor = bestIndex + bestEntry.Source.Length;
        }
        return new GlossaryProtection(builder.ToString(), replacements);
    }

    private static int FindNextMatch(string text, string source, int startIndex)
    {
        var search = startIndex;
        while (search <= text.Length - source.Length)
        {
            var found = text.IndexOf(source, search, StringComparison.OrdinalIgnoreCase);
            if (found < 0) return -1;
            if (HasAsciiWordBoundaries(text, found, source)) return found;
            search = found + 1;
        }
        return -1;
    }

    private static bool HasAsciiWordBoundaries(string text, int index, string source)
    {
        // ASCII terms such as "AI" or "C++" must not match inside larger Latin words
        // (for example "chair" or "said"). CJK terms legitimately sit next to other
        // CJK characters without spaces, so only ASCII word characters need protection.
        if (IsAsciiWordCharacter(source[0]) && index > 0 && IsAsciiWordCharacter(text[index - 1])) return false;
        var end = index + source.Length;
        if (IsAsciiWordCharacter(source[^1]) && end < text.Length && IsAsciiWordCharacter(text[end])) return false;
        return true;
    }

    private static bool IsAsciiWordCharacter(char value) =>
        value < 128 && (char.IsLetterOrDigit(value) || value == '_');

    public static string Restore(string text, GlossaryProtection protection)
    {
        if (string.IsNullOrEmpty(text) || protection.Replacements.Count == 0) return text;
        return PlaceholderPattern.Replace(text, match =>
            int.TryParse(match.Groups[1].Value, out var index) &&
            protection.Replacements.TryGetValue(index, out var target)
                ? target
                : match.Value);
    }
}

internal sealed record TranslationUnitOptions(
    int MaxCharacters = 280,
    int MaxCues = 12,
    double MaxGapSeconds = 2.5,
    int MaxSentencesPerUnit = 1)
{
    public static TranslationUnitOptions Default { get; } = new();

    public static TranslationUnitOptions NoGrouping { get; } = new(MaxCharacters: 1, MaxCues: 1, MaxGapSeconds: 0, MaxSentencesPerUnit: 1);
}

internal sealed record SubtitleTranslationUnit(IReadOnlyList<SubtitleCue> Cues, string SourceText);

/// <summary>
/// Groups short ASR cue fragments into one complete sentence (or a bounded slice)
/// and maps the translated sentence back onto the original cue timestamps. Keeping
/// each full sentence in its own unit avoids clause-order swaps when the target
/// language reorders reporting clauses (e.g. English "Said X, ..." to Chinese).
/// </summary>
internal static class SubtitleTranslationUnitPlanner
{
    private const string OpeningCharacters = "([{<「『【《（〔〈［｛";

    public static IReadOnlyList<SubtitleTranslationUnit> BuildUnits(
        IReadOnlyList<SubtitleCue> cues,
        TranslationUnitOptions? options = null)
    {
        var settings = options ?? TranslationUnitOptions.Default;
        var maxGap = (long)Math.Round(Math.Max(0, settings.MaxGapSeconds) * 1_000_000d);
        var ordered = cues
            .Where(cue => !string.IsNullOrWhiteSpace(cue.Text))
            .OrderBy(cue => cue.StartMicroseconds)
            .ThenBy(cue => cue.EndMicroseconds)
            .ToArray();
        if (ordered.Length == 0) return [];

        var units = new List<SubtitleTranslationUnit>();
        var current = new List<SubtitleCue>();
        var currentText = string.Empty;
        foreach (var cue in ordered)
        {
            if (current.Count > 0)
            {
                var gap = cue.StartMicroseconds - current[^1].EndMicroseconds;
                var combined = AppendText(currentText, cue.Text);
                var shouldSplit = gap > maxGap ||
                    current.Count >= Math.Max(1, settings.MaxCues) ||
                    CountVisible(combined) > Math.Max(1, settings.MaxCharacters) ||
                    (SubtitlePunctuation.EndsSentence(currentText) &&
                     CountSentenceEnds(currentText) >= Math.Max(1, settings.MaxSentencesPerUnit));
                if (shouldSplit) Flush();
            }
            current.Add(cue);
            currentText = AppendText(currentText, cue.Text);
        }
        Flush();
        return units;

        void Flush()
        {
            if (current.Count == 0) return;
            units.Add(new SubtitleTranslationUnit(current.ToArray(), currentText.Trim()));
            current.Clear();
            currentText = string.Empty;
        }
    }

    /// <summary>
    /// Splits one translated unit back onto the unit's cues. When the translated
    /// text contains the same number of sentences as the source unit, sentence
    /// boundaries are preserved first; otherwise splitting is proportional to
    /// source cue length and prefers punctuation/whitespace boundaries.
    /// </summary>
    public static IReadOnlyDictionary<Guid, string> SplitTranslation(
        SubtitleTranslationUnit unit,
        string translatedText)
    {
        var result = new Dictionary<Guid, string>();
        var cues = unit.Cues.ToArray();
        if (cues.Length == 0) return result;
        var text = NormalizeWhitespace(translatedText);
        if (text.Length == 0) return result;
        if (cues.Length == 1)
        {
            result[cues[0].Id] = text;
            return result;
        }

        var sourceGroups = BuildSourceSentenceGroups(cues);
        var targetPieces = SplitTargetSentences(text);
        if (sourceGroups.Count > 1 && sourceGroups.Count == targetPieces.Count)
        {
            for (var groupIndex = 0; groupIndex < sourceGroups.Count; groupIndex++)
            {
                var (start, count) = sourceGroups[groupIndex];
                var groupCues = cues.Skip(start).Take(count).ToArray();
                var parts = SplitProportionally(targetPieces[groupIndex], groupCues);
                for (var index = 0; index < groupCues.Length; index++)
                {
                    if (index < parts.Length && !string.IsNullOrWhiteSpace(parts[index]))
                        result[groupCues[index].Id] = parts[index].Trim();
                }
            }
            return result;
        }

        var proportional = SplitProportionally(text, cues);
        for (var index = 0; index < cues.Length && index < proportional.Length; index++)
        {
            if (!string.IsNullOrWhiteSpace(proportional[index]))
                result[cues[index].Id] = proportional[index].Trim();
        }
        return result;
    }

    private static List<(int Start, int Count)> BuildSourceSentenceGroups(SubtitleCue[] cues)
    {
        var groups = new List<(int Start, int Count)>();
        var groupStart = 0;
        for (var index = 0; index < cues.Length; index++)
        {
            if (SubtitlePunctuation.EndsSentence(cues[index].Text) || index == cues.Length - 1)
            {
                groups.Add((groupStart, index - groupStart + 1));
                groupStart = index + 1;
            }
        }
        return groups;
    }

    private static List<string> SplitTargetSentences(string text)
    {
        var pieces = new List<string>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (!SubtitlePunctuation.IsSentenceTerminator(text[index])) continue;
            var end = index + 1;
            while (end < text.Length &&
                (SubtitlePunctuation.IsSentenceTerminator(text[end]) ||
                 SubtitlePunctuation.IsClosingCharacter(text[end]) ||
                 char.IsWhiteSpace(text[end]))) end++;
            var piece = text[start..end].Trim();
            if (piece.Length > 0) pieces.Add(piece);
            start = end;
            index = end - 1;
        }
        if (start < text.Length)
        {
            var tail = text[start..].Trim();
            if (tail.Length > 0) pieces.Add(tail);
        }
        return pieces;
    }

    private static string[] SplitProportionally(string text, SubtitleCue[] cues)
    {
        if (cues.Length == 0) return [];
        if (cues.Length == 1) return [text.Trim()];
        if (text.Length < cues.Length)
            return text.Length == 0 ? [] : [text.Trim(), .. Enumerable.Repeat(string.Empty, cues.Length - 1)];

        var weights = cues.Select(cue => Math.Max(1, CountVisible(cue.Text))).ToArray();
        var totalWeight = weights.Sum();
        var parts = new string[cues.Length];
        var previous = 0;
        var cumulative = 0;
        for (var index = 0; index < cues.Length - 1; index++)
        {
            cumulative += weights[index];
            var remainingCues = cues.Length - 1 - index;
            if (previous >= text.Length)
            {
                parts[index] = string.Empty;
                continue;
            }
            var minimum = previous + 1;
            var maximum = text.Length - remainingCues;
            if (maximum < minimum)
            {
                parts[index] = text[previous..].Trim();
                previous = text.Length;
                continue;
            }
            var ideal = (int)Math.Round(text.Length * (double)cumulative / totalWeight);
            var target = Math.Clamp(ideal, minimum, maximum);
            var cut = ChooseCut(text, previous, target, minimum, maximum);
            parts[index] = text[previous..cut].Trim();
            previous = cut;
            while (previous < text.Length && char.IsWhiteSpace(text[previous])) previous++;
        }
        parts[^1] = previous < text.Length ? text[previous..].Trim() : string.Empty;
        // Ensure any empty middle part does not produce a missing translation for
        // the first cue when one clause swallowed all characters.
        return parts;
    }

    private static int ChooseCut(string text, int previous, int ideal, int minimum, int maximum)
    {
        if (maximum <= minimum) return Math.Clamp(ideal, minimum, maximum);
        var window = Math.Max(2, (maximum - minimum) / 4);
        var low = Math.Max(minimum, ideal - window);
        var high = Math.Min(maximum, ideal + window);
        var bestCut = Math.Clamp(ideal, low, high);
        var bestScore = double.MinValue;
        for (var cut = low; cut <= high; cut++)
        {
            if (cut >= text.Length || cut <= previous) continue;
            if (char.IsLowSurrogate(text[cut])) continue;
            var score = -Math.Abs(cut - ideal) * 0.75;
            var before = text[cut - 1];
            if (SubtitlePunctuation.IsSentenceTerminator(before) ||
                (SubtitlePunctuation.IsClosingCharacter(before) && cut >= 2 && SubtitlePunctuation.IsSentenceTerminator(text[cut - 2])))
                score += 10;
            else if (SubtitlePunctuation.IsClauseTerminator(before))
                score += 5;
            else if (char.IsWhiteSpace(before) || (cut < text.Length && char.IsWhiteSpace(text[cut])))
                score += 3;
            if (score > bestScore)
            {
                bestScore = score;
                bestCut = cut;
            }
        }
        return bestCut;
    }

    private static int CountSentenceEnds(string text)
    {
        var count = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (!SubtitlePunctuation.IsSentenceTerminator(text[index])) continue;
            if (index > 0 && SubtitlePunctuation.IsSentenceTerminator(text[index - 1])) continue;
            count++;
        }
        return count;
    }

    private static string NormalizeWhitespace(string text) =>
        Regex.Replace(text.Trim(), @"\s+", " ");

    private static int CountVisible(string text) => text.Count(character => !char.IsWhiteSpace(character));

    private static string AppendText(string current, string next)
    {
        current = current.TrimEnd();
        next = next.Trim();
        if (current.Length == 0) return next;
        if (next.Length == 0) return current;
        var previous = current[^1];
        var first = next[0];
        if (SubtitlePunctuation.IsClosingCharacter(first) || SubtitlePunctuation.IsSentenceTerminator(first) ||
            SubtitlePunctuation.IsClauseTerminator(first) || first is ')' or ']' or '}' or '、' or '，' or ',')
            return current + next;
        if (OpeningCharacters.Contains(previous)) return current + next;
        if (IsNoSpaceCjk(previous) && IsNoSpaceCjk(first)) return current + next;
        if (IsNoSpaceCjk(first) && !char.IsLetterOrDigit(previous)) return current + next;
        if (IsNoSpaceCjk(previous) && !char.IsLetterOrDigit(first)) return current + next;
        return current + " " + next;
    }

    private static bool IsNoSpaceCjk(char character) =>
        character is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
}