using AIplayer.Asr;

namespace AIplayer.Settings;

/// <summary>
/// Ordered one-way migrations for the persisted settings schema. Each step upgrades a
/// settings object from the previous schema to its target version. <see cref="SettingsService.Normalize"/>
/// runs all pending steps first and afterwards only applies current-version defaults and clamping,
/// so adding a schema version means appending one step here plus its unit test.
/// </summary>
public static class SettingsMigrations
{
    private readonly record struct Step(int ToVersion, Action<AppSettings> Apply);

    private static readonly Step[] Steps =
    [
        new(3, MigrateToVersion3SubtitleFontDefault),
        new(6, MigrateToVersion6CaptionPreviousSentenceCount),
        new(7, MigrateToVersion7CaptureFolderFallback),
        new(8, MigrateToVersion8SwapLegacyShortcutDefaults),
        new(10, MigrateToVersion10AsrModelFromFileName),
        new(12, MigrateToVersion12DevicePreset),
        new(13, MigrateToVersion13CompactPlayerLayout),
        new(14, MigrateToVersion14WorkspaceMode),
        new(15, MigrateToVersion15AlignerDevice),
        new(16, MigrateToVersion16PerformanceHistory),
        new(17, MigrateToVersion17TranslationQualityAndSetupGuide),
        new(18, MigrateToVersion18CohereTranscribe),
    ];

    /// <summary>
    /// Applies every step whose target version is newer than <paramref name="fromVersion"/>.
    /// Steps are idempotent and order-dependent only through their target version.
    /// </summary>
    public static AppSettings Migrate(AppSettings settings, int fromVersion)
    {
        ArgumentNullException.ThrowIfNull(settings);
        foreach (var step in Steps)
        {
            if (fromVersion >= step.ToVersion) continue;
            step.Apply(settings);
        }
        return settings;
    }

    // Schema 3: the stock Segoe UI subtitle font was replaced by the bundled CJK font.
    private static void MigrateToVersion3SubtitleFontDefault(AppSettings settings)
    {
        if (string.Equals(settings.Subtitle.FontFamily?.Trim(), "Segoe UI", StringComparison.OrdinalIgnoreCase))
            settings.Subtitle.FontFamily = SubtitleSettings.DefaultFontFamily;
    }

    // Schema 6: captions gained a second "previous sentence" line; older profiles start at one.
    private static void MigrateToVersion6CaptionPreviousSentenceCount(AppSettings settings) =>
        settings.Capture.WindowsCaptionPreviousSentenceCount = 1;

    // Schema 7: capture recordings defaulted to the general default folder.
    private static void MigrateToVersion7CaptureFolderFallback(AppSettings settings)
    {
        if (settings.Capture.CaptureFolder is null)
            settings.Capture.CaptureFolder = settings.General.DefaultFolder;
    }

    // Schema 8: the side/status panel shortcuts and previous/next media shortcuts swapped to
    // their current defaults. Only untouched legacy defaults are rewritten; custom bindings stay.
    private static void MigrateToVersion8SwapLegacyShortcutDefaults(AppSettings settings)
    {
        if (settings.General.Shortcuts.TryGetValue(ShortcutActions.ToggleSidePanel, out var sidePanelShortcut) &&
            string.Equals(sidePanelShortcut, "Ctrl+2", StringComparison.OrdinalIgnoreCase) &&
            (!settings.General.Shortcuts.TryGetValue(ShortcutActions.ToggleStatusPanel, out var statusPanelShortcut) ||
             string.Equals(statusPanelShortcut, "Ctrl+3", StringComparison.OrdinalIgnoreCase)))
        {
            settings.General.Shortcuts[ShortcutActions.ToggleSidePanel] = "Ctrl+3";
            settings.General.Shortcuts[ShortcutActions.ToggleStatusPanel] = "Ctrl+2";
        }

        if (settings.General.Shortcuts.TryGetValue(ShortcutActions.PreviousMedia, out var previousMedia) &&
            settings.General.Shortcuts.TryGetValue(ShortcutActions.NextMedia, out var nextMedia) &&
            string.Equals(previousMedia, "Ctrl+F", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(nextMedia, "Ctrl+B", StringComparison.OrdinalIgnoreCase))
        {
            settings.General.Shortcuts[ShortcutActions.PreviousMedia] = "Ctrl+B";
            settings.General.Shortcuts[ShortcutActions.NextMedia] = "Ctrl+F";
        }
    }

    // Schema 10: older profiles only stored the model file name (Qwen3-ASR Q8_0);
    // derive the explicit model choice once from it.
    private static void MigrateToVersion10AsrModelFromFileName(AppSettings settings) =>
        settings.Asr.Model = AsrModels.FromFileName(settings.Asr.ModelPath);

    // Schema 12: hardware presets are evaluated on startup. Profiles that already
    // customised the legacy defaults keep their choices; untouched defaults adopt
    // the recommended model for the current GPU/CPU.
    private static void MigrateToVersion12DevicePreset(AppSettings settings)
    {
        settings.DevicePreset ??= new DevicePresetSettings();
        settings.DevicePreset.Applied = false;
        settings.DevicePreset.AsrManuallySet =
            settings.Asr.Model != AsrModelChoice.CohereTranscribe2B ||
            settings.Asr.Device != AsrDevice.Auto ||
            settings.Asr.Precision != AsrPrecision.Auto;
        settings.DevicePreset.TranslationManuallySet =
            settings.Llm.VoxNexusAcceleration != VoxNexusAcceleration.Auto ||
            !settings.Llm.Provider.Equals(LlmSettings.DefaultLocalProvider, StringComparison.OrdinalIgnoreCase);
    }

    // Schema 13: adopt the content-first mpv-style layout once. The media canvas owns
    // the window; the AI workspace and cue timeline stay one click away in the menu/toggles.
    private static void MigrateToVersion13CompactPlayerLayout(AppSettings settings)
    {
        settings.Window ??= new WindowLayoutSettings();
        settings.Window.IsRightPanelVisible = false;
        settings.Window.IsBottomPanelVisible = false;
        settings.Window.IsStatusPanelVisible = true;
    }

    // Schema 14 records the explicit workspace mode. Profiles that already re-opened
    // the side panel or timeline adopt subtitle-editing mode instead of being reset
    // to the compact player layout on the next launch.
    private static void MigrateToVersion14WorkspaceMode(AppSettings settings)
    {
        settings.Window ??= new WindowLayoutSettings();
        settings.Window.WorkspaceMode = settings.Window.IsRightPanelVisible || settings.Window.IsBottomPanelVisible
            ? WorkspaceMode.SubtitleEdit
            : WorkspaceMode.Player;
    }

    // Schema 15: the forced aligner device is explicit. Auto follows the effective ASR
    // device (previously the aligner always preferred CUDA whenever a driver existed).
    private static void MigrateToVersion15AlignerDevice(AppSettings settings)
    {
        settings.Asr ??= new AsrSettings();
        settings.Asr.AlignerDevice = AsrAlignerDevice.Auto;
    }

    // Schema 16: performance history recording becomes an explicit user-visible toggle.
    private static void MigrateToVersion16PerformanceHistory(AppSettings settings)
    {
        settings.Diagnostics ??= new DiagnosticsSettings();
        settings.Diagnostics.RecordPerformanceHistory = true;
    }

    // Schema 17: balanced translation quality by default; no setup guide dismissed yet.
    private static void MigrateToVersion17TranslationQualityAndSetupGuide(AppSettings settings)
    {
        settings.Llm ??= new LlmSettings();
        settings.Llm.TranslationQuality = TranslationQualityMode.Balanced;
        settings.General ??= new GeneralSettings();
        settings.General.SetupGuideDismissedSignature = null;
    }

    // Schema 18: speech recognition moves to the two-pack model set: Cohere
    // Transcribe 2.0 2B + Parakeet or Qwen3-ASR 1.7B + Parakeet. The old
    // Qwen3-ForcedAligner and Qwen3-ASR 0.6B are retired. A legacy Qwen 1.7B
    // path/choice stays on Qwen3-ASR 1.7B; 0.6B/Nano or unknown paths become the
    // Cohere 2B default, and availability resolution picks whichever main
    // model the imported pack actually contains. Hardware preset re-evaluates
    // on startup so stale paths or aligner settings never survive a copy.
    private static void MigrateToVersion18CohereTranscribe(AppSettings settings)
    {
        settings.Asr ??= new AsrSettings();
        settings.Asr.AlignerPath = null;
        settings.Asr.AlignerDevice = AsrAlignerDevice.Auto;
        if (settings.Asr.Model == AsrModelChoice.ParakeetTdt06B)
        {
            settings.Asr.Model = AsrModelChoice.ParakeetTdt06B;
            settings.Asr.ModelPath = AsrModels.ParakeetFileName;
            return;
        }

        var pathChoice = AsrModels.FromFileName(settings.Asr.ModelPath);
        var keepQwen17 = pathChoice == AsrModelChoice.Qwen3Asr17B ||
                         settings.Asr.Model == AsrModelChoice.Qwen3Asr17B;
        settings.Asr.Model = keepQwen17
            ? AsrModelChoice.Qwen3Asr17B
            : AsrModelChoice.CohereTranscribe2B;
        settings.Asr.ModelPath = AsrModels.FileNameFor(settings.Asr.Model);
        settings.DevicePreset ??= new DevicePresetSettings();
        settings.DevicePreset.Applied = false;
        settings.DevicePreset.AsrManuallySet = false;
    }}
