using AIplayer.Settings;
using AIplayer.Asr;

namespace AIplayer.Tests;

public sealed class AsrLanguageSupportTests
{
    [Theory]
    [InlineData("zh")]
    [InlineData("zh-CN")]
    [InlineData("cmn")]
    [InlineData("yue")]
    [InlineData("Chinese")]
    [InlineData("ja")]
    [InlineData("Japanese")]
    [InlineData("ko")]
    [InlineData("Korean")]
    public void DetectsExplicitCjkLanguages(string language)
    {
        Assert.True(AsrLanguageSupport.IsExplicitCjkLanguage(language));
        Assert.False(AsrLanguageSupport.SupportsLanguage(AsrModelChoice.ParakeetTdt06B, language));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("auto")]
    [InlineData(null)]
    [InlineData("French")]
    public void KeepsParakeetForEuropeanOrAutoLanguage(string? language)
    {
        Assert.False(AsrLanguageSupport.IsExplicitCjkLanguage(language));
        Assert.True(AsrLanguageSupport.SupportsLanguage(AsrModelChoice.ParakeetTdt06B, language));
    }

    [Fact]
    public void ResolveForSettingsRoutesExplicitCjkAwayFromParakeetToInstalledMultilingualModel()
    {
        var root = Path.Combine(Path.GetTempPath(), "AIplayer-LangTest-" + Guid.NewGuid().ToString("N"));
        var models = Path.Combine(root, "models");
        Directory.CreateDirectory(models);
        try
        {
            File.WriteAllText(Path.Combine(models, AsrModels.ParakeetFileName), "stub");
            File.WriteAllText(Path.Combine(models, AsrModels.Cohere2BFileName), "stub");
            var settings = new AppSettings();
            settings.Asr.Model = AsrModelChoice.ParakeetTdt06B;
            settings.Asr.Language = "zh";

            var resolved = AsrModelAvailability.ResolveForSettings(settings, root);

            Assert.True(resolved.FellBack);
            Assert.Equal(AsrModelChoice.CohereTranscribe2B, resolved.Effective);

            settings.Asr.Language = "en";
            var english = AsrModelAvailability.ResolveForSettings(settings, root);
            Assert.False(english.FellBack);
            Assert.Equal(AsrModelChoice.ParakeetTdt06B, english.Effective);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}