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
    private async Task StartGeminiCaptionsAsync()
    {
        // Gemini 4 Live Translate shares the Google provider API key, so a single
        // stored credential covers both text generation and live translation.
        var apiKey = new WindowsCredentialService().Read(CredentialIdentifier.ForLlm("Google"))?.Secret;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            SetStatus(L("GeminiLiveApiKeyMissingTitle"), L("GeminiLiveApiKeyMissingMessage"), InfoBarSeverity.Warning);
            return;
        }

        ClearCaptionHistory();
        _geminiCommittedCaption = string.Empty;
        _geminiInterimCaption = string.Empty;
        _geminiTranslation = string.Empty;
        _geminiTurnActive = false;
        var controller = new GeminiLiveCaptionController();
        controller.InputTranscriptionReceived += OnGeminiInputTranscription;
        controller.OutputTranscriptionReceived += OnGeminiOutputTranscription;
        controller.TurnCompleted += OnGeminiTurnCompleted;
        controller.Failed += OnGeminiFailed;
        controller.Disconnected += OnGeminiDisconnected;
        _gemini = controller;
        StatusBar.IsOpen = false;
        try
        {
            var model = string.IsNullOrWhiteSpace(_settings.Llm.GeminiLiveModel) ? GeminiLiveTranslateClient.DefaultModel : _settings.Llm.GeminiLiveModel.Trim();
            var targetLanguage = LiveTranslateLanguages.Resolve(_settings.Llm.TranslationLanguage);
            var sourceLanguage = string.Equals(_settings.Asr.Language, "auto", StringComparison.OrdinalIgnoreCase)
                ? null
                : (LiveTranslateLanguages.TryResolve(_settings.Asr.Language, out var code) ? code : null);
            await controller.StartLoopbackAsync(null, apiKey, model, targetLanguage, sourceLanguage);
        }
        catch
        {
            await StopGeminiCaptionsAsync();
            throw;
        }
        CaptionButton.Content = L("WindowsCaptionStop.Content");
        TranslateButton.IsEnabled = true;
        TranslationOnlyButton.IsEnabled = true;
    }

    private async Task StopGeminiCaptionsAsync()
    {
        var controller = _gemini;
        _gemini = null;
        if (controller is not null)
        {
            controller.InputTranscriptionReceived -= OnGeminiInputTranscription;
            controller.OutputTranscriptionReceived -= OnGeminiOutputTranscription;
            controller.TurnCompleted -= OnGeminiTurnCompleted;
            controller.Failed -= OnGeminiFailed;
            controller.Disconnected -= OnGeminiDisconnected;
            try { await controller.StopAsync(); }
            catch (Exception exception) { await AppLog.WriteAsync("warning", "captions", "CAPTION_GEMINI_STOP_ERROR", exception.Message, exception); }
            try { await controller.DisposeAsync(); }
            catch (Exception exception) { await AppLog.WriteAsync("warning", "captions", "CAPTION_GEMINI_DISPOSE_ERROR", exception.Message, exception); }
        }
        _geminiTurnActive = false;
        _geminiInterimCaption = string.Empty;
        _translating = false;
        _translationQueue.Clear();
        _pendingCommittedSource = string.Empty;
        _translationSourceContext = string.Empty;
        CaptionButton.Content = L("WindowsCaptionStart.Content");
        TranslateButton.IsChecked = false;
        TranslateButton.IsEnabled = false;
        TranslationOnlyButton.IsEnabled = false;
    }

    private void ApplyGeminiTranslationToggle()
    {
        _translationGeneration++;
        _translationQueue.Clear();
        _translationDisplayRevision = 0;
        _pendingCommittedSource = string.Empty;
        _translationSourceContext = string.Empty;
        _geminiTurnActive = false;
        _geminiTranslation = string.Empty;
        if (TranslateButton.IsChecked == true)
        {
            _translating = true;
            TranslateButton.Content = L("WindowsCaptionTranslateOn.Content");
            TranslationOnlyButton.IsEnabled = true;
            RebuildHistoryText();
            UpdateCaptionFontSize();
            return;
        }
        _translating = false;
        _pendingFlushTimer.Stop();
        TranslateButton.Content = L("WindowsCaptionTranslate.Content");
        TranslationOnlyButton.IsEnabled = false;
        ClearTranslationHistory();
        RebuildHistoryText();
        UpdateCaptionFontSize();
    }

    private void OnGeminiInputTranscription(object? sender, GeminiLiveTranscription transcription) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(sender, _gemini)) ApplyGeminiInputTranscription(transcription);
        });

    private void ApplyGeminiInputTranscription(GeminiLiveTranscription transcription)
    {
        var text = NormalizeHistoryText(transcription.Text);
        if (text.Length == 0) return;
        if (transcription.IsInterim) _geminiInterimCaption = text;
        else
        {
            _geminiCommittedCaption = AppendSource(_geminiCommittedCaption, text);
            _geminiInterimCaption = string.Empty;
        }
        UpdateGeminiCaptionDisplay();
    }

    private void UpdateGeminiCaptionDisplay()
    {
        if (_geminiCommittedCaption.Length > 4000) _geminiCommittedCaption = _geminiCommittedCaption[^4000..].TrimStart();
        var text = NormalizeHistoryText(AppendSource(_geminiCommittedCaption, _geminiInterimCaption));
        if (text.Length == 0) return;
        if (UpdateCaptionSentences(text, null, out _)) UpdateCaptionFontSize();
    }

    private void OnGeminiOutputTranscription(object? sender, GeminiLiveTranscription transcription) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(sender, _gemini)) ApplyGeminiOutputTranscription(transcription);
        });

    private void ApplyGeminiOutputTranscription(GeminiLiveTranscription transcription)
    {
        if (!_translating) return;
        var text = NormalizeHistoryText(transcription.Text);
        if (text.Length == 0) return;
        var startsTurn = !_geminiTurnActive;
        if (startsTurn)
        {
            _geminiTurnActive = true;
            _geminiTranslation = string.Empty;
        }
        _geminiTranslation = AppendTranslation(_geminiTranslation, text);
        if (SetLatestTranslation(_geminiTranslation, ++_latestTranslationRevision, startsTurn)) UpdateCaptionFontSize();
        if (transcription.Finished) _geminiTurnActive = false;
    }

    private void OnGeminiTurnCompleted(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(sender, _gemini)) return;
            _geminiTurnActive = false;
            if (_geminiInterimCaption.Length == 0) return;
            // Input transcription is normally finalized before turnComplete; keep
            // any remaining interim hypothesis instead of dropping it silently.
            _geminiCommittedCaption = AppendSource(_geminiCommittedCaption, _geminiInterimCaption);
            _geminiInterimCaption = string.Empty;
            UpdateGeminiCaptionDisplay();
        });

    private void OnGeminiFailed(object? sender, Exception exception) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(sender, _gemini)) SetStatus(L("WindowsCaptionErrorTitle"), exception.Message, InfoBarSeverity.Error);
        });

    private void OnGeminiDisconnected(object? sender, string? reason)
    {
        if (!ReferenceEquals(sender, _gemini)) return;
        DispatcherQueue.TryEnqueue(() => HandleGeminiDisconnectedAsync(sender, reason));
    }

    private async void HandleGeminiDisconnectedAsync(object? sender, string? reason)
    {
        if (!ReferenceEquals(sender, _gemini)) return;
        await StopGeminiCaptionsAsync();
        SetStatus(L("GeminiLiveDisconnectedTitle"),
            string.IsNullOrWhiteSpace(reason) ? L("GeminiLiveDisconnectedMessage") : reason,
            InfoBarSeverity.Warning);
    }

    private void OnPendingFlushTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        if (!_translating || string.IsNullOrWhiteSpace(_pendingCommittedSource)) return;
        EnqueueTranslationChunk(_pendingCommittedSource, IsSentenceComplete(_pendingCommittedSource));
        _pendingCommittedSource = string.Empty;
    }
}
