using AIplayer.Diagnostics;
using AIplayer.Hardware;
using AIplayer.Llm;
using AIplayer.Llm.Providers;
using AIplayer.Media;
using AIplayer.Network;
using AIplayer.Playback;
using AIplayer.Settings;
using AIplayer.Subtitle;
using AIplayer.Subtitle.Editing;
using System.Diagnostics;

namespace AIplayer.Asr;

internal sealed partial class AiWorkflowController
{
    private void UpdateAsrModelProgress(AsrEvent update)
    {
        if (update.Stage == "download" && update.Progress is { } progress)
        {
            var model = update.Message ?? "ASR";
            var modelProgress = update.ModelProgress ?? progress;
            _host.SetStatus(update.TotalBytes is > 0 && update.DownloadedBytes is { } downloaded
                ? F("StatusDownloadingAsrModel", model, modelProgress, FormatDownloadSize(downloaded), FormatDownloadSize(update.TotalBytes.Value))
                : F("StatusPreparingAsrDownload", model));
            return;
        }
        if (update.Stage == "loading")
        {
            _host.SetStatus(update.ElapsedSeconds is > 0 ? $"{L("StatusLoadingAsr")} ({update.ElapsedSeconds}s)" : L("StatusLoadingAsr"));
            return;
        }
        _host.SetStatus(L("StatusLoadingAsr"));
    }

    private void SetSubtitleGenerationStatus(double progress)
    {
        if (!_combinedProgress.UpdateSubtitle(progress)) _host.SetStatus(F("StatusGeneratingSubtitles", progress));
    }

    private void SetTranslationProgressStatus(int completed, int total)
    {
        if (!_combinedProgress.UpdateTranslation(completed, total)) _host.SetStatus(F("StatusTranslating", completed, total));
    }

    private void OnCombinedProgressChanged(object? sender, AiProgressChangedEventArgs e)
    {
        void Apply()
        {
            var progress = e.Progress;
            if (progress.SubtitleGenerationComplete)
            {
                var missing = GetMissingSubtitleRanges();
                if (missing.Count > 0)
                {
                    _host.SetStatus(F("StatusFillingMissingSubtitles", missing.Count));
                    return;
                }
                if (_completeSubtitleReady && _host.Document.ActiveTrack is { } readyTrack &&
                    (!TranslateEnabled || readyTrack.Cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText))))
                {
                    _host.SetStatus(WithInferenceSummary(F("StatusCompleteSubtitleReady", readyTrack.Cues.Count)));
                    return;
                }
            }
            _host.SetStatus(progress.SubtitleGenerationComplete
                ? progress.TranslationComplete
                    ? L("StatusSubtitlesAndTranslationComplete")
                    : F("StatusSubtitlesGeneratedAndTranslating", progress.TranslatedCount, progress.TranslationTotal)
                : F("StatusGeneratingSubtitlesAndTranslating", progress.SubtitleProgress,
                    progress.TranslatedCount, progress.TranslationTotal));
        }
        if (_host.IsOnUiThread) Apply();
        else _host.PostToUi(Apply, AiUiPriority.Low);
    }

    private IReadOnlyList<SubtitleTimeRange> GetMissingSubtitleRanges(SubtitleTrack? track = null)
    {
        var duration = Math.Max(0, _playback.Duration.Ticks / 10);
        if (duration <= 0) return [];
        return _subtitleCoverage.GetMissingRanges(duration, (track ?? _host.Document.ActiveTrack)?.Cues);
    }

    private void RefreshCompletionState(bool announceComplete = false)
    {
        void Apply()
        {
            var track = _host.Document.ActiveTrack;
            var ready = !_host.Document.HasCompletedFileSubtitles &&
                        _subtitleCoverage.CoversAll(Math.Max(0, _playback.Duration.Ticks / 10), track?.Cues);
            if (_completeSubtitleReady == ready) return;
            _completeSubtitleReady = ready;
            _host.SetCompleteSubtitleExportState(ready);
            if (ready && announceComplete)
                _host.SetStatus(WithInferenceSummary(F("StatusCompleteSubtitleReady", track?.Cues.Count ?? 0)));
        }
        if (_host.IsOnUiThread) Apply();
        else _host.PostToUi(Apply, AiUiPriority.Normal);
    }

    private void ScheduleAutoFillIfNeeded()
    {
        void Apply()
        {
            if (_autoFillScheduled || _autoFillCancelledByUser || !GenerateEnabled || IsSeekRestartPending ||
                _operationCancellation is not null || _host.IsSubtitleDiscoveryPending ||
                _host.Document.HasCompletedFileSubtitles) return;
            var source = _playback.CurrentSource;
            if (string.IsNullOrWhiteSpace(source)) return;
            var duration = Math.Max(0, _playback.Duration.Ticks / 10);
            if (duration <= 0) return;
            var document = _host.Document;
            var missing = _subtitleCoverage.GetMissingRanges(duration, document.ActiveTrack?.Cues);
            if (missing.Count == 0) return;
            var target = missing[0];
            if (_lastAutoFillStartMicroseconds == target.StartMicroseconds)
            {
                // The previous attempt at this exact gap produced no new coverage; stop
                // instead of re-running the same slice forever.
                _host.SetStatus(F("StatusIncompleteSubtitleRanges", missing.Count));
                return;
            }
            _lastAutoFillStartMicroseconds = target.StartMicroseconds;
            _autoFillScheduled = true;
            _ = ContinueAutoFillAsync(source, document, target.StartMicroseconds, target.EndMicroseconds);
        }
        if (_host.IsOnUiThread) Apply();
        else _host.PostToUi(Apply, AiUiPriority.Normal);
    }

    private async Task ContinueAutoFillAsync(string source, SubtitleDocument document,
        long startMicroseconds, long endMicroseconds)
    {
        var handedOff = false;
        try
        {
            await Task.Delay(SeekRestartDelay).ConfigureAwait(false);
            await DispatchSubtitleUiAsync(() =>
            {
                _autoFillScheduled = false;
                if (_autoFillCancelledByUser || !GenerateEnabled || IsSeekRestartPending || _operationCancellation is not null ||
                    _pipelineTask is { IsCompleted: false } || _host.IsSubtitleDiscoveryPending ||
                    _host.Document.HasCompletedFileSubtitles || !ReferenceEquals(_host.Document, document) ||
                    !string.Equals(_playback.CurrentSource, source, StringComparison.OrdinalIgnoreCase)) return;
                var duration = Math.Max(0, _playback.Duration.Ticks / 10);
                var missing = _subtitleCoverage.GetMissingRanges(duration, document.ActiveTrack?.Cues);
                if (missing.Count == 0)
                {
                    RefreshCompletionState(announceComplete: true);
                    return;
                }
                var target = missing[0];
                if (target.StartMicroseconds != startMicroseconds)
                {
                    _lastAutoFillStartMicroseconds = null;
                    handedOff = true;
                    ScheduleAutoFillIfNeeded();
                    return;
                }
                _host.SetStatus(F("StatusFillingMissingSubtitles", missing.Count));
                _ = AppLog.WriteAsync("info", "asr", "ASR_AUTOFILL_GAP",
                    FormattableString.Invariant($"start={target.StartMicroseconds}us end={target.EndMicroseconds}us missing={missing.Count} cues={document.ActiveTrack?.Cues.Count ?? 0}"));
                StartPipeline(target.StartMicroseconds, false, true, target.EndMicroseconds, isAutoFill: true);
            }, document, CancellationToken.None);
        }
        catch (OperationCanceledException swallowed) { AppLog.Swallow(swallowed); }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("warning", "asr", "ASR_AUTOFILL_GAP_ERROR", exception.Message, exception);
        }
        finally
        {
            if (!handedOff) _autoFillScheduled = false;
        }
    }

    private void QueueRecoverySave(SubtitleDocument document, bool force = false)
    {
        void Apply()
        {
            if (!ReferenceEquals(_host.Document, document) || document.IsLoadedFromFile ||
                document.ActiveTrack is not { Cues.Count: > 0 }) return;
            var source = _playback.CurrentSource;
            if (!SubtitleRecoveryStore.IsLocalMediaPath(source)) return;
            var now = DateTimeOffset.UtcNow;
            if (!force && now - _lastRecoverySaveAt < TimeSpan.FromSeconds(2)) return;
            _lastRecoverySaveAt = now;
            var snapshot = SubtitleRecoveryStore.CreateSnapshot(source!, document.ActiveTrack);
            if (snapshot is not null) _ = SaveRecoverySnapshotAsync(source!, snapshot);
        }
        if (_host.IsOnUiThread) Apply();
        else _host.PostToUi(Apply, AiUiPriority.Low);
    }

    private static async Task SaveRecoverySnapshotAsync(string source, SubtitleRecoverySnapshot snapshot)
    {
        try
        {
            await SubtitleRecoveryStore.SaveSnapshotAsync(source, snapshot).ConfigureAwait(false);
        }
        catch (OperationCanceledException swallowed) { AppLog.Swallow(swallowed); }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("warning", "subtitle", "SUBTITLE_RECOVERY_SAVE_ERROR", exception.Message, exception);
        }
    }

    private void SetRetryableOperation(AiRetryRequest? retry)
    {
        _retryableOperation = retry;
    }

    private void PublishFeatureState() =>
        _host.SetAiFeatureState(GenerateEnabled, TranslateEnabled, _generationRunning, _translationRunning);

    private void RefreshOperationMenus()
    {
        var running = _operationCancellation is not null || IsSeekRestartPending;
        _host.SetAiOperationRunning(running);
        PublishFeatureState();
        if (!running) FlushPendingRetranslations();
    }

    private bool IsRetryStillValid(AiRetryRequest retry) =>
        ReferenceEquals(_host.Document, retry.Document) &&
        (retry.Kind != AiRetryOperationKind.SubtitlePipeline ||
         string.Equals(_playback.CurrentSource, retry.Source, StringComparison.OrdinalIgnoreCase));

    private ILlmProvider CreateLlmProvider()
    {
        var provider = new LlmProviderFactory(new WindowsCredentialService()).Create(_host.Settings.Llm);
        if (provider is not VoxNexusProvider)
            RuntimeResourceStatus.ReportTranslation(provider.Id, "External", 1);
        return provider;
    }

    private static long FindGenerationStartMicroseconds(SubtitleTrack track, long requestedStartMicroseconds)
    {
        var cursor = Math.Max(0, requestedStartMicroseconds);
        foreach (var cue in track.Cues.OrderBy(cue => cue.StartMicroseconds))
        {
            if (cue.EndMicroseconds <= cursor) continue;
            if (cue.StartMicroseconds > cursor) break;
            cursor = Math.Max(cursor, cue.EndMicroseconds);
        }
        return cursor;
    }

    private static bool IsAlreadyGeneratedCue(SubtitleTrack track, AsrSegment segment)
    {
        return IsAlreadyGeneratedCue(track, segment.StartMicroseconds, segment.EndMicroseconds, segment.Text);
    }

    private static bool IsAlreadyGeneratedCue(SubtitleTrack track, long startMicroseconds,
        long endMicroseconds, string text)
    {
        var start = Math.Max(0, startMicroseconds);
        var end = Math.Max(start + 1, endMicroseconds);
        var duration = end - start;
        var normalized = text.Trim();
        foreach (var existing in track.Cues)
        {
            var overlap = Math.Min(end, existing.EndMicroseconds) - Math.Max(start, existing.StartMicroseconds);
            if (overlap <= 0) continue;
            if (string.Equals(existing.Text.Trim(), normalized, StringComparison.OrdinalIgnoreCase)) return true;
            var existingDuration = Math.Max(1, existing.EndMicroseconds - existing.StartMicroseconds);
            if (overlap >= Math.Max(1, Math.Min(duration, existingDuration) / 2) &&
                overlap >= Math.Max(1, duration / 3)) return true;
        }
        return false;
    }

    /// <summary>Appends smoothed RTF / translation throughput to completion statuses.</summary>
    private static string WithInferenceSummary(string message)
    {
        var rtf = InferenceMetrics.AsrRtf;
        var cps = InferenceMetrics.MtCharactersPerSecond;
        if (rtf <= 0 && cps <= 0) return message;
        var parts = new List<string>(3) { message };
        if (rtf > 0) parts.Add($"RTF {rtf.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
        if (cps > 0) parts.Add($"MT {cps.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} chars/s");
        return string.Join(" · ", parts);
    }

    private static string FormatDownloadSize(long bytes) => bytes >= 1_073_741_824
        ? $"{bytes / 1_073_741_824d:0.00} GB"
        : $"{bytes / 1_048_576d:0.0} MB";

    private string L(string key) => _host.Localize(key);
    private string F(string key, params object[] arguments) => _host.FormatLocalized(key, arguments);

    private void RecordPipelineSession(string sessionId, TimeSpan elapsed, bool success, bool cancelled, string? errorCode,
        string kind = "subtitle_pipeline")
    {
        try
        {
            var resource = RuntimeResourceStatus.SnapshotCached();
            var settings = _host.Settings;
            var track = _host.Document.ActiveTrack;
            var asrDevice = _asrEngine.ActiveModelName is null
                ? (settings.Asr.Device == AsrDevice.Cpu ? "CPU" : settings.Asr.Device == AsrDevice.Cuda ? "CUDA" : "Auto")
                : (_asrEngine.SessionUsesGpu ? "CUDA" : "CPU");
            var alignerDevice = _asrEngine.ActiveModelName is null
                ? settings.Asr.AlignerDevice.ToString()
                : $"{_asrEngine.ActiveAlignerDevice} ({(_asrEngine.AlignerUsesGpu ? "CUDA" : "CPU")})";
            var translationBackend = resource.TranslationBackend
                ?? (settings.Llm.Provider.Equals("VoxNexus", StringComparison.OrdinalIgnoreCase)
                    ? settings.Llm.VoxNexusAcceleration.ToString()
                    : "External");
            PerformanceTelemetry.RecordSession(new PerformanceEvent
            {
                Timestamp = DateTimeOffset.UtcNow,
                SessionId = sessionId,
                Kind = kind,
                Success = success,
                Cancelled = cancelled,
                DurationMs = (long)elapsed.TotalMilliseconds,
                MediaDurationSeconds = Math.Round(Math.Max(0, _playback.Duration.TotalSeconds), 2),
                AsrModel = _asrEngine.ActiveModelName ?? settings.Asr.Model.ToString(),
                AsrDevice = asrDevice,
                AlignerDevice = alignerDevice,
                AsrMs = InferenceMetrics.AsrMs,
                AsrRtf = InferenceMetrics.AsrRtf > 0 ? Math.Round(InferenceMetrics.AsrRtf, 4) : null,
                TranslationProvider = settings.Llm.Provider,
                TranslationBackend = translationBackend,
                TranslationMs = InferenceMetrics.MtMs,
                TranslationCharsPerSecond = InferenceMetrics.MtCharactersPerSecond > 0
                    ? Math.Round(InferenceMetrics.MtCharactersPerSecond, 1)
                    : null,
                Cues = track?.Cues.Count ?? 0,
                TranslatedCues = track?.Cues.Count(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText)) ?? 0,
                WorkingSetMb = resource.WorkingSetMegabytes,
                PrivateMb = resource.PrivateMemoryMegabytes,
                GpuTotalMb = resource.Gpu?.TotalMegabytes,
                GpuUsedMb = resource.Gpu?.UsedMegabytes,
                GpuFreeMb = resource.Gpu?.FreeMegabytes,
                FallbackReason = _asrEngine.LastFallbackReason ?? resource.FallbackReason,
                ErrorCode = errorCode
            });
        }
        catch (Exception exception)
        {
            // Telemetry must never fail a subtitle run.
            AppLog.Swallow(exception);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _combinedProgress.ProgressChanged -= OnCombinedProgressChanged;
        try
        {
            await CancelAsync().WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch (TimeoutException exception)
        {
            await AppLog.WriteAsync("warning", "shutdown", "AI_PIPELINE_SHUTDOWN_TIMEOUT", exception.Message, exception);
        }
        _operationCancellation?.Dispose();
        _operationCancellation = null;
        await _asrEngine.DisposeAsync();
        // VoxNexus workers are cached process-wide and own child processes with
        // redirected pipes; shut them down explicitly so no CLI process survives
        // the application session.
        VoxNexusEngineCache.ShutdownAll();
    }

    private enum AiRetryOperationKind { SubtitlePipeline, Summary, Retranslation }
    private sealed record AiRetryRequest(AiRetryOperationKind Kind, SummaryKind SummaryKind, SubtitleDocument Document, string? Source, IReadOnlyList<Guid>? CueIds = null);
}
