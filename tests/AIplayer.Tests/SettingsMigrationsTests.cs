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
    public void Version10And18DeriveCohereModelFromLegacyFileName()
    {
        var legacy = new AppSettings { SchemaVersion = 9 };
        legacy.Asr.Model = AsrModelChoice.CohereTranscribe2B;
        legacy.Asr.ModelPath = "parakeet-tdt-0.6b-v3-Q4_K_M.gguf";
        SettingsMigrations.Migrate(legacy, legacy.SchemaVersion);
        Assert.Equal(AsrModelChoice.ParakeetTdt06B, legacy.Asr.Model);
        Assert.Equal(AsrModels.ParakeetFileName, legacy.Asr.ModelPath);
    }

    [Fact]
    public void Version18KeepsQwen17MigratesQwen06ToCohere2BAndDropsAligner()
    {
        var large = new AppSettings { SchemaVersion = 17 };
        large.Asr.Model = AsrModelChoice.Qwen3Asr17B;
        large.Asr.ModelPath = "Qwen3-ASR-1.7B-Q4_K_M.gguf";
        large.Asr.AlignerPath = "qwen3-forced-aligner-0.6b-q8_0.gguf";
        large.Asr.AlignerDevice = AsrAlignerDevice.Cuda;
        large.DevicePreset.Applied = true;
        large.DevicePreset.AsrManuallySet = true;

        SettingsMigrations.Migrate(large, large.SchemaVersion);

        Assert.Equal(AsrModelChoice.Qwen3Asr17B, large.Asr.Model);
        Assert.Equal(AsrModels.Qwen3Asr17BFileName, large.Asr.ModelPath);
        Assert.Null(large.Asr.AlignerPath);
        Assert.Equal(AsrAlignerDevice.Auto, large.Asr.AlignerDevice);
        Assert.False(large.DevicePreset.Applied);
        Assert.False(large.DevicePreset.AsrManuallySet);

        var compact = new AppSettings { SchemaVersion = 17 };
        compact.Asr.Model = AsrModelChoice.CohereTranscribe2B;
        compact.Asr.ModelPath = "Qwen3-ASR-0.6B-Q4_K_M.gguf";
        SettingsMigrations.Migrate(compact, compact.SchemaVersion);
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, compact.Asr.Model);
        Assert.Equal(AsrModels.Cohere2BFileName, compact.Asr.ModelPath);

        var parakeet = new AppSettings { SchemaVersion = 17 };
        parakeet.Asr.Model = AsrModelChoice.ParakeetTdt06B;
        parakeet.Asr.ModelPath = AsrModels.ParakeetFileName;
        parakeet.Asr.AlignerPath = "qwen3-forced-aligner-0.6b-q8_0.gguf";
        SettingsMigrations.Migrate(parakeet, parakeet.SchemaVersion);
        Assert.Equal(AsrModelChoice.ParakeetTdt06B, parakeet.Asr.Model);
        Assert.Equal(AsrModels.ParakeetFileName, parakeet.Asr.ModelPath);
        Assert.Null(parakeet.Asr.AlignerPath);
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
