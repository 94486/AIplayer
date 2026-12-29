using AIplayer.Playback;
using AIplayer.Controllers;
using AIplayer.Subtitle;
using AIplayer.Subtitle.Editing;
using AIplayer.Views;
using AIplayer.Settings;
using AIplayer.Asr;
using AIplayer.Hardware;
using AIplayer.Llm;
using AIplayer.Media;
using AIplayer.Diagnostics;
using AIplayer.Localization;
using AIplayer.Timeline;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using WinRT.Interop;
using Windows.ApplicationModel.DataTransfer;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;

namespace AIplayer;

public sealed partial class MainWindow
{
    private async void OnOpenMediaClick(object sender, RoutedEventArgs e) => await _mediaSession.PickAndOpenMediaAsync();

    private async void OnOpenUrlClick(object sender, RoutedEventArgs e)
    {
        var input = new TextBox { PlaceholderText = "https://example.com/video.m3u8", MinWidth = 460 };
        var dialog = CreateDialog(L("OpenUrlTitle"), input, L("OpenButton"));
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return;
        if (!Uri.TryCreate(input.Text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            await ShowMessageAsync(L("InvalidUrlTitle"), L("InvalidUrlMessage"));
            return;
        }
        await _mediaSession.OpenAsync(uri.AbsoluteUri);
    }

    private void OnRootDragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = L("OpenMedia.Text");
            e.DragUIOverride.IsCaptionVisible = true;
        }
        else if (e.DataView.Contains(StandardDataFormats.Text)) e.AcceptedOperation = DataPackageOperation.Link;
    }

    private async void OnRootDrop(object sender, DragEventArgs e)
    {
        try
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                await _mediaSession.OpenDroppedFilesAsync(items.OfType<StorageFile>().Select(file => file.Path));
                return;
            }
            if (e.DataView.Contains(StandardDataFormats.Text))
            {
                var value = (await e.DataView.GetTextAsync()).Trim();
                if (Path.IsPathFullyQualified(value)) await _mediaSession.OpenDroppedFilesAsync(new[] { value });
                else if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") await _mediaSession.OpenAsync(uri.AbsoluteUri);
            }
        }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "drag-drop", "DROP_OPEN_ERROR", exception.Message, exception);
            await ShowMessageAsync(L("PlaybackErrorTitle"), exception.Message);
        }
    }

    private void OnNativeVideoFilesDropped(object? sender, FilesDroppedEventArgs e)
    {
        var paths = e.Paths.ToArray();
        DispatcherQueue.TryEnqueue(async () =>
        {
            try { await _mediaSession.OpenDroppedFilesAsync(paths); }
            catch (Exception exception)
            {
                await AppLog.WriteAsync("error", "drag-drop", "NATIVE_DROP_OPEN_ERROR", exception.Message, exception);
                await ShowMessageAsync(L("PlaybackErrorTitle"), exception.Message);
            }
        });
    }

    private void OnNativeVideoDoubleClicked(object? sender, EventArgs e)
    {
        if (_playback.State is PlaybackState.Playing or PlaybackState.Paused) TryPlayback(_playback.TogglePause);
    }

    private void OnNativeVideoClicked(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(() =>
        {
            _fullscreen.RevealPanelAtCurrentPointer();
            DismissOpenMenus();
            FocusPlaybackSurface();
        });

    private void DismissOpenMenus()
    {
        if (RootGrid.XamlRoot is not { } xamlRoot) return;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).ToArray())
        {
            if (popup.Child is MenuFlyoutPresenter) popup.IsOpen = false;
        }
    }

    /// <summary>
    /// Handles a launch redirected from a secondary app instance: brings this window
    /// to the foreground and opens the forwarded files.
    /// </summary>
    public void ActivateFromExternalLaunch(IReadOnlyList<string>? filePaths)
    {
        BringToFront();
        if (filePaths is not { Count: > 0 }) return;
        _ = _mediaSession.OpenForwardedFilesAsync(filePaths);
    }

    private void BringToFront()
    {
        var handle = WindowNative.GetWindowHandle(this);
        // Restoring is limited to the minimized state: issuing SW_RESTORE while the window is
        // maximized would return it to its normal size, so a maximized window is only brought
        // to the foreground and keeps its maximized state.
        if (_appWindow?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            ShowWindow(handle, 9); // SW_RESTORE
        SetForegroundWindow(handle);
    }

    private void UpdateWindowTitle(string displayName)
    {
        var title = string.IsNullOrWhiteSpace(displayName) ? "AIplayer" : $"{displayName} - AIplayer";
        Title = title;
        if (_appWindow is not null) _appWindow.Title = title;
        // Keep the brand label stable in the custom title bar and show the
        // current media beside it instead of replacing the app name.
        if (WindowMediaTitleText is not null)
            WindowMediaTitleText.Text = string.IsNullOrWhiteSpace(displayName) ? string.Empty : $"/ {displayName}";
        if (EmptyStateOverlay is not null)
            EmptyStateOverlay.Visibility = string.IsNullOrWhiteSpace(displayName) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => _playbackController.TogglePause();
    private void PlayFromBeginning() => _playbackController.PlayFromBeginning();
    private void OnGoToBeginningClick(object sender, RoutedEventArgs e) => _playbackController.GoToBeginning();
    private void OnStopClick(object sender, RoutedEventArgs e) => _playbackController.Stop();
    private async void OnPreviousMediaClick(object sender, RoutedEventArgs e) => await _mediaNavigation.OpenPreviousAsync();
    private async void OnNextMediaClick(object sender, RoutedEventArgs e) => await _mediaNavigation.OpenNextAsync();
    private void OnFrameStepClick(object sender, RoutedEventArgs e) => _playbackController.FrameStep();
    private async void OnSaveScreenshotClick(object sender, RoutedEventArgs e) => await _playbackController.SaveScreenshotAsync();
    private void OnSeekBackClick(object sender, RoutedEventArgs e) => _playbackController.SeekBackward();
    private void OnSeekForwardClick(object sender, RoutedEventArgs e) => _playbackController.SeekForward();
    private void OnMuteClick(object sender, RoutedEventArgs e) => _playbackController.ToggleMute();
    private void OnToggleSubtitleVisibilityClick(object sender, RoutedEventArgs e) => ApplySubtitleVisibilitySelection();

    private void ToggleSubtitleVisibility()
    {
        SubtitleVisibilityMenuItem.IsChecked = !_playback.AreSubtitlesVisible;
        ApplySubtitleVisibilitySelection();
    }

    private void ApplySubtitleVisibilitySelection()
    {
        var visible = SubtitleVisibilityMenuItem.IsChecked;
        _settings.Playback.ShowSubtitles = visible;
        ApplySubtitleVisibilityPreference();
        ShowSubtitleVisibilityOverlay();
    }
    private void OnRateChanged(object sender, SelectionChangedEventArgs e) => _playbackController?.ChangeRate(RateCombo.SelectedItem);
    private void OnRepeatClick(object sender, RoutedEventArgs e) => _playbackController.CycleRepeatMode();
    private void OnSetAbStartClick(object sender, RoutedEventArgs e) => _playbackController.SetAbStart();
    private void OnSetAbEndClick(object sender, RoutedEventArgs e) => _playbackController.SetAbEnd();
    private void OnClearAbClick(object sender, RoutedEventArgs e) => _playbackController.ClearAb();
    private void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs e) => _playbackController?.ChangeVolume(e.NewValue);

    private void ShowSubtitleVisibilityOverlay()
    {
        if (!_playback.IsAvailable) return;
        TryPlayback(() => _playback.ShowOsdText(L(_playback.AreSubtitlesVisible ? "OsdSubtitlesOn" : "OsdSubtitlesOff"), 1.5));
    }

    private void OnPositionSliderChanged(object sender, RangeBaseValueChangedEventArgs e) => _playbackController?.PositionSliderChanged(e.NewValue);
    private void OnPositionSliderPointerPressed(object sender, PointerRoutedEventArgs e) => _playbackController?.PositionSliderPressed();
    private void OnPositionSliderPointerReleased(object sender, PointerRoutedEventArgs e) => _playbackController?.PositionSliderReleased();

    private async void OnLoadSubtitleClick(object sender, RoutedEventArgs e) => await _subtitleSession.PickAndLoadAsync();
    private async Task LoadSubtitleFromPathAsync(string path) => await _subtitleSession.LoadAsync(path);

    private bool LoadRecoveredSubtitle(SubtitleDocument document)
    {
        _subtitleSession.BindRecovered(document);
        ShowSubtitlePanelForWorkspace();
        ScheduleSubtitleOverlaySync(force: true);
        return true;
    }
    private async void OnSaveSubtitleClick(object sender, RoutedEventArgs e) => await _subtitleSession.SaveCurrentAsync();
    private async void OnSaveSubtitleAsClick(object sender, RoutedEventArgs e) => await _subtitleSession.SaveAsAsync();
    private async void OnExportCompleteSrtClick(object sender, RoutedEventArgs e) => await _subtitleSession.ExportCompleteSrtAsync();

    private void OnAddCueClick(object sender, RoutedEventArgs e)
        => _subtitleEditor.AddCue();

    private void OnDeleteCueClick(object sender, RoutedEventArgs e)
        => _subtitleEditor.DeleteSelectedCues();

    private void OnDeleteAllCuesClick(object sender, RoutedEventArgs e)
        => _subtitleEditor.DeleteAllCues();

    private void OnSplitCueClick(object sender, RoutedEventArgs e)
        => _subtitleEditor.SplitSelectedCue();

    private void OnMergeCueClick(object sender, RoutedEventArgs e)
        => _subtitleEditor.MergeSelectedCues();

    private void OnUndoClick(object sender, RoutedEventArgs e) => _subtitleEditor.Undo();
    private void OnRedoClick(object sender, RoutedEventArgs e) => _subtitleEditor.Redo();
    private void OnCueTextGotFocus(object sender, RoutedEventArgs e) => _subtitleEditor.CueTextGotFocus(sender);
    private void OnCueTextLostFocus(object sender, RoutedEventArgs e) => _subtitleEditor.CueTextLostFocus(sender);
    private void OnCueTextPreviewKeyDown(object sender, KeyRoutedEventArgs e) => _subtitleEditor.CueTextPreviewKeyDown(sender, e);
    private void OnCueTextCompositionStarted(object sender, TextCompositionStartedEventArgs e) => _subtitleEditor.CueTextCompositionStarted(sender);
    private void OnCueTextCompositionEnded(object sender, TextCompositionEndedEventArgs e) => _subtitleEditor.CueTextCompositionEnded(sender);
    private void OnRetranslateCueClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: SubtitleCue cue }) _ = _aiWorkflow.RetranslateCuesAsync(new[] { cue });
    }

    private void OnCueTimeGotFocus(object sender, RoutedEventArgs e) => _subtitleEditor.CueTimeGotFocus(sender);

    private void OnCueTimeLostFocus(object sender, RoutedEventArgs e) => _subtitleEditor.CueTimeLostFocus(sender);

    private void OnCueTimePreviewKeyDown(object sender, KeyRoutedEventArgs e) => _subtitleEditor.CueTimePreviewKeyDown(sender, e);

    private void OnDuplicateCueClick(object sender, RoutedEventArgs e)
        => _subtitleEditor.DuplicateSelectedCues();

    private async void OnShiftCueClick(object sender, RoutedEventArgs e)
        => await _subtitleEditor.ShiftCuesAsync();

    private async void OnAdjustSubtitleSyncClick(object sender, RoutedEventArgs e)
        => await _subtitleEditor.AdjustSynchronizationAsync();

    private void OnSelectAllCuesClick(object sender, RoutedEventArgs e) => _subtitleEditor.SelectAll();

    private void OnCopyCuesClick(object sender, RoutedEventArgs e)
        => _subtitleEditor.CopySelectedCues();

    private async void OnPasteCuesClick(object sender, RoutedEventArgs e)
        => await _subtitleEditor.PasteCuesAsync();
    private void OnSubtitleItemClick(object sender, ItemClickEventArgs e) => _subtitleEditor.SubtitleItemClicked(e);

    private void OnSubtitleItemDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        var element = e.OriginalSource as DependencyObject;
        while (element is not null)
        {
            if (element is FrameworkElement { DataContext: SubtitleCue cue })
            {
                _subtitleEditor.EditCue(cue);
                e.Handled = true;
                return;
            }
            element = VisualTreeHelper.GetParent(element);
        }
    }

    private void OnSetCueStartClick(object sender, RoutedEventArgs e) => _subtitleEditor.SetSelectedCueStartToPlayhead();
    private void OnSetCueEndClick(object sender, RoutedEventArgs e) => _subtitleEditor.SetSelectedCueEndToPlayhead();
    private void OnNudgeCuesBackClick(object sender, RoutedEventArgs e) => _subtitleEditor.NudgeSelectedCuesBackward();
    private void OnNudgeCuesForwardClick(object sender, RoutedEventArgs e) => _subtitleEditor.NudgeSelectedCuesForward();

    private void OnToggleCueLoopClick(object sender, RoutedEventArgs e)
    {
        if (_syncingCueLoopButton) return;
        _subtitleEditor.ToggleCueLoop();
    }

    private void OnTimelineEditClick(object sender, RoutedEventArgs e) => _subtitleEditor.FocusSelectedCueText();

private void OnTimelineZoomOutClick(object sender, RoutedEventArgs e) => _subtitleEditor.ZoomTimeline(0.8);
    private void OnTimelineZoomInClick(object sender, RoutedEventArgs e) => _subtitleEditor.ZoomTimeline(1.25);
    private void OnTimelineFitClick(object sender, RoutedEventArgs e) => _subtitleEditor.FitTimeline();

    private void UpdateTimelineZoomUi(double pixelsPerSecond)
    {
        _syncingTimelineZoom = true;
        try
        {
            TimelineZoomSlider.Value = TimelineTransform.PixelsPerSecondToZoomFraction(pixelsPerSecond) * 100;
            var percent = pixelsPerSecond / TimelineTransform.DefaultPixelsPerSecond * 100;
            TimelineZoomText.Text = percent.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "%";
        }
        finally
        {
            _syncingTimelineZoom = false;
        }
    }

    private void OnTimelineZoomSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingTimelineZoom || _subtitleEditor is null) return;
        _subtitleEditor.SetTimelineZoomFraction(e.NewValue / 100d);
    }

    private void OnTimelineRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var point = e.GetPosition(TimelineCanvas);
        var hasCue = _subtitleEditor.TrySelectTimelineCueAt(point.X, point.Y);
        string Gesture(string action) => _settings.General.Shortcuts.TryGetValue(action, out var gesture) ? gesture : string.Empty;
        var flyout = new MenuFlyout();
        if (hasCue)
        {
            flyout.Items.Add(CreateMenuAction(L("TimelineMenuEdit"), Symbol.Edit, _subtitleEditor.FocusSelectedCueText));
            flyout.Items.Add(CreateMenuAction(L("SplitCue.Text"), Symbol.Cut, _subtitleEditor.SplitSelectedCue, Gesture(ShortcutActions.SplitCue)));
            flyout.Items.Add(CreateMenuAction(L("MergeCue.Text"), Symbol.Shuffle, _subtitleEditor.MergeSelectedCues));
            var loop = new ToggleMenuFlyoutItem { Text = L("TimelineCueLoopButton.Content"), IsChecked = _subtitleEditor.CueLoopEnabled };
            loop.Click += (_, _) => _subtitleEditor.ToggleCueLoop();
            flyout.Items.Add(loop);
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(CreateMenuAction(L("DeleteCue.Text"), Symbol.Delete, _subtitleEditor.DeleteSelectedCues, Gesture(ShortcutActions.DeleteCue)));
            flyout.Items.Add(new MenuFlyoutSeparator());
        }
        flyout.Items.Add(CreateMenuAction(L("SelectAll.Text"), Symbol.SelectAll, _subtitleEditor.SelectAll));
        flyout.ShowAt(TimelineCanvas, new FlyoutShowOptions { Position = point });
        e.Handled = true;
    }

    private static MenuFlyoutItem CreateMenuAction(string text, Symbol icon, Action action, string? accelerator = null)
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = new SymbolIcon(icon),
            KeyboardAcceleratorTextOverride = accelerator
        };
        item.Click += (_, _) => action();
        return item;
    }

    private void OnTimelinePointerExited(object sender, PointerRoutedEventArgs e) => _subtitleEditor.TimelinePointerExited(e);
    private void OnTimelineDoubleTapped(object sender, DoubleTappedRoutedEventArgs e) => _subtitleEditor.TimelineDoubleTapped(e);

    private void RefreshTimelineToolbarTooltips()
    {
        string Gesture(string action) => _settings.General.Shortcuts.TryGetValue(action, out var gesture) ? gesture : string.Empty;
        static string WithShortcut(string text, string gesture) => string.IsNullOrWhiteSpace(gesture) ? text : $"{text} ({gesture})";
        ToolTipService.SetToolTip(TimelineEditButton, L("TooltipTimelineEdit"));
        ToolTipService.SetToolTip(TimelineSplitButton, WithShortcut(L("TooltipTimelineSplit"), Gesture(ShortcutActions.SplitCue)));
        ToolTipService.SetToolTip(TimelineMergeButton, L("TooltipTimelineMerge"));
        ToolTipService.SetToolTip(TimelineSetStartButton, WithShortcut(L("TooltipTimelineSetStart"), Gesture(ShortcutActions.SetCueStart)));
        ToolTipService.SetToolTip(TimelineSetEndButton, WithShortcut(L("TooltipTimelineSetEnd"), Gesture(ShortcutActions.SetCueEnd)));
        ToolTipService.SetToolTip(TimelineNudgeBackButton, L("TooltipTimelineNudgeBack"));
        ToolTipService.SetToolTip(TimelineNudgeForwardButton, L("TooltipTimelineNudgeForward"));
        ToolTipService.SetToolTip(TimelineCueLoopButton, L("TooltipTimelineCueLoop"));
        ToolTipService.SetToolTip(TimelineZoomOutButton, L("TooltipTimelineZoomOut"));
        ToolTipService.SetToolTip(TimelineZoomInButton, L("TooltipTimelineZoomIn"));
        ToolTipService.SetToolTip(TimelineZoomSlider, L("TooltipTimelineZoomSlider"));
        AutomationProperties.SetName(TimelineZoomSlider, L("TooltipTimelineZoomSlider"));
        ToolTipService.SetToolTip(TimelineFitButton, L("TooltipTimelineFit"));
    }

    private void OnTimelinePointerPressed(object sender, PointerRoutedEventArgs e)
        => _subtitleEditor.TimelinePointerPressed(e);

    private void OnTimelinePointerMoved(object sender, PointerRoutedEventArgs e)
        => _subtitleEditor.TimelinePointerMoved(e);

    private void OnTimelinePointerReleased(object sender, PointerRoutedEventArgs e)
        => _subtitleEditor.TimelinePointerReleased(e);

    private void OnTimelinePointerWheelChanged(object sender, PointerRoutedEventArgs e)
        => _subtitleEditor.TimelinePointerWheelChanged(e);
    private void OnVisualizationSizeChanged(object sender, SizeChangedEventArgs e) => _subtitleEditor.DrawTimeline();

    private void DrawTimeline(long? positionMicroseconds = null)
        => _subtitleEditor.DrawTimeline(positionMicroseconds);

    private async Task<bool> PrepareForSubtitleLoadAsync()
    {
        await CancelAiPipelineAsync();
        return await _subtitleSession.ConfirmDiscardChangesAsync(L("ActionLoadSubtitle"));
    }

    private void CompleteSubtitleLoad(SubtitleDocument document)
    {
        ShowSubtitlePanelForWorkspace();
        // Keep the native player and editable document on the same rendered track.
        ScheduleSubtitleOverlaySync();
        StatusText.Text = F("StatusSubtitlesLoaded", document.ActiveTrack?.Cues.Count ?? 0);
        // An already-enabled translation switch covers newly loaded subtitle files too.
        if (_aiWorkflow.TranslateEnabled && document.ActiveTrack is { Cues.Count: > 0 })
            _aiWorkflow.RequestTranslation(true);
    }

    private string? _autoCaptionSource;
    private bool _setupGuideShown;

    private async Task ShowSetupGuideIfNeededAsync()
    {
        if (_setupGuideShown) return;
        _setupGuideShown = true;
        // Automated UI smoke tests point settings at a temp folder; never cover the
        // main window with a startup dialog there.
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("AIPLAYER_SETTINGS_PATH"))) return;
        try
        {
            var report = PortablePreflight.Check(_settings);
            if (report.IsHealthy) return;
            var signature = string.Join("|", report.Issues.Select(issue => $"{issue.Component}:{issue.Path}"));
            if (string.Equals(_settings.General.SetupGuideDismissedSignature, signature, StringComparison.Ordinal)) return;
            var details = string.Join(Environment.NewLine, report.Issues.Select(issue => $"• {issue.Component}: {issue.Path}"));
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = RootGrid.ActualTheme,
                Title = L("SetupGuideTitle"),
                Content = new TextBlock
                {
                    Text = F("SetupGuideMessage", details),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = L("SetupGuideOpenSettings"),
                CloseButtonText = L("SetupGuideContinue"),
                DefaultButton = ContentDialogButton.Primary,
            };
            var result = await ShowDialogAsync(dialog);
            _settings.General.SetupGuideDismissedSignature = signature;
            try { await SettingsService.CreateDefault().SaveAsync(_settings); }
            catch (Exception exception) { await AppLog.WriteAsync("warning", "settings", "SETUP_GUIDE_SETTINGS_SAVE_ERROR", exception.Message, exception); }
            if (result == ContentDialogResult.Primary)
                await _auxiliaryWindows.ShowSettingsAsync(3);
        }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("warning", "startup", "SETUP_GUIDE_ERROR", exception.Message, exception);
        }
    }

    private void HandlePlaybackStateChanged(PlaybackState state)
    {
        // Reopening the same file must be able to start auto captions again.
        if (_playback.CurrentSource is null) _autoCaptionSource = null;
        if (state == PlaybackState.Playing)
        {
            // Auto mode or an already-enabled Generate subtitles toggle runs the offline
            // caption pipeline once per media so opening while paused still starts on play.
            TryStartAutomaticCaptions();
            // Refresh the current generated cue when playback resumes.
            _subtitleOverlay.InvalidateGeneratedCue();
        }
        RefreshGeneratedSubtitleOsd(CurrentPlaybackPositionMicroseconds);
    }

    private void TryStartAutomaticCaptions()
    {
        if (_mediaNavigation.IsSubtitleDiscoveryPending) return;
        if (_playback.CurrentSource is not { } source) return;
        var autoMode = _settings.Asr.PlaybackCaptions == PlaybackCaptionMode.Auto;
        var generateOn = _aiWorkflow.GenerateEnabled || GenerateSubtitlesMenuItem.IsChecked;
        if (!autoMode && !generateOn) return;
        if (string.Equals(_autoCaptionSource, source, StringComparison.Ordinal)) return;
        _autoCaptionSource = source;
        // Caption start must never take the app down: a failed ASR start has to
        // surface as a status message, not as an exception inside a XAML event.
        try
        {
            if (autoMode && !_aiWorkflow.GenerateEnabled)
            {
                _aiWorkflow.RequestSubtitleGeneration(true);
                GenerateSubtitlesMenuItem.IsChecked = true;
                GenerateStatusToggle.IsChecked = true;
            }
            else
            {
                _aiWorkflow.TryStartAutomaticSubtitles();
            }
            _ = AppLog.WriteAsync("info", "captions", "AUTO_CAPTIONS_TRIGGERED",
                $"auto={autoMode} generate={_aiWorkflow.GenerateEnabled}");
        }
        catch (Exception exception)
        {
            _ = AppLog.WriteAsync("error", "captions", "AUTO_CAPTIONS_START_FAILED", exception.Message, exception);
        }
    }

    private void OnFirstFrameReady(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        ApplySubtitleVisibilityPreference();
        _mediaSession.FirstFrameReady();
    });
    private void HandlePlaybackSeeked()
    {
        if (_subtitleOverlay.IsGeneratedOverlayActive)
        {
            ApplySubtitleVisibilityPreference();
            ClearGeneratedSubtitleOsd(force: true);
            RefreshGeneratedSubtitleOsd(CurrentPlaybackPositionMicroseconds);
            return;
        }

        // Seeking can temporarily clear the selected subtitle track in libmpv. Restore the
        // visibility preference and reselect the editor overlay without rebuilding its file.
        ApplySubtitleVisibilityPreference();
        if (_subtitleTracks.DisplayMode is not null && _subtitleSession.Document.ActiveTrack is { Cues.Count: > 0 } &&
            !_playback.RestoreEditorSubtitleAfterSeek())
            ScheduleSubtitleOverlaySync(force: true);
    }

    private void HandlePlaybackPositionChanged(long positionMicroseconds)
    {
        _subtitleEditor.UpdatePlaybackPosition(positionMicroseconds);
        RefreshGeneratedSubtitleOsd(positionMicroseconds);
        RefreshAudioCaption(positionMicroseconds);
    }

    private void HandlePlaybackTracksChanged()
    {
        ApplySubtitleVisibilityPreference();
        _subtitleTracks.Refresh();
    }

    private void OnAudioTrackChanged(object sender, SelectionChangedEventArgs e) =>
        _playbackController?.SelectAudioTrack(AudioTrackCombo.SelectedItem);
    private void FocusPlaybackSurface()
    {
        VideoFocusTarget.Focus(FocusState.Programmatic);
        DispatcherQueue.TryEnqueue(
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low,
            () => VideoFocusTarget.Focus(FocusState.Programmatic));
    }

    private void SelectRelativeCue(int delta)
        => _subtitleEditor.SelectRelativeCue(delta);

    private void OnPreviousSubtitleClick(object sender, RoutedEventArgs e) => SelectRelativeCue(-1);
    private void OnNextSubtitleClick(object sender, RoutedEventArgs e) => SelectRelativeCue(1);
    private void OnExitClick(object sender, RoutedEventArgs e) => Close();

    private void OnFullscreenClick(object sender, RoutedEventArgs e) => _shortcuts.ToggleFullscreen();
    private void OnVideoDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_playback.State is PlaybackState.Playing or PlaybackState.Paused) TryPlayback(_playback.TogglePause);
        e.Handled = true;
    }
    private void OnToggleRightPanelClick(object sender, RoutedEventArgs e) { _panels.IsRightVisible = ShowRightPanelMenuItem.IsChecked; ApplyPanelVisibility(); }
    private void OnToggleBottomPanelClick(object sender, RoutedEventArgs e) { _panels.IsBottomVisible = ShowBottomPanelMenuItem.IsChecked; ApplyPanelVisibility(); }
    private void OnToggleStatusPanelClick(object sender, RoutedEventArgs e) { _panels.IsStatusVisible = ShowStatusPanelMenuItem.IsChecked; ApplyPanelVisibility(); }
    private void OnRightPanelToggleButtonClick(object sender, RoutedEventArgs e) { _panels.IsRightVisible = RightPanelToggleButton.IsChecked == true; ApplyPanelVisibility(); }
    private void OnBottomPanelToggleButtonClick(object sender, RoutedEventArgs e) { _panels.IsBottomVisible = BottomPanelToggleButton.IsChecked == true; ApplyPanelVisibility(); }
    private void OnStatusPanelToggleButtonClick(object sender, RoutedEventArgs e) { _panels.IsStatusVisible = StatusPanelToggleButton.IsChecked == true; ApplyPanelVisibility(); }

    private void ToggleRightPanel()
    {
        _panels.IsRightVisible = !_panels.IsRightVisible;
        ApplyPanelVisibility();
    }

    private void ToggleBottomPanel()
    {
        _panels.IsBottomVisible = !_panels.IsBottomVisible;
        ApplyPanelVisibility();
    }

    private void ToggleStatusPanel()
    {
        _panels.IsStatusVisible = !_panels.IsStatusVisible;
        ApplyPanelVisibility();
    }

    private void ApplyPanelVisibility()
    {
        if (_fullscreen.IsFullscreen) return;
        _panels.Apply(_initialized);
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fullscreen.IsFullscreen) return;
        _chrome.UpdateTitleBarDragRegion();
        if (_panels.Clamp(MainContentGrid.ActualWidth, RootGrid.ActualHeight)) ApplyPanelVisibility();
    }

    private void ClampPanelSizesToAvailable() => _panels.Clamp(MainContentGrid.ActualWidth, RootGrid.ActualHeight);

    private void OnRightPanelSplitterDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_fullscreen.IsFullscreen || !_panels.IsRightVisible) return;
        _panels.ResizeRight(e.HorizontalChange, MainContentGrid.ActualWidth, RightPanelSplitterColumn.ActualWidth, _initialized);
    }

    private void OnBottomPanelSplitterDragDelta(object sender, DragDeltaEventArgs e)
    {
        if (_fullscreen.IsFullscreen || !_panels.IsBottomVisible) return;
        _panels.ResizeBottom(e.VerticalChange, RootGrid.ActualHeight, _initialized);
    }

    private async void OnDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        StatusText.Text = L("StatusCollectingDiagnostics");
        var snapshot = await new DiagnosticsService().CollectAsync(_playback, _aiWorkflow.AsrState, AsrRuntimePaths.GetCrispAsrRuntimeDirectory(_settings.Asr.CrispAsrRuntimeDirectory), _settings.Asr.ModelPath, null);
        var output = new TextBox { Text = snapshot.ToString(), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 650, MinHeight = 420, FontFamily = new FontFamily("Consolas") };
        await ShowDialogAsync(new ContentDialog { XamlRoot = RootGrid.XamlRoot, RequestedTheme = RootGrid.ActualTheme, Title = L("DiagnosticsTitle"), Content = output, CloseButtonText = L("CloseButton") });
        StatusText.Text = L("ReadyText");
    }
    private async void OnBatchSubtitlesClick(object sender, RoutedEventArgs e)
        => await _auxiliaryWindows.ShowBatchSubtitlesAsync(_settings);

    private void OnGenerateSubtitleClick(object sender, RoutedEventArgs e)
        => _aiWorkflow.RequestSubtitleGeneration(GenerateSubtitlesMenuItem.IsChecked);

    private void OnGenerateStatusToggleClick(object sender, RoutedEventArgs e)
        => _aiWorkflow.RequestSubtitleGeneration(GenerateStatusToggle.IsChecked == true);

    private void OnTranslateStatusToggleClick(object sender, RoutedEventArgs e)
        => _aiWorkflow.RequestTranslation(TranslateStatusToggle.IsChecked == true);

    private async void OnTranslateExistingSubtitlesClick(object sender, RoutedEventArgs e)
        => await _aiWorkflow.TranslateAllCuesAsync();

    private bool _syncingTranslateLanguage;

    private void InitializeTranslateLanguageSelector()
    {
        _syncingTranslateLanguage = true;
        try
        {
            TranslateLanguageCombo.ItemsSource = TranslationLanguages.Choices;
            ApplyTranslateLanguageSelection(_settings.Llm.TranslationLanguage);
        }
        finally { _syncingTranslateLanguage = false; }
        RefreshTranslateLanguageTooltip();
    }

    private void ApplyTranslateLanguageSelection(string? language)
    {
        _syncingTranslateLanguage = true;
        try
        {
            var choice = TranslationLanguages.Find(language);
            TranslateLanguageCombo.SelectedItem = choice;
            TranslateLanguageCombo.PlaceholderText = choice is null && !string.IsNullOrWhiteSpace(language)
                ? language.Trim()
                : string.Empty;
        }
        finally { _syncingTranslateLanguage = false; }
    }

    private void RefreshTranslateLanguageTooltip()
    {
        var tooltip = L("TranslationLanguageSetting.Text");
        ToolTipService.SetToolTip(TranslateLanguageCombo, tooltip);
        AutomationProperties.SetName(TranslateLanguageCombo, tooltip);
    }

    private async void OnTranslateLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingTranslateLanguage || TranslateLanguageCombo.SelectedItem is not TranslationLanguageChoice choice) return;
        var language = TranslationLanguages.ResolveValue(choice.Value);
        if (string.IsNullOrWhiteSpace(language) ||
            string.Equals(_settings.Llm.TranslationLanguage, language, StringComparison.OrdinalIgnoreCase)) return;
        _settings.Llm.TranslationLanguage = language;
        TranslateLanguageCombo.PlaceholderText = string.Empty;
        _aiWorkflow.OnTranslationLanguageChanged();
        _auxiliaryWindows.SyncTranslationLanguage(language);
        await SaveTranslationLanguageAsync();
    }

    private async Task SaveTranslationLanguageAsync()
    {
        try { await SettingsService.CreateDefault().SaveAsync(_settings); }
        catch (Exception exception) { await AppLog.WriteAsync("warning", "settings", "TRANSLATION_LANGUAGE_SAVE_ERROR", exception.Message, exception); }
    }

    private void QueueAutoRetranslation(IReadOnlyList<SubtitleCue> cues, bool hadTranslation)
    {
        if (_aiWorkflow is null) return;
        if (_aiWorkflow.TranslateEnabled || hadTranslation) _aiWorkflow.RequestAutoRetranslation(cues);
    }

    private bool _aiGenerateEnabled;
    private bool _aiTranslateEnabled;
    private bool _aiGenerationRunning;
    private bool _aiTranslationRunning;

    private void SyncAiFeatureState(bool generateEnabled, bool translateEnabled, bool generationRunning, bool translationRunning)
    {
        _aiGenerateEnabled = generateEnabled;
        _aiTranslateEnabled = translateEnabled;
        _aiGenerationRunning = generationRunning;
        _aiTranslationRunning = translationRunning;
        if (GenerateSubtitlesMenuItem.IsChecked != generateEnabled) GenerateSubtitlesMenuItem.IsChecked = generateEnabled;
        if (TranslateMenuItem.IsChecked != translateEnabled) TranslateMenuItem.IsChecked = translateEnabled;
        if (GenerateStatusToggle.IsChecked != generateEnabled) GenerateStatusToggle.IsChecked = generateEnabled;
        if (TranslateStatusToggle.IsChecked != translateEnabled) TranslateStatusToggle.IsChecked = translateEnabled;
        UpdateAiFeatureToggle(GenerateStatusToggle, GenerateStatusDot, GenerateStatusStateText,
            L("AiRecognizeLabel.Text"), generateEnabled, generationRunning, "AiFeatureRecognitionRunning");
        UpdateAiFeatureToggle(TranslateStatusToggle, TranslateStatusDot, TranslateStatusStateText,
            L("AiTranslateLabel.Text"), translateEnabled, translationRunning, "AiFeatureTranslationRunning");
        UpdateAiRuntimeStatus();
    }

    private async void OnAiRuntimeStatusClick(object sender, RoutedEventArgs e)
        => await _auxiliaryWindows.ShowSettingsAsync(3, "Common");

    private static void UpdateAiFeatureToggle(ToggleButton toggle, Microsoft.UI.Xaml.Shapes.Ellipse dot, TextBlock stateText,
        string label, bool enabled, bool running, string runningKey)
    {
        var state = running ? L(runningKey) : L(enabled ? "AiFeatureOn" : "AiFeatureOff");
        stateText.Text = state;
        dot.Opacity = running ? 1 : enabled ? 0.85 : 0.3;
        stateText.Opacity = running ? 1 : 0.72;
        var tooltip = string.Format(System.Globalization.CultureInfo.CurrentCulture, L("TooltipAiFeatureToggle"), label, state);
        ToolTipService.SetToolTip(toggle, tooltip);
        AutomationProperties.SetName(toggle, tooltip);
    }

    private void StartCheckedAiPipeline(long? requestedStartMicroseconds = null, bool waitForMediaReady = false, bool continueExistingResults = false)
        => _aiWorkflow.StartPipeline(requestedStartMicroseconds, waitForMediaReady, continueExistingResults);

    private async Task CancelAiPipelineAsync()
        => await _aiWorkflow.CancelAsync();

    private void ScheduleAiRestartAfterSeek(TimeSpan requestedPosition)
        => _aiWorkflow.ScheduleRestartAfterSeek(requestedPosition);

    private void OnTranslateClick(object sender, RoutedEventArgs e)
        => _aiWorkflow.RequestTranslation(TranslateMenuItem.IsChecked);

    private async void OnSummarizeClick(object sender, RoutedEventArgs e)
        => await _aiWorkflow.SummarizeAsync();

    private void OnCancelAiClick(object sender, RoutedEventArgs e)
        => _aiWorkflow.CancelWithRetry();

    private async void OnRetryAiClick(object sender, RoutedEventArgs e)
        => await _aiWorkflow.RetryAsync();
    private async void OnCameraClick(object sender, RoutedEventArgs e) =>
        await _auxiliaryWindows.ShowCameraAsync();

    private async void OnWindowsCaptionsClick(object sender, RoutedEventArgs e) =>
        await _auxiliaryWindows.ShowWindowsCaptionsAsync();

    private async void OnCaptureRecorderClick(object sender, RoutedEventArgs e) =>
        await _auxiliaryWindows.ShowCaptureRecorderAsync();
    private async void OnSettingsClick(object sender, RoutedEventArgs e) =>
        await _auxiliaryWindows.ShowSettingsAsync();

    private void ApplySettings(AppSettings settings)
    {
        var previousTranslationLanguage = _settings.Llm.TranslationLanguage;
        _settings = settings;
        // The settings dialog is not modal for runtime AI controls; keep the live
        // recognition/translation switches authoritative across a Preferences save.
        _settings.Asr.GenerateSubtitles = _aiWorkflow.GenerateEnabled;
        _settings.Llm.TranslateSubtitles = _aiWorkflow.TranslateEnabled;
        AsrRuntimePaths.SetWorkerDirectory(settings.Asr.WorkerDirectory);
        _mediaNavigation.ApplySettings();
        LocalizationService.Apply(settings.General.Language);
        UiFontService.Apply(settings.General.UiFontFamily, RootGrid);
        ApplyAudioCaptionStyle(settings);
        _playbackController.ApplyToolbarSize();
        _chrome.ApplyTheme(settings.General.Theme);
        _rightPanel.RefreshLabels();
        _shortcuts.RefreshHints();
        UpdateWorkspaceModeUi();
        RefreshWorkspaceModeTooltips();
        ApplyTranslateLanguageSelection(settings.Llm.TranslationLanguage);
        RefreshTranslateLanguageTooltip();
        _aiWorkflow.RefreshFeatureState();
        if (!string.Equals(previousTranslationLanguage, settings.Llm.TranslationLanguage, StringComparison.OrdinalIgnoreCase))
            _aiWorkflow.OnTranslationLanguageChanged();
        if (!_playback.IsAvailable) return;
        TryPlayback(() =>
        {
            _playback.SetVolume(settings.Playback.DefaultVolume);
            _playback.SetRate(settings.Playback.PlaybackRate);
            _playback.ConfigureNetwork(TimeSpan.FromSeconds(settings.Network.TimeoutSeconds), settings.Network.Proxy);
            _playback.ConfigurePreferredLanguages(settings.Playback.DefaultAudioLanguage, settings.Playback.DefaultSubtitleLanguage);
            _playback.ConfigureSubtitleStyle(
                settings.Subtitle.FontFamily,
                settings.Subtitle.FontSize,
                settings.Subtitle.Color,
                settings.Subtitle.Background,
                settings.Subtitle.Outline,
                settings.Subtitle.BottomMargin);
            _playback.ConfigureSubtitleSyncOffset(settings.Subtitle.SyncOffsetMs);
            _playback.ConfigureHdrOutput(settings.Playback.HdrOutput);
            _playback.ConfigureRtxVideoSuperResolution(settings.Playback.RtxVideoSuperResolution);
        });
        ScheduleSubtitleOverlaySync();
    }

    private async void OnAboutClick(object sender, RoutedEventArgs e) =>
        await _aboutDialog.ShowAsync();

    private async void OnCheckSubtitleQualityClick(object sender, RoutedEventArgs e)
    {
        var track = _subtitleSession.Document.ActiveTrack;
        if (track is null || track.Cues.Count == 0)
        {
            StatusText.Text = L("LoadSubtitlesFirst");
            return;
        }
        var requireTranslation = _aiWorkflow.TranslateEnabled ||
            track.Cues.Any(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
        var report = SubtitleQualityService.Check(track, requireTranslation);
        string content;
        if (report.IsClean)
        {
            content = L("SubtitleQualityClean");
        }
        else
        {
            var lines = new List<string>
            {
                F("SubtitleQualitySummary", report.Issues.Count, report.MissingTranslationCount,
                    report.TimingCount, report.OverlapCount, report.TextCount)
            };
            lines.AddRange(report.Issues.Take(12).Select(issue =>
                F("SubtitleQualityIssueFormat", issue.CueIndex,
                    SubtitleTime.FormatCompact(issue.StartMicroseconds),
                    SubtitleQualityLabel(issue.Kind), issue.Detail)));
            if (report.Issues.Count > 12) lines.Add(F("SubtitleQualityMore", report.Issues.Count - 12));
            content = string.Join(Environment.NewLine, lines);
        }
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Title = L("SubtitleQualityTitle"),
            Content = new TextBlock
            {
                Text = content,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            },
            CloseButtonText = L("CloseButton"),
            DefaultButton = ContentDialogButton.Close,
        };
        await ShowDialogAsync(dialog);
    }

    private static string SubtitleQualityLabel(SubtitleQualityIssueKind kind) => kind switch
    {
        SubtitleQualityIssueKind.EmptyOriginal => L("SubtitleQualityIssueEmptyOriginal"),
        SubtitleQualityIssueKind.MissingTranslation => L("SubtitleQualityIssueMissingTranslation"),
        SubtitleQualityIssueKind.InvalidTiming => L("SubtitleQualityIssueInvalidTiming"),
        SubtitleQualityIssueKind.Overlap => L("SubtitleQualityIssueOverlap"),
        SubtitleQualityIssueKind.TooFast => L("SubtitleQualityIssueTooFast"),
        SubtitleQualityIssueKind.TooLong => L("SubtitleQualityIssueTooLong"),
        _ => kind.ToString(),
    };

    private void UpdatePanelToggleIcons() => _chrome.UpdatePanelToggleIcons();

    private void OnRootActualThemeChanged(FrameworkElement sender, object args)
    {
        _chrome.ActualThemeChanged(sender.ActualTheme);
        _subtitleEditor.DrawTimeline();
    }

    private async void OnPlaylistItemClick(object sender, ItemClickEventArgs e) =>
        await _mediaNavigation.OpenPlaylistItemAsync(e.ClickedItem);

    private void OnClearPlaylistClick(object sender, RoutedEventArgs e) =>
        _mediaNavigation.ClearPlaylist();

    private async void OnFavoriteDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        await _mediaNavigation.ReorderFavoritesAsync();

    private async void OnFavoriteItemClick(object sender, ItemClickEventArgs e) =>
        await _mediaNavigation.OpenFavoriteItemAsync(e.ClickedItem);

    private async void OnRemoveFavoriteItemClick(object sender, RoutedEventArgs e) =>
        await _mediaNavigation.RemoveFavoriteAsync(sender);

    private async Task<bool> PrepareForRemoteSubtitleLoadAsync()
        => await PrepareForSubtitleLoadAsync();

    private async Task ApplyDownloadedWebDavSubtitleAsync(DownloadedWebDavSubtitle subtitle)
    {
        await CancelAiPipelineAsync();
        _subtitleSession.DecodeAndBind(subtitle.Path, subtitle.Bytes);
        if (subtitle.ShowSubtitlePanel) ShowSubtitlePanelForWorkspace();
    }

    private void OnPlayerModeClick(object sender, RoutedEventArgs e) => SetWorkspaceMode(WorkspaceMode.Player);
    private void OnSubtitleEditModeClick(object sender, RoutedEventArgs e) => SetWorkspaceMode(WorkspaceMode.SubtitleEdit);

    private void SetWorkspaceMode(WorkspaceMode mode)
    {
        _settings.Window.WorkspaceMode = mode;
        if (mode == WorkspaceMode.Player)
        {
            _panels.IsRightVisible = false;
            _panels.IsBottomVisible = false;
            _rightPanel.Select(RightPanelSection.Subtitles);
        }
        else
        {
            _panels.IsRightVisible = true;
            _panels.IsBottomVisible = true;
            _rightPanel.Show(RightPanelSection.Subtitles);
        }
        ApplyPanelVisibility();
        UpdateWorkspaceModeUi();
        if (mode == WorkspaceMode.Player) FocusPlaybackSurface();
        else SubtitleList.Focus(FocusState.Programmatic);
        _ = SaveWorkspaceModeAsync();
    }

    private void ShowSubtitlePanelForWorkspace() => ShowPanelForWorkspace(RightPanelSection.Subtitles);

    private void ShowPanelForWorkspace(RightPanelSection section)
    {
        // Player mode keeps the video full-width: background work and shell opens only
        // select the destination tab, so it is ready when the user switches to editing.
        if (_settings.Window.WorkspaceMode == WorkspaceMode.SubtitleEdit) _rightPanel.Show(section);
        else _rightPanel.Select(section);
    }

    private void UpdateWorkspaceModeUi()
    {
        var isPlayer = _settings.Window.WorkspaceMode == WorkspaceMode.Player;
        PlayerModeButton.IsChecked = isPlayer;
        SubtitleEditModeButton.IsChecked = !isPlayer;
        PlayerModeMenuItem.IsChecked = isPlayer;
        SubtitleEditModeMenuItem.IsChecked = !isPlayer;
    }

    private void RefreshWorkspaceModeTooltips()
    {
        var playerTooltip = L("PlayerModeTooltip");
        var editTooltip = L("SubtitleEditModeTooltip");
        ToolTipService.SetToolTip(PlayerModeButton, playerTooltip);
        ToolTipService.SetToolTip(SubtitleEditModeButton, editTooltip);
        AutomationProperties.SetName(PlayerModeButton, playerTooltip);
        AutomationProperties.SetName(SubtitleEditModeButton, editTooltip);
    }

    private async Task SaveWorkspaceModeAsync()
    {
        try { await SettingsService.CreateDefault().SaveAsync(_settings); }
        catch (Exception exception) { await AppLog.WriteAsync("warning", "settings", "WORKSPACE_MODE_SAVE_ERROR", exception.Message, exception); }
    }

    private void ScheduleSubtitleOverlaySync(bool force = false)
        => _subtitleOverlay.ScheduleSync(force);

    private void ScheduleGeneratedSubtitleUiRefresh()
    {
        if (Interlocked.Exchange(ref _generatedSubtitleUiRefreshQueued, 1) != 0) return;
        _ = DispatchGeneratedSubtitleUiRefreshAsync();
    }

    private async Task DispatchGeneratedSubtitleUiRefreshAsync()
    {
        await Task.Delay(200);
        if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            Interlocked.Exchange(ref _generatedSubtitleUiRefreshQueued, 0);
            DrawTimeline();
            // Captions can finish ahead of playback (or while paused after a seek);
            // re-evaluate the overlay as soon as a new cue lands instead of waiting
            // for the next position poll.
            RefreshGeneratedSubtitleOsd(CurrentPlaybackPositionMicroseconds);
            // The native ASS track is refreshed once when generation/translation
            // completes. Keeping this UI refresh local prevents every incoming cue
            // from asking mpv to rebuild its subtitle renderer.
        })) Interlocked.Exchange(ref _generatedSubtitleUiRefreshQueued, 0);
    }

    private void EnableGeneratedSubtitleOverlay()
        => _subtitleOverlay.EnableGeneratedOverlay();

    private void ApplySubtitleVisibilityPreference()
        => _subtitleOverlay.ApplyVisibilityPreference();

    private void RefreshGeneratedSubtitleOsd(long positionMicroseconds)
        => _subtitleOverlay.RefreshGeneratedOsd(positionMicroseconds);

    private void ClearGeneratedSubtitleOsd(bool force = false)
        => _subtitleOverlay.ClearGeneratedOsd(force);

    private void OnInferenceMetricsUpdated() => DispatcherQueue.TryEnqueue(UpdateAiRuntimeStatus);

    private void UpdateAiRuntimeStatus()
    {
        if (AiRuntimeStatusText is null || AiRuntimeStatusButton is null) return;
        var snapshot = RuntimeResourceStatus.Snapshot();
        var running = _aiGenerationRunning || _aiTranslationRunning;
        var enabled = _aiGenerateEnabled || _aiTranslateEnabled;
        var state = L(running ? "AiRuntimeWorking" : enabled ? "AiRuntimeReady" : "AiRuntimeIdle");

        var configuredAsr = AsrModels.Get(_settings.Asr.Model).ShortLabel;
        var asrModel = string.IsNullOrWhiteSpace(snapshot.AsrModel) ? configuredAsr : snapshot.AsrModel!;
        var translationProvider = snapshot.TranslationProvider ?? _settings.Llm.Provider;
        var asrLabel = string.IsNullOrWhiteSpace(snapshot.AsrBackend) ? asrModel : $"{asrModel} {snapshot.AsrBackend}";
        var nativeWordTimestamps = !asrLabel.Contains("Qwen", StringComparison.OrdinalIgnoreCase);
        var timestampLabel = L(nativeWordTimestamps ? "AiRuntimeTimestampsNative" : "AiRuntimeTimestampsSegment");
        var translationLabel = string.IsNullOrWhiteSpace(snapshot.TranslationBackend)
            ? translationProvider
            : $"{translationProvider} {snapshot.TranslationBackend}";
        var parts = new List<string>(5) { asrLabel, timestampLabel, translationLabel };
        var (asrMs, mtMs) = InferenceMetrics.Snapshot();
        if (InferenceMetrics.AsrRtf > 0)
            parts.Add("RTF " + InferenceMetrics.AsrRtf.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
        if (InferenceMetrics.MtCharactersPerSecond > 0)
            parts.Add("MT " + InferenceMetrics.MtCharactersPerSecond.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " c/s");
        AiRuntimeStatusText.Text = $"{state} · {string.Join(" · ", parts)}";
        AiRuntimeStatusDot.Opacity = running ? 1 : enabled ? 0.85 : 0.3;

        var gpu = snapshot.Gpu is { } memory
            ? F("AiRuntimeTooltipGpu", memory.TotalMegabytes, memory.UsedMegabytes, memory.FreeMegabytes)
            : L("DiagnosticsNoGpu");
        var fallback = string.IsNullOrWhiteSpace(snapshot.FallbackReason) ? L("DiagnosticsNone") : snapshot.FallbackReason!;
        var tooltip = string.Join(Environment.NewLine,
            $"{L("AiRuntimeTooltipTitle")}: {state}",
            F("DiagnosticsAsrFormat", snapshot.AsrModel ?? L("AiRuntimeNotLoaded"), snapshot.AsrBackend ?? L("AiRuntimeNotLoaded")),
            F("DiagnosticsTranslationFormat", snapshot.TranslationProvider ?? L("AiRuntimeNotLoaded"), snapshot.TranslationBackend ?? L("AiRuntimeNotLoaded"), snapshot.ActiveTranslationWorkers),
            gpu,
            F("DiagnosticsMemoryFormat", snapshot.WorkingSetMegabytes, snapshot.PrivateMemoryMegabytes),
            F("DiagnosticsFallbackFormat", fallback),
            L("AiRuntimeTooltipClick"));
        ToolTipService.SetToolTip(AiRuntimeStatusButton, tooltip);
        AutomationProperties.SetName(AiRuntimeStatusButton, tooltip);
    }

    private void UpdateAudioCaption(string? text)
    {
        var normalized = string.IsNullOrWhiteSpace(text)
            ? null
            : text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (string.Equals(_audioCaptionText, normalized, StringComparison.Ordinal)) return;
        _audioCaptionText = normalized;
        AudioCaptionText.Text = normalized ?? string.Empty;
        AudioCaptionPanel.Visibility = normalized is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshAudioCaption(long positionMicroseconds)
    {
        // Generated captions are mirrored by the overlay's alternate presenter.
        // Documents rendered into mpv's ASS track are invisible while the audio
        // artwork surface replaces the video window, so show them here as well.
        if (_subtitleOverlay.IsGeneratedOverlayActive) return;
        if (!_settings.Playback.ShowSubtitles || _subtitleTracks.DisplayMode is not { } displayMode)
        {
            UpdateAudioCaption(null);
            return;
        }
        var lookupPosition = Math.Max(0, positionMicroseconds - _settings.Subtitle.SyncOffsetMs * 1000L);
        UpdateAudioCaption(_subtitleSession.Document.FindActiveCue(lookupPosition)?.GetDisplayText(displayMode));
    }

    private void ApplyAudioCaptionStyle(AppSettings settings)
    {
        AudioCaptionText.FontFamily = new FontFamily(settings.Subtitle.FontFamily);
        AudioCaptionText.FontSize = Math.Clamp(settings.Subtitle.FontSize, 12, 96);
        AudioCaptionText.Foreground = new SolidColorBrush(ParseCaptionColor(settings.Subtitle.Color,
            Windows.UI.Color.FromArgb(255, 255, 255, 255)));
        AudioCaptionPanel.Background = new SolidColorBrush(ParseCaptionColor(settings.Subtitle.Background,
            Windows.UI.Color.FromArgb(128, 0, 0, 0)));
        AudioCaptionPanel.Margin = new Thickness(32, 24, 32, Math.Clamp(settings.Subtitle.BottomMargin, 8, 240));
    }

    private static Windows.UI.Color ParseCaptionColor(string? value, Windows.UI.Color fallback)
    {
        var text = value?.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(text) ||
            !uint.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out var packed)) return fallback;
        return text.Length switch
        {
            8 => Windows.UI.Color.FromArgb((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed),
            6 => Windows.UI.Color.FromArgb(255, (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed),
            _ => fallback
        };
    }
}
