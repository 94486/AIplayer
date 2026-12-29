using AIplayer.Playback;
using AIplayer.Llm;
using AIplayer.Controllers;
using AIplayer.Subtitle;
using AIplayer.Subtitle.Editing;
using AIplayer.Views;
using AIplayer.Settings;
using AIplayer.Asr;
using AIplayer.Media;
using AIplayer.Diagnostics;
using AIplayer.Hardware;
using AIplayer.Localization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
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

public sealed partial class MainWindow : Window, IAiWorkflowHost
{
    private const uint DwmwaCloak = 13;

    private readonly MpvPlaybackEngine _playback = new();
    private readonly SubtitleSessionController _subtitleSession;
    private readonly SubtitleEditorController _subtitleEditor;
    private readonly SubtitleOverlayController _subtitleOverlay;
    private NativeVideoHost? _videoHost;
    private AppWindow? _appWindow;
    private bool _initialized;
    private AppSettings _settings = new();
    private readonly AiWorkflowController _aiWorkflow;
    private int _generatedSubtitleUiRefreshQueued;
    private string? _audioCaptionText;
    private MediaSessionController _mediaSession = null!;
    private bool _allowClose;
    private bool _closeInProgress;
    private Task? _shutdownTask;
    private SubtitleTrackController _subtitleTracks = null!;
    private readonly AudioPresentationController _audioPresentation;
    private readonly TaskCompletionSource _firstUiFrameReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _firstUiFrameWaitStarted;
    private readonly Task _playbackInitializationTask;
    private Task _startupPreparation = Task.CompletedTask;
    private readonly PanelLayoutController _panels;
    private readonly FullscreenPresentationController _fullscreen;
    private readonly RightPanelController _rightPanel;
    private readonly MediaNavigationController _mediaNavigation;
    private readonly WindowChromeController _chrome;
    private readonly WindowDialogService _dialogs;
    private readonly AboutDialogService _aboutDialog;
    private readonly AuxiliaryWindowController _auxiliaryWindows;
    private PlaybackController _playbackController = null!;
    private readonly ShortcutController _shortcuts;
    private readonly nint _windowHandle;
    private bool _startupWindowCloaked;
    private bool _syncingCueLoopButton;
    private bool _syncingTimelineZoom;

    public MainWindow() : this(null, new AppSettings()) { }

    public MainWindow(string? initialSource) : this(initialSource, new AppSettings()) { }

    public MainWindow(string? initialSource, AppSettings settings)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _windowHandle = WindowNative.GetWindowHandle(this);
        // A WinUI HWND can briefly expose its default light surface after Activate and
        // before the first XAML frame reaches DWM. Keep it composed but invisible until
        // that first frame is ready, so only the correctly themed UI is ever presented.
        _startupWindowCloaked = SetWindowCloak(_windowHandle, cloak: true);
        StartupProfiler.Mark("xaml-start");
        InitializeComponent();
        // Set the saved theme before any potentially expensive window setup. This keeps
        // the first composed frame from using the default light resources and then
        // flashing to dark when WindowChromeController is initialized later.
        RootGrid.RequestedTheme = _settings.General.Theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        StartupProfiler.Mark("xaml-ready");
        _dialogs = new WindowDialogService(RootGrid, () => _videoHost);
        _aboutDialog = new AboutDialogService(_dialogs);
        _subtitleSession = new SubtitleSessionController(new SubtitleSessionHost(
            _windowHandle,
            () => _settings,
            () => _playback.CurrentSource,
            () => _subtitleTracks.DisplayMode,
            PrepareForSubtitleLoadAsync,
            document =>
            {
                _subtitleTracks.BindDocument(document);
                _aiWorkflow?.OnDocumentChanged();
            },
            CompleteSubtitleLoad,
            message => StatusText.Text = message,
            _dialogs));
        _subtitleEditor = new SubtitleEditorController(
            SubtitleList,
            TimelineCanvas,
            () => _subtitleSession.Document,
            () => CurrentPlaybackPositionMicroseconds,
            position => SeekAndRestartAi(position, () => _playback.Seek(position, true)),
            position => TryPlayback(() => _playback.Seek(position, true)),
            () => ScheduleSubtitleOverlaySync(),
            (cues, hadTranslation) => QueueAutoRetranslation(cues, hadTranslation),
            message => StatusText.Text = message,
            L,
            async (title, content, primaryText) => await ShowDialogAsync(CreateDialog(title, content, primaryText)),
            ShowMessageAsync,
            (start, end) => _playbackController.SetCueLoop(start, end),
            () => _playbackController.ClearCueLoop(),
            enabled =>
            {
                _syncingCueLoopButton = true;
                TimelineCueLoopButton.IsChecked = enabled;
                _syncingCueLoopButton = false;
            },
            () => { if (_playback.State != PlaybackState.Playing) TryPlayback(() => _playback.TogglePause()); },
            UpdateTimelineZoomUi);
        _subtitleOverlay = new SubtitleOverlayController(
            _playback,
            () => _subtitleSession.Document,
            () => _settings,
            () => _subtitleTracks.DisplayMode,
            () => _subtitleTracks.SelectedNativeTrackId,
            () => CurrentPlaybackPositionMicroseconds,
            visible => SubtitleVisibilityMenuItem.IsChecked = visible,
            message => StatusText.Text = message,
            DispatcherQueue);
        _subtitleTracks = new SubtitleTrackController(
            _playback,
            _subtitleSession,
            _subtitleOverlay,
            _subtitleEditor,
            SubtitleTrackCombo,
            force => ScheduleSubtitleOverlaySync(force),
            TryPlayback);
        _subtitleOverlay.AlternateCaptionPresenter = UpdateAudioCaption;
        _aiWorkflow = new AiWorkflowController(
            this,
            _playback,
            GenerateSubtitlesMenuItem.IsChecked,
            TranslateMenuItem.IsChecked);
        _panels = new PanelLayoutController(
            new PanelLayoutViewElements(
                VideoPlaceholder, SubtitlePanel, RightPanelSplitter, RightPanelSplitterColumn, RightPanelColumn,
                VisualizationPanel, BottomPanelSplitter, BottomPanelSplitterRow, BottomPanelRow, StatusPanel,
                ShowRightPanelMenuItem, ShowBottomPanelMenuItem, ShowStatusPanelMenuItem,
                RightPanelToggleButton, BottomPanelToggleButton, StatusPanelToggleButton),
            () => _settings.Window,
            UpdatePanelToggleIcons);
        // Apply the saved font to already-created elements as well as the app resource.
        // The custom title bar is part of this visual tree and must follow the setting
        // on the first launch, not only after the Preferences window is saved.
        UiFontService.Apply(_settings.General.UiFontFamily, RootGrid);
        ApplyAudioCaptionStyle(_settings);
        _playback.FirstFrameReady += OnFirstFrameReady;
        _videoHost = new NativeVideoHost(this, VideoPlaceholder);
        _videoHost.FilesDropped += OnNativeVideoFilesDropped;
        _videoHost.Clicked += OnNativeVideoClicked;
        _videoHost.DoubleClicked += OnNativeVideoDoubleClicked;
        _audioPresentation = new AudioPresentationController(
            new AudioPresentationViewElements(AudioArtworkSurface, AlbumArtImage, AudioArtworkFallback),
            DispatcherQueue,
            () => _videoHost,
            message => StatusText.Text = message);
        _playbackInitializationTask = InitializePlaybackAfterFirstUiFrameAsync(_videoHost.Create());
        ExtendsContentIntoTitleBar = true;
        _rightPanel = new RightPanelController(
            new RightPanelViewElements(
                RightPanelSectionList, ExplorerSection, PlaylistSection, WebDavSection, FavoritesSection,
                SubtitlesSection, RightPanelTitleText),
            () =>
            {
                _panels.IsRightVisible = true;
                ApplyPanelVisibility();
            });
        _mediaNavigation = new MediaNavigationController(
            new MediaNavigationViewElements(
                this, MediaBrowser, WebDavBrowser, PlaylistList, FavoriteList, FavoritesEmptyText,
                RecentMenu, PreviousButton, NextButton),
            new MediaNavigationHost(
                () => _settings,
                () => _mediaSession.CurrentSource,
                () => _playback.CurrentSource,
                () => CurrentPlaybackPositionMicroseconds,
                request => _mediaSession.OpenAsync(request.Source, request.HttpHeaders, request.MediaSource, request.PreservePlaylist),
                LoadSubtitleFromPathAsync,
                LoadRecoveredSubtitle,
                PrepareForRemoteSubtitleLoadAsync,
                ApplyDownloadedWebDavSubtitleAsync,
                source => _mediaSession.WaitForFirstFrameAsync(source),
                position => SeekAndRestartAi(position, () => _playback.Seek(position, true)),
                ShowPanelForWorkspace,
                message => StatusText.Text = message,
                ShowMessageAsync,
                dialog =>
                {
                    dialog.XamlRoot ??= RootGrid.XamlRoot;
                    dialog.RequestedTheme = RootGrid.ActualTheme;
                    return ShowDialogAsync(dialog);
                }));
        _mediaNavigation.SubtitleDiscoveryCompleted += (_, _) =>
        {
            // Discovery can finish while paused; starting then lets cues be ready on play.
            if (_playback.State is PlaybackState.Playing or PlaybackState.Paused)
                TryStartAutomaticCaptions();
        };
        _rightPanel.SectionChanged += (_, section) =>
        {
            if (_initialized && section == RightPanelSection.Favorites) _ = _mediaNavigation.LoadFavoritesAsync();
        };
        GenerateSubtitlesMenuItem.IsChecked = _settings.Asr.GenerateSubtitles;
        TranslateMenuItem.IsChecked = _settings.Llm.TranslateSubtitles;
        InitializeTranslateLanguageSelector();
        _aiWorkflow.UpdateModes(GenerateSubtitlesMenuItem.IsChecked, TranslateMenuItem.IsChecked);
        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(_windowHandle));
        _chrome = new WindowChromeController(
            _appWindow,
            new WindowChromeViewElements(
                RootGrid, AppTitleBarArea, BeginningIcon, PreviousIcon, SeekBackIcon, PlayPauseIcon,
                StopIcon, SeekForwardIcon, NextIcon, MuteIcon, RepeatIcon,
                BottomPanelToggleIcon, StatusPanelToggleIcon, RightPanelToggleIcon),
            () => _playback.State,
            () => _playback.IsMuted,
            () => _playbackController.RepeatIconName,
            () => _panels.IsRightVisible,
            () => _panels.IsBottomVisible,
            () => _panels.IsStatusVisible);
        _chrome.ResizeToAvailableWorkArea(1280, 820);
        _auxiliaryWindows = new AuxiliaryWindowController(
            this,
            _appWindow,
            () => _closeInProgress || _allowClose,
            ApplySettings,
            _ => Close(),
            _dialogs,
            () => _mediaNavigation.ClearRecentAsync());
        if (_appWindow is not null)
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath)) _appWindow.SetIcon(iconPath);
        }
        _fullscreen = new FullscreenPresentationController(
            this,
            _appWindow,
            new FullscreenViewElements(
                MainMenuBarHost, AppTitleBarArea, PlaybackControls, VisualizationPanel, StatusPanel,
                SubtitlePanel, RightPanelSplitter, RightPanelSplitterColumn, RightPanelColumn,
                BottomPanelSplitter, BottomPanelSplitterRow, BottomPanelRow, VideoPlaceholder),
            () => _panels.RightWidth,
            ApplyPanelVisibility,
            FocusPlaybackSurface,
            hidden => _videoHost?.SetCursorHidden(hidden),
            message => StatusText.Text = message);
        _mediaSession = new MediaSessionController(
            _playback,
            _audioPresentation,
            _subtitleSession,
            initialSource,
            new MediaSessionHost(
                _windowHandle,
                _firstUiFrameReady.Task,
                _playbackInitializationTask,
                action => DispatcherQueue.TryEnqueue(() => action()),
                CancelAiPipelineAsync,
                _mediaNavigation.PrepareForMediaOpenAsync,
                paths => _mediaNavigation.OpenFilesAsync(paths),
                _mediaNavigation.MediaOpened,
                _mediaNavigation.NotifyFirstFrameReady,
                () => _playbackController.ApplyRepeatMode(),
                _subtitleEditor.ResetTimeline,
                () => { _autoCaptionSource = null; _aiWorkflow.ResetForMedia(); },
                UpdateWindowTitle,
                FocusPlaybackSurface,
                () => _aiWorkflow.IsSeekRestartPending,
                () => StartCheckedAiPipeline(waitForMediaReady: true),
                message => StatusText.Text = message,
                ShowMessageAsync));
        _playbackController = new PlaybackController(
            _playback,
            new PlaybackViewElements(
                PlaybackControls, PositionSlider, AbMarkerCanvas, AbStartMarker, AbEndMarker,
                PositionText, VolumeSlider, RateCombo,
                AudioTrackCombo, ResolutionText, DecoderText, AudioCodecText, RepeatButton,
                (ButtonBase[])[BeginningButton, PreviousButton, SeekBackButton, PlayPauseButton, StopButton,
                    SeekForwardButton, NextButton, ScreenshotButton, MuteButton, RepeatButton,
                    FullscreenButton, CloseButton],
                BeginningIcon, PreviousIcon, SeekBackIcon, PlayPauseIcon, StopIcon, SeekForwardIcon,
                NextIcon, MuteIcon, RepeatIcon, ScreenshotButtonIcon, FullscreenButtonIcon, CloseButtonIcon),
            new PlaybackControllerHost(
                _windowHandle,
                DispatcherQueue,
                () => _settings,
                () => _audioPresentation.StatusText,
                () => _mediaSession.CurrentSource,
                message => StatusText.Text = message,
                SeekAndRestartAi,
                HandlePlaybackStateChanged,
                HandlePlaybackSeeked,
                HandlePlaybackTracksChanged,
                HandlePlaybackPositionChanged,
                _mediaNavigation.AutoAdvanceAsync,
                _chrome.UpdateIcons,
                ShowMessageAsync,
                () => StatusText.Text));
        _playbackController.ApplyToolbarSize();
        _playbackController.CueLoopCleared += (_, _) => _subtitleEditor.DisableCueLoop();
        _shortcuts = new ShortcutController(
            new ShortcutViewElements(
                RootGrid, VideoFocusTarget, SaveSubtitleMenuItem, SaveSubtitleAsMenuItem, ExitMenuItem,
                PlayPauseMenuItem, SetAbStartMenuItem, SetAbEndMenuItem, ClearAbMenuItem,
                DeleteCueMenuItem, PreviousSubtitleMenuItem, NextSubtitleMenuItem,
                UndoMenuItem, RedoMenuItem, SubtitleVisibilityMenuItem, ShowBottomPanelMenuItem,
                ShowRightPanelMenuItem, ShowStatusPanelMenuItem, FullscreenMenuItem,
                BottomPanelToggleButton, RightPanelToggleButton, StatusPanelToggleButton,
                PlayPauseButton, BeginningButton, PreviousButton, NextButton, SeekBackButton,
                SeekForwardButton, StopButton, MuteButton, VolumeSlider, PositionSlider, SubtitleList,
                CloseButton, FullscreenButton, FullscreenButtonIcon,
                SplitCueMenuItem, SetCueStartMenuItem, SetCueEndMenuItem),
            new ShortcutControllerHost(
                () => _settings,
                () => _fullscreen.IsFullscreen,
                _fullscreen.Exit,
                _fullscreen.Toggle,
                FocusPlaybackSurface,
                Close,
                _subtitleSession.SaveCurrentAsync,
                _subtitleSession.SaveAsAsync,
                _playbackController.PlayFromBeginning,
                _playbackController.PlayFromAbStartOrBeginning,
                _playbackController.TogglePause,
                _mediaNavigation.OpenPreviousAsync,
                _mediaNavigation.OpenNextAsync,
                _subtitleEditor.SelectRelativeCue,
                _playbackController.SeekBackward,
                _playbackController.SeekForward,
                _subtitleEditor.Undo,
                _subtitleEditor.Redo,
                _subtitleEditor.DeleteSelectedCues,
                ToggleSubtitleVisibility,
                ToggleBottomPanel,
                ToggleRightPanel,
                ToggleStatusPanel,
                _playbackController.ToggleMute,
                _playbackController.AdjustVolume,
                _playbackController.GoToBeginning,
                _playbackController.SeekToEnd,
                _playbackController.SetAbStart,
                _playbackController.SetAbEnd,
                _playbackController.ClearAb,
                _playbackController.RefreshRepeatToolTip,
                AdjustSubtitleOffset,
                () => _settings.Window.WorkspaceMode == WorkspaceMode.SubtitleEdit,
                _subtitleEditor.FocusSelectedCueText,
                _subtitleEditor.SplitSelectedCue,
                _subtitleEditor.SetSelectedCueStartToPlayhead,
                _subtitleEditor.SetSelectedCueEndToPlayhead));
        if (_appWindow is not null) { _appWindow.Closing += OnAppWindowClosing; _appWindow.Changed += OnAppWindowChanged; }
        Closed += OnWindowClosed;
        RootGrid.ActualThemeChanged += OnRootActualThemeChanged;
        _chrome.ApplyTheme(_settings.General.Theme);
        PositionSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnPositionSliderPointerPressed), true);
        PositionSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnPositionSliderPointerReleased), true);
        PositionSlider.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(OnPositionSliderPointerReleased), true);
        _subtitleSession.Bind(_subtitleSession.Document);
        UpdateWorkspaceModeUi();
        RefreshWorkspaceModeTooltips();
        RefreshTimelineToolbarTooltips();
        // Subscribe before Activate so the reveal cannot be skipped by other Loaded work.
        _ = WaitForFirstUiFrameAsync();
    }

    private async Task InitializePlaybackAsync(nint videoWindowHandle)
    {
        await _playback.InitializeAsync(videoWindowHandle, _settings.Playback.HardwareDecoder, _settings.Playback.Renderer, _settings.Playback.RtxVideoSuperResolution, _settings.Playback.HdrOutput).ConfigureAwait(false);
        if (!_playback.IsAvailable) return;
        _playback.SetLoopFile(_playbackController.RepeatMode == PlaybackRepeatMode.One);
        _playback.SetVolume(_settings.Playback.DefaultVolume);
        _playback.SetRate(_settings.Playback.PlaybackRate);
        _playback.ConfigureNetwork(TimeSpan.FromSeconds(_settings.Network.TimeoutSeconds), _settings.Network.Proxy);
        _playback.ConfigurePreferredLanguages(_settings.Playback.DefaultAudioLanguage, _settings.Playback.DefaultSubtitleLanguage);
        _playback.ConfigureSubtitleStyle(_settings.Subtitle.FontFamily, _settings.Subtitle.FontSize, _settings.Subtitle.Color, _settings.Subtitle.Background, _settings.Subtitle.Outline, _settings.Subtitle.BottomMargin);
        _playback.SetSubtitleVisibility(_settings.Playback.ShowSubtitles);
    }

    private async Task InitializePlaybackAfterFirstUiFrameAsync(nint videoWindowHandle)
    {
        // Warm libmpv even when no file was supplied, but only after the initial WinUI frame
        // has been submitted. File-open paths reuse this single task and therefore enter
        // playback immediately when initialization has already completed.
        await _firstUiFrameReady.Task.ConfigureAwait(false);
        await InitializePlaybackAsync(videoWindowHandle).ConfigureAwait(false);
    }

    public void SetStartupPreparation(Task task) => _startupPreparation = task ?? Task.CompletedTask;

    public void ApplySavedWindowPlacement(WindowLayoutSettings layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        _panels.Load(layout);
        ApplyPanelVisibility();
        UpdateWorkspaceModeUi();
        _chrome.ApplySavedWindowPlacement(layout);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!_initialized || _fullscreen.HandleAppWindowChanged()) return;
        if (sender.Presenter is not OverlappedPresenter presenter || presenter.State == OverlappedPresenterState.Minimized) return;
        WindowChromeController.CaptureWindowPlacement(sender, presenter, _settings.Window);
        _chrome.UpdateTitleBarDragRegion();
    }

    private async void OnRootLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        InferenceMetrics.Updated += OnInferenceMetricsUpdated;
        RuntimeResourceStatus.GpuMemoryUpdated += OnInferenceMetricsUpdated;
        UpdateAiRuntimeStatus();
        _chrome.UpdateTitleBarDragRegion();
        try
        {
            _panels.Load(_settings.Window);
            ClampPanelSizesToAvailable();
            ApplyPanelVisibility();
            var recentLoad = _mediaNavigation.LoadRecentAsync();
            _ = _mediaNavigation.InitializeBrowserAsync();
            SubtitleVisibilityMenuItem.IsChecked = _settings.Playback.ShowSubtitles;
            _playbackController.InitializeView();
            _shortcuts.RefreshHints();
            UpdateWorkspaceModeUi();
            RefreshWorkspaceModeTooltips();
            // Shell activation previously issued loadfile from the constructor, before WinUI
            // had presented its first frame. Let one complete composition pass finish first so
            // decoder/GPU startup cannot delay painting the window chrome and controls.
            await WaitForFirstUiFrameAsync();
            await _playbackInitializationTask;
            StatusText.Text = _playback.IsAvailable ? L("StatusLibmpvReady") : L("StatusPlaybackUnavailable");
            await _mediaSession.OpenPendingAsync();
            await recentLoad;
            _ = ShowSetupGuideIfNeededAsync();
            _chrome.ApplyTheme(_settings.General.Theme);
        }
        catch (Exception exception) { StatusText.Text = exception.Message; }
    }

    private Task WaitForFirstUiFrameAsync()
    {
        if (_firstUiFrameReady.Task.IsCompleted || _firstUiFrameWaitStarted) return _firstUiFrameReady.Task;
        _firstUiFrameWaitStarted = true;
        EventHandler<object>? rendering = null;
        rendering = (_, _) =>
        {
            Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= rendering;
            // Rendering is raised while the frame is being prepared. Complete from a low
            // priority dispatcher item so the current frame is submitted before playback work.
            if (!DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, CompleteFirstUiFrame))
                CompleteFirstUiFrame();
        };
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering += rendering;
        return _firstUiFrameReady.Task;
    }

    private void CompleteFirstUiFrame()
    {
        StartupProfiler.Mark("first-ui-frame");
        // Re-apply the preferred DIP size once the window is really attached to its
        // monitor; the constructor-time DPI query can still return 96 on first launch.
        if (!_settings.Window.HasPlacement) _chrome.ResizeToAvailableWorkArea(1280, 820);
        RevealStartupWindow();
        StartupProfiler.CompleteAtFirstUiFrame();
        _firstUiFrameReady.TrySetResult();
    }

    private void RevealStartupWindow()
    {
        if (!_startupWindowCloaked) return;
        _startupWindowCloaked = !SetWindowCloak(_windowHandle, cloak: false);
        if (!_startupWindowCloaked) StartupProfiler.Mark("window-revealed");
    }

    private static bool SetWindowCloak(nint windowHandle, bool cloak)
    {
        var value = cloak ? 1 : 0;
        return DwmSetWindowAttribute(windowHandle, DwmwaCloak, ref value, sizeof(int)) == 0;
    }

    private async void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_fullscreen.IsFullscreen && sender.Presenter is OverlappedPresenter presenter && presenter.State != OverlappedPresenterState.Minimized)
            WindowChromeController.CaptureWindowPlacement(sender, presenter, _settings.Window);
        if (_allowClose) return;

        // Closed is too late for asynchronous cleanup: WinUI can stop its dispatcher before
        // child processes and native playback have finished shutting down. Keep the window
        // alive until all owned resources have been released, then issue the final Close.
        args.Cancel = true;
        if (_closeInProgress) return;
        _closeInProgress = true;
        try
        {
            if (!await _subtitleSession.ConfirmCloseAsync()) return;

            _shutdownTask ??= ShutdownAsync();
            await _shutdownTask;
            _allowClose = true;
            Close();
        }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "shutdown", "APPLICATION_SHUTDOWN_ERROR", exception.Message, exception);
            _allowClose = true;
            Close();
        }
        finally
        {
            if (!_allowClose) _closeInProgress = false;
        }
    }

    private void TryPlayback(Action action) { try { action(); } catch (Exception exception) { StatusText.Text = exception.Message; } }
    private void AdjustSubtitleOffset(int deltaMilliseconds)
    {
        var current = _settings.Subtitle.SyncOffsetMs;
        var updated = Math.Clamp(current + deltaMilliseconds, SubtitleSettings.MinimumSyncOffsetMs, SubtitleSettings.MaximumSyncOffsetMs);
        if (updated != current)
        {
            _settings.Subtitle.SyncOffsetMs = updated;
            TryPlayback(() => _playback.ConfigureSubtitleSyncOffset(updated));
            ScheduleSubtitleOverlaySync(force: true);
            _ = SaveSubtitleOffsetAsync();
        }
        if (_playback.IsAvailable)
        {
            var signed = updated.ToString("+0;-0;0", System.Globalization.CultureInfo.InvariantCulture);
            TryPlayback(() => _playback.ShowOsdText(F("OsdSubtitleOffset", signed), 1.5));
        }
    }
    private async Task SaveSubtitleOffsetAsync()
    {
        try { await SettingsService.CreateDefault().SaveAsync(_settings); }
        catch (Exception exception) { await AppLog.WriteAsync("warning", "settings", "SUBTITLE_OFFSET_SAVE_ERROR", exception.Message, exception); }
    }
    private void SeekAndRestartAi(TimeSpan requestedPosition, Action seek)
    {
        TryPlayback(seek);
        ScheduleAiRestartAfterSeek(requestedPosition);
    }
    private ContentDialog CreateDialog(string title, object content, string primaryText) =>
        _dialogs.Create(title, content, primaryText);
    private Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog) => _dialogs.ShowAsync(dialog);
    private Task ShowMessageAsync(string title, string message) => _dialogs.ShowMessageAsync(title, message);
    private static string L(string key) => LocalizationService.Get(key);
    private static string F(string key, params object[] arguments) => string.Format(System.Globalization.CultureInfo.CurrentCulture, L(key), arguments);
    private long CurrentPlaybackPositionMicroseconds => Math.Max(0, _playback.Position.Ticks / 10);
    private async Task ShutdownAsync()
    {
        _audioPresentation.Dispose();
        _shortcuts.Dispose();
        _playbackController.Dispose();
        _fullscreen.Dispose();
        if (_appWindow is not null)
        {
            _appWindow.Changed -= OnAppWindowChanged;
        }
        _mediaNavigation.CancelPendingWork();
        _subtitleOverlay.CancelPendingSync();

        await _auxiliaryWindows.CloseAsync();

        try { await _aiWorkflow.DisposeAsync(); }
        catch (Exception exception) { await AppLog.WriteAsync("error", "shutdown", "ASR_DISPOSE_ERROR", exception.Message, exception); }

        try { await _mediaNavigation.SaveHistoryAsync(); }
        catch (Exception exception) { await AppLog.WriteAsync("error", "shutdown", "HISTORY_SAVE_ERROR", exception.Message, exception); }
        try { await SettingsService.CreateDefault().SaveAsync(_settings); }
        catch (Exception exception) { await AppLog.WriteAsync("error", "shutdown", "SETTINGS_SAVE_ERROR", exception.Message, exception); }
        _rightPanel.Dispose();
        _subtitleTracks.Dispose();
        _mediaNavigation.Dispose();
        try { await _playback.DisposeAsync(); }
        catch (Exception exception) { await AppLog.WriteAsync("error", "shutdown", "PLAYBACK_DISPOSE_ERROR", exception.Message, exception); }
        _playback.FirstFrameReady -= OnFirstFrameReady;
        if (_videoHost is not null)
        {
            _videoHost.FilesDropped -= OnNativeVideoFilesDropped;
            _videoHost.Clicked -= OnNativeVideoClicked;
            _videoHost.DoubleClicked -= OnNativeVideoDoubleClicked;
            _videoHost.Dispose();
        }
        _subtitleOverlay.Dispose();

        if (_auxiliaryWindows.RestartRequested)
        {
            try { Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().UnregisterKey(); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath ?? "AIplayer.exe") { UseShellExecute = true });
            }
            catch (Exception exception) { await AppLog.WriteAsync("error", "shutdown", "APPLICATION_RESTART_ERROR", exception.Message, exception); }
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        InferenceMetrics.Updated -= OnInferenceMetricsUpdated;
        RuntimeResourceStatus.GpuMemoryUpdated -= OnInferenceMetricsUpdated;
        _shortcuts.Dispose();
        _playbackController.Dispose();
        if (_appWindow is not null)
        {
            _appWindow.Closing -= OnAppWindowClosing;
            _appWindow.Changed -= OnAppWindowChanged;
        }
        Closed -= OnWindowClosed;
        Application.Current.Exit();
    }

    bool IAiWorkflowHost.IsSubtitleDiscoveryPending => _mediaNavigation.IsSubtitleDiscoveryPending;
    Task IAiWorkflowHost.StartupPreparation => _startupPreparation;
    AppSettings IAiWorkflowHost.Settings => _settings;
    SubtitleDocument IAiWorkflowHost.Document => _subtitleSession.Document;
    SubtitleDisplayMode? IAiWorkflowHost.CurrentSubtitleDisplayMode => _subtitleTracks.DisplayMode;
    IReadOnlyDictionary<string, string>? IAiWorkflowHost.CurrentHttpHeaders => _mediaSession.CurrentHttpHeaders;
    HttpClientHandler? IAiWorkflowHost.CreateRemoteMediaHttpHandler() =>
        _mediaSession.CurrentSource is WebDavMediaSource ? _mediaNavigation.CreateWebDavHttpHandler() : null;
    long IAiWorkflowHost.CurrentPlaybackPositionMicroseconds => CurrentPlaybackPositionMicroseconds;
    double IAiWorkflowHost.ViewWidth => RootGrid.ActualWidth;
    double IAiWorkflowHost.ViewHeight => RootGrid.ActualHeight;
    bool IAiWorkflowHost.IsOnUiThread => DispatcherQueue.HasThreadAccess;
    void IAiWorkflowHost.PostToUi(Action action, AiUiPriority priority)
    {
        if (DispatcherQueue.HasThreadAccess) action();
        else DispatcherQueue.TryEnqueue(priority == AiUiPriority.Low ? DispatcherQueuePriority.Low : DispatcherQueuePriority.Normal, () => action());
    }
    string IAiWorkflowHost.Localize(string key) => LocalizationService.Get(key);
    void IAiWorkflowHost.BindDocument(SubtitleDocument document) => _subtitleSession.Bind(document);
    void IAiWorkflowHost.SetSubtitleDisplayMode(SubtitleDisplayMode displayMode, bool refreshOverlay) =>
        _subtitleTracks.SetDisplayMode(displayMode, refreshOverlay);
    void IAiWorkflowHost.ShowSubtitlePanel()
    {
        ShowSubtitlePanelForWorkspace();
    }
    void IAiWorkflowHost.DrawTimeline() => DrawTimeline();
    void IAiWorkflowHost.ScheduleSubtitleOverlaySync(bool force) => ScheduleSubtitleOverlaySync(force);
    void IAiWorkflowHost.ScheduleGeneratedSubtitleUiRefresh() => ScheduleGeneratedSubtitleUiRefresh();
    void IAiWorkflowHost.EnableGeneratedSubtitleOverlay() => EnableGeneratedSubtitleOverlay();
    void IAiWorkflowHost.ExecuteSubtitleCommand(IUndoableSubtitleCommand command) => _subtitleEditor.Execute(command);
    void IAiWorkflowHost.SetStatus(string message)
    {
        AiStatusText.Text = string.IsNullOrWhiteSpace(message) ? string.Empty : $" - {message}";
        AiStatusText.Visibility = string.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
    }
    void IAiWorkflowHost.SetCompleteSubtitleExportState(bool ready)
    {
        ExportCompleteSrtMenuItem.IsEnabled = ready;
        CompleteSubtitleBanner.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
    }
    void IAiWorkflowHost.SetAiOperationRunning(bool running)
    {
        RetryAiMenuItem.IsEnabled = !running;
        CancelAiMenuItem.IsEnabled = running;
    }
    void IAiWorkflowHost.SetAiFeatureState(bool generateEnabled, bool translateEnabled, bool generationRunning, bool translationRunning) =>
        SyncAiFeatureState(generateEnabled, translateEnabled, generationRunning, translationRunning);
    Task<SummaryKind?> IAiWorkflowHost.PickSummaryKindAsync(string title, string header, string primaryText)
    {
        var choices = new ComboBox
        {
            Header = header,
            MinWidth = 300,
            SelectedIndex = 0,
            ItemsSource = new[]
            {
                new ComboBoxItem { Content = LocalizationService.Get("SummaryKindShort"), Tag = SummaryKind.Short },
                new ComboBoxItem { Content = LocalizationService.Get("SummaryKindDetailed"), Tag = SummaryKind.Detailed }
            }
        };
        return PickAsync(choices, title, primaryText);

        async Task<SummaryKind?> PickAsync(ComboBox combo, string dialogTitle, string primary)
        {
            var result = await ShowDialogAsync(CreateDialog(dialogTitle, combo, primary));
            return result == ContentDialogResult.Primary && combo.SelectedItem is ComboBoxItem { Tag: SummaryKind kind }
                ? kind
                : null;
        }
    }

    async Task IAiWorkflowHost.ShowSummaryDialogAsync(string title, string summary)
    {
        var width = Math.Min(480, Math.Max(240, RootGrid.ActualWidth - 96));
        var height = Math.Clamp(RootGrid.ActualHeight - 440, 140, 280);
        var output = new TextBlock
        {
            Text = summary, TextWrapping = TextWrapping.Wrap, Width = Math.Max(200, width - 32)
        };
        var viewer = new ScrollViewer
        {
            Content = output, Width = width, MaxWidth = width, Height = height,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Disabled, VerticalScrollMode = ScrollMode.Auto,
            Padding = new Thickness(4, 0, 4, 0)
        };
        var copyButton = new Button
        {
            Content = new SymbolIcon(Symbol.Copy), Width = 40, Height = 40,
            Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copyButton, LocalizationService.Get("Copy.Text"));
        ToolTipService.SetToolTip(copyButton, LocalizationService.Get("Copy.Text"));
        copyButton.Click += (_, _) =>
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(summary);
            Clipboard.SetContent(package);
        };
        var content = new StackPanel { Width = width, Spacing = 8 };
        content.Children.Add(viewer);
        content.Children.Add(copyButton);
        await ShowDialogAsync(new ContentDialog
        {
            Title = title, Content = content, CloseButtonText = LocalizationService.Get("CloseButton")
        });
    }

    Task IAiWorkflowHost.ShowMessageAsync(string title, string message) => ShowMessageAsync(title, message);

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetForegroundWindow(nint window);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, uint valueSize);

}
