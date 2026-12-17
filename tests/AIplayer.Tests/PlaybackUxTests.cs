using AIplayer.Settings;

namespace AIplayer.Tests;

public sealed class PlaybackUxTests
{
    [Fact]
    public void DefaultShortcutsIncludeSubtitleOffsetAdjustments()
    {
        var defaults = ShortcutActions.CreateDefaults();
        Assert.Equal("Alt+Left", defaults[ShortcutActions.SubtitleOffsetEarlier]);
        Assert.Equal("Alt+Right", defaults[ShortcutActions.SubtitleOffsetLater]);
        Assert.True(ShortcutGesture.Matches(defaults[ShortcutActions.SubtitleOffsetEarlier], "Left", control: false, shift: false, alt: true));
        Assert.True(ShortcutGesture.Matches(defaults[ShortcutActions.SubtitleOffsetLater], "Right", control: false, shift: false, alt: true));
        Assert.False(ShortcutGesture.Matches(defaults[ShortcutActions.SubtitleOffsetEarlier], "Left", control: false, shift: false, alt: false));
        Assert.False(ShortcutGesture.Matches(defaults[ShortcutActions.SubtitleOffsetEarlier], "Left", control: true, shift: false, alt: false));
    }

    [Fact]
    public void DefaultShortcutsKeepUniqueGestures()
    {
        var defaults = ShortcutActions.CreateDefaults();
        var gestures = defaults.Select(pair => pair.Value).ToList();
        Assert.Equal(gestures.Count, gestures.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(ShortcutActions.SubtitleOffsetEarlier, defaults.Keys);
        Assert.Contains(ShortcutActions.SubtitleOffsetLater, defaults.Keys);
    }
}