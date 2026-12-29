using AIplayer.Playback;
using AIplayer.Asr;
using System.Text.Json.Serialization;

namespace AIplayer.Settings;

public enum AppTheme { System, Light, Dark }
public enum AppLanguage { Default, English, Korean, Japanese, Chinese }
public enum AsrDevice { Auto, Cpu, Cuda }
// Legacy 3.4.x setting kept for settings.json compatibility; Cohere Transcribe
// 2.0 and Parakeet provide native word timestamps and need no forced aligner.
public enum AsrAlignerDevice { Auto, Cpu, Cuda }
public enum AsrPrecision { Auto, Float32, Float16, BFloat16, Int8 }
public enum ThinkingLevel { Default, Off, Low, Medium, High, XHigh, Max }

// VoxNexus-MT runs through its native CLI. Auto enables GPU offload when the
// runtime supports it and transparently falls back to CPU when a worker fails.
public enum VoxNexusAcceleration { Auto, Cpu, Gpu }

// How subtitle text is translated: through a general chat LLM that returns a JSON
// batch, or through a dedicated translation model such as Hy-MT3 that takes one
// segment and returns the translated text only.
public enum TranslationEngine { Llm, TranslationModel }

// Translation speed/quality preset. Fast uses less context and larger batches,
// Quality uses more surrounding cues and smaller, more careful batches.
public enum TranslationQualityMode { Fast, Balanced, Quality }

// What happens to subtitles when playback starts: nothing automatic, or the offline
// pipeline (ASR + optional translation) runs and reveals cues as they are produced.
public enum PlaybackCaptionMode { Manual, Auto }

// Two workspace layouts that can be switched at any time: a clean player that hides
// the side panel and timeline, and a subtitle-editing layout that shows both.
public enum WorkspaceMode { Player, SubtitleEdit }

public sealed class AppSettings
{
    // Schema 12 adds hardware-based ASR/translation presets and the Qwen3-ASR 0.6B model.
    // Schema 13 adds the compact player layout. Schema 14 records the workspace mode
    // (player vs. subtitle editing) so the two layouts switch and persist as one unit.
    // Schema 15 records the forced-aligner device (Auto follows the ASR device).
    // Schema 16 adds the diagnostics performance-history toggle (default on).
    // Schema 17 adds the translation quality preset and first-run setup-guide dismissal.
    // Schema 18 migrates legacy Qwen3/aligner settings to the Cohere 2B / Qwen3-ASR 1.7B / Parakeet model set.
    public const int CurrentSchemaVersion = 18;
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public PlaybackSettings Playback { get; set; } = new();
    public SubtitleSettings Subtitle { get; set; } = new();
    public AsrSettings Asr { get; set; } = new();
    public NetworkSettings Network { get; set; } = new();
    public CaptureSettings Capture { get; set; } = new();
    public LlmSettings Llm { get; set; } = new();
    public DevicePresetSettings DevicePreset { get; set; } = new();
    public GeneralSettings General { get; set; } = new();
    public DiagnosticsSettings Diagnostics { get; set; } = new();
    public WindowLayoutSettings Window { get; set; } = new();
}

public sealed class DiagnosticsSettings
{
    // Writes only model/device/RTF/memory samples, never media names or paths.
    public bool RecordPerformanceHistory { get; set; } = true;
}

public sealed class PlaybackSettings
{
    public string Renderer { get; set; } = "gpu-next";
    public HardwareDecoder HardwareDecoder { get; set; } = HardwareDecoder.Auto;
    public HdrOutputMode HdrOutput { get; set; } = HdrOutputMode.Auto;
    public RtxVideoSuperResolutionMode RtxVideoSuperResolution { get; set; } = RtxVideoSuperResolutionMode.Auto;
    public double DefaultVolume { get; set; } = 100;
    public double PlaybackRate { get; set; } = 1;
    public double SeekIntervalSeconds { get; set; } = 5;
    public bool UseLargeToolbarIcons { get; set; }
    public string? DefaultAudioLanguage { get; set; }
    public string? DefaultSubtitleLanguage { get; set; }
    public bool ShowSubtitles { get; set; } = true;
}

public sealed class SubtitleSettings
{
    public const string DefaultFontFamily = "Noto Sans CJK JP";
    public string FontFamily { get; set; } = DefaultFontFamily;
    public double FontSize { get; set; } = 42;
    public string Color { get; set; } = "#FFFFFFFF";
    public string Background { get; set; } = "#80000000";
    public double Outline { get; set; } = 2;
    public int BottomMargin { get; set; } = 45;
    public string Encoding { get; set; } = "utf-8";
    // Display-only subtitle delay in milliseconds; positive values show subtitles later.
    public const int MinimumSyncOffsetMs = -3000;
    public const int MaximumSyncOffsetMs = 3000;
    public int SyncOffsetMs { get; set; }
    public SegmentationSettings Segmentation { get; set; } = new();
}

public sealed class SegmentationSettings
{
    public double MinimumCueSeconds { get; set; } = 1;
    public double MaximumCueSeconds { get; set; } = 6;
    public int MaximumLines { get; set; } = 2;
    public int TargetCharactersPerLine { get; set; } = 24;
    public double SilenceSplitSeconds { get; set; } = 0.6;
    public double MaximumCharactersPerSecond { get; set; } = 20;
}

public sealed class AsrSettings
{
    public const string DefaultModelId = AsrRuntimePaths.AsrModelFileName;

    // Custom asr-worker folder holding crispasr, ffmpeg, and models. Null uses
    // the default folder beside the executable.
    public string? WorkerDirectory { get; set; }
    // Active speech recognition model: Cohere Transcribe 2.0 2B, Qwen3-ASR 1.7B or Parakeet.
    [JsonConverter(typeof(AsrModelChoiceJsonConverter))]
    public AsrModelChoice Model { get; set; } = AsrModelChoice.CohereTranscribe2B;
    public string? ModelPath { get; set; } = DefaultModelId;
    // Legacy field from Qwen3 builds; null for all supported models.
    public string? AlignerPath { get; set; }
    // Derived at runtime from WorkerDirectory; never persisted because an absolute
    // path from another machine or folder would become stale after copying the app.
    [JsonIgnore]
    public string CrispAsrRuntimeDirectory { get; set; } = AsrRuntimePaths.CrispAsrRuntimeDirectory;
    public AsrDevice Device { get; set; } = AsrDevice.Auto;
    public AsrAlignerDevice AlignerDevice { get; set; } = AsrAlignerDevice.Auto;
    public AsrPrecision Precision { get; set; } = AsrPrecision.Auto;
    public string Language { get; set; } = "auto";
    public bool UseVad { get; set; } = true;
    public double ChunkDurationSeconds { get; set; } = 30;
    public PlaybackCaptionMode PlaybackCaptions { get; set; } = PlaybackCaptionMode.Manual;
    public bool GenerateSubtitles { get; set; }
}

public sealed class NetworkSettings
{
    public int TimeoutSeconds { get; set; } = 30;
    public string? Proxy { get; set; }
    public List<WebDavServerSettings> WebDavServers { get; set; } = [];
}

public sealed class WebDavServerSettings
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;
    public string Authentication { get; set; } = "Basic";

    // Read only for migrating settings created before connection details moved to Windows Credential Manager.
    [JsonPropertyName("Url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyUrl { get; set; }

    [JsonPropertyName("Username")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyUsername { get; set; }
}

public sealed class CaptureSettings
{
    public string? CaptureFolder { get; set; }
    public string? CameraDeviceId { get; set; }
    public string? MicrophoneDeviceId { get; set; }
    public int Width { get; set; } = 1920;
    public int Height { get; set; } = 1080;
    public int FrameRate { get; set; } = 30;
    public double CaptionFontSize { get; set; } = 32;
    public string CaptionTextColor { get; set; } = "#FFFFFFFF";
    public string CaptionBackgroundColor { get; set; } = "#A0000000";
    public string CaptionPosition { get; set; } = "Bottom";
    public int CaptionMaximumLines { get; set; } = 2;
    public double WindowsCaptionFontSize { get; set; } = 20;
    public bool WindowsCaptionTranslationOnly { get; set; }
    public bool WindowsCaptionShowPrevious { get; set; } = true;
    public int WindowsCaptionPreviousSentenceCount { get; set; } = 1;
}

public sealed class DevicePresetSettings
{
    // Set after the device preset has been evaluated once. Manual flags preserve
    // user-picked ASR / translation choices across restarts.
    public bool Applied { get; set; }
    public bool AsrManuallySet { get; set; }
    public bool TranslationManuallySet { get; set; }
    public string? GpuName { get; set; }
    public long VramMegabytes { get; set; }
    public bool CudaAvailable { get; set; }
    public string Tier { get; set; } = string.Empty;
}

public sealed class LlmSettings
{
    public const string DefaultTranslationLanguage = "English";
    public const string DefaultVoxNexusModel = "VoxNexus-MT-0.6B-Q4_0";
    public const string DefaultLocalProvider = "VoxNexus";

    public string Provider { get; set; } = "VoxNexus";
    public string? Model { get; set; } = DefaultVoxNexusModel;
    public ThinkingLevel ThinkingLevel { get; set; } = ThinkingLevel.Default;
    public string TranslationLanguage { get; set; } = DefaultTranslationLanguage;
    public TranslationEngine TranslationEngine { get; set; } = TranslationEngine.Llm;
    public TranslationQualityMode TranslationQuality { get; set; } = TranslationQualityMode.Balanced;
    // Optional endpoint override for local providers such as llama.cpp, Ollama,
    // and LM Studio. Null uses the provider's built-in default.
    public string? BaseUrl { get; set; }
    // Optional overrides for the bundled VoxNexus runtime executable directory
    // and GGUF model. Empty uses asr-worker\voxnexus and asr-worker\models.
    public string? VoxNexusRuntimeDirectory { get; set; }
    public string? VoxNexusModelPath { get; set; }
    public VoxNexusAcceleration VoxNexusAcceleration { get; set; } = VoxNexusAcceleration.Auto;
    public bool TranslateSubtitles { get; set; }
    // Optional terminology table, one "source=target" pair per line. Protected
    // during sentence translation and restored before cues are displayed.
    public string Glossary { get; set; } = string.Empty;
    public Dictionary<string, List<string>> CachedModels { get; set; } = [];
}

public sealed class GeneralSettings
{
    public const string DefaultUiFontFamily = "Noto Sans CJK JP";
    public const AppTheme DefaultTheme = AppTheme.Dark;

    public AppLanguage Language { get; set; } = AppLanguage.Default;
    public AppTheme Theme { get; set; } = DefaultTheme;
    public string UiFontFamily { get; set; } = DefaultUiFontFamily;
    public int RecentMediaCount { get; set; } = 20;
    public bool ResumePlayback { get; set; } = true;
    public string? DefaultFolder { get; set; }
    // Signature of missing offline components the user already chose to skip at
    // startup. A different missing set shows the setup guide again.
    public string? SetupGuideDismissedSignature { get; set; }
    public Dictionary<string, string> Shortcuts { get; set; } = ShortcutActions.CreateDefaults();
}

public sealed class WindowLayoutSettings
{
    public const double MinimumBottomPanelHeight = 64;

    public bool HasPlacement { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 820;
    public bool IsMaximized { get; set; }
    public WorkspaceMode WorkspaceMode { get; set; } = WorkspaceMode.Player;
    public bool IsRightPanelVisible { get; set; }
    public bool IsBottomPanelVisible { get; set; }
    public bool IsStatusPanelVisible { get; set; } = true;
    public double RightPanelWidth { get; set; } = 360;
    public double BottomPanelHeight { get; set; } = 140;
}
