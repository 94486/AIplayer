using AIplayer.Network;
using AIplayer.Playback;
using AIplayer.Settings;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using AIplayer.Diagnostics;
using AIplayer.Asr;
using AIplayer.Hardware;
using AIplayer.Llm;
using AIplayer.Localization;
using AIplayer.WindowsIntegration;
using System.ComponentModel;

namespace AIplayer.Views;

public sealed partial class SettingsWindow
{
    private async void OnSyncModelsClick(object sender, RoutedEventArgs e)
    {
        var providerId = ProviderCombo.SelectedItem?.ToString() ?? "Unsloth Desktop";
        try
        {
            var provider = new LlmProviderFactory(_credentials).Create(providerId,
                string.IsNullOrWhiteSpace(ApiKeyBox.Password) ? null : ApiKeyBox.Password,
                EmptyToNull(BaseUrlBox.Text), EmptyToNull(VoxNexusModelBox.Text), EmptyToNull(VoxNexusRuntimeBox.Text),
                (VoxNexusAcceleration)(VoxNexusAccelerationCombo.SelectedItem ?? VoxNexusAcceleration.Auto));
            using var disposable = provider as IDisposable;
            var models = await provider.GetModelsAsync();
            if (models.Count == 0) throw new InvalidOperationException(L("ProviderNoModelsMessage"));
            _settings.Llm.CachedModels[providerId] = models.Select(model => model.Id).ToList();
            var list = new ListView { ItemsSource = models, DisplayMemberPath = "Id", SelectionMode = ListViewSelectionMode.Single, MinWidth = 420, MinHeight = 320 };
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = F("ProviderModelsTitle", provider.DisplayName), Content = list, PrimaryButtonText = L("UseSelectedButton"), CloseButtonText = L("CloseButton") };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedItem is LlmModel selected) ModelBox.Text = selected.Id;
            await _service.SaveAsync(_settings);
            LocalizationService.Apply(_settings.General.Language);
        }
        catch (Exception exception)
        {
            if (_settings.Llm.CachedModels.TryGetValue(providerId, out var cached) && cached.Count > 0)
            {
                var list = new ListView { ItemsSource = cached, SelectionMode = ListViewSelectionMode.Single, MinWidth = 420, MinHeight = 280 };
                var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = L("CachedModelsTitle"), Content = new StackPanel { Spacing = 8, Children = { new TextBlock { Text = F("ModelSyncCachedMessage", exception.Message), TextWrapping = TextWrapping.Wrap }, list } }, PrimaryButtonText = L("UseSelectedButton"), CloseButtonText = L("CloseButton") };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary && list.SelectedItem is string selected) ModelBox.Text = selected;
            }
            else { StatusBar.Title = L("ModelSyncFailedTitle"); StatusBar.Message = F("ModelSyncManualMessage", exception.Message); StatusBar.Severity = InfoBarSeverity.Warning; StatusBar.IsOpen = true; }
        }
    }

    private async void OnClearRecentHistoryClick(object sender, RoutedEventArgs e)
    {
        if (_clearPlaybackHistory is null) return;
        try
        {
            await _clearPlaybackHistory();
            StatusBar.Title = L("StatusRecentHistoryCleared");
            StatusBar.Message = L("RecentHistoryClearedMessage");
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.IsOpen = true;
        }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "history", "RECENT_HISTORY_CLEAR_ERROR", exception.Message, exception);
            StatusBar.Title = L("ClearRecentHistoryText");
            StatusBar.Message = F("RecentHistoryClearFailedMessage", exception.Message);
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (MinCueDurationBox.Value > CueDurationBox.Value) throw new InvalidOperationException(L("CueDurationValidationMessage"));
            if (string.IsNullOrWhiteSpace(CrispAsrRuntimeBox.Text)) throw new InvalidOperationException(L("CrispAsrRuntimeRequiredMessage"));
            _ = EncodingBox.Text.Trim().Equals("utf-8", StringComparison.OrdinalIgnoreCase) ? new System.Text.UTF8Encoding(false, true) : System.Text.Encoding.GetEncoding(EncodingBox.Text.Trim());
            var previousLanguage = _settings.General.Language;
            _settings.General.Language = (LanguageCombo.SelectedItem as AppLanguageOption)?.Value ?? AppLanguage.Default; _settings.General.Theme = (AppTheme)(ThemeCombo.SelectedItem ?? AppTheme.Dark); _settings.General.UiFontFamily = UiFontButton.Content?.ToString() ?? GeneralSettings.DefaultUiFontFamily; _settings.General.RecentMediaCount = (int)RecentCountBox.Value; _settings.General.ResumePlayback = ResumeCheck.IsChecked == true; _settings.General.DefaultFolder = EmptyToNull(DefaultFolderBox.Text);
            _settings.Playback.HardwareDecoder = (HardwareDecoder)(HardwareCombo.SelectedItem ?? HardwareDecoder.Auto); _settings.Playback.HdrOutput = (HdrOutputMode)(HdrOutputCombo.SelectedItem ?? HdrOutputMode.Auto); _settings.Playback.RtxVideoSuperResolution = (RtxVideoSuperResolutionMode)(RtxCombo.SelectedItem ?? RtxVideoSuperResolutionMode.Auto); _settings.Playback.DefaultVolume = VolumeBox.Value; _settings.Playback.SeekIntervalSeconds = SeekBox.Value; _settings.Playback.UseLargeToolbarIcons = ToolbarIconSizeCombo.SelectedIndex == 1; _settings.Playback.Renderer = RendererBox.Text.Trim(); _settings.Playback.DefaultAudioLanguage = EmptyToNull(AudioLanguageBox.Text); _settings.Playback.DefaultSubtitleLanguage = EmptyToNull(SubtitleLanguageBox.Text);
            _settings.Subtitle.FontFamily = SubtitleFontButton.Content?.ToString() ?? SubtitleSettings.DefaultFontFamily; _settings.Subtitle.FontSize = SubtitleSizeBox.Value; _settings.Subtitle.SyncOffsetMs = (int)Math.Clamp(double.IsFinite(SubtitleOffsetBox.Value) ? SubtitleOffsetBox.Value : 0, SubtitleSettings.MinimumSyncOffsetMs, SubtitleSettings.MaximumSyncOffsetMs); _settings.Subtitle.Segmentation.MaximumCueSeconds = CueDurationBox.Value; _settings.Subtitle.Color = FormatColor(SubtitleColorPicker.Color); _settings.Subtitle.Background = FormatColor(SubtitleBackgroundPicker.Color); _settings.Subtitle.Outline = OutlineBox.Value; _settings.Subtitle.BottomMargin = (int)BottomMarginBox.Value; _settings.Subtitle.Encoding = EncodingBox.Text; _settings.Subtitle.Segmentation.MinimumCueSeconds = MinCueDurationBox.Value; _settings.Subtitle.Segmentation.MaximumLines = (int)MaxLinesBox.Value; _settings.Subtitle.Segmentation.TargetCharactersPerLine = (int)TargetCharsBox.Value; _settings.Subtitle.Segmentation.SilenceSplitSeconds = SilenceSplitBox.Value; _settings.Subtitle.Segmentation.MaximumCharactersPerSecond = MaximumCpsBox.Value;
            _settings.Asr.Model = SelectedAsrChoice(); _settings.Asr.ModelPath = AsrModels.FileNameFor(_settings.Asr.Model); _settings.Asr.AlignerPath = null; AsrRuntimePaths.SetWorkerDirectory(ResolveAsrWorkerDirectory(AsrWorkerFolderBox.Text)); _settings.Asr.WorkerDirectory = EmptyToNull(AsrWorkerFolderBox.Text); _settings.Asr.CrispAsrRuntimeDirectory = AsrRuntimePaths.CrispAsrRuntimeDirectory; _settings.Asr.Device = (AsrDevice)(AsrDeviceCombo.SelectedItem ?? AsrDevice.Auto); _settings.Asr.AlignerDevice = AsrAlignerDevice.Auto; _settings.Asr.Precision = (AsrPrecision)(PrecisionCombo.SelectedItem ?? AsrPrecision.Auto); _settings.Asr.UseVad = VadCheck.IsChecked == true; _settings.Asr.PlaybackCaptions = PlaybackCaptionModeCombo.SelectedIndex == 1 ? PlaybackCaptionMode.Auto : PlaybackCaptionMode.Manual; _settings.Asr.Language = AsrLanguageBox.Text.Trim(); _settings.Asr.ChunkDurationSeconds = ChunkDurationBox.Value;
            _settings.Network.TimeoutSeconds = (int)NetworkTimeoutBox.Value; _settings.Network.Proxy = EmptyToNull(ProxyBox.Text); _settings.Capture.CaptureFolder = EmptyToNull(CaptureFolderBox.Text); _settings.Capture.CameraDeviceId = EmptyToNull(CameraIdBox.Text); _settings.Capture.MicrophoneDeviceId = EmptyToNull(MicrophoneIdBox.Text); _settings.Capture.Width = (int)CaptureWidthBox.Value; _settings.Capture.Height = (int)CaptureHeightBox.Value; _settings.Capture.FrameRate = (int)CaptureFpsBox.Value; _settings.Capture.CaptionFontSize = CaptionSizeBox.Value; _settings.Capture.CaptionTextColor = FormatColor(CaptionTextColorPicker.Color); _settings.Capture.CaptionBackgroundColor = FormatColor(CaptionBackgroundPicker.Color); _settings.Capture.CaptionPosition = CaptionPositionCombo.SelectedItem?.ToString() ?? "Bottom"; _settings.Capture.CaptionMaximumLines = (int)CaptionLinesBox.Value;
            _settings.Llm.Provider = ProviderCombo.SelectedItem?.ToString() ?? LlmSettings.DefaultLocalProvider; _settings.Llm.Model = EmptyToNull(ModelBox.Text) ?? (_settings.Llm.Provider == "VoxNexus" ? LlmSettings.DefaultVoxNexusModel : null); _settings.Llm.VoxNexusRuntimeDirectory = EmptyToNull(VoxNexusRuntimeBox.Text); _settings.Llm.VoxNexusModelPath = EmptyToNull(VoxNexusModelBox.Text); _settings.Llm.VoxNexusAcceleration = (VoxNexusAcceleration)(VoxNexusAccelerationCombo.SelectedItem ?? VoxNexusAcceleration.Auto); _settings.Llm.ThinkingLevel = (ThinkingLevel)(ThinkingCombo.SelectedItem ?? ThinkingLevel.Default); _settings.Llm.TranslationLanguage = TranslationLanguages.ResolveValue(TranslationLanguageCombo.Text) is { Length: > 0 } translationTarget ? translationTarget : LlmSettings.DefaultTranslationLanguage; _settings.Llm.BaseUrl = EmptyToNull(BaseUrlBox.Text); _settings.Llm.TranslationEngine = TranslationEngineCombo.SelectedIndex == 1 ? TranslationEngine.TranslationModel : TranslationEngine.Llm; _settings.Llm.TranslationQuality = (TranslationQualityMode)Math.Clamp(TranslationQualityCombo.SelectedIndex, 0, 2); _settings.Llm.Glossary = (GlossaryBox.Text ?? string.Empty).Trim();
            _settings.Diagnostics.RecordPerformanceHistory = TelemetryCheck.IsChecked == true;
            DevicePresetService.RecordUserChoices(_settings, _hardware, IsAsrModelInstalled, IsVoxNexusGpuBackendAvailable());
            if (!string.IsNullOrEmpty(ApiKeyBox.Password)) _credentials.Save(CredentialIdentifier.ForLlm(_settings.Llm.Provider), _settings.Llm.Provider, ApiKeyBox.Password);
            // Window layout and workspace mode are owned by the main window (and may have
            // changed while Preferences was open); never overwrite them with this dialog's
            // startup snapshot.
            try { _settings.Window = (await _service.LoadAsync()).Window; }
            catch (Exception exception) { await AppLog.WriteAsync("warning", "settings", "SETTINGS_WINDOW_PRESERVE_ERROR", exception.Message, exception); }
            await _service.SaveAsync(_settings);
            PerformanceTelemetry.Enabled = _settings.Diagnostics.RecordPerformanceHistory;
            SettingsSaved?.Invoke(this, _settings);
            if (_settings.General.Language != previousLanguage)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot,
                    RequestedTheme = Root.ActualTheme,
                    Title = L("LanguageRestartTitle"),
                    Content = L("LanguageRestartMessage"),
                    PrimaryButtonText = L("RestartNowButton"),
                    CloseButtonText = L("LaterButton")
                };
                if (await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    RestartRequested?.Invoke(this, EventArgs.Empty);
                    return;
                }
            }
            Close();
        }
        catch (Exception exception) { StatusBar.Title = L("SettingsErrorTitle"); StatusBar.Message = exception.Message; StatusBar.Severity = InfoBarSeverity.Error; StatusBar.IsOpen = true; }
    }

    private async void OnBrowseDefaultFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null) DefaultFolderBox.Text = folder.Path;
        }
        catch (Exception exception) { StatusBar.Title = L("SettingsErrorTitle"); StatusBar.Message = exception.Message; StatusBar.Severity = InfoBarSeverity.Error; StatusBar.IsOpen = true; }
    }

    private void OnClearDefaultFolderClick(object sender, RoutedEventArgs e) => DefaultFolderBox.Text = string.Empty;

    private async void OnBrowseCaptureFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null) CaptureFolderBox.Text = folder.Path;
        }
        catch (Exception exception) { StatusBar.Title = L("SettingsErrorTitle"); StatusBar.Message = exception.Message; StatusBar.Severity = InfoBarSeverity.Error; StatusBar.IsOpen = true; }
    }

    private void OnClearCaptureFolderClick(object sender, RoutedEventArgs e) => CaptureFolderBox.Text = string.Empty;

    private async void OnBrowseAsrWorkerFolderClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null) AsrWorkerFolderBox.Text = folder.Path;
        }
        catch (Exception exception) { StatusBar.Title = L("SettingsErrorTitle"); StatusBar.Message = exception.Message; StatusBar.Severity = InfoBarSeverity.Error; StatusBar.IsOpen = true; }
    }

    private void OnClearAsrWorkerFolderClick(object sender, RoutedEventArgs e) => AsrWorkerFolderBox.Text = string.Empty;

    private void OnAsrWorkerFolderChanged(object sender, TextChangedEventArgs e)
    {
        try
        {
            var workerDirectory = AsrRuntimePaths.ResolveWorkerDirectory(AsrWorkerFolderBox.Text);
            CrispAsrRuntimeBox.Text = Path.Combine(workerDirectory, "crispasr");
            AsrModelFolderBox.Text = workerDirectory;
            UpdateAsrModelPaths();
            UpdateAsrAccelerationSummary();
            UpdateHardwarePresetDisplay();
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or System.Security.SecurityException or IOException) { }
    }

    private static string ResolveAsrWorkerDirectory(string text)
    {
        try { return AsrRuntimePaths.ResolveWorkerDirectory(text); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or System.Security.SecurityException or IOException)
        {
            throw new InvalidOperationException(L("AsrWorkerFolderInvalidMessage"), exception);
        }
    }

    private void OnClearApiKeyClick(object sender, RoutedEventArgs e)
    {
        var provider = ProviderCombo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(provider)) return;
        _credentials.Delete(CredentialIdentifier.ForLlm(provider));
        ApiKeyBox.Password = string.Empty;
        StatusBar.Title = L("CredentialRemovedTitle"); StatusBar.Message = F("CredentialRemovedMessage", provider); StatusBar.Severity = InfoBarSeverity.Success; StatusBar.IsOpen = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Close();
    private static string? EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    private static string L(string key) => LocalizationService.Get(key);
}
