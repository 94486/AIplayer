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

public sealed partial class SettingsWindow : Window
{
    // Device-independent pixels; scaled by monitor DPI before sizing AppWindow.
    private const int PreferredWidth = 1360;
    private const int PreferredHeight = 900;

    public IReadOnlyList<string> CaptionPositions { get; } = Array.AsReadOnly<string>(["Top", "Center", "Bottom"]);
    private readonly SettingsService _service = SettingsService.CreateDefault();
    private readonly WindowsCredentialService _credentials = new();
    private readonly WindowsFileAssociationService _fileAssociations = new();
    private readonly Func<Task>? _clearPlaybackHistory;
    private AppSettings _settings = new();
    private HardwareProfile _hardware = HardwareProfile.CpuOnly;
    private AppWindow? _appWindow;
    private CancellationTokenSource? _asrInstallCancellation;
    private readonly HashSet<ListView> _loadedFontLists = [];
    private readonly HashSet<ListView> _loadingFontLists = [];
    private bool _settingFontSelection;
    private bool _syncingTranslationLanguage;
    private readonly int _initialSectionIndex;
    private readonly string _initialLayer;
    public IReadOnlyList<AppLanguageOption> Languages { get; } = LocalizationService.CreateLanguageOptions();
    public Array Themes { get; } = Enum.GetValues<AppTheme>();
    public Array HardwareDecoders { get; } = Enum.GetValues<HardwareDecoder>();
    public Array HdrOutputModes { get; } = Enum.GetValues<HdrOutputMode>();
    public Array RtxModes { get; } = Enum.GetValues<RtxVideoSuperResolutionMode>();
    public IReadOnlyList<string> ToolbarIconSizeOptions { get; } = Array.AsReadOnly<string>([L("ToolbarIconSizeDefault"), L("ToolbarIconSizeLarge")]);
    public IReadOnlyList<string> PlaybackCaptionModes { get; } = Array.AsReadOnly<string>([L("PlaybackCaptionModeManualOption"), L("PlaybackCaptionModeAutoOption")]);
    public IReadOnlyList<string> TranslationEngines { get; } = Array.AsReadOnly<string>([L("TranslationEngineLlmOption"), L("TranslationEngineModelOption")]);
    public IReadOnlyList<string> TranslationQualities { get; } = Array.AsReadOnly<string>([L("TranslationQualityFast"), L("TranslationQualityBalanced"), L("TranslationQualityQuality")]);
    public IReadOnlyList<string> AsrModelOptions { get; } = AsrModels.All.Select(model => model.ShortLabel).ToArray();
    public Array VoxNexusAccelerationModes { get; } = Enum.GetValues<VoxNexusAcceleration>();
    public Array AsrDevices { get; } = new[] { AsrDevice.Auto, AsrDevice.Cpu, AsrDevice.Cuda };
    public Array Precisions { get; } = new[] { AsrPrecision.Auto };
    public Array ThinkingLevels { get; } = Enum.GetValues<ThinkingLevel>();
    public IReadOnlyList<FileAssociationOption> AssociationOptions { get; } = WindowsFileAssociationService.SupportedExtensions.Select(extension => new FileAssociationOption(extension)).ToArray();
    // Pure local build: no cloud providers or cloud live-caption engines.
    public string[] Providers { get; } = ["VoxNexus", "Hy-MT3", "Unsloth Desktop", "llama.cpp", "Ollama", "LM Studio"];
    public IReadOnlyList<TranslationLanguageChoice> TranslationLanguageChoices { get; } = TranslationLanguages.Choices;
    public string GeneralHeading { get; } = L("GeneralExpander.Header");
    public string PlaybackHeading { get; } = L("PlaybackExpander.Header");
    public string PlaybackAdvancedHeading { get; } = L("PlaybackAdvancedExpander.Header");
    public string SubtitleHeading { get; } = L("SubtitleExpander.Header");
    public string SubtitleAdvancedHeading { get; } = L("SubtitleAdvancedExpander.Header");
    public string AsrHeading { get; } = L("AsrExpander.Header");
    public string AsrProcessingHeading { get; } = L("AsrProcessingExpander.Header");
    public string NetworkHeading { get; } = L("NetworkExpander.Header");
    public string CaptureHeading { get; } = L("CaptureExpander.Header");
    public string LlmHeading { get; } = L("LlmExpander.Header");
    public event EventHandler<AppSettings>? SettingsSaved;
    public event EventHandler? DllUnloadRequested;
    public event EventHandler? RestartRequested;

    public SettingsWindow(Window owner, Func<Task>? clearPlaybackHistory = null, int initialSectionIndex = 0, string? initialLayer = null)
    {
        _clearPlaybackHistory = clearPlaybackHistory;
        _initialSectionIndex = Math.Clamp(initialSectionIndex, 0, 7);
        _initialLayer = initialLayer is "Advanced" or "Diagnostics" ? initialLayer : "Common";
        InitializeComponent();
        AddEscapeShortcut();
        StabilizeSettingsControlHeights(Root);
        Title = L("SettingsWindow.Title");
        WindowOwner.Attach(this, owner);
        var handle = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle));
        CenterOnOwnerDisplay(owner);
        if (_appWindow?.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
            presenter.IsResizable = true;
            presenter.IsMaximizable = true;
        }
        SettingsSectionList.SelectionChanged += OnSettingsSectionChanged;
        SettingsSectionList.SelectedIndex = 0;
        ThemeCombo.SelectionChanged += OnThemeComboChanged;
        Root.ActualThemeChanged += OnRootActualThemeChanged;
        Closed += (_, _) => _asrInstallCancellation?.Cancel();
    }

    private void AddEscapeShortcut()
    {
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape, ScopeOwner = Root };
        escape.Invoked += (_, args) =>
        {
            args.Handled = true;
            Close();
        };
        Root.KeyboardAccelerators.Add(escape);
    }

    private static void StabilizeSettingsControlHeights(DependencyObject element)
    {
        // Leave multiline editors (the glossary) at their natural height.
        if (element is TextBox { AcceptsReturn: true })
        {
            ((FrameworkElement)element).MinHeight = 104;
        }
        else if (element is TextBox or PasswordBox or ComboBox or NumberBox or DropDownButton or CheckBox)
            ((FrameworkElement)element).Height = 40;

        var childCount = VisualTreeHelper.GetChildrenCount(element);
        for (var index = 0; index < childCount; index++)
            StabilizeSettingsControlHeights(VisualTreeHelper.GetChild(element, index));
    }

    private void CenterOnOwnerDisplay(Window owner)
    {
        if (_appWindow is null) return;

        var ownerHandle = WindowNative.GetWindowHandle(owner);
        var ownerWindowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(ownerHandle);
        var workArea = DisplayArea.GetFromWindowId(ownerWindowId, DisplayAreaFallback.Nearest).WorkArea;
        var scale = WindowChromeController.GetWindowScale(WindowNative.GetWindowHandle(this));
        var width = (int)Math.Min(Math.Round(PreferredWidth * scale), Math.Max(1, workArea.Width - 32));
        var height = (int)Math.Min(Math.Round(PreferredHeight * scale), Math.Max(1, workArea.Height - 32));
        var x = workArea.X + (workArea.Width - width) / 2;
        var y = workArea.Y + (workArea.Height - height) / 2;

        _appWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private void OnSettingsLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (SettingsSidebarColumn is null) return;
        var width = e.NewSize.Width;
        var narrow = width < 980;
        var compact = width < 1200;

        // Keep a compact icon-friendly navigation rail on small displays while
        // preserving the full branded sidebar on desktop widths.
        SettingsSidebarColumn.Width = new GridLength(narrow ? 168 : compact ? 190 : 212);

        var labelWidth = narrow ? 132 : compact ? 164 : 200;
        var columnSpacing = narrow ? 12 : compact ? 16 : 20;
        UpdateSettingsGridWidths(Root, labelWidth, columnSpacing);
    }

    private void UpdateSettingsGridWidths(DependencyObject element, double labelWidth, double columnSpacing)
    {
        if (element is Grid grid &&
            grid.ColumnDefinitions.Count == 2 &&
            grid.ColumnDefinitions[0].Width.IsAbsolute &&
            grid.ColumnDefinitions[1].Width.IsStar &&
            grid.ColumnDefinitions[0].Width.Value is 132 or 164 or 200 or 120 or 160 or 220)
        {
            grid.ColumnDefinitions[0].Width = new GridLength(labelWidth);
            grid.ColumnSpacing = columnSpacing;
        }

        var childCount = VisualTreeHelper.GetChildrenCount(element);
        for (var index = 0; index < childCount; index++)
            UpdateSettingsGridWidths(VisualTreeHelper.GetChild(element, index), labelWidth, columnSpacing);
    }

    private void OnSettingsSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_activeSettingsLayer == "Diagnostics") return;
        if (_activeSettingsLayer == "Common" && SettingsSectionList.SelectedIndex >= 5)
        {
            SettingsSectionList.SelectedIndex = 0;
            return;
        }
        ApplySettingsSectionVisibility();
    }

    private void OnThemeComboChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ThemeCombo.SelectedItem is AppTheme theme) ApplyTheme(theme);
    }

    private void ApplyTheme(AppTheme theme)
    {
        Root.RequestedTheme = theme switch { AppTheme.Light => ElementTheme.Light, AppTheme.Dark => ElementTheme.Dark, _ => ElementTheme.Default };
        ApplyTitleBarTheme(Root.ActualTheme);
    }

    private void OnRootActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyTitleBarTheme(sender.ActualTheme);
    }

    private void ApplyTitleBarTheme(ElementTheme theme)
    {
        if (_appWindow?.TitleBar is not { } titleBar) return;
        var dark = theme == ElementTheme.Dark;
        // Mirrors TitleBarBrush and text tones in App.xaml so the custom title
        // bar blends into the redesigned header instead of showing a gray band.
        var background = dark ? Windows.UI.Color.FromArgb(255, 10, 13, 19) : Windows.UI.Color.FromArgb(255, 247, 248, 251);
        var foreground = dark ? Windows.UI.Color.FromArgb(255, 240, 243, 250) : Windows.UI.Color.FromArgb(255, 20, 24, 38);
        var inactiveForeground = dark ? Windows.UI.Color.FromArgb(255, 138, 147, 166) : Windows.UI.Color.FromArgb(255, 115, 123, 144);
        var hover = dark ? Windows.UI.Color.FromArgb(255, 22, 27, 38) : Windows.UI.Color.FromArgb(255, 235, 238, 245);
        var pressed = dark ? Windows.UI.Color.FromArgb(255, 32, 39, 54) : Windows.UI.Color.FromArgb(255, 224, 228, 238);
        titleBar.BackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = background;
        titleBar.InactiveForegroundColor = inactiveForeground;
        titleBar.ButtonBackgroundColor = background;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = pressed;
        titleBar.ButtonPressedForegroundColor = foreground;
        titleBar.ButtonInactiveBackgroundColor = background;
        titleBar.ButtonInactiveForegroundColor = inactiveForeground;
    }

    private void OnColorPickerChanged(ColorPicker sender, ColorChangedEventArgs args)
    {
        if (ReferenceEquals(sender, SubtitleColorPicker))
        {
            UpdateColorPreview(SubtitleColorPreview, SubtitleColorValue, args.NewColor);
        }
        else if (ReferenceEquals(sender, SubtitleBackgroundPicker))
        {
            UpdateColorPreview(SubtitleBackgroundPreview, SubtitleBackgroundValue, args.NewColor);
        }
        else if (ReferenceEquals(sender, CaptionTextColorPicker))
        {
            UpdateColorPreview(CaptionTextColorPreview, CaptionTextColorValue, args.NewColor);
        }
        else if (ReferenceEquals(sender, CaptionBackgroundPicker))
        {
            UpdateColorPreview(CaptionBackgroundPreview, CaptionBackgroundValue, args.NewColor);
        }
    }

    private static void SetColorPicker(ColorPicker picker, Border preview, TextBlock value, string? storedValue, Color fallback)
    {
        var color = ParseColor(storedValue, fallback);
        picker.Color = color;
        UpdateColorPreview(preview, value, color);
    }

    private static void UpdateColorPreview(Border preview, TextBlock value, Color color)
    {
        preview.Background = new SolidColorBrush(color);
        value.Text = FormatColor(color);
    }

    private static Color ParseColor(string? value, Color fallback)
    {
        var hex = value?.Trim();
        if (hex?.StartsWith('#') == true) hex = hex[1..];
        if (hex is not { Length: 6 or 8 } ||
            !uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var packed))
            return fallback;

        return hex.Length == 6
            ? Color.FromArgb(255, (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed)
            : Color.FromArgb((byte)(packed >> 24), (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
    }

    private static string FormatColor(Color color) => $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hardwareTask = Task.Run(HardwareCapabilityService.Detect);
        var rtxTask = Task.Run(() => new GraphicsCapabilityService().DetectRtxVideoSuperResolution());
        _settings = await _service.LoadAsync();
        ApplyTheme(_settings.General.Theme);
        LanguageCombo.SelectedItem = Languages.FirstOrDefault(option => option.Value == _settings.General.Language); ThemeCombo.SelectedItem = _settings.General.Theme; UiFontButton.Content = _settings.General.UiFontFamily; RecentCountBox.Value = _settings.General.RecentMediaCount; ResumeCheck.IsChecked = _settings.General.ResumePlayback; DefaultFolderBox.Text = _settings.General.DefaultFolder ?? string.Empty;
        HardwareCombo.SelectedItem = _settings.Playback.HardwareDecoder; HdrOutputCombo.SelectedItem = _settings.Playback.HdrOutput; RtxCombo.SelectedItem = _settings.Playback.RtxVideoSuperResolution; VolumeBox.Value = _settings.Playback.DefaultVolume; SeekBox.Value = _settings.Playback.SeekIntervalSeconds; ToolbarIconSizeCombo.SelectedIndex = _settings.Playback.UseLargeToolbarIcons ? 1 : 0;
        RendererBox.Text = _settings.Playback.Renderer; AudioLanguageBox.Text = _settings.Playback.DefaultAudioLanguage ?? string.Empty; SubtitleLanguageBox.Text = _settings.Playback.DefaultSubtitleLanguage ?? string.Empty;
        SubtitleFontButton.Content = _settings.Subtitle.FontFamily; SubtitleSizeBox.Value = _settings.Subtitle.FontSize; SubtitleOffsetBox.Value = _settings.Subtitle.SyncOffsetMs; CueDurationBox.Value = _settings.Subtitle.Segmentation.MaximumCueSeconds; SetColorPicker(SubtitleColorPicker, SubtitleColorPreview, SubtitleColorValue, _settings.Subtitle.Color, Color.FromArgb(255, 255, 255, 255)); SetColorPicker(SubtitleBackgroundPicker, SubtitleBackgroundPreview, SubtitleBackgroundValue, _settings.Subtitle.Background, Color.FromArgb(128, 0, 0, 0)); OutlineBox.Value = _settings.Subtitle.Outline; BottomMarginBox.Value = _settings.Subtitle.BottomMargin; EncodingBox.Text = _settings.Subtitle.Encoding; MinCueDurationBox.Value = _settings.Subtitle.Segmentation.MinimumCueSeconds; MaxLinesBox.Value = _settings.Subtitle.Segmentation.MaximumLines; TargetCharsBox.Value = _settings.Subtitle.Segmentation.TargetCharactersPerLine; SilenceSplitBox.Value = _settings.Subtitle.Segmentation.SilenceSplitSeconds; MaximumCpsBox.Value = _settings.Subtitle.Segmentation.MaximumCharactersPerSecond;
        AsrModelCombo.SelectedIndex = IndexOfAsrChoice(_settings.Asr.Model); UpdateAsrModelPaths(); UpdateAsrAccelerationSummary(); AsrWorkerFolderBox.Text = _settings.Asr.WorkerDirectory ?? string.Empty; CrispAsrRuntimeBox.Text = _settings.Asr.CrispAsrRuntimeDirectory; AsrModelFolderBox.Text = AsrRuntimePaths.WorkerDirectory; AsrDeviceCombo.SelectedItem = _settings.Asr.Device; PrecisionCombo.SelectedItem = _settings.Asr.Precision; VadCheck.IsChecked = _settings.Asr.UseVad; PlaybackCaptionModeCombo.SelectedIndex = _settings.Asr.PlaybackCaptions == PlaybackCaptionMode.Auto ? 1 : 0; AsrLanguageBox.Text = _settings.Asr.Language; ChunkDurationBox.Value = _settings.Asr.ChunkDurationSeconds;
        NetworkTimeoutBox.Value = _settings.Network.TimeoutSeconds; ProxyBox.Text = _settings.Network.Proxy ?? string.Empty; CaptureFolderBox.Text = _settings.Capture.CaptureFolder ?? string.Empty; CameraIdBox.Text = _settings.Capture.CameraDeviceId ?? string.Empty; MicrophoneIdBox.Text = _settings.Capture.MicrophoneDeviceId ?? string.Empty; CaptureWidthBox.Value = _settings.Capture.Width; CaptureHeightBox.Value = _settings.Capture.Height; CaptureFpsBox.Value = _settings.Capture.FrameRate; SetColorPicker(CaptionTextColorPicker, CaptionTextColorPreview, CaptionTextColorValue, _settings.Capture.CaptionTextColor, Color.FromArgb(255, 255, 255, 255)); SetColorPicker(CaptionBackgroundPicker, CaptionBackgroundPreview, CaptionBackgroundValue, _settings.Capture.CaptionBackgroundColor, Color.FromArgb(160, 0, 0, 0)); CaptionSizeBox.Value = _settings.Capture.CaptionFontSize; CaptionPositionCombo.SelectedItem = _settings.Capture.CaptionPosition; CaptionLinesBox.Value = _settings.Capture.CaptionMaximumLines;
        ProviderCombo.SelectedItem = _settings.Llm.Provider.Equals("Unsloth", StringComparison.OrdinalIgnoreCase) ? "Unsloth Desktop" : _settings.Llm.Provider; ModelBox.Text = _settings.Llm.Model ?? string.Empty; ThinkingCombo.SelectedItem = _settings.Llm.ThinkingLevel; var translationLanguage = TranslationLanguages.Find(_settings.Llm.TranslationLanguage); TranslationLanguageCombo.SelectedItem = translationLanguage; TranslationLanguageCombo.Text = translationLanguage?.Label ?? _settings.Llm.TranslationLanguage; BaseUrlBox.Text = _settings.Llm.BaseUrl ?? string.Empty; VoxNexusRuntimeBox.Text = _settings.Llm.VoxNexusRuntimeDirectory ?? string.Empty; VoxNexusModelBox.Text = _settings.Llm.VoxNexusModelPath ?? string.Empty; VoxNexusAccelerationCombo.SelectedItem = _settings.Llm.VoxNexusAcceleration; TranslationEngineCombo.SelectedIndex = _settings.Llm.TranslationEngine == TranslationEngine.TranslationModel ? 1 : 0; TranslationQualityCombo.SelectedIndex = (int)_settings.Llm.TranslationQuality; GlossaryBox.Text = _settings.Llm.Glossary ?? string.Empty;
        UpdateLlmProviderVisibility();
        _hardware = await hardwareTask;
        UpdateHardwarePresetDisplay();
        UpdateAsrAccelerationSummary();
        var rtx = await rtxTask;
        RtxStatusText.Text = rtx.Status;
        if (!rtx.IsSupported) { RtxCombo.SelectedItem = RtxVideoSuperResolutionMode.Off; RtxCombo.IsEnabled = false; }
        var isPackaged = _fileAssociations.IsPackaged;
        var registeredExtensions = isPackaged
            ? AssociationOptions.Select(option => option.Extension).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : AssociationOptions.Where(option => _fileAssociations.IsRegistered(option.Extension)).Select(option => option.Extension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!isPackaged && registeredExtensions.Count > 0)
            foreach (var option in AssociationOptions) option.IsSelected = registeredExtensions.Contains(option.Extension);
        RegisterAssociationsButton.IsEnabled = !isPackaged;
        UnregisterAndUnloadButton.IsEnabled = !isPackaged;
        AssociationOptionsList.IsEnabled = !isPackaged;
        AssociationStateText.Text = isPackaged
            ? L("FileAssociationsPackagedStatus")
            : registeredExtensions.Count > 0
                ? L("FileAssociationsRegisteredStatus")
                : L("FileAssociationsNotRegisteredStatus");
        InitializeSettingsLayers();
        ApplyInitialSettingsNavigation();
        TelemetryCheck.IsChecked = _settings.Diagnostics.RecordPerformanceHistory;
    }

    private async void OnFontFlyoutOpening(object sender, object e)
    {
        var isUiFont = ReferenceEquals(sender, UiFontFlyout);
        var list = isUiFont ? UiFontList : SubtitleFontList;
        var progress = isUiFont ? UiFontProgress : SubtitleFontProgress;
        var selectedFont = (isUiFont ? UiFontButton.Content : SubtitleFontButton.Content)?.ToString()
            ?? (isUiFont ? GeneralSettings.DefaultUiFontFamily : SubtitleSettings.DefaultFontFamily);
        if (_loadedFontLists.Contains(list) || !_loadingFontLists.Add(list)) return;

        progress.IsActive = true;
        progress.Visibility = Visibility.Visible;
        list.Visibility = Visibility.Collapsed;
        try
        {
            var fonts = await InstalledFontCatalog.GetAsync();
            list.ItemsSource = fonts;
            _settingFontSelection = true;
            list.SelectedItem = fonts.FirstOrDefault(font => string.Equals(font, selectedFont, StringComparison.OrdinalIgnoreCase));
            _settingFontSelection = false;
            list.Visibility = Visibility.Visible;
            progress.IsActive = false;
            progress.Visibility = Visibility.Collapsed;
            _loadedFontLists.Add(list);
            if (list.SelectedItem is not null)
            {
                list.UpdateLayout();
                list.ScrollIntoView(list.SelectedItem);
            }
        }
        catch (Exception exception)
        {
            progress.IsActive = false;
            StatusBar.Title = L("SettingsErrorTitle");
            StatusBar.Message = exception.Message;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
        }
        finally
        {
            _settingFontSelection = false;
            _loadingFontLists.Remove(list);
        }
    }

    private void OnFontListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingFontSelection || sender is not ListView { SelectedItem: string selectedFont } list) return;
        if (ReferenceEquals(list, UiFontList))
        {
            UiFontButton.Content = selectedFont;
            UiFontFlyout.Hide();
        }
        else
        {
            SubtitleFontButton.Content = selectedFont;
            SubtitleFontFlyout.Hide();
        }
    }

    private void OnRegisterAssociationsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            _fileAssociations.Register(GetSelectedAssociationExtensions());
            AssociationStateText.Text = L("FileAssociationsRegisteredStatus");
            StatusBar.Title = L("FileAssociationsRegisteredTitle");
            StatusBar.Message = L("FileAssociationsRegisteredMessage");
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.IsOpen = true;
        }
        catch (Exception exception)
        {
            StatusBar.Title = L("FileAssociationsErrorTitle");
            StatusBar.Message = exception.Message;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
        }
    }

    private async void OnUnregisterAndUnloadClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var confirmation = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme,
                Title = L("FileAssociationsUnregisterTitle"),
                Content = L("FileAssociationsUnregisterConfirmation"),
                PrimaryButtonText = L("UnregisterAndExitButton"),
                CloseButtonText = L("CancelButtonText"),
                DefaultButton = ContentDialogButton.Close
            };
            if (await confirmation.ShowAsync() != ContentDialogResult.Primary) return;

            _fileAssociations.Unregister();
            foreach (var option in AssociationOptions) option.IsSelected = false;
            AssociationStateText.Text = L("FileAssociationsNotRegisteredStatus");
            StatusBar.Title = L("FileAssociationsUnregisteredTitle");
            StatusBar.Message = L("FileAssociationsUnregisteredMessage");
            StatusBar.Severity = InfoBarSeverity.Success;
            StatusBar.IsOpen = true;

            DllUnloadRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
        {
            StatusBar.Title = L("FileAssociationsErrorTitle");
            StatusBar.Message = exception.Message;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
        }
    }

    private async void OnOpenDefaultAppsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_fileAssociations.IsPackaged) _fileAssociations.Register(GetSelectedAssociationExtensions());
            if (!await Windows.System.Launcher.LaunchUriAsync(_fileAssociations.GetDefaultAppsSettingsUri()))
                throw new InvalidOperationException(L("DefaultAppsOpenFailedMessage"));
        }
        catch (Exception exception)
        {
            StatusBar.Title = L("FileAssociationsErrorTitle");
            StatusBar.Message = exception.Message;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
        }
    }

    private string[] GetSelectedAssociationExtensions()
    {
        var selected = AssociationOptions.Where(option => option.IsSelected).Select(option => option.Extension).ToArray();
        if (selected.Length == 0) throw new InvalidOperationException(L("FileAssociationsSelectionRequiredMessage"));
        return selected;
    }

    private void OnAsrModelSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AsrModelBox is null) return;
        UpdateAsrModelPaths();
        UpdateAsrAccelerationSummary();
        UpdateHardwarePresetDisplay();
    }

    private void OnAsrDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateAsrAccelerationSummary();
        UpdateHardwarePresetDisplay();
    }

    private static int IndexOfAsrChoice(AsrModelChoice choice)
    {
        for (var index = 0; index < AsrModels.All.Count; index++)
            if (AsrModels.All[index].Choice == choice) return index;
        return 0;
    }

    private AsrModelChoice SelectedAsrChoice() =>
        AsrModels.All[Math.Clamp(AsrModelCombo.SelectedIndex, 0, AsrModels.All.Count - 1)].Choice;

    private void UpdateAsrModelPaths()
    {
        var choice = SelectedAsrChoice();
        var descriptor = AsrModels.Get(choice);
        AsrModelBox.Text = descriptor.FileName;
        if (AsrRuntimeSelectionDescriptionText is not null)
        {
            var installed = IsAsrModelInstalled(choice);
            var status = installed ? "模型已就绪" : "未找到模型文件，请安装或导入离线资源包";
            var warning = choice == AsrModelChoice.ParakeetTdt06B
                ? Environment.NewLine + L("AsrModelParakeetLanguageWarning")
                : string.Empty;
            AsrRuntimeSelectionDescriptionText.Text = $"{descriptor.DisplayName} · {AsrModelDescription(descriptor)} · {status}{warning}";
        }
    }

    private static string AsrModelDescription(AsrModelDescriptor descriptor)
    {
        var key = descriptor.Choice switch
        {
            AsrModelChoice.CohereTranscribe2B => "AsrModelDescriptionCohere2B",
            AsrModelChoice.Qwen3Asr17B => "AsrModelDescriptionQwen17B",
            AsrModelChoice.ParakeetTdt06B => "AsrModelDescriptionParakeet",
            _ => string.Empty
        };
        if (key.Length == 0) return descriptor.Description;
        var localized = L(key);
        return string.Equals(localized, key, StringComparison.Ordinal) ? descriptor.Description : localized;
    }

    private bool IsAsrModelInstalled(AsrModelChoice choice)
    {
        try
        {
            var workerText = AsrWorkerFolderBox?.Text ?? _settings.Asr.WorkerDirectory ?? string.Empty;
            var workerDirectory = ResolveAsrWorkerDirectory(workerText);
            return AsrModelAvailability.IsInstalled(choice, Path.Combine(workerDirectory, "models"));
        }
        catch (InvalidOperationException) { return false; }
    }

    private bool IsVoxNexusGpuBackendAvailable()
    {
        try { return VoxNexusRuntimePaths.HasGpuBackend(EmptyToNull(VoxNexusRuntimeBox?.Text ?? _settings.Llm.VoxNexusRuntimeDirectory ?? string.Empty)); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static string AsrDeviceLabel(AsrDevice device) => device switch
    {
        AsrDevice.Cuda => "CUDA",
        AsrDevice.Cpu => "CPU",
        _ => "自动"
    };

    private static string VoxAccelerationLabel(VoxNexusAcceleration acceleration) => acceleration switch
    {
        VoxNexusAcceleration.Gpu => "GPU",
        VoxNexusAcceleration.Cpu => "CPU",
        _ => "自动"
    };

    private void UpdateHardwarePresetDisplay()
    {
        if (HardwareStatusText is null || HardwarePresetText is null) return;
        var voxGpuBackend = IsVoxNexusGpuBackendAvailable();
        var preset = DevicePresetService.Recommend(_hardware, voxGpuBackend);
        var gpu = string.IsNullOrWhiteSpace(_hardware.GpuName) ? "未检测到 NVIDIA GPU" : _hardware.GpuName;
        HardwareStatusText.Text = $"{gpu} · 显存 {_hardware.VramLabel} · CUDA {(_hardware.CudaAvailable ? "可用" : "不可用")} · CPU {_hardware.LogicalCores} 线程";
        var recommendedModel = AsrModels.Get(preset.AsrModel);
        var installedNote = IsAsrModelInstalled(preset.AsrModel)
            ? "已安装"
            : $"未找到 {recommendedModel.FileName}（导入/安装资源包后启用；运行时自动回退到其它已安装模型）";
        HardwarePresetText.Text = $"{preset.Label} 推荐：{recommendedModel.ShortLabel}（{AsrDeviceLabel(preset.AsrDevice)}）+ VoxNexus（{VoxAccelerationLabel(preset.VoxAcceleration)}）\n{preset.Summary}\n{preset.OptionalTranslationNote}\n{installedNote}";
        if (HardwarePresetStateText is not null && AsrModelCombo?.SelectedIndex >= 0)
        {
            var selectedModel = SelectedAsrChoice();
            var selectedDevice = (AsrDevice)(AsrDeviceCombo?.SelectedItem ?? _settings.Asr.Device);
            var provider = ProviderCombo?.SelectedItem?.ToString() ?? _settings.Llm.Provider;
            var selectedVoxAcceleration = (VoxNexusAcceleration)(VoxNexusAccelerationCombo?.SelectedItem ?? _settings.Llm.VoxNexusAcceleration);
            var effectiveRecommended = DevicePresetService.EffectiveAsrModel(preset, IsAsrModelInstalled);
            var asrMatches = selectedModel == effectiveRecommended && selectedDevice == preset.AsrDevice;
            var translationMatches = provider.Equals(LlmSettings.DefaultLocalProvider, StringComparison.OrdinalIgnoreCase) &&
                                    selectedVoxAcceleration == preset.VoxAcceleration;
            HardwarePresetStateText.Text = asrMatches && translationMatches
                ? "当前配置：与本机推荐一致（以下选项仍可自由修改，修改后下次启动会保留）。"
                : $"当前配置：自定义（重启后保留）；ASR 推荐 {AsrModels.Get(effectiveRecommended).ShortLabel} / {AsrDeviceLabel(preset.AsrDevice)}，翻译推荐 {(provider.Equals(LlmSettings.DefaultLocalProvider, StringComparison.OrdinalIgnoreCase) ? $"VoxNexus {VoxAccelerationLabel(preset.VoxAcceleration)}" : provider)}。";
        }
    }

    private void OnApplyRecommendedPresetClick(object sender, RoutedEventArgs e)
    {
        var preset = DevicePresetService.Recommend(_hardware, IsVoxNexusGpuBackendAvailable());
        var effectiveModel = DevicePresetService.EffectiveAsrModel(preset, IsAsrModelInstalled);
        AsrModelCombo.SelectedIndex = IndexOfAsrChoice(effectiveModel);
        AsrDeviceCombo.SelectedItem = preset.AsrDevice;
        var usingVoxNexus = ProviderCombo.SelectedItem?.ToString() is null or "VoxNexus";
        if (usingVoxNexus)
            VoxNexusAccelerationCombo.SelectedItem = preset.VoxAcceleration;
        UpdateAsrModelPaths();
        UpdateAsrAccelerationSummary();
        UpdateLlmProviderVisibility();
        UpdateHardwarePresetDisplay();
        StatusBar.Title = "推荐配置已填入";
        StatusBar.Message = usingVoxNexus
            ? "已按当前硬件选择 ASR 与翻译加速方式，点击“保存”后生效；仍可随时手动修改，手动修改不会被下次启动覆盖。"
            : "已按当前硬件选择 ASR 模型与设备；当前使用外部翻译引擎，翻译引擎设置保持不变。点击“保存”后生效。";
        StatusBar.Severity = InfoBarSeverity.Success;
        StatusBar.IsOpen = true;
    }

    private void UpdateAsrAccelerationSummary()
    {
        if (AsrAccelerationSummaryText is null || AsrModelCombo is null || AsrDeviceCombo is null) return;
        var choice = SelectedAsrChoice();
        var descriptor = AsrModels.Get(choice);
        var kind = AsrModels.KindOf(choice);
        var device = (AsrDevice)(AsrDeviceCombo.SelectedItem ?? AsrDevice.Auto);
        var asrOnGpu = device == AsrDevice.Cuda || (device == AsrDevice.Auto && ThreadBudget.CudaAvailable);
        var provider = ProviderCombo?.SelectedItem?.ToString() ?? _settings.Llm.Provider;
        var voxAcceleration = (VoxNexusAcceleration)(VoxNexusAccelerationCombo?.SelectedItem ?? _settings.Llm.VoxNexusAcceleration);
        var voxGpuBackend = IsVoxNexusGpuBackendAvailable();
        var mtOnGpu = provider.Equals("VoxNexus", StringComparison.OrdinalIgnoreCase) &&
                      voxAcceleration != VoxNexusAcceleration.Cpu && ThreadBudget.CudaAvailable && voxGpuBackend;
        var threads = ThreadBudget.AsrThreads(kind, asrOnGpu, translationActive: true, translationOnGpu: mtOnGpu);
        var mtLabel = provider.Equals("VoxNexus", StringComparison.OrdinalIgnoreCase)
            ? voxAcceleration switch
            {
                VoxNexusAcceleration.Cpu => "VoxNexus CPU",
                VoxNexusAcceleration.Gpu => mtOnGpu ? "VoxNexus GPU" : "VoxNexus GPU（不可用，回退 CPU）",
                _ => mtOnGpu ? "VoxNexus GPU (Auto)" : "VoxNexus CPU (Auto)"
            }
            : $"{provider} (外部或独立进程)";
        var (asrMs, mtMs) = InferenceMetrics.Snapshot();
        var perf = asrMs > 0
            ? $"RTF {InferenceMetrics.AsrRtf.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} · ASR {asrMs} ms" +
              (InferenceMetrics.MtCharactersPerSecond > 0 ? $" · MT {InferenceMetrics.MtCharactersPerSecond.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} chars/s" : "")
            : "尚无推理样本";
        var gpuInfo = _hardware.GpuName is { Length: > 0 } gpuName ? $"{gpuName} ({_hardware.VramLabel})" : "未检测到 NVIDIA GPU";
        var timestampsLabel = kind == AsrModelKind.Qwen3Asr ? "段级时间戳 · 自动切句" : "词级时间戳内置";
        AsrAccelerationSummaryText.Text = $"GPU: {gpuInfo} · CUDA: {(ThreadBudget.CudaAvailable ? "可用" : "不可用")} · ASR: {threads} 线程（{AsrDeviceLabel(device)}）· {timestampsLabel} · 翻译: {mtLabel} · {perf}";
    }

    private void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        var provider = ProviderCombo.SelectedItem?.ToString();
        if (provider == "VoxNexus") ModelBox.Text = LlmSettings.DefaultVoxNexusModel;
        else if (ModelBox.Text == LlmSettings.DefaultVoxNexusModel) ModelBox.Text = string.Empty;
        ApiKeyBox.Password = provider is null ? string.Empty : _credentials.Read(CredentialIdentifier.ForLlm(provider))?.Secret
            ?? (provider == "Unsloth Desktop" ? _credentials.Read(CredentialIdentifier.ForLlm("Unsloth"))?.Secret : null)
            ?? string.Empty;
        ThinkingCombo.IsEnabled = provider is "Unsloth Desktop";
        BaseUrlBox.IsEnabled = provider is "Unsloth Desktop" or "llama.cpp" or "Hy-MT3" or "Ollama" or "LM Studio";
        UpdateLlmProviderVisibility();
        UpdateAsrAccelerationSummary();
        UpdateHardwarePresetDisplay();
    }

    private void UpdateLlmProviderVisibility()
    {
        if (VoxNexusPanel is null || ExternalProviderPanel is null) return;
        var provider = ProviderCombo.SelectedItem?.ToString() ?? LlmSettings.DefaultLocalProvider;
        var isVox = provider.Equals("VoxNexus", StringComparison.OrdinalIgnoreCase);
        VoxNexusPanel.Visibility = isVox ? Visibility.Visible : Visibility.Collapsed;
        ExternalProviderPanel.Visibility = isVox ? Visibility.Collapsed : Visibility.Visible;
        if (ProviderHintText is not null)
        {
            var hint = provider switch
            {
                "VoxNexus" => "VoxNexus 是默认翻译引擎，完全离线；字幕会先合并为完整句并结合上下文再翻译，术语表在译后保护还原。",
                "Hy-MT3" => "Hy-MT3 可选方案：用 llama.cpp 的 llama-server 加载 Hy-MT3-1.8B-Q4_K_M.gguf，Base URL 填 http://127.0.0.1:8080/v1/，Model id 填服务端模型别名（无需 API key）；也兼容其他 OpenAI 兼容本地服务。",
                "llama.cpp" => "llama.cpp：连接已启动的 llama-server（默认 http://127.0.0.1:8080/v1/），可点击“Sync models”或在 Model id 手动填写加载的模型别名。",
                "Ollama" => "Ollama：默认连接 http://localhost:11434/v1/，可点击“Sync models”读取本机模型。",
                "LM Studio" => "LM Studio：默认连接 http://localhost:1234/v1/，先在 LM Studio 中启动本地服务器。",
                _ => "Unsloth Desktop：默认连接 http://127.0.0.1:8888/v1/；按服务要求填写 Base URL、Model id 与 API key。"
            };
            var voxAcceleration = (VoxNexusAcceleration)(VoxNexusAccelerationCombo?.SelectedItem ?? _settings.Llm.VoxNexusAcceleration);
            if (isVox && voxAcceleration != VoxNexusAcceleration.Cpu && ThreadBudget.CudaAvailable && !IsVoxNexusGpuBackendAvailable())
                hint += " 当前 VoxNexus 运行时未检测到 CUDA 后端（ggml-cuda*.dll），GPU 选项会自动回退到 CPU；需要 GPU 翻译请替换为 CUDA 版运行时。";
            ProviderHintText.Text = hint;
        }
    }

    private void OnVoxNexusAccelerationChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateLlmProviderVisibility();
        UpdateAsrAccelerationSummary();
        UpdateHardwarePresetDisplay();
    }

    private void OnVoxNexusRuntimeChanged(object sender, TextChangedEventArgs e)
    {
        if (ProviderHintText is null) return;
        UpdateLlmProviderVisibility();
        UpdateAsrAccelerationSummary();
        UpdateHardwarePresetDisplay();
    }

    private void OnTranslationLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        // Writing Text from SelectionChanged re-enters the combo box selection logic
        // and can recurse, so the sync is guarded and only applied when it differs.
        if (_syncingTranslationLanguage) return;
        if (TranslationLanguageCombo.SelectedItem is not TranslationLanguageChoice choice) return;
        if (string.Equals(TranslationLanguageCombo.Text, choice.Label, StringComparison.Ordinal)) return;
        _syncingTranslationLanguage = true;
        try { TranslationLanguageCombo.Text = choice.Label; }
        finally { _syncingTranslationLanguage = false; }
    }

    /// <summary>Keeps an open Preferences window in sync with the playback toolbar language picker.</summary>
    public void ApplyExternalTranslationLanguage(string language)
    {
        _settings.Llm.TranslationLanguage = language;
        if (TranslationLanguageCombo is null) return;
        var choice = TranslationLanguages.Find(language);
        _syncingTranslationLanguage = true;
        try
        {
            TranslationLanguageCombo.SelectedItem = choice;
            TranslationLanguageCombo.Text = choice?.Label ?? language;
        }
        finally { _syncingTranslationLanguage = false; }
    }

    private async void OnInstallAsrClick(object sender, RoutedEventArgs e)
    {
        if (_asrInstallCancellation is not null) return;
        _asrInstallCancellation = new CancellationTokenSource();
        InstallAsrButton.IsEnabled = false;
        ImportOfflinePackButton.IsEnabled = false;
        AsrInstallProgressBar.Visibility = Visibility.Visible;
        AsrInstallProgressBar.IsIndeterminate = true;
        AsrInstallStatusText.Text = L("AsrInstallStartingMessage");
        try
        {
            var workerDirectory = ResolveAsrWorkerDirectory(AsrWorkerFolderBox.Text);
            var progress = new Progress<AsrInstallationProgress>(UpdateAsrInstallationProgress);
            await new AsrInstallationService(workerDirectory).InstallAsync(progress, _asrInstallCancellation.Token);
            AsrRuntimePaths.SetWorkerDirectory(workerDirectory);
            _settings.Asr.WorkerDirectory = EmptyToNull(AsrWorkerFolderBox.Text);
            CrispAsrRuntimeBox.Text = AsrRuntimePaths.CrispAsrRuntimeDirectory;
            AsrModelFolderBox.Text = AsrRuntimePaths.WorkerDirectory;
            _settings.Asr.CrispAsrRuntimeDirectory = AsrRuntimePaths.CrispAsrRuntimeDirectory;
            _settings.Asr.ModelPath = AsrModels.FileNameFor(_settings.Asr.Model);
            _settings.Asr.AlignerPath = null;
            UpdateHardwarePresetDisplay();
            var saveError = await TrySaveSettingsAsync("ASR_INSTALL_SETTINGS_SAVE_FAILED");
            AsrInstallProgressBar.IsIndeterminate = false;
            AsrInstallProgressBar.Value = 100;
            AsrInstallStatusText.Text = L("AsrInstallCompleteMessage");
            if (saveError is null)
            {
                StatusBar.Title = L("AsrInstallCompleteTitle");
                StatusBar.Message = F("AsrInstallCompleteDetail", AsrRuntimePaths.WorkerDirectory);
                StatusBar.Severity = InfoBarSeverity.Success;
            }
            else
            {
                StatusBar.Title = L("RuntimeReadySettingsWarningTitle");
                StatusBar.Message = F("RuntimeReadySettingsWarningDetail", AsrRuntimePaths.WorkerDirectory, saveError);
                StatusBar.Severity = InfoBarSeverity.Warning;
            }
            StatusBar.IsOpen = true;
        }
        catch (OperationCanceledException)
        {
            AsrInstallStatusText.Text = L("AsrInstallCancelledMessage");
        }
        catch (Exception exception)
        {
            _ = AppLog.WriteAsync("error", "asr-install", "INSTALL_FAILED", exception.Message, exception);
            AsrInstallProgressBar.IsIndeterminate = false;
            AsrInstallStatusText.Text = L("AsrInstallFailedMessage");
            StatusBar.Title = L("AsrInstallFailedTitle");
            StatusBar.Message = exception.Message;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
        }
        finally
        {
            _asrInstallCancellation.Dispose();
            _asrInstallCancellation = null;
            InstallAsrButton.IsEnabled = true;
            ImportOfflinePackButton.IsEnabled = true;
        }
    }

    private async void OnImportOfflinePackClick(object sender, RoutedEventArgs e)
    {
        if (_asrInstallCancellation is not null) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.Downloads };
        picker.FileTypeFilter.Add(".zip");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        var file = await picker.PickSingleFileAsync();
        if (file is null) return;

        var workerDirectory = ResolveAsrWorkerDirectory(AsrWorkerFolderBox.Text);
        var service = new OfflinePackService(workerDirectory);
        OfflinePackInfo info;
        try
        {
            info = await Task.Run(() => service.ReadInfo(file.Path));
        }
        catch (OfflinePackException exception)
        {
            ShowOfflinePackError(exception);
            return;
        }
        catch (Exception exception)
        {
            _ = AppLog.WriteAsync("error", "offline-pack", "READ_INFO_FAILED", exception.Message, exception);
            StatusBar.Title = L("OfflinePackFailedTitle");
            StatusBar.Message = exception.Message;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
            return;
        }

        var recommendedModel = DevicePresetService.Recommend(_hardware, IsVoxNexusGpuBackendAvailable()).AsrModel;
        var selection = new OfflinePackSelectionDialog(info, workerDirectory, _settings.Asr.Model, recommendedModel)
        {
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.ActualTheme
        };
        if (await selection.ShowAsync() != ContentDialogResult.Primary) return;
        var selectedPaths = selection.SelectedPaths;
        if (selectedPaths.Count == 0) return;

        _asrInstallCancellation = new CancellationTokenSource();
        InstallAsrButton.IsEnabled = false;
        ImportOfflinePackButton.IsEnabled = false;
        AsrInstallProgressBar.Visibility = Visibility.Visible;
        AsrInstallProgressBar.IsIndeterminate = true;
        AsrInstallProgressBar.Value = 0;
        AsrInstallStatusText.Text = L("OfflinePackCheckingMessage");
        try
        {
            var progress = new Progress<OfflinePackProgress>(UpdateOfflinePackProgress);
            var result = await service.ImportAsync(file.Path, selectedPaths, progress, _asrInstallCancellation.Token);
            AsrRuntimePaths.SetWorkerDirectory(workerDirectory);
            if (!IsConfiguredAsrModelPresent() && TryPickImportedAsrModel(selectedPaths, recommendedModel, out var importedModel))
            {
                _settings.Asr.Model = importedModel;
                AsrModelCombo.SelectedIndex = IndexOfAsrChoice(importedModel);
            }
            _settings.Asr.WorkerDirectory = EmptyToNull(AsrWorkerFolderBox.Text);
            CrispAsrRuntimeBox.Text = AsrRuntimePaths.CrispAsrRuntimeDirectory;
            AsrModelFolderBox.Text = AsrRuntimePaths.WorkerDirectory;
            _settings.Asr.CrispAsrRuntimeDirectory = AsrRuntimePaths.CrispAsrRuntimeDirectory;
            _settings.Asr.ModelPath = AsrModels.FileNameFor(_settings.Asr.Model);
            _settings.Asr.AlignerPath = null;
            UpdateHardwarePresetDisplay();
            var saveError = await TrySaveSettingsAsync("OFFLINE_PACK_SETTINGS_SAVE_FAILED");
            AsrInstallProgressBar.IsIndeterminate = false;
            AsrInstallProgressBar.Value = 100;
            AsrInstallStatusText.Text = F("OfflinePackCompleteMessage", result.InstalledFiles, result.SkippedFiles);
            if (saveError is null)
            {
                StatusBar.Title = L("OfflinePackCompleteTitle");
                StatusBar.Message = F(info.IsModelPack ? "OfflinePackModelPackCompleteDetail" : "OfflinePackCompleteDetail", workerDirectory);
                StatusBar.Severity = InfoBarSeverity.Success;
            }
            else
            {
                StatusBar.Title = L("RuntimeReadySettingsWarningTitle");
                StatusBar.Message = F("RuntimeReadySettingsWarningDetail", workerDirectory, saveError);
                StatusBar.Severity = InfoBarSeverity.Warning;
            }
            StatusBar.IsOpen = true;
        }
        catch (OperationCanceledException)
        {
            AsrInstallProgressBar.IsIndeterminate = false;
            AsrInstallStatusText.Text = L("OfflinePackCancelledMessage");
        }
        catch (OfflinePackException exception)
        {
            AsrInstallProgressBar.IsIndeterminate = false;
            ShowOfflinePackError(exception);
        }
        catch (Exception exception)
        {
            _ = AppLog.WriteAsync("error", "offline-pack", "IMPORT_FAILED", exception.Message, exception);
            AsrInstallProgressBar.IsIndeterminate = false;
            AsrInstallStatusText.Text = L("OfflinePackFailedMessage");
            StatusBar.Title = L("OfflinePackFailedTitle");
            StatusBar.Message = exception.Message;
            StatusBar.Severity = InfoBarSeverity.Error;
            StatusBar.IsOpen = true;
        }
        finally
        {
            _asrInstallCancellation.Dispose();
            _asrInstallCancellation = null;
            InstallAsrButton.IsEnabled = true;
            ImportOfflinePackButton.IsEnabled = true;
        }
    }

    private bool IsConfiguredAsrModelPresent()
    {
        try
        {
            var path = Path.Combine(AsrRuntimePaths.ModelsDirectory, AsrModels.FileNameFor(_settings.Asr.Model));
            var file = new FileInfo(path);
            return file.Exists && file.Length > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool TryPickImportedAsrModel(IReadOnlyCollection<string> selectedPaths, AsrModelChoice recommended, out AsrModelChoice model)
    {
        var selectedNames = selectedPaths
            .Where(path => OfflinePackService.IsModelFile(path))
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var preferred = new[] { recommended }
            .Concat(AsrModels.All.Select(item => item.Choice))
            .Distinct();
        foreach (var choice in preferred)
        {
            var fileName = AsrModels.FileNameFor(choice);
            if (!selectedNames.Contains(fileName)) continue;
            try
            {
                var file = new FileInfo(Path.Combine(AsrRuntimePaths.ModelsDirectory, fileName));
                if (!file.Exists || file.Length <= 0) continue;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }
            model = choice;
            return true;
        }
        model = default;
        return false;
    }

    private void UpdateOfflinePackProgress(OfflinePackProgress update)
    {
        if (update.Progress is { } value)
        {
            AsrInstallProgressBar.IsIndeterminate = false;
            AsrInstallProgressBar.Value = Math.Clamp(value, 0, 1) * 100;
        }
        else
        {
            AsrInstallProgressBar.IsIndeterminate = true;
        }
        AsrInstallStatusText.Text = update.Stage switch
        {
            "verify-existing" => string.IsNullOrEmpty(update.Message) ? L("OfflinePackVerifyingMessage") : F("OfflinePackVerifyingFileMessage", update.Message),
            "extract" => F("OfflinePackExtractingMessage", update.Message, FormatBytes(update.ProcessedBytes), FormatBytes(update.TotalBytes)),
            "complete" => L("OfflinePackCompleteStatusMessage"),
            _ => update.Message
        };
    }

    private async Task<string?> TrySaveSettingsAsync(string logCode)
    {
        try
        {
            await _service.SaveAsync(_settings);
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
            _ = AppLog.WriteAsync("warn", "settings", logCode, exception.Message, exception);
            return exception.Message;
        }
    }

    private void ShowOfflinePackError(OfflinePackException exception)
    {
        _ = AppLog.WriteAsync("error", "offline-pack", exception.Code, exception.Message, exception);
        AsrInstallStatusText.Text = L("OfflinePackFailedMessage");
        StatusBar.Title = L("OfflinePackFailedTitle");
        StatusBar.Message = exception.Code switch
        {
            "INSUFFICIENT_SPACE" => F("OfflinePackErrorSpace", exception.Message),
            "MANIFEST_MISMATCH" => F("OfflinePackErrorMismatch", exception.Message),
            "NO_FILES_SELECTED" or "INVALID_SELECTION" => F("OfflinePackErrorSelection", exception.Message),
            "UNSUPPORTED_PACK" or "INVALID_PACK" => F("OfflinePackErrorInvalid", exception.Message),
            "EXTRACT_FAILED" => F("OfflinePackErrorExtract", exception.Message),
            "INSTALL_FAILED" => F("OfflinePackErrorInstall", exception.Message),
            _ => exception.Message
        };
        StatusBar.Severity = InfoBarSeverity.Error;
        StatusBar.IsOpen = true;
    }

    private void UpdateAsrInstallationProgress(AsrInstallationProgress update)
    {
        if (update.Progress is { } value)
        {
            AsrInstallProgressBar.IsIndeterminate = false;
            AsrInstallProgressBar.Value = value * 100;
        }
        else
        {
            AsrInstallProgressBar.IsIndeterminate = true;
        }

        var detail = update.TotalBytes > 0
            ? $"{FormatBytes(update.DownloadedBytes)} / {FormatBytes(update.TotalBytes)}"
            : update.Message;
        AsrInstallStatusText.Text = update.Stage switch
        {
            "runtime" => F("AsrInstallRuntimeMessage", detail),
            "runtime-skipped" => L("AsrInstallRuntimeSkippedMessage"),
            "runtime-complete" => L("AsrInstallRuntimeCompleteMessage"),
            "requirements" => F("AsrInstallRequirementsMessage", update.Message),
            "requirements-skipped" => F("AsrInstallRequirementsSkippedMessage", update.Message),
            "requirements-complete" => L("AsrInstallRequirementsCompleteMessage"),
            "asr-lite-skipped" or "asr-skipped" or "aligner-skipped" or "parakeet-skipped" or "voxnexus-skipped" => F("AsrInstallModelSkippedMessage", update.Message),
            "asr-lite" or "asr" or "aligner" or "parakeet" or "voxnexus" => F("AsrInstallModelMessage", update.Message, detail),
            "complete" => L("AsrInstallCompleteMessage"),
            _ => detail
        };
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }

    private static string F(string key, params object[] arguments) => string.Format(System.Globalization.CultureInfo.CurrentCulture, L(key), arguments);
}

public sealed class FileAssociationOption : INotifyPropertyChanged
{
    private bool _isSelected = true;

    public FileAssociationOption(string extension) => Extension = extension;
    public string Extension { get; }
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
