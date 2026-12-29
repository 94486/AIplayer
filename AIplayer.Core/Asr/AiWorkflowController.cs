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
using System.Threading.Channels;

namespace AIplayer.Asr;

/// <summary>
/// Coordinates ASR, real-time translation, transcript summaries, cancellation, retries,
/// coverage recovery and resource/telemetry reporting. UI rendering is expressed through
/// <see cref="IAiWorkflowHost"/>; the class lives in Core so orchestration is testable
/// without WinUI.
/// </summary>
internal sealed partial class AiWorkflowController : IAsyncDisposable
{
    private static readonly TimeSpan AutomaticStartDelay = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan SeekRestartDelay = TimeSpan.FromMilliseconds(350);
    private readonly IAiWorkflowHost _host;
    private readonly IAiPlayback _playback;
    private readonly AsrWorkerClient _asrEngine = new();
    private readonly AiProgressTracker _combinedProgress = new();
    private readonly RemoteMediaDownloadService _remoteMediaDownloader = new();
    private readonly SubtitleCoverageMap _subtitleCoverage = new();
    private CancellationTokenSource? _operationCancellation;
    private CancellationTokenSource? _seekRestartCancellation;
    private Task? _pipelineTask;
    private Task? _summaryTask;
    private Task? _retranslationTask;
    private IReadOnlyList<Guid>? _activeRetranslationIds;
    private SummaryKind _activeSummaryKind = SummaryKind.Short;
    private AiRetryRequest? _retryableOperation;
    private bool _translationCompleted;
    private bool _autoFillScheduled;
    private bool _autoFillCancelledByUser;
    private long? _lastAutoFillStartMicroseconds;
    private DateTimeOffset _lastRecoverySaveAt = DateTimeOffset.MinValue;
    private bool _completeSubtitleReady;
    private bool _generationRunning;
    private bool _translationRunning;
    private bool _pendingRetranslateAll;
    private readonly HashSet<Guid> _pendingRetranslationIds = [];

    public AiWorkflowController(IAiWorkflowHost host, IAiPlayback playback, bool generateEnabled, bool translateEnabled)
    {
        _host = host;
        _playback = playback;
        GenerateEnabled = generateEnabled;
        TranslateEnabled = translateEnabled;
        _combinedProgress.ProgressChanged += OnCombinedProgressChanged;
    }

    public AsrWorkerState AsrState => _asrEngine.State;
    public bool GenerateEnabled { get; private set; }
    public bool TranslateEnabled { get; private set; }
    public bool IsSeekRestartPending => _seekRestartCancellation is not null;

    private bool IsGenerationCoveredAt(long positionMicroseconds)
    {
        var duration = _playback.Duration.Ticks / 10;
        if (duration > 0 && positionMicroseconds >= duration) return true;
        if (_subtitleCoverage.IsCovered(positionMicroseconds)) return true;
        var track = _host.Document.ActiveTrack;
        return track is not null && track.Cues.Any(cue =>
            positionMicroseconds >= cue.StartMicroseconds && positionMicroseconds < cue.EndMicroseconds);
    }

    private bool NeedsSubtitleWorkAt(long positionMicroseconds)
    {
        if (_host.IsSubtitleDiscoveryPending) return false;
        if (TranslateEnabled && !_translationCompleted) return true;
        if (_host.Document.HasCompletedFileSubtitles) return false;
        // Recovered cues were interrupted mid-run: always resume to fill the rest.
        if (_host.Document.IsRecovered && GenerateEnabled) return true;
        return GenerateEnabled && !IsGenerationCoveredAt(positionMicroseconds);
    }

    public void UpdateModes(bool generateEnabled, bool translateEnabled)
    {
        GenerateEnabled = generateEnabled;
        TranslateEnabled = translateEnabled;
        if (!generateEnabled) _autoFillScheduled = false;
        RefreshCompletionState();
        PublishFeatureState();
    }

    public void RefreshFeatureState() => PublishFeatureState();

    public void OnDocumentChanged()
    {
        _pendingRetranslationIds.Clear();
        _pendingRetranslateAll = false;
        _subtitleCoverage.Clear();
        _translationCompleted = false;
        _lastAutoFillStartMicroseconds = null;
        _autoFillScheduled = false;
        _autoFillCancelledByUser = false;
        RefreshCompletionState();
    }

    public void ResetForMedia()
    {
        _pendingRetranslationIds.Clear();
        _pendingRetranslateAll = false;
        _subtitleCoverage.Clear();
        _translationCompleted = false;
        _autoFillScheduled = false;
        _autoFillCancelledByUser = false;
        _lastAutoFillStartMicroseconds = null;
        _completeSubtitleReady = false;
        _lastRecoverySaveAt = DateTimeOffset.MinValue;
        _host.SetCompleteSubtitleExportState(false);
    }

    public void ResetTranslation() => _translationCompleted = false;

    public void RequestSubtitleGeneration(bool enabled)
    {
        GenerateEnabled = enabled;
        _host.Settings.Asr.GenerateSubtitles = enabled;
        PublishFeatureState();
        if (!enabled)
        {
            _autoFillScheduled = false;
            RefreshCompletionState();
            return;
        }
        if (_host.Document.HasCompletedFileSubtitles) return;
        ResetForMedia();
        StartPipeline();
    }

    /// <summary>
    /// Single idempotent entry point for automatic captions after discovery/first
    /// playback. Enables generation in Auto mode and safely resumes recovered cues.
    /// </summary>
    public bool TryStartAutomaticSubtitles()
    {
        if (_host.IsSubtitleDiscoveryPending) return false;
        if (!GenerateEnabled) RequestSubtitleGeneration(true);
        else StartPipeline(waitForMediaReady: true);
        return true;
    }

    public void RequestTranslation(bool enabled)
    {
        TranslateEnabled = enabled;
        _host.Settings.Llm.TranslateSubtitles = enabled;
        PublishFeatureState();
        if (!enabled) return;
        _host.SetSubtitleDisplayMode(SubtitleDisplayMode.Translation, refreshOverlay: false);
        _translationCompleted = false;
        if (_host.Document.ActiveTrack is { Cues.Count: > 0 })
        {
            // Existing cues (ASR output, imported files or edits) are translated in place.
            // Never start ASR generation or replace the document just to translate them.
            StartPipeline(translateExistingOnly: true);
            return;
        }
        if (_host.Document.HasCompletedFileSubtitles) return;
        StartPipeline();
    }

    public void StartPipeline(long? requestedStartMicroseconds = null, bool waitForMediaReady = false,
        bool continueExistingResults = false, long? endMicroseconds = null, bool isAutoFill = false,
        bool translateExistingOnly = false)
    {
        var startMicroseconds = waitForMediaReady ? 0 : requestedStartMicroseconds ?? _host.CurrentPlaybackPositionMicroseconds;
        if (!translateExistingOnly && !NeedsSubtitleWorkAt(startMicroseconds)) return;
        if (_pipelineTask is { IsCompleted: false } || _operationCancellation is not null) return;
        SetRetryableOperation(null);
        if (!isAutoFill)
        {
            _lastAutoFillStartMicroseconds = null;
            _autoFillCancelledByUser = false;
        }
        _pipelineTask = RunPipelineAsync(requestedStartMicroseconds, waitForMediaReady, continueExistingResults, endMicroseconds, translateExistingOnly);
    }

    public async Task CancelAsync()
    {
        CancelPendingSeekRestart();
        _pendingRetranslationIds.Clear();
        _pendingRetranslateAll = false;
        _autoFillCancelledByUser = true;
        _autoFillScheduled = false;
        var operations = new[] { _pipelineTask, _summaryTask, _retranslationTask };
        _operationCancellation?.Cancel();
        foreach (var operation in operations)
        {
            if (operation is null || operation.IsCompleted) continue;
            try { await operation; }
            catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
            catch (Exception exception)
            {
                await AppLog.WriteAsync("warning", "ai", "AI_CANCEL_WAIT_ERROR", exception.Message, exception);
            }
        }
    }

    public void ScheduleRestartAfterSeek(TimeSpan requestedPosition)
    {
        var maximum = _playback.Duration > TimeSpan.Zero ? _playback.Duration : TimeSpan.MaxValue;
        var position = requestedPosition < TimeSpan.Zero ? TimeSpan.Zero : requestedPosition > maximum ? maximum : requestedPosition;
        var positionMicroseconds = Math.Max(0, position.Ticks / 10);
        CancelPendingSeekRestart();
        if (!NeedsSubtitleWorkAt(positionMicroseconds))
        {
            // Seeking inside an already generated range must not cancel background
            // transcription that is still producing captions for a later range.
            return;
        }
        // The running pipeline belongs to the old playback position. Stop its GPU
        // work right away; the short debounce below launches work for the new spot.
        _operationCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _seekRestartCancellation = cancellation;
        RefreshOperationMenus();
        _ = RestartAfterSeekAsync(cancellation, positionMicroseconds);
    }

    public void CancelPendingSeekRestart()
    {
        var cancellation = _seekRestartCancellation;
        _seekRestartCancellation = null;
        RefreshOperationMenus();
        cancellation?.Cancel();
    }

    public void CancelWithRetry()
    {
        CancelPendingSeekRestart();
        _pendingRetranslationIds.Clear();
        _pendingRetranslateAll = false;
        if (_operationCancellation is null) return;
        var kind = _summaryTask is { IsCompleted: false } ? AiRetryOperationKind.Summary
            : _activeRetranslationIds is not null ? AiRetryOperationKind.Retranslation
            : AiRetryOperationKind.SubtitlePipeline;
        SetRetryableOperation(new AiRetryRequest(kind, _activeSummaryKind, _host.Document, _playback.CurrentSource, _activeRetranslationIds));
        _operationCancellation.Cancel();
    }

    public async Task RetryAsync()
    {
        if (_operationCancellation is not null || IsSeekRestartPending) return;
        var retry = _retryableOperation;
        if (retry is null || !IsRetryStillValid(retry))
        {
            StartPipeline(continueExistingResults: true);
            return;
        }
        SetRetryableOperation(null);
        if (!IsRetryStillValid(retry)) return;
        try
        {
            await CancelAsync();
            if (retry.Kind == AiRetryOperationKind.Summary)
            {
                var track = _host.Document.ActiveTrack;
                if (track is null || track.Cues.Count == 0 || string.IsNullOrWhiteSpace(_host.Settings.Llm.Model)) return;
                await RunSummaryWithTrackingAsync(track, retry.SummaryKind);
                return;
            }
            if (retry.Kind == AiRetryOperationKind.Retranslation)
            {
                var requestedIds = retry.CueIds ?? [];
                var cues = _host.Document.ActiveTrack?.Cues.Where(cue => requestedIds.Contains(cue.Id)).ToArray() ?? [];
                if (cues.Length > 0) await RunRetranslationWithTrackingAsync(cues);
                return;
            }
            if (GenerateEnabled || TranslateEnabled) StartPipeline(continueExistingResults: true);
        }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("warning", "ai", "AI_RETRY_ERROR", exception.Message, exception);
        }
    }

    public async Task SummarizeAsync()
    {
        var track = _host.Document.ActiveTrack;
        if (track is null || track.Cues.Count == 0)
        {
            await _host.ShowMessageAsync(L("SummaryTitle"), L("LoadSubtitlesFirst"));
            return;
        }
        if (string.IsNullOrWhiteSpace(_host.Settings.Llm.Model))
        {
            await _host.ShowMessageAsync(L("LlmModelMissingTitle"), L("LlmModelMissingMessage"));
            return;
        }
        if (_host.Settings.Llm.Provider.Equals("VoxNexus", StringComparison.OrdinalIgnoreCase) ||
            _host.Settings.Llm.Provider.Equals("VoxNexus MT", StringComparison.OrdinalIgnoreCase))
        {
            await _host.ShowMessageAsync(L("SummaryUnsupportedProviderTitle"), L("SummaryRequiresGeneralLlmMessage"));
            return;
        }
        if (_operationCancellation is not null) return;
        var summaryKind = await _host.PickSummaryKindAsync(
            L("SummarizeTranscriptTitle"), L("SummaryStyleHeader"), L("SummarizeButton"));
        if (summaryKind is null) return;
        await RunSummaryWithTrackingAsync(track, summaryKind.Value);
    }

    private async Task RestartAfterSeekAsync(CancellationTokenSource cancellation, long requestedStartMicroseconds)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Delay(SeekRestartDelay, token);
            // Work may have finished or the user may have dragged into a covered range.
            if (!NeedsSubtitleWorkAt(requestedStartMicroseconds)) return;
            await CancelPipelineForSeekAsync(token);
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_seekRestartCancellation, cancellation)) return;
            if (!NeedsSubtitleWorkAt(requestedStartMicroseconds)) return;
            await AppLog.WriteAsync("info", "ai", "AI_SEEK_RESTART",
                $"Restarting subtitle work at {requestedStartMicroseconds} us after seek.");
            StartPipeline(requestedStartMicroseconds);
        }
        catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "ai", "AI_SEEK_RESTART_ERROR", exception.Message, exception);
        }
        finally
        {
            if (ReferenceEquals(_seekRestartCancellation, cancellation)) _seekRestartCancellation = null;
            RefreshOperationMenus();
            cancellation.Dispose();
        }
    }

    private async Task CancelPipelineForSeekAsync(CancellationToken seekCancellationToken)
    {
        var operation = _pipelineTask;
        _operationCancellation?.Cancel();
        if (operation is null || operation.IsCompleted) return;
        try { await operation.WaitAsync(seekCancellationToken); }
        catch (OperationCanceledException) when (seekCancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        catch (Exception exception)
        {
            // A fault from the abandoned run must never prevent the next run from starting.
            await AppLog.WriteAsync("warning", "ai", "AI_SEEK_CANCEL_WAIT_ERROR", exception.Message, exception);
        }
    }

    private async Task RunPipelineAsync(long? requestedStartMicroseconds, bool waitForMediaReady, bool continueExistingResults, long? endMicroseconds, bool translateExistingOnly = false)
    {
        if (_operationCancellation is not null) return;
        // Hardware preset detection runs after the window is visible; do not read
        // ASR model / translation acceleration settings before it has settled.
        try { await _host.StartupPreparation.ConfigureAwait(true); }
        catch (Exception exception) { AppLog.Swallow(exception); }
        var startMicroseconds = waitForMediaReady ? 0 : requestedStartMicroseconds ?? _host.CurrentPlaybackPositionMicroseconds;
        if (!translateExistingOnly && !NeedsSubtitleWorkAt(startMicroseconds)) return;
        var hasCompletedFileSubtitles = _host.Document.HasCompletedFileSubtitles;
        var generate = !translateExistingOnly && !hasCompletedFileSubtitles &&
                       GenerateEnabled && (_host.Document.IsRecovered || !IsGenerationCoveredAt(startMicroseconds));
        var translate = TranslateEnabled && !_translationCompleted;
        if (!generate && !translate) return;
        var telemetryStarted = Stopwatch.StartNew();
        var telemetrySessionId = Guid.NewGuid().ToString("N");
        var telemetryErrorCode = (string?)null;
        var telemetryCancelled = false;
        var source = _playback.CurrentSource;
        if (generate || waitForMediaReady)
        {
            if (source is not { } currentSource ||
                !File.Exists(currentSource) && !(Uri.TryCreate(currentSource, UriKind.Absolute, out var remoteUri) && remoteUri.Scheme is "http" or "https"))
            {
                _host.SetStatus(L("AutomaticSubtitlesOpenMedia"));
                return;
            }
            source = currentSource;
        }
        if (generate && !File.Exists(Path.Combine(
                AsrRuntimePaths.GetCrispAsrRuntimeDirectory(_host.Settings.Asr.CrispAsrRuntimeDirectory), "crispasr.dll")))
        {
            _host.SetStatus(L("AsrInstallRequiredMessage"));
            return;
        }
        await AppLog.WriteAsync("info", "ai", "AI_PIPELINE_START",
            FormattableString.Invariant($"start={startMicroseconds}us end={(endMicroseconds.HasValue ? endMicroseconds.Value.ToString() + "us" : "EOF")} generate={generate} translate={translate} preserve={continueExistingResults || requestedStartMicroseconds.HasValue && !waitForMediaReady} existingOnly={translateExistingOnly}"));

        _operationCancellation = new CancellationTokenSource();
        _generationRunning = generate;
        _translationRunning = translate;
        RefreshOperationMenus();
        var combineProgress = generate && translate;
        if (combineProgress) _combinedProgress.Begin();
        string? temporaryInput = null;
        var translating = false;
        var pipelineSucceeded = false;
        try
        {
            var token = _operationCancellation.Token;
            if (waitForMediaReady)
            {
                await Task.Delay(AutomaticStartDelay, token);
                token.ThrowIfCancellationRequested();
                if (!string.Equals(_playback.CurrentSource, source, StringComparison.OrdinalIgnoreCase) ||
                    _playback.State is not (PlaybackState.Playing or PlaybackState.Paused)) return;
            }
            if (translateExistingOnly)
            {
                if (!TranslateEnabled || _translationCompleted) return;
            }
            else if (!NeedsSubtitleWorkAt(startMicroseconds)) return;
            var preserveExisting = continueExistingResults || requestedStartMicroseconds.HasValue && !waitForMediaReady ||
                               _host.Document.IsRecovered;
            if (generate)
            {
                if (!File.Exists(source!) && _host.CurrentHttpHeaders is { Count: > 0 } headers)
                {
                    _host.SetStatus(L("StatusPreparingRemoteAsr"));
                    temporaryInput = await _remoteMediaDownloader.DownloadAsync(
                        source!, headers, _host.Settings.Network.Proxy, _host.Settings.Network.TimeoutSeconds, token,
                        _host.CreateRemoteMediaHttpHandler());
                    source = temporaryInput;
                }
                _translationCompleted = await GenerateSubtitlesAsync(source!, startMicroseconds, token, preserveExisting, endMicroseconds);
                _generationRunning = false;
                _translationRunning = false;
                RefreshOperationMenus();
            }
            if (TranslateEnabled && !_translationCompleted)
            {
                translating = true;
                _translationRunning = true;
                RefreshOperationMenus();
                _translationCompleted = await TranslateSubtitlesAsync(
                    startMicroseconds, token,
                    includeAllMissing: translateExistingOnly || !generate || preserveExisting && !continueExistingResults);
            }
            pipelineSucceeded = true;
        }
        catch (OperationCanceledException)
        {
            telemetryCancelled = true;
            _host.SetStatus(L(translating ? "StatusTranslationCancelled" : "StatusSubtitleGenerationCancelled"));
        }
        catch (AsrWorkerException exception)
        {
            telemetryErrorCode = exception.Code;
            _host.SetStatus(L(UserErrorFormatter.AsrStatusKey(exception)));
            await AppLog.WriteAsync("error", "asr", exception.Code, exception.Message, exception);
        }
        catch (Exception exception)
        {
            telemetryErrorCode = "AI_PIPELINE_ERROR";
            _host.SetStatus(L(UserErrorFormatter.MessageKey(exception)));
            await AppLog.WriteAsync("error", "ai", "AI_PIPELINE_ERROR", exception.Message, exception);
        }
        finally
        {
            RecordPipelineSession(telemetrySessionId, telemetryStarted.Elapsed, pipelineSucceeded, telemetryCancelled, telemetryErrorCode);
            if (temporaryInput is not null)
                try { File.Delete(temporaryInput); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            if (combineProgress) _combinedProgress.End();
            _generationRunning = false;
            _translationRunning = false;
            _operationCancellation?.Dispose();
            _operationCancellation = null;
            QueueRecoverySave(_host.Document, force: true);
            RefreshOperationMenus();
            RefreshCompletionState(announceComplete: pipelineSucceeded && GenerateEnabled);
            if (pipelineSucceeded && GenerateEnabled) ScheduleAutoFillIfNeeded();
        }
    }

    private async Task<bool> GenerateSubtitlesAsync(string source, long startMicroseconds, CancellationToken token, bool preserveExisting, long? endMicroseconds = null)
    {
        // Snapshot the selected track for this run before model loading can yield.
        var selectedAudio = _playback.GetSelectedAudioTrack();
        var audioTracks = selectedAudio is null ? Array.Empty<MediaTrack>() : new[] { selectedAudio };
        var audio = AsrAudioTrackSelection.Resolve(source, audioTracks);
        var document = preserveExisting ? _host.Document : new SubtitleDocument();
        var track = document.EnsureTrack("srt");
        var settings = _host.Settings;
        var runtimeDirectory = AsrRuntimePaths.GetCrispAsrRuntimeDirectory(settings.Asr.CrispAsrRuntimeDirectory);
        var workerDirectory = AsrRuntimePaths.GetWorkerDirectory(runtimeDirectory);
        var resolvedModel = AsrModelAvailability.ResolveForSettings(settings, workerDirectory);
        if (string.IsNullOrWhiteSpace(track.Name)) track.Name = AsrModels.Get(resolvedModel.Effective).DisplayName;
        var generationStart = preserveExisting ? FindGenerationStartMicroseconds(track, startMicroseconds) : Math.Max(0, startMicroseconds);
        var translateGeneratedCues = TranslateEnabled;

        _host.SetStatus(L("StatusStartingAsr"));
        if (resolvedModel.FellBack)
        {
            await AppLog.WriteAsync("warning", "asr", "ASR_MODEL_FALLBACK",
                $"requested={AsrModels.FileNameFor(resolvedModel.Requested)} effective={resolvedModel.ModelPath} " +
                $"models={Path.Combine(workerDirectory, "models")}");
        }
        await _asrEngine.StartAsync(runtimeDirectory, token);
        _host.SetStatus(L("StatusLoadingAsr"));
        var acceptingLoadProgress = true;
        var loadProgress = new Progress<AsrEvent>(update => { if (acceptingLoadProgress) UpdateAsrModelProgress(update); });
        try
        {
            await _asrEngine.LoadModelAsync(resolvedModel.ModelPath, null,
                settings.Asr.Device.ToString(), settings.Asr.Precision.ToString(),
                settings.Asr.AlignerDevice, loadProgress, token);
        }
        finally { acceptingLoadProgress = false; }

        if (!preserveExisting) _host.BindDocument(document);
        else if (!ReferenceEquals(_host.Document, document)) return false;

        var displayMode = preserveExisting && _host.CurrentSubtitleDisplayMode is { } existingDisplayMode
            ? existingDisplayMode
            : TranslateEnabled ? SubtitleDisplayMode.Translation : SubtitleDisplayMode.Original;
        _host.SetSubtitleDisplayMode(displayMode, refreshOverlay: false);
        _host.ShowSubtitlePanel();
        SetSubtitleGenerationStatus(0);
        _host.EnableGeneratedSubtitleOverlay();

        var durationMicroseconds = Math.Max(0, _playback.Duration.Ticks / 10);
        var effectiveEndMicroseconds = endMicroseconds ?? durationMicroseconds;
        if (preserveExisting && effectiveEndMicroseconds > 0 && generationStart >= effectiveEndMicroseconds)
        {
            await DispatchSubtitleUiAsync(() =>
            {
                _host.DrawTimeline();
                var missing = GetMissingSubtitleRanges(track);
                if (missing.Count > 0)
                {
                    _host.SetStatus(F("StatusFillingMissingSubtitles", missing.Count));
                    return;
                }
                if (translateGeneratedCues)
                {
                    _combinedProgress.CompleteSubtitle();
                    var translatedCount = track.Cues.Count(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
                    if (track.Cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText)))
                        _combinedProgress.CompleteTranslation(translatedCount, track.Cues.Count);
                    else if (!_combinedProgress.UpdateTranslation(translatedCount, track.Cues.Count))
                        _host.SetStatus(WithInferenceSummary(F("StatusTranslated", translatedCount)));
                }
                else _host.SetStatus(WithInferenceSummary(F("StatusGeneratedSubtitles", track.Cues.Count)));
            }, document, token);
            return !translateGeneratedCues || track.Cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
        }

        var translationQueue = Channel.CreateUnbounded<SubtitleCue>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var translationTask = TranslateGeneratedCuesRealtimeAsync(translationQueue.Reader, document, track, token);
        var translatedCountResult = 0;
        var segmentation = settings.Subtitle.Segmentation;
        var options = new AsrSegmentationOptions(segmentation.MinimumCueSeconds, segmentation.MaximumCueSeconds,
            segmentation.MaximumLines, segmentation.TargetCharactersPerLine, segmentation.SilenceSplitSeconds,
            segmentation.MaximumCharactersPerSecond);
        var generationCompleted = false;
        try
        {
            await foreach (var result in _asrEngine.TranscribeFileAsync(audio.Input, settings.Asr.Language,
                settings.Asr.ChunkDurationSeconds, settings.Asr.UseVad, options, generationStart, token,
                audio.StreamIndex, durationMicroseconds, endMicroseconds).ConfigureAwait(false))
            {
                if (!ReferenceEquals(_host.Document, document)) throw new OperationCanceledException(token);
                if (result.Event == "progress" && result.Progress is { } progress)
                    await DispatchSubtitleUiAsync(() => SetSubtitleGenerationStatus(progress), document, token);
                if (result.Event != "segment" || result.Segment is not { } segment) continue;
                var cue = new SubtitleCue
                {
                    StartMicroseconds = segment.StartMicroseconds, EndMicroseconds = segment.EndMicroseconds,
                    Text = segment.Text, Confidence = segment.Confidence,
                    Source = SubtitleCueSource.AutomaticSpeechRecognition
                };
                await DispatchSubtitleUiAsync(() =>
                {
                    // Audio up to the end of this cached segment was already decoded and
                    // transcribed, even if the cue duplicates one from an earlier run.
                    var coveredEnd = endMicroseconds is { } boundary
                        ? Math.Min(segment.EndMicroseconds, boundary)
                        : segment.EndMicroseconds;
                    _subtitleCoverage.Add(generationStart, coveredEnd);
                    if (IsAlreadyGeneratedCue(track, segment)) return;
                    track.Cues.Add(cue);
                    QueueRecoverySave(document);
                    translationQueue.Writer.TryWrite(cue);
                    _host.ScheduleGeneratedSubtitleUiRefresh();
                }, document, token);
            }
            generationCompleted = true;
            // Preserve coverage even if seeking cancels the remaining translation. A run
            // that decoded to EOF covers every later position; a gap-fill run covers only
            // its requested [start, end) slice.
            await DispatchSubtitleUiAsync(() => _subtitleCoverage.Add(generationStart, endMicroseconds),
                document, CancellationToken.None);
            var coveredTo = endMicroseconds.HasValue
                ? FormattableString.Invariant($"{endMicroseconds.Value}us")
                : "EOF";
            await AppLog.WriteAsync("info", "asr", "ASR_GENERATION_COVERAGE_ADDED",
                FormattableString.Invariant($"from={generationStart}us to={coveredTo} cues={track.Cues.Count}"));
        }
        finally
        {
            translationQueue.Writer.TryComplete();
            if (generationCompleted && translateGeneratedCues) _combinedProgress.CompleteSubtitle();
            if (token.IsCancellationRequested)
            {
                try { await translationTask.ConfigureAwait(false); }
                catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
                catch (Exception exception)
                {
                    await AppLog.WriteAsync("warning", "translation", "TRANSLATION_CANCEL_WAIT_ERROR", exception.Message, exception);
                }
            }
            else translatedCountResult = await translationTask.ConfigureAwait(false);
        }
        if (!ReferenceEquals(_host.Document, document)) return false;
        var translationFinished = false;
        await DispatchSubtitleUiAsync(() =>
        {
            var normalization = SubtitleTrackNormalizer.NormalizeInPlace(track);
            if (normalization.Changed)
                _ = AppLog.WriteAsync("info", "asr", "SUBTITLE_TRACK_NORMALIZED",
                    FormattableString.Invariant($"input={normalization.InputCues} output={normalization.OutputCues} removed={normalization.RemovedCues} adjusted={normalization.AdjustedCues} reordered={normalization.Reordered}"));
            document.MarkDirty();
            document.ClearRecovered();
            QueueRecoverySave(document, force: true);
            _host.DrawTimeline();
            _host.ScheduleSubtitleOverlaySync(force: true);
            translationFinished = !translateGeneratedCues || track.Cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
            var missing = GetMissingSubtitleRanges(track);
            if (missing.Count > 0)
            {
                _host.SetStatus(F("StatusFillingMissingSubtitles", missing.Count));
                return;
            }
            var completedTranslations = track.Cues.Count(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
            if (translateGeneratedCues)
            {
                if (track.Cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText)))
                    _combinedProgress.CompleteTranslation(completedTranslations, track.Cues.Count);
                else if (!_combinedProgress.UpdateTranslation(completedTranslations, track.Cues.Count))
                    _host.SetStatus(WithInferenceSummary(F("StatusTranslated", translatedCountResult)));
            }
            else _host.SetStatus(WithInferenceSummary(translatedCountResult > 0
                ? F("StatusTranslated", translatedCountResult)
                : F("StatusGeneratedSubtitles", track.Cues.Count)));
        }, document, token);
        return translationFinished;
    }

}
