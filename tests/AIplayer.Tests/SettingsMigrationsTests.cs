using AIplayer.Asr;
using AIplayer.Settings;

namespace AIplayer.Tests;

public sealed class SettingsMigrationsTests
{
    [Fact]
    public void Version2ProfileRunsEveryPendingStep()
    {
        var settings = new AppSettings { SchemaVersion = 2 };
        settings.Subtitle.FontFamily = "Segoe UI";
        settings.Capture.WindowsCaptionPreviousSentenceCount = 2;
        settings.General.DefaultFolder = @"D:\media";
        settings.Capture.CaptureFolder = null;
        settings.Asr.Model = AsrModelChoice.ParakeetTdt06B;
        settings.Asr.ModelPath = "Qwen3-ASR-1.7B-Q8_0.gguf";

        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        Assert.Equal(SubtitleSettings.DefaultFontFamily, settings.Subtitle.FontFamily);
        Assert.Equal(1, settings.Capture.WindowsCaptionPreviousSentenceCount);
        Assert.Equal(@"D:\media", settings.Capture.CaptureFolder);
        Assert.Equal(AsrModelChoice.Qwen3Asr17B, settings.Asr.Model);
    }

    [Fact]
    public void Version6ProfileKeepsCustomSubtitleFontCaptureFolderAndCaptionCount()
    {
        var settings = new AppSettings { SchemaVersion = 6 };
        settings.Subtitle.FontFamily = "Microsoft YaHei";
        settings.Capture.WindowsCaptionPreviousSentenceCount = 2;
        settings.Capture.CaptureFolder = @"E:\captures";
        settings.General.DefaultFolder = @"D:\media";

        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        Assert.Equal("Microsoft YaHei", settings.Subtitle.FontFamily);
        Assert.Equal(2, settings.Capture.WindowsCaptionPreviousSentenceCount);
        Assert.Equal(@"E:\captures", settings.Capture.CaptureFolder);
    }

    [Fact]
    public void Version7SwapsUntouchedLegacyShortcutDefaults()
    {
        var settings = new AppSettings { SchemaVersion = 7 };
        settings.General.Shortcuts[ShortcutActions.ToggleSidePanel] = "Ctrl+2";
        settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel] = "Ctrl+3";
        settings.General.Shortcuts[ShortcutActions.PreviousMedia] = "Ctrl+F";
        settings.General.Shortcuts[ShortcutActions.NextMedia] = "Ctrl+B";

        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        Assert.Equal("Ctrl+3", settings.General.Shortcuts[ShortcutActions.ToggleSidePanel]);
        Assert.Equal("Ctrl+2", settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel]);
        Assert.Equal("Ctrl+B", settings.General.Shortcuts[ShortcutActions.PreviousMedia]);
        Assert.Equal("Ctrl+F", settings.General.Shortcuts[ShortcutActions.NextMedia]);
    }

    [Fact]
    public void Version7KeepsCustomisedShortcuts()
    {
        var settings = new AppSettings { SchemaVersion = 7 };
        settings.General.Shortcuts[ShortcutActions.ToggleSidePanel] = "Ctrl+2";
        settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel] = "Ctrl+9";
        settings.General.Shortcuts[ShortcutActions.PreviousMedia] = "Ctrl+Left";
        settings.General.Shortcuts[ShortcutActions.NextMedia] = "Ctrl+B";

        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        Assert.Equal("Ctrl+2", settings.General.Shortcuts[ShortcutActions.ToggleSidePanel]);
        Assert.Equal("Ctrl+9", settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel]);
        Assert.Equal("Ctrl+Left", settings.General.Shortcuts[ShortcutActions.PreviousMedia]);
        Assert.Equal("Ctrl+B", settings.General.Shortcuts[ShortcutActions.NextMedia]);
    }

    [Fact]
    public void Version10DerivesAsrModelFromLegacyFileName()
    {
        var legacy = new AppSettings { SchemaVersion = 9 };
        legacy.Asr.Model = AsrModelChoice.Qwen3Asr17B;
        legacy.Asr.ModelPath = "parakeet-tdt-0.6b-v3-Q4_K_M.gguf";
        SettingsMigrations.Migrate(legacy, legacy.SchemaVersion);
        Assert.Equal(AsrModelChoice.ParakeetTdt06B, legacy.Asr.Model);

        var current = new AppSettings { SchemaVersion = 10 };
        current.Asr.Model = AsrModelChoice.Qwen3Asr17B;
        current.Asr.ModelPath = "parakeet-tdt-0.6b-v3-Q4_K_M.gguf";
        SettingsMigrations.Migrate(current, current.SchemaVersion);
        Assert.Equal(AsrModelChoice.Qwen3Asr17B, current.Asr.Model);
    }

    [Fact]
    public void CurrentVersionIsNeverRewrittenByMigrations()
    {
        var settings = new AppSettings();
        settings.General.Shortcuts[ShortcutActions.ToggleSidePanel] = "Ctrl+2";
        settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel] = "Ctrl+3";
        settings.Subtitle.FontFamily = "Segoe UI";
        settings.Capture.WindowsCaptionPreviousSentenceCount = 2;

        SettingsMigrations.Migrate(settings, AppSettings.CurrentSchemaVersion);

        Assert.Equal("Ctrl+2", settings.General.Shortcuts[ShortcutActions.ToggleSidePanel]);
        Assert.Equal("Ctrl+3", settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel]);
        Assert.Equal("Segoe UI", settings.Subtitle.FontFamily);
        Assert.Equal(2, settings.Capture.WindowsCaptionPreviousSentenceCount);
    }

    [Fact]
    public void Version12AdoptsCompactPlayerLayoutOnce()
    {
        var settings = new AppSettings { SchemaVersion = 12 };
        settings.Window.IsRightPanelVisible = true;
        settings.Window.IsBottomPanelVisible = true;
        settings.Window.IsStatusPanelVisible = false;

        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        Assert.False(settings.Window.IsRightPanelVisible);
        Assert.False(settings.Window.IsBottomPanelVisible);
        Assert.True(settings.Window.IsStatusPanelVisible);
        Assert.Equal(WorkspaceMode.Player, settings.Window.WorkspaceMode);

        settings.Window.IsRightPanelVisible = true;
        SettingsMigrations.Migrate(settings, AppSettings.CurrentSchemaVersion);
        Assert.True(settings.Window.IsRightPanelVisible);
    }

    [Fact]
    public void Version13InfersWorkspaceModeFromVisiblePanels()
    {
        var editing = new AppSettings { SchemaVersion = 13 };
        editing.Window.IsRightPanelVisible = true;
        editing.Window.IsBottomPanelVisible = false;
        SettingsMigrations.Migrate(editing, editing.SchemaVersion);
        Assert.Equal(WorkspaceMode.SubtitleEdit, editing.Window.WorkspaceMode);

        var timelineOnly = new AppSettings { SchemaVersion = 13 };
        timelineOnly.Window.IsRightPanelVisible = false;
        timelineOnly.Window.IsBottomPanelVisible = true;
        SettingsMigrations.Migrate(timelineOnly, timelineOnly.SchemaVersion);
        Assert.Equal(WorkspaceMode.SubtitleEdit, timelineOnly.Window.WorkspaceMode);

        var player = new AppSettings { SchemaVersion = 13 };
        player.Window.IsRightPanelVisible = false;
        player.Window.IsBottomPanelVisible = false;
        SettingsMigrations.Migrate(player, player.SchemaVersion);
        Assert.Equal(WorkspaceMode.Player, player.Window.WorkspaceMode);
    }

    [Fact]
    public void MigratingTwiceIsIdempotent()
    {
        var settings = new AppSettings { SchemaVersion = 2 };
        settings.Subtitle.FontFamily = "Segoe UI";
        settings.General.Shortcuts[ShortcutActions.ToggleSidePanel] = "Ctrl+2";
        settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel] = "Ctrl+3";

        SettingsMigrations.Migrate(settings, settings.SchemaVersion);
        settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
        var snapshot = System.Text.Json.JsonSerializer.Serialize(settings);
        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        Assert.Equal(snapshot, System.Text.Json.JsonSerializer.Serialize(settings));
    }
}