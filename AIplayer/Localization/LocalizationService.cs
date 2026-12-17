using AIplayer.Settings;
using Microsoft.Windows.Globalization;
using System.Globalization;
using System.Linq;
using Windows.ApplicationModel.Resources.Core;
using Windows.System.UserProfile;

namespace AIplayer.Localization;

/// <summary>
/// A language entry shown in the Settings language box. The box displays the
/// localized label while the stored setting keeps the <see cref="AppLanguage"/> value.
/// </summary>
public sealed record AppLanguageOption(AppLanguage Value, string Label)
{
    public override string ToString() => Label;
}

public static class LocalizationService
{
    public static string ToLanguageTag(AppLanguage language)
    {
        if (language == AppLanguage.Default)
        {
            var systemLanguage = GetSystemLanguage();
            return systemLanguage.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? "ko-KR"
                : systemLanguage.StartsWith("ja", StringComparison.OrdinalIgnoreCase) ? "ja-JP"
                : systemLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-CN"
                : "en-US";
        }
        return language switch
        {
            AppLanguage.Korean => "ko-KR",
            AppLanguage.Japanese => "ja-JP",
            AppLanguage.Chinese => "zh-CN",
            _ => "en-US"
        };
    }

    /// <summary>
    /// Language choices for the Settings box. Each language name is written in its
    /// own script so the list stays readable under any UI language.
    /// </summary>
    public static IReadOnlyList<AppLanguageOption> CreateLanguageOptions()
    {
        AppLanguageOption[] options =
        [
            new(AppLanguage.Default, Get("LanguageSystemOption")),
            new(AppLanguage.English, "English"),
            new(AppLanguage.Korean, "한국어"),
            new(AppLanguage.Japanese, "日本語"),
            new(AppLanguage.Chinese, "简体中文")
        ];
        return options;
    }

    public static void Apply(AppLanguage language)
    {
        var tag = ToLanguageTag(language);
        ApplicationLanguages.PrimaryLanguageOverride = tag;
        ResourceContext.SetGlobalQualifierValue("Language", tag);
    }

    public static string Get(string key)
    {
        var resourcePath = key.Replace('.', '/');
        var value = ResourceManager.Current.MainResourceMap.GetValue($"Resources/{resourcePath}", ResourceContext.GetForViewIndependentUse());
        return value?.ValueAsString ?? key;
    }

    private static string GetSystemLanguage()
    {
        try
        {
            return GlobalizationPreferences.Languages.FirstOrDefault() ?? CultureInfo.CurrentUICulture.Name;
        }
        catch
        {
            return CultureInfo.CurrentUICulture.Name;
        }
    }
}
