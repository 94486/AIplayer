namespace AIplayer.Llm;

/// <summary>
/// One entry of the translation language box. <see cref="Value"/> is the canonical
/// English language name stored in settings and embedded in translation prompts;
/// <see cref="Label"/> is what the box displays.
/// </summary>
public sealed record TranslationLanguageChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Translation target languages offered in Preferences. The list mirrors the
/// languages mapped by <see cref="TranslationLanguageCodes"/> so every choice can
/// be resolved to a BCP-47 code by local translation engines.
/// </summary>
public static class TranslationLanguages
{
    public static IReadOnlyList<TranslationLanguageChoice> Choices { get; } = CreateChoices();

    private static TranslationLanguageChoice[] CreateChoices()
    {
        TranslationLanguageChoice[] choices =
        [
            new("English", "English"),
            new("Korean", "한국어 (Korean)"),
            new("Japanese", "日本語 (Japanese)"),
            new("Chinese", "简体中文 (Chinese)"),
            new("Traditional Chinese", "繁體中文 (Traditional Chinese)"),
            new("Cantonese", "廣東話 (Cantonese)"),
            new("Spanish", "Español (Spanish)"),
            new("French", "Français (French)"),
            new("German", "Deutsch (German)"),
            new("Italian", "Italiano (Italian)"),
            new("Portuguese", "Português (Portuguese)"),
            new("Russian", "Русский (Russian)"),
            new("Hindi", "हिन्दी (Hindi)"),
            new("Thai", "ไทย (Thai)"),
            new("Vietnamese", "Tiếng Việt (Vietnamese)"),
            new("Indonesian", "Bahasa Indonesia (Indonesian)"),
            new("Arabic", "العربية (Arabic)"),
            new("Turkish", "Türkçe (Turkish)"),
            new("Dutch", "Nederlands (Dutch)"),
            new("Polish", "Polski (Polish)"),
            new("Ukrainian", "Українська (Ukrainian)")
        ];
        return choices;
    }

    /// <summary>
    /// Chinese language names used by dedicated translation models. Hy-MT3 is
    /// trained with Chinese instructions ("将以下文本翻译成英语"), so prompts use
    /// these names and fall back to the stored value for custom targets.
    /// </summary>
    private static readonly Dictionary<string, string> ChineseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["English"] = "英语", ["Korean"] = "韩语", ["Japanese"] = "日语", ["Chinese"] = "中文",
        ["Traditional Chinese"] = "繁体中文", ["Cantonese"] = "粤语", ["Spanish"] = "西班牙语",
        ["French"] = "法语", ["German"] = "德语", ["Italian"] = "意大利语", ["Portuguese"] = "葡萄牙语",
        ["Russian"] = "俄语", ["Hindi"] = "印地语", ["Thai"] = "泰语", ["Vietnamese"] = "越南语",
        ["Indonesian"] = "印尼语", ["Arabic"] = "阿拉伯语", ["Turkish"] = "土耳其语",
        ["Dutch"] = "荷兰语", ["Polish"] = "波兰语", ["Ukrainian"] = "乌克兰语"
    };

    public static string PromptName(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var canonical = Find(text)?.Value ?? text;
        return ChineseNames.TryGetValue(canonical, out var name) ? name : canonical;
    }

    public static TranslationLanguageChoice? Find(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        return Choices.FirstOrDefault(choice =>
            choice.Value.Equals(text, StringComparison.OrdinalIgnoreCase) ||
            choice.Label.Equals(text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Maps a value typed or selected in the box to the canonical English name used
    /// by prompts and settings. Custom text is preserved so hand written targets such
    /// as "Korean (formal)" keep working.
    /// </summary>
    public static string ResolveValue(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return string.Empty;
        return Find(trimmed)?.Value ?? trimmed;
    }
}
