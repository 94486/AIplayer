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

internal sealed partial class AiWorkflowController
{
    private async Task<int> TranslateGeneratedCuesRealtimeAsync(
        ChannelReader<SubtitleCue> reader, SubtitleDocument targetDocument, SubtitleTrack track,
        CancellationToken cancellationToken)
    {
        const int batchSize = 10;
        var pending = new List<SubtitleCue>(batchSize);
        DateTimeOffset? firstPendingAt = null;
        ILlmProvider? provider = null;
        IDisposable? disposable = null;
        LlmService? service = null;
        var translatedCount = 0;
        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                while (reader.TryRead(out var cue))
                {
                    pending.Add(cue);
                    firstPendingAt ??= DateTimeOffset.UtcNow;
                }
                if (pending.Count == 0)
                {
                    if (reader.Completion.IsCompleted) break;
                    await Task.Delay(100, cancellationToken);
                    continue;
                }
                if (!TranslateEnabled)
                {
                    if (reader.Completion.IsCompleted) break;
                    await Task.Delay(100, cancellationToken);
                    continue;
                }
                if (string.IsNullOrWhiteSpace(_host.Settings.Llm.Model))
                    throw new InvalidOperationException(L("LlmModelMissingMessage"));

                var waitRemaining = TimeSpan.FromMilliseconds(750) - (DateTimeOffset.UtcNow - firstPendingAt!.Value);
                if (pending.Count < batchSize && !reader.Completion.IsCompleted && waitRemaining > TimeSpan.Zero)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(100, waitRemaining.TotalMilliseconds)), cancellationToken);
                    continue;
                }

                provider ??= CreateLlmProvider();
                disposable ??= provider as IDisposable;
                service ??= new LlmService(provider, _host.Settings.Llm.Model, _host.Settings.Llm.ThinkingLevel, _host.Settings.Llm.TranslationEngine,
                    TranslationGlossary.Parse(_host.Settings.Llm.Glossary), _host.Settings.Llm.TranslationQuality);
                // Extend the realtime slice to the end of the current sentence (bounded by the
// translation planner's MaxCues) so a sentence spanning several short ASR cues
// is not cut in half at the batch boundary.
                var take = Math.Min(batchSize, pending.Count);
                var extendLimit = Math.Min(pending.Count, 12);
                while (take > 0 && take < extendLimit && !SubtitlePunctuation.EndsSentence(pending[take - 1].Text)) take++;
                var batch = pending.Take(take).ToArray();
                pending.RemoveRange(0, batch.Length);
                firstPendingAt = pending.Count > 0 ? DateTimeOffset.UtcNow : null;
                var cuesById = batch.ToDictionary(cue => cue.Id);
                var sourceSnapshots = batch.ToDictionary(cue => cue.Id, cue => cue.Text);
                var translatedBeforeBatch = translatedCount;
                SetTranslationProgressStatus(translatedCount, Math.Max(translatedCount + batch.Length, track.Cues.Count));
                var translated = await service.TranslateAsync(batch, _host.Settings.Llm.TranslationLanguage,
                    batchCompleted: (result, token) => ApplyTranslationBatchAsync(targetDocument,
                        new TranslationBatch(result.Items, translatedBeforeBatch + result.Completed,
                            Math.Max(translatedBeforeBatch + result.Completed, track.Cues.Count)), cuesById, token, sourceSnapshots),
                    batchSize: batchSize, contextCues: track.Cues.ToArray(), cancellationToken: cancellationToken);
                translatedCount += translated.Count;
                await AppLog.WriteAsync("info", "translation", "TRANSLATION_BATCH_COMPLETED",
                    $"Realtime translation completed {translatedCount} cues; {pending.Count} queued.");
            }
            return translatedCount;
        }
        finally { disposable?.Dispose(); }
    }

    private async Task<bool> TranslateSubtitlesAsync(long startMicroseconds, CancellationToken cancellationToken, bool includeAllMissing)
    {
        var targetDocument = _host.Document;
        var track = targetDocument.ActiveTrack;
        if (track is null || track.Cues.Count == 0)
        {
            _host.SetStatus(L("LoadSubtitlesFirst"));
            return false;
        }
        if (string.IsNullOrWhiteSpace(_host.Settings.Llm.Model))
        {
            _host.SetStatus(L("LlmModelMissingMessage"));
            return false;
        }
        var cues = track.Cues
            .Where(cue => !string.IsNullOrWhiteSpace(cue.Text) &&
                          string.IsNullOrWhiteSpace(cue.TranslatedText) &&
                          (includeAllMissing || cue.EndMicroseconds > startMicroseconds))
            .OrderBy(cue => cue.StartMicroseconds)
            .ToArray();
        _host.SetSubtitleDisplayMode(SubtitleDisplayMode.Translation, refreshOverlay: false);
        if (cues.Length == 0)
        {
            _host.ScheduleSubtitleOverlaySync(force: true);
            var existingCount = track.Cues.Count(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
            if (track.Cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText)))
                _combinedProgress.CompleteTranslation(existingCount, track.Cues.Count);
            else if (!_combinedProgress.UpdateTranslation(existingCount, track.Cues.Count))
                _host.SetStatus(F("StatusTranslated", 0));
            return track.Cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
        }

        _host.EnableGeneratedSubtitleOverlay();
        var translatedBefore = track.Cues.Count(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
        SetTranslationProgressStatus(translatedBefore, track.Cues.Count);
        var provider = CreateLlmProvider();
        using var disposable = provider as IDisposable;
        var service = new LlmService(provider, _host.Settings.Llm.Model, _host.Settings.Llm.ThinkingLevel, _host.Settings.Llm.TranslationEngine,
            TranslationGlossary.Parse(_host.Settings.Llm.Glossary), _host.Settings.Llm.TranslationQuality);
        var cuesById = cues.ToDictionary(cue => cue.Id);
        var sourceSnapshots = cues.ToDictionary(cue => cue.Id, cue => cue.Text);
        var translated = await service.TranslateAsync(cues, _host.Settings.Llm.TranslationLanguage,
            batchCompleted: (batch, token) => ApplyTranslationBatchAsync(targetDocument,
                new TranslationBatch(batch.Items, translatedBefore + batch.Completed, track.Cues.Count), cuesById, token, sourceSnapshots),
            contextCues: track.Cues.ToArray(),
            cancellationToken: cancellationToken);
        if (!ReferenceEquals(_host.Document, targetDocument)) return false;
        _host.ScheduleSubtitleOverlaySync(force: true);
        var translatedCount = track.Cues.Count(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
        var allCuesTranslated = cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
        if (allCuesTranslated)
            _combinedProgress.CompleteTranslation(translatedCount, track.Cues.Count);
        else
            _combinedProgress.UpdateTranslation(translatedCount, track.Cues.Count);
        // A standalone Translate run has no combined-progress tracker, so its
        // completion status must be written explicitly; previously the last
        // "Translating 2/2" progress text stayed on screen after success.
        if (!_combinedProgress.IsActive)
            _host.SetStatus(WithInferenceSummary(F("StatusTranslated", translatedCount)));
        var (asrMs, mtMs) = InferenceMetrics.Snapshot();
        var backendLabel = provider is VoxNexusProvider voxProvider ? $"{provider.Id} ({voxProvider.AccelerationLabel})" : _host.Settings.Llm.Provider;
        await AppLog.WriteAsync("info", "translation", "TRANSLATION_COMPLETED",
            $"Translated {translated.Count} cues from {startMicroseconds} microseconds using {backendLabel}; ewma asr={asrMs}ms mt={mtMs}ms.");
        return cues.All(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
    }

    private Task ApplyTranslationBatchAsync(SubtitleDocument targetDocument, TranslationBatch batch,
        IReadOnlyDictionary<Guid, SubtitleCue> cuesById, CancellationToken cancellationToken,
        IReadOnlyDictionary<Guid, string>? sourceSnapshots = null, Action<int>? onApplied = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(_host.Document, targetDocument)) return Task.CompletedTask;
        if (_host.IsOnUiThread)
        {
            Apply();
            return Task.CompletedTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            _host.PostToUi(() =>
            {
                try { Apply(); completion.SetResult(); }
                catch (Exception exception) { completion.SetException(exception); }
            }, AiUiPriority.Low);
        }
        catch (Exception exception) { completion.SetException(exception); }
        return completion.Task;

        void Apply()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_host.Document, targetDocument)) return;
            var activeTrack = targetDocument.ActiveTrack;
            var commands = new List<IUndoableSubtitleCommand>();
            foreach (var item in batch.Items)
            {
                if (!cuesById.TryGetValue(item.Key, out var cue) ||
                    activeTrack is null || !activeTrack.Cues.Contains(cue)) continue;
                // A manual source edit invalidates the old translation and may happen
                // while the request is in flight; never write a translation for text
                // that is no longer current.
                if (sourceSnapshots is not null &&
                    (!sourceSnapshots.TryGetValue(item.Key, out var source) ||
                     !string.Equals(cue.Text, source, StringComparison.Ordinal))) continue;
                commands.Add(new SetSubtitleTranslationCommand(targetDocument, cue, item.Value));
            }
            if (commands.Count > 0)
            {
                _host.ExecuteSubtitleCommand(new CompositeSubtitleCommand("Translate subtitle batch", commands));
                onApplied?.Invoke(commands.Count);
                QueueRecoverySave(targetDocument);
            }
            _host.ScheduleSubtitleOverlaySync();
            _host.ScheduleGeneratedSubtitleUiRefresh();
            SetTranslationProgressStatus(batch.Completed, batch.Total);
        }
    }

    public void RequestAutoRetranslation(IReadOnlyCollection<SubtitleCue> cues)
    {
        var added = false;
        foreach (var cue in cues)
        {
            if (cue.CanRetranslate) added |= _pendingRetranslationIds.Add(cue.Id);
        }
        if (added) FlushPendingRetranslations();
    }

    /// <summary>
    /// Called after the target translation language changes. Existing translations
    /// are stale, so all cues are retranslated in one batch (also when the toggle
    /// is off but translations already exist); never make the user edit them one by one.
    /// </summary>
    public void OnTranslationLanguageChanged()
    {
        _translationCompleted = false;
        var track = _host.Document.ActiveTrack;
        if (track is null || track.Cues.Count == 0) return;
        if (!TranslateEnabled && !track.Cues.Any(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText))) return;
        if (_operationCancellation is not null || IsSeekRestartPending || _retranslationTask is { IsCompleted: false })
        {
            _pendingRetranslateAll = true;
            // A translation-only run (no ASR generation in flight) is already using
            // the old language; cancel it so the new language starts immediately.
            if (_operationCancellation is not null && _translationRunning && !_generationRunning)
                _operationCancellation.Cancel();
            return;
        }
        _ = StartFullRetranslationAsync();
    }

    /// <summary>
    /// Explicit bulk action for existing subtitles (menu): fills every missing
    /// translation, or retranslates all cues when the track is already translated.
    /// Works for ASR output and imported subtitle files alike.
    /// </summary>
    public async Task TranslateAllCuesAsync()
    {
        var track = _host.Document.ActiveTrack;
        if (track is null || track.Cues.Count == 0)
        {
            _host.SetStatus(L("LoadSubtitlesFirst"));
            return;
        }
        if (string.IsNullOrWhiteSpace(_host.Settings.Llm.Model))
        {
            _host.SetStatus(L("LlmModelMissingMessage"));
            return;
        }
        if (_operationCancellation is not null || IsSeekRestartPending || _retranslationTask is { IsCompleted: false })
        {
            _host.SetStatus(L("StatusAiBusy"));
            return;
        }
        var cues = track.Cues
            .Where(cue => !string.IsNullOrWhiteSpace(cue.Text))
            .OrderBy(cue => cue.StartMicroseconds)
            .ToArray();
        if (cues.Length == 0) return;
        var missing = cues.Where(cue => string.IsNullOrWhiteSpace(cue.TranslatedText)).ToArray();
        var targets = missing.Length > 0 ? missing : cues;
        _translationCompleted = false;
        _host.SetSubtitleDisplayMode(SubtitleDisplayMode.Translation, refreshOverlay: false);
        _host.EnableGeneratedSubtitleOverlay();
        await RunRetranslationWithTrackingAsync(targets);
    }

    private Task StartFullRetranslationAsync()
    {
        var track = _host.Document.ActiveTrack;
        if (track is null || track.Cues.Count == 0) return Task.CompletedTask;
        if (!TranslateEnabled && !track.Cues.Any(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText)))
            return Task.CompletedTask;
        _translationCompleted = false;
        if (TranslateEnabled)
        {
            _host.SetSubtitleDisplayMode(SubtitleDisplayMode.Translation, refreshOverlay: false);
            _host.EnableGeneratedSubtitleOverlay();
        }
        var cues = track.Cues
            .Where(cue => !string.IsNullOrWhiteSpace(cue.Text))
            .OrderBy(cue => cue.StartMicroseconds)
            .ToArray();
        return cues.Length == 0 ? Task.CompletedTask : RunRetranslationWithTrackingAsync(cues);
    }

    private void FlushPendingRetranslations()
    {
        if (_operationCancellation is not null || IsSeekRestartPending) return;
        if (_pendingRetranslateAll)
        {
            _pendingRetranslateAll = false;
            _ = StartFullRetranslationAsync();
            return;
        }
        if (_pendingRetranslationIds.Count == 0) return;
        var track = _host.Document.ActiveTrack;
        var queued = _pendingRetranslationIds.ToArray();
        _pendingRetranslationIds.Clear();
        if (track is null) return;
        var cues = new List<SubtitleCue>(queued.Length);
        foreach (var id in queued)
        {
            var cue = track.Cues.FirstOrDefault(item => item.Id == id);
            if (cue is { CanRetranslate: true }) cues.Add(cue);
        }
        if (cues.Count > 0) _ = RunRetranslationWithTrackingAsync(cues);
    }

    public async Task RetranslateCuesAsync(IReadOnlyCollection<SubtitleCue> cues)
    {
        if (_operationCancellation is not null || IsSeekRestartPending)
        {
            _host.SetStatus(L("StatusAiBusy"));
            return;
        }
        await RunRetranslationWithTrackingAsync(cues);
    }

    private async Task RunRetranslationWithTrackingAsync(IReadOnlyCollection<SubtitleCue> cues)
    {
        SetRetryableOperation(null);
        var operation = RetranslateCuesCoreAsync(cues);
        _retranslationTask = operation;
        try { await operation; }
        finally
        {
            if (ReferenceEquals(_retranslationTask, operation)) _retranslationTask = null;
            if (_operationCancellation is null && !IsSeekRestartPending && GenerateEnabled) ScheduleAutoFillIfNeeded();
        }
    }

    private async Task RetranslateCuesCoreAsync(IReadOnlyCollection<SubtitleCue> requestedCues)
    {
        var targetDocument = _host.Document;
        var track = targetDocument.ActiveTrack;
        if (track is null || requestedCues.Count == 0) return;
        var targets = requestedCues
            .Where(track.Cues.Contains)
            .Distinct()
            .Where(cue => !string.IsNullOrWhiteSpace(cue.Text))
            .OrderBy(cue => cue.StartMicroseconds)
            .ThenBy(cue => cue.EndMicroseconds)
            .ToArray();
        if (targets.Length == 0) return;
        if (string.IsNullOrWhiteSpace(_host.Settings.Llm.Model))
        {
            _host.SetStatus(L("LlmModelMissingMessage"));
            return;
        }

        var cueIds = targets.Select(cue => cue.Id).ToArray();
        _activeRetranslationIds = cueIds;
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        _translationRunning = true;
        RefreshOperationMenus();
        var token = cancellation.Token;
        var cuesById = targets.ToDictionary(cue => cue.Id);
        var sourceSnapshots = targets.ToDictionary(cue => cue.Id, cue => cue.Text);
        var appliedCount = 0;
        SetTranslationProgressStatus(0, targets.Length);
        var telemetryStarted = Stopwatch.StartNew();
        var telemetrySessionId = Guid.NewGuid().ToString("N");
        var telemetryErrorCode = (string?)null;
        var telemetryCancelled = false;
        try
        {
            var provider = CreateLlmProvider();
            using var disposable = provider as IDisposable;
            var service = new LlmService(provider, _host.Settings.Llm.Model, _host.Settings.Llm.ThinkingLevel,
                _host.Settings.Llm.TranslationEngine, TranslationGlossary.Parse(_host.Settings.Llm.Glossary),
                _host.Settings.Llm.TranslationQuality);
            await service.TranslateAsync(targets, _host.Settings.Llm.TranslationLanguage,
                batchCompleted: (batch, batchToken) => ApplyTranslationBatchAsync(targetDocument, batch, cuesById, batchToken,
                    sourceSnapshots, count => appliedCount += count),
                contextCues: track.Cues.ToArray(),
                cancellationToken: token);
            if (!ReferenceEquals(_host.Document, targetDocument)) return;
            _translationCompleted = track.Cues.All(cue =>
                string.IsNullOrWhiteSpace(cue.Text) || !string.IsNullOrWhiteSpace(cue.TranslatedText));
            _host.ScheduleSubtitleOverlaySync(force: true);
            _host.ScheduleGeneratedSubtitleUiRefresh();
            _host.SetStatus(WithInferenceSummary(F("StatusTranslated", appliedCount)));
            await AppLog.WriteAsync("info", "translation", "RETRANSLATION_COMPLETED",
                $"Retranslated {appliedCount}/{targets.Length} cues using target language {_host.Settings.Llm.TranslationLanguage}.");
        }
        catch (OperationCanceledException)
        {
            telemetryCancelled = true;
            _host.SetStatus(L("StatusTranslationCancelled"));
        }
        catch (Exception exception)
        {
            telemetryErrorCode = "RETRANSLATION_ERROR";
            _host.SetStatus(L(UserErrorFormatter.MessageKey(exception)));
            await AppLog.WriteAsync("error", "translation", "RETRANSLATION_ERROR", exception.Message, exception);
        }
        finally
        {
            RecordPipelineSession(telemetrySessionId, telemetryStarted.Elapsed, appliedCount > 0, telemetryCancelled,
                telemetryErrorCode, "translation_retry");
            if (ReferenceEquals(_operationCancellation, cancellation)) _operationCancellation = null;
            _activeRetranslationIds = null;
            _translationRunning = false;
            RefreshOperationMenus();
        }
    }

    private Task DispatchSubtitleUiAsync(Action action, SubtitleDocument targetDocument, CancellationToken cancellationToken,
        AiUiPriority priority = AiUiPriority.Low)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Run()
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ReferenceEquals(_host.Document, targetDocument)) action();
                completion.TrySetResult();
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(cancellationToken); }
            catch (Exception exception) { completion.TrySetException(exception); }
        }
        if (_host.IsOnUiThread)
        {
            Run();
            return completion.Task;
        }
        try { _host.PostToUi(Run, priority); }
        catch (Exception exception) { completion.TrySetException(exception); }
        return completion.Task;
    }

    private async Task RunSummaryWithTrackingAsync(SubtitleTrack track, SummaryKind summaryKind)
    {
        if (_operationCancellation is not null) return;
        SetRetryableOperation(new AiRetryRequest(AiRetryOperationKind.Summary, summaryKind, _host.Document, _playback.CurrentSource));
        _activeSummaryKind = summaryKind;
        var operation = RunSummaryAsync(track, summaryKind);
        _summaryTask = operation;
        try { await operation; }
        finally { if (ReferenceEquals(_summaryTask, operation)) _summaryTask = null; }
    }

    private async Task RunSummaryAsync(SubtitleTrack track, SummaryKind summaryKind)
    {
        using var cancellation = new CancellationTokenSource();
        _operationCancellation = cancellation;
        RefreshOperationMenus();
        try
        {
            var provider = CreateLlmProvider();
            using var disposable = provider as IDisposable;
            var service = new LlmService(provider, _host.Settings.Llm.Model!, _host.Settings.Llm.ThinkingLevel, _host.Settings.Llm.TranslationEngine);
            var progress = new Progress<double>(value => _host.SetStatus(F("StatusSummarizing", value)));
            var summary = await service.SummarizeAsync(track.Cues, summaryKind,
                _host.Settings.Llm.TranslationLanguage.Trim(), progress, cancellationToken: cancellation.Token);
            await _host.ShowSummaryDialogAsync(L("TranscriptSummaryTitle"), summary);
            _host.SetStatus(L("StatusSummaryComplete"));
        }
        catch (OperationCanceledException) { _host.SetStatus(L("StatusSummaryCancelled")); }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "summary", "SUMMARY_ERROR", exception.Message, exception);
            await _host.ShowMessageAsync(L("AiErrorTitle"), L(UserErrorFormatter.MessageKey(exception)));
        }
        finally
        {
            if (ReferenceEquals(_operationCancellation, cancellation)) _operationCancellation = null;
            RefreshOperationMenus();
        }
    }
}
