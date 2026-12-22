using AIplayer.Diagnostics;
using AIplayer.Hardware;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace AIplayer.Views;

public sealed partial class SettingsWindow
{
    private string _activeSettingsLayer = "Common";
    private List<FrameworkElement>? _advancedElements;

    private void InitializeSettingsLayers()
    {
        _advancedElements = [];
        CollectTaggedElements(SettingsBody, _advancedElements);
    }

    private static void CollectTaggedElements(DependencyObject root, List<FrameworkElement> result)
    {
        if (root is FrameworkElement element && element.Tag is "Advanced" && root is not Button)
            result.Add(element);
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            CollectTaggedElements(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i), result);
    }

    private void ApplyInitialSettingsNavigation()
    {
        if (_initialLayer == "Diagnostics")
        {
            SetSettingsLayer("Diagnostics");
            return;
        }
        SettingsSectionList.SelectedIndex = _initialSectionIndex;
        ApplySettingsSectionVisibility();
        SetSettingsLayer(_initialLayer);
    }

    private void OnSettingsLayerClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string layer }) SetSettingsLayer(layer);
    }

    private void SetSettingsLayer(string layer)
    {
        _activeSettingsLayer = layer is "Advanced" or "Diagnostics" ? layer : "Common";
        var isCommon = _activeSettingsLayer == "Common";
        var isDiagnostics = _activeSettingsLayer == "Diagnostics";

        SettingsSectionList.Visibility = isDiagnostics ? Visibility.Collapsed : Visibility.Visible;
        CaptureNavItem.Visibility = isCommon ? Visibility.Collapsed : Visibility.Visible;
        NetworkNavItem.Visibility = isCommon ? Visibility.Collapsed : Visibility.Visible;
        AssociationsNavItem.Visibility = isCommon ? Visibility.Collapsed : Visibility.Visible;

        if (_advancedElements is not null)
        {
            foreach (var element in _advancedElements)
                element.Visibility = isCommon ? Visibility.Collapsed : Visibility.Visible;
        }

        ApplyLayerButtonStyle(SettingsCommonButton, isCommon);
        ApplyLayerButtonStyle(SettingsAdvancedButton, _activeSettingsLayer == "Advanced");
        ApplyLayerButtonStyle(SettingsDiagnosticsButton, isDiagnostics);

        if (isDiagnostics)
        {
            foreach (var section in StandardSections())
                section.Visibility = Visibility.Collapsed;
            DiagnosticsSection.Visibility = Visibility.Visible;
            RefreshDiagnostics();
            return;
        }

        DiagnosticsSection.Visibility = Visibility.Collapsed;
        if (isCommon && SettingsSectionList.SelectedIndex >= 5)
            SettingsSectionList.SelectedIndex = 0;
        else
            ApplySettingsSectionVisibility();
    }

    private static void ApplyLayerButtonStyle(Button button, bool active)
    {
        button.Style = active && Application.Current.Resources.TryGetValue("AccentButtonStyle", out var style) && style is Style accent
            ? accent
            : null;
    }

    private FrameworkElement[] StandardSections() =>
        [GeneralSection, PlaybackSection, SubtitleSection, AiSection, TranslationSection, CaptureSection, NetworkSection, AssociationsSection];

    private void ApplySettingsSectionVisibility()
    {
        if (_activeSettingsLayer == "Diagnostics") return;
        var sections = StandardSections();
        var selectedIndex = Math.Clamp(SettingsSectionList.SelectedIndex, 0, sections.Length - 1);
        for (var index = 0; index < sections.Length; index++)
            sections[index].Visibility = index == selectedIndex ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsSection.Visibility = Visibility.Collapsed;
    }

    private void OnAlignerDeviceSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateAsrAccelerationSummary();
        UpdateHardwarePresetDisplay();
    }

    private async void OnDiagnosticsRefreshClick(object sender, RoutedEventArgs e) => await RefreshDiagnosticsAsync();

    private void RefreshDiagnostics()
    {
        _ = RefreshDiagnosticsAsync();
    }

    private async Task RefreshDiagnosticsAsync()
    {
        try
        {
            var snapshot = await Task.Run(() => RuntimeResourceStatus.Snapshot(refreshGpu: true));
            var gpuText = snapshot.Gpu is { } gpu
                ? F("DiagnosticsGpuFormat", gpu.TotalMegabytes, gpu.UsedMegabytes, gpu.FreeMegabytes)
                : L("DiagnosticsNoGpu");
            DiagnosticsRuntimeText.Text = string.Join(Environment.NewLine,
                F("DiagnosticsAsrFormat", snapshot.AsrModel ?? "-", snapshot.AsrBackend ?? "-"),
                F("DiagnosticsAlignerFormat", snapshot.AlignerOnGpu is null ? "-" : snapshot.AlignerOnGpu == true ? "CUDA" : "CPU"),
                F("DiagnosticsTranslationFormat", snapshot.TranslationProvider ?? "-", snapshot.TranslationBackend ?? "-", snapshot.ActiveTranslationWorkers),
                gpuText,
                F("DiagnosticsMemoryFormat", snapshot.WorkingSetMegabytes, snapshot.PrivateMemoryMegabytes),
                F("DiagnosticsFallbackFormat", string.IsNullOrWhiteSpace(snapshot.FallbackReason) ? L("DiagnosticsNone") : snapshot.FallbackReason));

            var summary = await PerformanceTelemetry.GetSummaryAsync();
            var rtf = summary.AverageAsrRtf is { } rtfValue ? rtfValue.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "-";
            var cps = summary.AverageTranslationCharsPerSecond is { } cpsValue ? cpsValue.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) : "-";
            var last = summary.LastRecordAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) ?? "-";
            DiagnosticsPerformanceSummaryText.Text = F("DiagnosticsSummaryFormat",
                summary.SessionCount, summary.AsrSampleCount, summary.TranslationSampleCount, rtf, cps,
                summary.LatestWorkingSetMb?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-",
                summary.LatestGpuUsedMb?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-", last);
            DiagnosticsLogPathText.Text = F("DiagnosticsLogPathFormat", summary.LogPath);

            var recent = await PerformanceTelemetry.ReadRecentAsync(120);
            var sessions = recent.Where(item => item.Event == "session").TakeLast(8).Reverse().ToArray();
            if (sessions.Length == 0)
            {
                DiagnosticsRecentText.Text = L("DiagnosticsRecentEmpty");
            }
            else
            {
                DiagnosticsRecentText.Text = string.Join(Environment.NewLine, sessions.Select(item =>
                    F("DiagnosticsRecentLineFormat",
                        item.Timestamp.ToLocalTime().ToString("MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
                        item.Kind ?? "-",
                        item.Success == true ? L("DiagnosticsSuccess") : item.Cancelled == true ? L("DiagnosticsCancelled") : L("DiagnosticsFailed"),
                        item.AsrModel ?? "-",
                        item.AsrDevice ?? "-",
                        item.AlignerDevice ?? "-",
                        item.AsrRtf?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "-",
                        item.DurationMs is { } ms ? $"{ms} ms" : "-")));
            }
        }
        catch (Exception exception)
        {
            _ = AppLog.WriteAsync("error", "diagnostics", "DIAGNOSTICS_LOAD_ERROR", exception.Message, exception);
            DiagnosticsInfoBar.Title = L("DiagnosticsLoadErrorTitle");
            DiagnosticsInfoBar.Message = L("DiagnosticsLoadErrorMessage");
            DiagnosticsInfoBar.Severity = InfoBarSeverity.Error;
            DiagnosticsInfoBar.IsOpen = true;
        }
    }

    private async void OnDiagnosticsExportClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            var exported = await PerformanceTelemetry.ExportDiagnosticsAsync(folder.Path);
            DiagnosticsInfoBar.Severity = exported is null ? InfoBarSeverity.Error : InfoBarSeverity.Success;
            DiagnosticsInfoBar.Title = L(exported is null ? "DiagnosticsExportFailedTitle" : "DiagnosticsExportSuccessTitle");
            DiagnosticsInfoBar.Message = exported is null ? L("DiagnosticsExportFailedMessage") : F("DiagnosticsExportSuccessMessage", exported);
            DiagnosticsInfoBar.IsOpen = true;
        }
        catch (Exception exception)
        {
            _ = AppLog.WriteAsync("error", "diagnostics", "DIAGNOSTICS_EXPORT_ERROR", exception.Message, exception);
            DiagnosticsInfoBar.Title = L("DiagnosticsExportFailedTitle");
            DiagnosticsInfoBar.Message = L("DiagnosticsExportFailedMessage");
            DiagnosticsInfoBar.Severity = InfoBarSeverity.Error;
            DiagnosticsInfoBar.IsOpen = true;
        }
    }

    private async void OnDiagnosticsOpenLogsClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var directory = Path.GetDirectoryName(PerformanceTelemetry.LogPath) ?? AppLog.DirectoryPath;
            Directory.CreateDirectory(directory);
            if (!await Windows.System.Launcher.LaunchFolderPathAsync(directory))
                throw new InvalidOperationException(L("DiagnosticsOpenLogsFailedMessage"));
        }
        catch (Exception exception)
        {
            _ = AppLog.WriteAsync("error", "diagnostics", "DIAGNOSTICS_OPEN_LOGS_ERROR", exception.Message, exception);
            DiagnosticsInfoBar.Title = L("DiagnosticsOpenLogsFailedTitle");
            DiagnosticsInfoBar.Message = L("DiagnosticsOpenLogsFailedMessage");
            DiagnosticsInfoBar.Severity = InfoBarSeverity.Error;
            DiagnosticsInfoBar.IsOpen = true;
        }
    }
}