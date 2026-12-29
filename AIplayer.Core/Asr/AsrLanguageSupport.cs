namespace AIplayer.Asr;

/// <summary>
/// Language compatibility guard for the compact Parakeet fallback model.
/// Parakeet covers 25 European languages and produces garbage on Chinese,
/// Japanese or Korean audio, so explicit CJK language hints must route to one
/// of the multilingual primary models when available.
/// </summary>
public static class AsrLanguageSupport
{
    public static bool IsExplicitCjkLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return false;
        var normalized = language.Trim().ToLowerInvariant().Replace('_', '-');
        if (normalized is "" or "auto" or "automatic") return false;
        return normalized.StartsWith("zh", StringComparison.Ordinal) ||
               normalized.StartsWith("cmn", StringComparison.Ordinal) ||
               normalized.StartsWith("yue", StringComparison.Ordinal) ||
               normalized.StartsWith("chinese", StringComparison.Ordinal) ||
               normalized.StartsWith("mandarin", StringComparison.Ordinal) ||
               normalized.StartsWith("ja", StringComparison.Ordinal) ||
               normalized.StartsWith("japanese", StringComparison.Ordinal) ||
               normalized.StartsWith("ko", StringComparison.Ordinal) ||
               normalized.StartsWith("korean", StringComparison.Ordinal);
    }

    public static bool SupportsLanguage(AsrModelChoice choice, string? language) =>
        choice != AsrModelChoice.ParakeetTdt06B || !IsExplicitCjkLanguage(language);
}
