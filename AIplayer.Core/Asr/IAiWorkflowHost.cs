using System.Globalization;
using AIplayer.Llm;
using AIplayer.Playback;
using AIplayer.Settings;
using AIplayer.Subtitle;
using AIplayer.Subtitle.Editing;

namespace AIplayer.Asr;

public enum AiUiPriority { Low, Normal }

/// <summary>Playback facts the AI pipeline needs; implemented by the mpv engine adapter.</summary>
public interface IAiPlayback
{
    PlaybackState State { get; }
    TimeSpan Duration { get; }
    string? CurrentSource { get; }
    MediaTrack? GetSelectedAudioTrack();
}

/// <summary>
/// WinUI-independent boundary between the Core orchestration pipeline and the
/// desktop shell. Dialogs are expressed as semantic requests (summary style,
/// summary result) so Core never references ContentDialog or XAML types.
/// </summary>
public interface IAiWorkflowHost
{
    AppSettings Settings { get; }
    Task StartupPreparation => Task.CompletedTask;
    SubtitleDocument Document { get; }
    bool IsSubtitleDiscoveryPending { get; }
    SubtitleDisplayMode? CurrentSubtitleDisplayMode { get; }
    IReadOnlyDictionary<string, string>? CurrentHttpHeaders { get; }
    HttpClientHandler? CreateRemoteMediaHttpHandler();
    long CurrentPlaybackPositionMicroseconds { get; }
    double ViewWidth { get; }
    double ViewHeight { get; }
    bool IsOnUiThread { get; }
    void PostToUi(Action action, AiUiPriority priority = AiUiPriority.Normal);
    string Localize(string key);
    string FormatLocalized(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Localize(key), arguments);

    void BindDocument(SubtitleDocument document);
    void SetSubtitleDisplayMode(SubtitleDisplayMode displayMode, bool refreshOverlay);
    void ShowSubtitlePanel();
    void DrawTimeline();
    void ScheduleSubtitleOverlaySync(bool force = false);
    void ScheduleGeneratedSubtitleUiRefresh();
    void EnableGeneratedSubtitleOverlay();
    void ExecuteSubtitleCommand(IUndoableSubtitleCommand command);
    void SetStatus(string message);
    void SetCompleteSubtitleExportState(bool ready);
    void SetAiOperationRunning(bool running);
    void SetAiFeatureState(bool generateEnabled, bool translateEnabled, bool generationRunning, bool translationRunning);

    /// <summary>Lets the user pick the summary level; null means cancelled.</summary>
    Task<SummaryKind?> PickSummaryKindAsync(string title, string header, string primaryText);
    /// <summary>Shows the finished summary with an action to copy it to the clipboard.</summary>
    Task ShowSummaryDialogAsync(string title, string summary);
    Task ShowMessageAsync(string title, string message);
}