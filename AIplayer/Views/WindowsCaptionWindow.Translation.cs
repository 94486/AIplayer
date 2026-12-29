using AIplayer.Asr;
using AIplayer.Capture;
using AIplayer.Diagnostics;
using AIplayer.Llm;
using AIplayer.Localization;
using AIplayer.Network;
using AIplayer.Settings;
using AIplayer.Subtitle;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace AIplayer.Views;

public sealed partial class WindowsCaptionWindow
{
    private void OnTranslateClick(object sender, RoutedEventArgs e)
    {
        if (TranslateButton.IsChecked == true)
        {
            if (string.IsNullOrWhiteSpace(_settings.Llm.Model))
            {
                TranslateButton.IsChecked = false;
                SetStatus(L("LlmModelMissingTitle"), L("LlmModelMissingMessage"), InfoBarSeverity.Warning);
                return;
            }
            try
            {
                _llm ??= new LlmService(new LlmProviderFactory(new WindowsCredentialService()).Create(_settings.Llm),
                    _settings.Llm.Model, _settings.Llm.ThinkingLevel, _settings.Llm.TranslationEngine,
                    AIplayer.Llm.TranslationGlossary.Parse(_settings.Llm.Glossary), _settings.Llm.TranslationQuality);
            }
            catch (Exception exception)
            {
                TranslateButton.IsChecked = false;
                SetStatus(L("WindowsCaptionErrorTitle"), L(UserErrorFormatter.MessageKey(exception)), InfoBarSeverity.Error);
                return;
            }
            _translating = true;
            _translationGeneration++;
            _translationQueue.Clear();
            _translationDisplayRevision = 0;
            _pendingCommittedSource = string.Empty;
            _translationSourceContext = string.Empty;
            TranslationOnlyButton.IsEnabled = true;
            TranslateButton.Content = L("WindowsCaptionTranslateOn.Content");
            RebuildHistoryText();
            UpdateCaptionFontSize();
            var cancellation = _translationCancellation ??= new CancellationTokenSource();
            _translationTask ??= Task.Run(() => TranslationLoopAsync(cancellation.Token));
            // Translation can be enabled midway through a sentence. Seed the
            // new generation with the currently visible stable sentence once.
            var currentStable = NormalizeHistoryText(_captionStabilizer.ConfirmedText);
            var currentSentence = LiveCaptionDisplaySegmenter.Split(currentStable, _settings.Asr.Language).LastOrDefault();
            if (!string.IsNullOrWhiteSpace(currentSentence)) QueueStableTranslation(currentSentence, false);
        }
        else
        {
            _translating = false;
            _translationGeneration++;
            _translationQueue.Clear();
            _translationDisplayRevision = 0;
            _pendingCommittedSource = string.Empty;
            _translationSourceContext = string.Empty;
            _pendingFlushTimer.Stop();
            TranslateButton.Content = L("WindowsCaptionTranslate.Content");
            TranslationOnlyButton.IsEnabled = false;
            ClearTranslationHistory();
            UpdateCaptionFontSize();
        }
    }

    private async Task TranslationLoopAsync(CancellationToken cancellationToken)
    {
        var activeGeneration = -1L;
        var activeDisplayRevision = -1L;
        var translatedSentence = string.Empty;
        var sentenceCompleted = false;
        var replaceDisplayedTranslation = false;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var firstItem = await _translationQueue.ReadAsync(cancellationToken).ConfigureAwait(false);
                if (!_translating || firstItem.Generation != _translationGeneration ||
                    string.IsNullOrWhiteSpace(firstItem.Text)) continue;
                if (firstItem.Generation != activeGeneration)
                {
                    activeGeneration = firstItem.Generation;
                    activeDisplayRevision = firstItem.DisplayRevision;
                    translatedSentence = string.Empty;
                    sentenceCompleted = false;
                    replaceDisplayedTranslation = false;
                }
                else if (firstItem.DisplayRevision != activeDisplayRevision)
                {
                    activeDisplayRevision = firstItem.DisplayRevision;
                    translatedSentence = string.Empty;
                    sentenceCompleted = false;
                    replaceDisplayedTranslation = true;
                }
                if (sentenceCompleted)
                {
                    translatedSentence = string.Empty;
                    sentenceCompleted = false;
                    replaceDisplayedTranslation = true;
                }

                var translated = await TranslateAsync(
                    firstItem,
                    translatedSentence,
                    replaceDisplayedTranslation,
                    cancellationToken).ConfigureAwait(false);
                if (translated.Length == 0) continue;
                translatedSentence = AppendTranslation(translatedSentence, translated);
                sentenceCompleted = firstItem.CompletesSentence;
                replaceDisplayedTranslation = false;
            }
        }
        catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        catch (Exception exception) { await AppLog.WriteAsync("error", "captions", "CAPTION_TRANSLATION_ERROR", exception.Message, exception); }
    }

    private async Task<string> TranslateAsync(
        LiveTranslationRequest request,
        string prefix,
        bool replaceDisplayedTranslation,
        CancellationToken cancellationToken)
    {
        var llm = _llm;
        if (llm is null) return string.Empty;
        try
        {
            var replacementApplied = false;
            var progress = new InlineProgress<string>(partial => DispatcherQueue.TryEnqueue(() =>
            {
                if (!_translating || request.Generation != _translationGeneration ||
                    request.Sequence < _latestTranslationRevision) return;
                if (SetLatestTranslation(
                    AppendTranslation(prefix, partial),
                    request.Sequence,
                    replaceDisplayedTranslation && !replacementApplied))
                {
                    replacementApplied = true;
                }
                UpdateCaptionFontSize();
            }));
            var translated = await llm.TranslateLiveAsync(
                request.Text,
                request.SourceContext,
                prefix,
                _settings.Llm.TranslationLanguage,
                progress,
                cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(translated))
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!_translating || request.Generation != _translationGeneration) return;
                    if (SetLatestTranslation(
                        AppendTranslation(prefix, translated),
                        request.Sequence,
                        replaceDisplayedTranslation && !replacementApplied))
                    {
                        replacementApplied = true;
                    }
                    UpdateCaptionFontSize();
                });
            return translated;
        }
        catch (OperationCanceledException) { return string.Empty; }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "captions", "CAPTION_TRANSLATION_ERROR", exception.Message, exception);
            DispatcherQueue.TryEnqueue(() => SetStatus(L("WindowsCaptionErrorTitle"), L(UserErrorFormatter.MessageKey(exception)), InfoBarSeverity.Error));
            return string.Empty;
        }
    }

    private void QueueStableTranslation(string stableDelta, bool flush)
    {
        var delta = NormalizeHistoryText(stableDelta);
        if (delta.Length > 0) _pendingCommittedSource = AppendSource(_pendingCommittedSource, delta);
        if (_pendingCommittedSource.Length == 0) return;

        var consumed = 0;
        for (var index = 0; index < _pendingCommittedSource.Length; index++)
        {
            var character = _pendingCommittedSource[index];
            if (!IsClauseBoundary(character)) continue;
            var completesSentence = SubtitlePunctuation.IsSentenceTerminator(character) ||
                SubtitlePunctuation.IsComma(character) &&
                LiveCaptionDisplaySegmenter.IsJapaneseText(_settings.Asr.Language, _pendingCommittedSource);
            var end = index + 1;
            if (completesSentence)
            {
                while (end < _pendingCommittedSource.Length &&
                    (SubtitlePunctuation.IsSentenceTerminator(_pendingCommittedSource[end]) ||
                     SubtitlePunctuation.IsClosingCharacter(_pendingCommittedSource[end]))) end++;
            }
            var chunk = _pendingCommittedSource[consumed..end].Trim();
            if (chunk.Length > 0) EnqueueTranslationChunk(chunk, completesSentence);
            consumed = end;
            index = end - 1;
        }

        _pendingCommittedSource = _pendingCommittedSource[consumed..].TrimStart();
        if (flush && _pendingCommittedSource.Length > 0)
        {
            EnqueueTranslationChunk(_pendingCommittedSource, true);
            _pendingCommittedSource = string.Empty;
        }

        if (_pendingCommittedSource.Length > 0)
        {
            // Do not restart the debounce window for every rolling ASR update.
            // Live recognition commonly commits another delta before 1.2 s;
            // continually resetting the timer meant punctuation-free speech
            // could remain buffered forever and no translation was displayed.
            if (!_pendingFlushTimer.IsRunning) _pendingFlushTimer.Start();
        }
        else if (_pendingFlushTimer.IsRunning)
        {
            _pendingFlushTimer.Stop();
        }
    }

    private void EnqueueTranslationChunk(string text, bool completesSentence)
    {
        var normalized = NormalizeHistoryText(text);
        if (normalized.Length == 0) return;
        var request = new LiveTranslationRequest(
            normalized,
            _translationSourceContext,
            _translationGeneration,
            ++_translationRequestSequence,
            _translationDisplayRevision,
            completesSentence);
        _translationQueue.Enqueue(request);
        _translationSourceContext = AppendSource(_translationSourceContext, normalized);
        if (_translationSourceContext.Length > 480) _translationSourceContext = _translationSourceContext[^480..].TrimStart();
    }

    private static bool IsClauseBoundary(char character) =>
        SubtitlePunctuation.IsSentenceTerminator(character) || SubtitlePunctuation.IsClauseTerminator(character);

    private static bool IsSentenceComplete(string text)
    {
        return SubtitlePunctuation.EndsSentence(text);
    }

    // Japanese never separates its words with spaces, so a fragment that ends
    // next to CJK text must be appended without the space a Korean or Latin
    // transcript would need.
    private static string AppendSource(string current, string next) =>
        SubtitleTextFlow.Append(NormalizeHistoryText(current), NormalizeHistoryText(next));

    private static string AppendTranslation(string current, string next) =>
        SubtitleTextFlow.Append(NormalizeHistoryText(current), NormalizeHistoryText(next));

    private void OnPendingFlushTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (!_translating || string.IsNullOrWhiteSpace(_pendingCommittedSource)) return;
        EnqueueTranslationChunk(_pendingCommittedSource, IsSentenceComplete(_pendingCommittedSource));
        _pendingCommittedSource = string.Empty;
    }
}
