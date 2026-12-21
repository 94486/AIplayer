using AIplayer.Llm;

namespace AIplayer.Tests;

public sealed class TranslationLanguageTests
{
    [Fact]
    public void EveryChoiceMapsToABcp47Code()
    {
        foreach (var choice in TranslationLanguages.Choices)
            Assert.True(TranslationLanguageCodes.TryResolve(choice.Value, out _), choice.Value);
    }

    [Theory]
    [InlineData("Chinese", "Chinese")]
    [InlineData("简体中文 (Chinese)", "Chinese")]
    [InlineData("한국어 (Korean)", "Korean")]
    [InlineData("繁體中文 (Traditional Chinese)", "Traditional Chinese")]
    public void LabelsResolveToCanonicalValues(string text, string expected) =>
        Assert.Equal(expected, TranslationLanguages.ResolveValue(text));

    [Theory]
    [InlineData("简体中文 (Chinese)", "zh")]
    [InlineData("繁體中文 (Traditional Chinese)", "zh-TW")]
    [InlineData("廣東話 (Cantonese)", "yue")]
    [InlineData("中文", "zh")]
    [InlineData("Tiếng Việt (Vietnamese)", "vi")]
    [InlineData("Bahasa Indonesia (Indonesian)", "id")]
    public void LocalizedLabelsResolveToBcp47(string value, string expected) =>
        Assert.Equal(expected, TranslationLanguageCodes.Resolve(value));

    [Fact]
    public void CustomTargetTextIsPreserved()
    {
        Assert.Equal("Korean (formal)", TranslationLanguages.ResolveValue("Korean (formal)"));
        Assert.Null(TranslationLanguages.Find("Klingon"));
        Assert.Equal(string.Empty, TranslationLanguages.ResolveValue("  "));
    }

    [Theory]
    [InlineData("Chinese", "中文")]
    [InlineData("简体中文 (Chinese)", "中文")]
    [InlineData("Traditional Chinese", "繁体中文")]
    [InlineData("Korean (formal)", "Korean (formal)")]
    public void PromptNameMapsToChineseNames(string value, string expected) =>
        Assert.Equal(expected, TranslationLanguages.PromptName(value));

    [Theory]
    [InlineData("Chinese", "将以下文本翻译成中文，注意只需要输出翻译后的结果，不要额外解释：\n\n你好")]
    [InlineData("English", "将以下文本翻译成英语，注意只需要输出翻译后的结果，不要额外解释：\n\n你好")]
    public void TranslationModelPromptUsesTheModelInstruction(string language, string expected) =>
        Assert.Equal(expected, TranslationModelTranslator.BuildTranslationModelPrompt("你好", language));

    [Theory]
    [InlineData("  你好  ", "你好")]
    [InlineData("译文：你好", "你好")]
    [InlineData("Translation: hi there", "hi there")]
    [InlineData("```\n你好\n```", "你好")]
    [InlineData("", "")]
    public void TranslationModelOutputIsCleaned(string response, string expected) =>
        Assert.Equal(expected, TranslationModelTranslator.CleanTranslationModelOutput(response));
}
