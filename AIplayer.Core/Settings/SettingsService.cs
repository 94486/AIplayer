using System.Text.Json;
using System.Text.Json.Serialization;
using AIplayer.Asr;
using AIplayer.Diagnostics;
using AIplayer.Playback;

namespace AIplayer.Settings;

public sealed class SettingsService
{
    // SettingsWindow and the main window each own a SettingsService instance.
    // Serialize writes process-wide and use a unique temporary file so two
    // overlapping saves (for example closing while the preferences dialog
    // saves) cannot collide on the same .tmp path.
    private static readonly SemaphoreSlim SaveGate = new(1, 1);
    private readonly string[] _paths;

    public SettingsService(string path) : this([path])
    {
    }

    internal SettingsService(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) throw new ArgumentException("At least one settings path is required.", nameof(paths));
        _paths = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal IReadOnlyList<string> CandidatePaths => _paths;

    /// <summary>
    /// Portable/green builds keep settings beside the executable so they never depend on AppData
    /// permissions; read-only installs (e.g. MSIX under Program Files) fall back to LocalAppData.
    /// </summary>
    public static SettingsService CreateDefault()
    {
        // Explicit override keeps automated smoke tests and portable diagnostics from
        // touching the user's real settings file.
        var overridePath = Environment.GetEnvironmentVariable("AIPLAYER_SETTINGS_PATH");
        if (!string.IsNullOrWhiteSpace(overridePath))
            return new SettingsService([Path.GetFullPath(overridePath)]);

        var portable = Path.Combine(AppContext.BaseDirectory, "settings.json");
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIplayer", "settings.json");
        return new SettingsService([portable, local]);
    }

    private string? SelectLoadPath()
    {
        foreach (var path in _paths)
        {
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public AppLanguage LoadLanguage()
    {
        var path = SelectLoadPath();
        if (path is null) return AppLanguage.Default;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.AppSettings)?.General?.Language ?? AppLanguage.Default;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return AppLanguage.Default;
        }
    }

    public AppTheme LoadTheme()
    {
        var path = SelectLoadPath();
        if (path is null) return GeneralSettings.DefaultTheme;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.AppSettings)?.General?.Theme ?? GeneralSettings.DefaultTheme;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            return GeneralSettings.DefaultTheme;
        }
    }

    /// <summary>
    /// Synchronous startup load. The settings file is small (a few KB) and must be read
    /// before the first window is created for the startup theme/language; doing it once
    /// here avoids both a second deserialization pass and blocking the UI on a background
    /// task that also performs hardware detection.
    /// </summary>
    public AppSettings Load()
    {
        var path = SelectLoadPath();
        if (path is null) return Normalize(new AppSettings());
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.SequentialScan);
            return Normalize(JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.AppSettings));
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            TryPreserveCorruptFile(path);
            return Normalize(new AppSettings());
        }
    }

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        var path = SelectLoadPath();
        if (path is null) return Normalize(new AppSettings());
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            return Normalize(await JsonSerializer.DeserializeAsync(stream, SettingsJsonContext.Default.AppSettings, cancellationToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            TryPreserveCorruptFile(path);
            return Normalize(new AppSettings());
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Normalize(settings);
        await SaveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Exception? lastError = null;
            foreach (var path in _paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var directory = Path.GetDirectoryName(path)!;
                string? temporaryPath = null;
                try
                {
                    Directory.CreateDirectory(directory);
                    temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
                    await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
                    {
                        await JsonSerializer.SerializeAsync(stream, settings, SettingsJsonContext.Default.AppSettings, cancellationToken).ConfigureAwait(false);
                        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                    File.Move(temporaryPath, path, true);
                    return;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
                {
                    lastError = exception;
                }
                finally
                {
                    try { if (temporaryPath is not null && File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
            }
            throw lastError ?? new IOException("No writable settings path was found.");
        }
        finally
        {
            SaveGate.Release();
        }
    }

    private static bool IsCloudProvider(string? provider)
    {
        var value = provider?.Trim();
        if (string.IsNullOrEmpty(value)) return false;
        return value.Equals("Google", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("Gemini", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("OllamaCloud", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("Ollama Cloud", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("OpenCodeGo", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("OpenCode Go", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("OpenCodeZen", StringComparison.OrdinalIgnoreCase) ||
               value.Equals("OpenCode Zen", StringComparison.OrdinalIgnoreCase);
    }

    private static void TryPreserveCorruptFile(string path)
    {
        try
        {
            var backup = $"{path}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmssfff}";
            File.Move(path, backup, false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private static AppSettings Normalize(AppSettings? settings)
    {
        settings ??= new AppSettings();
        settings.Playback ??= new PlaybackSettings();
        settings.Subtitle ??= new SubtitleSettings();
        settings.Subtitle.Segmentation ??= new SegmentationSettings();
        settings.Asr ??= new AsrSettings();
        settings.Network ??= new NetworkSettings();
        settings.Network.WebDavServers ??= [];
        settings.Capture ??= new CaptureSettings();
        settings.Llm ??= new LlmSettings();
        settings.DevicePreset ??= new DevicePresetSettings();
        settings.Llm.CachedModels ??= [];
        settings.General ??= new GeneralSettings();
        settings.General.Shortcuts ??= [];
        settings.Diagnostics ??= new DiagnosticsSettings();
        settings.Window ??= new WindowLayoutSettings();

        // Upgrade older schemas first; everything below only applies current-version defaults and clamping.
        SettingsMigrations.Migrate(settings, settings.SchemaVersion);

        settings.Playback.Renderer = string.IsNullOrWhiteSpace(settings.Playback.Renderer) ? "gpu-next" : settings.Playback.Renderer.Trim();
        if (!Enum.IsDefined(settings.Playback.HardwareDecoder)) settings.Playback.HardwareDecoder = HardwareDecoder.Auto;
        if (!Enum.IsDefined(settings.Playback.HdrOutput)) settings.Playback.HdrOutput = HdrOutputMode.Auto;
        if (!Enum.IsDefined(settings.Playback.RtxVideoSuperResolution)) settings.Playback.RtxVideoSuperResolution = RtxVideoSuperResolutionMode.Auto;
        settings.Playback.DefaultVolume = ClampFinite(settings.Playback.DefaultVolume, 0, 130, 100);
        settings.Playback.PlaybackRate = ClampFinite(settings.Playback.PlaybackRate, 0.25, 4, 1);
        settings.Subtitle.FontFamily = string.IsNullOrWhiteSpace(settings.Subtitle.FontFamily) ? SubtitleSettings.DefaultFontFamily : settings.Subtitle.FontFamily.Trim();
        settings.Subtitle.FontSize = ClampFinite(settings.Subtitle.FontSize, 8, 144, 42);
        settings.Subtitle.Outline = ClampFinite(settings.Subtitle.Outline, 0, 10, 2);
        settings.Subtitle.BottomMargin = Math.Clamp(settings.Subtitle.BottomMargin, 0, 500);
        settings.Subtitle.Encoding = string.IsNullOrWhiteSpace(settings.Subtitle.Encoding) ? "utf-8" : settings.Subtitle.Encoding.Trim();
        settings.Subtitle.SyncOffsetMs = Math.Clamp(settings.Subtitle.SyncOffsetMs, SubtitleSettings.MinimumSyncOffsetMs, SubtitleSettings.MaximumSyncOffsetMs);
        settings.Subtitle.Segmentation.MinimumCueSeconds = ClampFinite(settings.Subtitle.Segmentation.MinimumCueSeconds, 0.1, 10, 1);
        settings.Subtitle.Segmentation.MaximumCueSeconds = ClampFinite(settings.Subtitle.Segmentation.MaximumCueSeconds, 1, 20, 6);
        if (settings.Subtitle.Segmentation.MaximumCueSeconds < settings.Subtitle.Segmentation.MinimumCueSeconds)
            settings.Subtitle.Segmentation.MaximumCueSeconds = settings.Subtitle.Segmentation.MinimumCueSeconds;
        settings.Subtitle.Segmentation.MaximumLines = Math.Clamp(settings.Subtitle.Segmentation.MaximumLines, 1, 5);
        settings.Subtitle.Segmentation.TargetCharactersPerLine = Math.Clamp(settings.Subtitle.Segmentation.TargetCharactersPerLine, 5, 100);
        settings.Subtitle.Segmentation.SilenceSplitSeconds = ClampFinite(settings.Subtitle.Segmentation.SilenceSplitSeconds, 0.1, 5, 0.6);
        settings.Subtitle.Segmentation.MaximumCharactersPerSecond = ClampFinite(settings.Subtitle.Segmentation.MaximumCharactersPerSecond, 1, 100, 20);
        // The session ABI supports CPU, CUDA, or GPU-when-available; precision comes from GGUF.
        if (!Enum.IsDefined(settings.Asr.Device)) settings.Asr.Device = AsrDevice.Auto;
        if (!Enum.IsDefined(settings.Asr.AlignerDevice)) settings.Asr.AlignerDevice = AsrAlignerDevice.Auto;
        settings.Asr.Precision = AsrPrecision.Auto;
        settings.Asr.ChunkDurationSeconds = double.IsFinite(settings.Asr.ChunkDurationSeconds)
            ? Math.Clamp(settings.Asr.ChunkDurationSeconds, 5, 30) : 30;
        if (!Enum.IsDefined(settings.Asr.Model))
            settings.Asr.Model = AsrModels.FromFileName(settings.Asr.ModelPath);
        settings.Asr.ModelPath = AsrModels.FileNameFor(settings.Asr.Model);
        settings.Asr.AlignerPath = null;
        settings.Asr.AlignerDevice = AsrAlignerDevice.Auto;
        // A copied portable directory may still carry absolute runtime paths from the
        // previous machine or folder. Keeping them would send model/runtime lookups to
        // a directory that no longer exists, so drop stale paths and let the runtime
        // fall back to the asr-worker folder beside the executable.
        settings.Asr.WorkerDirectory = NormalizeExistingDirectory(settings.Asr.WorkerDirectory, nameof(AsrSettings.WorkerDirectory), portableRelative: true);
        var workerDirectory = AsrRuntimePaths.ResolveWorkerDirectory(settings.Asr.WorkerDirectory);
        settings.Asr.CrispAsrRuntimeDirectory = Path.Combine(workerDirectory, "crispasr");
        if (!Enum.IsDefined(settings.Asr.PlaybackCaptions)) settings.Asr.PlaybackCaptions = PlaybackCaptionMode.Manual;
        settings.Asr.Language = string.IsNullOrWhiteSpace(settings.Asr.Language) ? "auto" : settings.Asr.Language.Trim();
        settings.Capture.Width = Math.Clamp(settings.Capture.Width, 160, 7680);
        settings.Capture.Height = Math.Clamp(settings.Capture.Height, 120, 4320);
        settings.Capture.FrameRate = Math.Clamp(settings.Capture.FrameRate, 1, 240);
        settings.Capture.CaptionFontSize = ClampFinite(settings.Capture.CaptionFontSize, 8, 144, 32);
        settings.Capture.WindowsCaptionFontSize = ClampFinite(settings.Capture.WindowsCaptionFontSize, 16, 72, 20);
        settings.Capture.WindowsCaptionPreviousSentenceCount = Math.Clamp(settings.Capture.WindowsCaptionPreviousSentenceCount, 1, 2);
        settings.Capture.CaptionMaximumLines = Math.Clamp(settings.Capture.CaptionMaximumLines, 1, 6);
        settings.Capture.CaptureFolder = NormalizeExistingUserFolder(settings.Capture.CaptureFolder, nameof(CaptureSettings.CaptureFolder));
        // Pure local build: legacy cloud providers are no longer selectable.
        // Existing cloud settings migrate to VoxNexus.
        var wasCloudProvider = IsCloudProvider(settings.Llm.Provider);
        if (wasCloudProvider || string.IsNullOrWhiteSpace(settings.Llm.Provider))
        {
            settings.Llm.Provider = LlmSettings.DefaultLocalProvider;
            settings.Llm.Model = null;
        }
        if (string.Equals(settings.Llm.Provider, "Unsloth", StringComparison.OrdinalIgnoreCase)) settings.Llm.Provider = "Unsloth Desktop";
        if (settings.Llm.Provider.Equals(LlmSettings.DefaultLocalProvider, StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(settings.Llm.Model))
            settings.Llm.Model = LlmSettings.DefaultVoxNexusModel;
        settings.Llm.VoxNexusRuntimeDirectory = NormalizeExistingDirectory(settings.Llm.VoxNexusRuntimeDirectory, nameof(LlmSettings.VoxNexusRuntimeDirectory), portableRelative: true);
        settings.Llm.VoxNexusModelPath = NormalizeExistingModelFile(settings.Llm.VoxNexusModelPath);
        if (!Enum.IsDefined(settings.Llm.VoxNexusAcceleration)) settings.Llm.VoxNexusAcceleration = VoxNexusAcceleration.Auto;
        if (!Enum.IsDefined(settings.Llm.ThinkingLevel)) settings.Llm.ThinkingLevel = ThinkingLevel.Default;
        if (!Enum.IsDefined(settings.Llm.TranslationEngine)) settings.Llm.TranslationEngine = TranslationEngine.Llm;
        if (!Enum.IsDefined(settings.Llm.TranslationQuality)) settings.Llm.TranslationQuality = TranslationQualityMode.Balanced;
        settings.Llm.Glossary = (settings.Llm.Glossary ?? string.Empty).Trim();
        if (string.Equals(settings.Llm.Provider, "VoxNexus", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(settings.Llm.Model))
            settings.Llm.Model = LlmSettings.DefaultVoxNexusModel;
        if (!Enum.IsDefined(settings.General.Language)) settings.General.Language = AppLanguage.Default;
        if (!Enum.IsDefined(settings.General.Theme)) settings.General.Theme = GeneralSettings.DefaultTheme;
        settings.General.UiFontFamily = string.IsNullOrWhiteSpace(settings.General.UiFontFamily)
            ? GeneralSettings.DefaultUiFontFamily
            : settings.General.UiFontFamily.Trim();
        settings.General.DefaultFolder = NormalizeExistingUserFolder(settings.General.DefaultFolder, nameof(GeneralSettings.DefaultFolder));
        settings.General.SetupGuideDismissedSignature = string.IsNullOrWhiteSpace(settings.General.SetupGuideDismissedSignature)
            ? null : settings.General.SetupGuideDismissedSignature.Trim();
        foreach (var item in ShortcutActions.CreateDefaults()) settings.General.Shortcuts.TryAdd(item.Key, item.Value);
        settings.General.RecentMediaCount = Math.Clamp(settings.General.RecentMediaCount, 1, 20);
        settings.Network.TimeoutSeconds = Math.Clamp(settings.Network.TimeoutSeconds, 5, 300);
        settings.Playback.SeekIntervalSeconds = ClampFinite(settings.Playback.SeekIntervalSeconds, 1, 60, 5);
        settings.Window.Width = Math.Clamp(settings.Window.Width, 640, 7680);
        settings.Window.Height = Math.Clamp(settings.Window.Height, 420, 4320);
        settings.Window.RightPanelWidth = ClampFinite(settings.Window.RightPanelWidth, 240, 1200, 360);
        settings.Window.BottomPanelHeight = ClampFinite(settings.Window.BottomPanelHeight, WindowLayoutSettings.MinimumBottomPanelHeight, 800, 140);
        if (!Enum.IsDefined(settings.Window.WorkspaceMode)) settings.Window.WorkspaceMode = WorkspaceMode.Player;
        settings.SchemaVersion = AppSettings.CurrentSchemaVersion;
        return settings;
    }

    private static double ClampFinite(double value, double minimum, double maximum, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    private static readonly string PortableBaseDirectory =
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

    private static bool TryGetFullPath(string value, out string fullPath)
    {
        try
        {
            fullPath = Path.GetFullPath(value);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or System.Security.SecurityException or IOException)
        {
            fullPath = string.Empty;
            return false;
        }
    }

    private static string ResolveStoredPath(string value) =>
        Path.GetFullPath(Path.IsPathRooted(value) ? value : Path.Combine(PortableBaseDirectory, value));

    /// <summary>
    /// Paths inside the application folder are stored relative to the executable so a
    /// copied portable folder keeps working on another drive or machine. External
    /// absolute paths are preserved only when the user explicitly points outside the app.
    /// </summary>
    private static string ToPortableStoredPath(string fullPath)
    {
        var normalized = Path.TrimEndingDirectorySeparator(fullPath);
        if (normalized.Equals(PortableBaseDirectory, StringComparison.OrdinalIgnoreCase)) return ".";
        if (normalized.StartsWith(PortableBaseDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            return Path.GetRelativePath(PortableBaseDirectory, normalized);
        return normalized;
    }

    private static string? NormalizeExistingDirectory(string? value, string field, bool portableRelative)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        if (!TryGetFullPath(ResolveStoredPathSafe(trimmed), out var fullPath)) return ResetStaleDirectory(field, trimmed);
        if (Directory.Exists(fullPath))
            return portableRelative ? ToPortableStoredPath(fullPath) : fullPath;
        return ResetStaleDirectory(field, trimmed);
    }

    private static string ResolveStoredPathSafe(string value)
    {
        try { return ResolveStoredPath(value); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or System.Security.SecurityException or IOException)
        {
            return value;
        }
    }

    private static string? ResetStaleDirectory(string field, string original)
    {
        _ = AppLog.WriteAsync("warning", "settings", "SETTINGS_STALE_DIRECTORY_FALLBACK",
            $"{field} does not exist and was reset to the portable default: {original}");
        return null;
    }

    private static string? NormalizeExistingUserFolder(string? value, string field) =>
        NormalizeExistingDirectory(value, field, portableRelative: false);

    private static string? NormalizeExistingModelFile(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        // Bare file names are resolved against the portable models directory by
        // VoxNexusRuntimePaths; only paths that can go stale across machines are checked.
        if (!Path.IsPathRooted(trimmed) && string.IsNullOrEmpty(Path.GetDirectoryName(trimmed))) return trimmed;
        if (!TryGetFullPath(ResolveStoredPathSafe(trimmed), out var fullPath)) return ResetStaleModel(trimmed);
        if (File.Exists(fullPath)) return ToPortableStoredPath(fullPath);
        return ResetStaleModel(trimmed);
    }

    private static string? ResetStaleModel(string original)
    {
        _ = AppLog.WriteAsync("warning", "settings", "SETTINGS_STALE_MODEL_FALLBACK",
            $"VoxNexusModelPath does not exist and was reset to the portable default: {original}");
        return null;
    }
}
