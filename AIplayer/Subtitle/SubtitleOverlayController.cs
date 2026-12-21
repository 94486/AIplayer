using System.Collections.Concurrent;
using AIplayer.Playback;
using AIplayer.Settings;
using AIplayer.Subtitle.Writing;
using Microsoft.UI.Dispatching;

namespace AIplayer.Subtitle;

/// <summary>
/// Synchronizes the editable subtitle document with mpv's native subtitle track and
/// manages the lightweight OSD path used while subtitles are generated in real time.
/// </summary>
internal sealed class SubtitleOverlayController : IDisposable
{
    private readonly MpvPlaybackEngine _playback;
    private readonly Func<SubtitleDocument> _document;
    private readonly Func<AppSettings> _settings;
    private readonly Func<SubtitleDisplayMode?> _displayMode;
    private readonly Func<int?> _selectedNativeTrackId;
    private readonly Func<long> _playbackPositionMicroseconds;
    private readonly Action<bool> _visibilityChanged;
    private readonly Action<string> _setStatus;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly SemaphoreSlim _overlayWriteLock = new(1, 1);
    private readonly object _syncGate = new();
    // Windows keeps the ASS file locked while mpv has the track loaded, so every update
    // gets a fresh file name. The engine removes the previous editor track and this
    // controller deletes the retired file once mpv releases it.
    private readonly string _editorOverlayDirectory = ResolveOverlayDirectory();
    private readonly string _editorOverlayPrefix = $"AIplayer-{Environment.ProcessId}-{Guid.NewGuid():N}";
    private readonly ConcurrentDictionary<string, byte> _ownedOverlayFiles = new(StringComparer.OrdinalIgnoreCase);
    private string? _editorOverlayPath;
    private int _editorOverlaySequence;
    private CancellationTokenSource? _syncCancellation;
    private string? _renderedContent;
    private string? _renderedFontFamily;
    private SubtitleDisplayMode? _renderedDisplayMode;
    private bool _generatedOsdConfigured;
    private Guid? _generatedOsdCueId;
    private string? _generatedOsdText;
    private SubtitleCue? _liveCaption;
    private bool _disposed;

    public SubtitleOverlayController(
        MpvPlaybackEngine playback,
        Func<SubtitleDocument> document,
        Func<AppSettings> settings,
        Func<SubtitleDisplayMode?> displayMode,
        Func<int?> selectedNativeTrackId,
        Func<long> playbackPositionMicroseconds,
        Action<bool> visibilityChanged,
        Action<string> setStatus,
        DispatcherQueue dispatcherQueue)
    {
        _playback = playback;
        _document = document;
        _settings = settings;
        _displayMode = displayMode;
        _selectedNativeTrackId = selectedNativeTrackId;
        _playbackPositionMicroseconds = playbackPositionMicroseconds;
        _visibilityChanged = visibilityChanged;
        _setStatus = setStatus;
        _dispatcherQueue = dispatcherQueue;
    }

    public bool IsGeneratedOverlayActive { get; private set; }

    /// <summary>
    /// Receives the same generated caption text for playback surfaces that cannot
    /// show mpv's OSD, such as the audio-only artwork view.
    /// </summary>
    public Action<string?>? AlternateCaptionPresenter { get; set; }

    public void ResetForDocument()
    {
        ClearGeneratedOsd(force: true);
        IsGeneratedOverlayActive = false;
        _liveCaption = null;
        CancelPendingSync();
        _renderedContent = null;
        _renderedFontFamily = null;
        _renderedDisplayMode = null;
    }

    public void InvalidateGeneratedCue()
    {
        _generatedOsdCueId = null;
        _generatedOsdText = null;
    }

    public void DisableGeneratedOverlay()
    {
        IsGeneratedOverlayActive = false;
        _liveCaption = null;
        ClearGeneratedOsd(force: true);
    }

    /// <summary>
    /// Pins the newest live-translated segment on screen until the next one
    /// arrives, like Windows captions, while its recorded cue keeps its own
    /// timeline for playback and saving.
    /// </summary>
    public void ShowLiveCaption(SubtitleCue? cue)
    {
        _liveCaption = cue;
        if (!IsGeneratedOverlayActive) return;
        RefreshGeneratedOsd(_playbackPositionMicroseconds());
    }

    public void ScheduleSync(bool force = false)
    {
        if (_disposed || _displayMode() is null || !_playback.IsAvailable ||
            _playback.CurrentSource is null || _document().ActiveTrack is null) return;
        if (IsGeneratedOverlayActive)
        {
            RefreshGeneratedOsd(_playbackPositionMicroseconds());
            return;
        }

        CancelPendingSync();
        CancellationTokenSource cancellation;
        lock (_syncGate)
        {
            cancellation = new CancellationTokenSource();
            _syncCancellation = cancellation;
        }
        _ = SyncAsync(cancellation, force);
    }

    public void EnableGeneratedOverlay()
    {
        if (!_playback.IsAvailable) return;
        IsGeneratedOverlayActive = true;
        ClearGeneratedOsd(force: true);
        CancelPendingSync();
        TryPlayback(() =>
        {
            _playback.SetSubtitleVisibility(true);
            _playback.SelectTrack(MediaTrackType.Subtitle, null);
            _playback.ConfigureGeneratedSubtitleOsd(true);
            _generatedOsdConfigured = true;
        });
        var visible = _playback.AreSubtitlesVisible;
        _settings().Playback.ShowSubtitles = visible;
        _visibilityChanged(visible);
        RefreshGeneratedOsd(_playbackPositionMicroseconds());
    }

    public void ApplyVisibilityPreference()
    {
        var visible = _settings().Playback.ShowSubtitles;
        TryPlayback(() =>
        {
            _playback.SetSubtitleVisibility(visible);
            if (IsGeneratedOverlayActive)
            {
                _playback.SelectTrack(MediaTrackType.Subtitle, null);
                _playback.ConfigureGeneratedSubtitleOsd(visible);
                _generatedOsdConfigured = visible;
            }
            else if (visible)
            {
                _playback.RestoreSubtitleSelection(_selectedNativeTrackId(), _displayMode() is not null);
            }
        });
        _visibilityChanged(_playback.AreSubtitlesVisible);
        if (!IsGeneratedOverlayActive) return;
        if (visible) RefreshGeneratedOsd(_playbackPositionMicroseconds());
        else ClearGeneratedOsd();
    }

    public void RefreshGeneratedOsd(long positionMicroseconds)
    {
        if (!IsGeneratedOverlayActive || !_playback.IsAvailable) return;
        if (!_settings().Playback.ShowSubtitles || _displayMode() is not { } displayMode)
        {
            ClearGeneratedOsd();
            return;
        }

        // While Gemini 4 Live Translate streams, the newest segment is shown until
        // the next one arrives instead of waiting for its recorded cue time.
        // Positive offset delays captions (cue appears later); live pinned
        // captions are already in real time and are not offset.
        var lookupPosition = Math.Max(0, positionMicroseconds - _settings().Subtitle.SyncOffsetMs * 1000L);
        var cue = _liveCaption ?? _document().FindActiveCue(lookupPosition);
        var text = cue?.GetDisplayText(displayMode).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (cue is null || string.IsNullOrWhiteSpace(text))
        {
            ClearGeneratedOsd();
            return;
        }
        if (_generatedOsdCueId == cue.Id && string.Equals(_generatedOsdText, text, StringComparison.Ordinal)) return;

        _generatedOsdCueId = cue.Id;
        _generatedOsdText = text;
        _generatedOsdConfigured = true;
        AlternateCaptionPresenter?.Invoke(text);
        TryPlayback(() => _playback.ShowSubtitleOsdText(text));
    }

    public void ClearGeneratedOsd(bool force = false)
    {
        var wasShowing = _generatedOsdCueId is not null || _generatedOsdText is not null;
        var shouldClear = force || wasShowing || _generatedOsdConfigured;
        _generatedOsdConfigured = false;
        _generatedOsdCueId = null;
        _generatedOsdText = null;
        if (!shouldClear) return;
        AlternateCaptionPresenter?.Invoke(null);
        if (_playback.IsAvailable) TryPlayback(_playback.ClearSubtitleOsdText);
    }

    public void CancelPendingSync()
    {
        CancellationTokenSource? cancellation;
        lock (_syncGate)
        {
            cancellation = _syncCancellation;
            _syncCancellation = null;
            if (cancellation is null) return;
            cancellation.Cancel();
        }
    }

    private async Task SyncAsync(CancellationTokenSource cancellation, bool force)
    {
        var cancellationToken = cancellation.Token;
        try
        {
            await Task.Delay(150, cancellationToken);
            var document = _document();
            var track = document.ActiveTrack;
            if (track is null) return;
            var fontFamily = _settings().Subtitle.FontFamily;
            var displayMode = _displayMode() ?? SubtitleDisplayMode.Original;
            var cues = track.Cues
                .Select(cue => new AssCueSnapshot(cue.Id, cue.StartMicroseconds, cue.EndMicroseconds,
                    cue.GetDisplayText(displayMode), cue.Style, cue.Speaker))
                .OrderBy(cue => cue.StartMicroseconds)
                .ToArray();
            var content = await Task.Run(
                () => AssWriter.Write(cues, track.NativeHeader, fontFamily), cancellationToken).ConfigureAwait(false);
            if (!ReferenceEquals(_document(), document)) return;
            var contentChanged = !string.Equals(content, _renderedContent, StringComparison.Ordinal);
            var fontChanged = !string.Equals(fontFamily, _renderedFontFamily, StringComparison.OrdinalIgnoreCase);
            var displayModeChanged = displayMode != _renderedDisplayMode;

            if (!contentChanged && !fontChanged && (displayModeChanged || force) && _playback.RestoreEditorSubtitleAfterSeek())
            {
                _renderedDisplayMode = displayMode;
                return;
            }
            if (!force && !contentChanged && !fontChanged && !displayModeChanged) return;

            await _overlayWriteLock.WaitAsync(cancellationToken);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(_document(), document)) return;
                var overlayPath = CreateEditorOverlayPath();
                try
                {
                    await WriteOverlayFileAsync(overlayPath, content, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(_document(), document))
                    {
                        ScheduleOverlayCleanup(overlayPath);
                        return;
                    }
                    _playback.UpdateEditorSubtitle(overlayPath);
                }
                catch
                {
                    ScheduleOverlayCleanup(overlayPath);
                    throw;
                }
                var previousPath = _editorOverlayPath;
                _editorOverlayPath = overlayPath;
                _renderedContent = content;
                _renderedFontFamily = fontFamily;
                _renderedDisplayMode = displayMode;
                if (previousPath is not null) ScheduleOverlayCleanup(previousPath);
            }
            finally
            {
                _overlayWriteLock.Release();
            }
        }
        catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        catch (Exception exception)
        {
            _ = AIplayer.Diagnostics.AppLog.WriteAsync("warning", "subtitle", "SUBTITLE_OVERLAY_UPDATE_ERROR", exception.Message, exception);
            _dispatcherQueue.TryEnqueue(() => _setStatus($"Subtitle overlay update failed: {exception.Message}"));
        }
        finally
        {
            lock (_syncGate)
            {
                if (ReferenceEquals(_syncCancellation, cancellation)) _syncCancellation = null;
                cancellation.Dispose();
            }
        }
    }

    private string CreateEditorOverlayPath()
    {
        var path = Path.Combine(
            _editorOverlayDirectory, $"{_editorOverlayPrefix}-{++_editorOverlaySequence}.ass");
        _ownedOverlayFiles[path] = 0;
        return path;
    }

    // Prefer the portable app's own cache directory; some security suites deny
    // unsigned desktop apps access to the shared user Temp folder. Fall back to
    // LocalAppData for read-only installs, then to Temp as a last resort.
    private static string ResolveOverlayDirectory()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Cache"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIplayer", "Cache"),
            Path.Combine(Path.GetTempPath(), "AIplayer")
        };
        foreach (var candidate in candidates)
        {
            try
            {
                Directory.CreateDirectory(candidate);
                var probe = Path.Combine(candidate, $".write-probe-{Guid.NewGuid():N}");
                File.WriteAllText(probe, string.Empty);
                File.Delete(probe);
                CleanupStaleOverlayFiles(candidate);
                return candidate;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return Path.GetTempPath();
    }

    // Overlay files left behind by a crash or by mpv holding the file during shutdown
    // are removed on the next launch once their owning process is gone.
    private static void CleanupStaleOverlayFiles(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "AIplayer-*-*.ass"))
            {
                var parts = Path.GetFileNameWithoutExtension(file).Split('-');
                if (parts.Length < 4 || !int.TryParse(parts[1], out var ownerPid) ||
                    ownerPid == Environment.ProcessId) continue;
                var ownerRunning = false;
                try
                {
                    using var owner = System.Diagnostics.Process.GetProcessById(ownerPid);
                    ownerRunning = string.Equals(owner.ProcessName, "AIplayer", StringComparison.OrdinalIgnoreCase);
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }

                if (!ownerRunning)
                {
                    try { File.Delete(file); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    private void ScheduleOverlayCleanup(string path)
    {
        // mpv processes sub-remove asynchronously; retry briefly until the file handle
        // is released, then delete the retired overlay so Temp does not accumulate files.
        _ = Task.Run(async () =>
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    _ownedOverlayFiles.TryRemove(path, out _);
                    return;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    await Task.Delay(100).ConfigureAwait(false);
                }
            }
        });
    }

    // A file may still be scanned or briefly locked by the OS right after creation;
    // retry a few times before surfacing a status error.
    private static async Task WriteOverlayFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await File.WriteAllTextAsync(path, content, new System.Text.UTF8Encoding(false), cancellationToken);
                return;
            }
            catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException) && attempt < 6)
            {
                await Task.Delay(40 * (attempt + 1), cancellationToken);
            }
        }
    }

    private void TryPlayback(Action action)
    {
        try { action(); }
        catch (Exception exception) { _dispatcherQueue.TryEnqueue(() => _setStatus(exception.Message)); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        CancelPendingSync();
        // A cancelled sync may still be unwinding; SemaphoreSlim without a wait handle
        // needs no unmanaged cleanup, so leave it for GC instead of racing a Dispose.
        foreach (var path in _ownedOverlayFiles.Keys)
        {
            try { File.Delete(path); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { AIplayer.Diagnostics.AppLog.Swallow(exception); }
        }
        _ownedOverlayFiles.Clear();
    }
}
