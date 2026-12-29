using System.ComponentModel;
using System.Runtime.CompilerServices;
using AIplayer.Asr;
using AIplayer.Llm;
using AIplayer.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AIplayer.Views;

/// <summary>
/// Lets the user choose which models from an offline pack to install.
/// Full resource packs install runtime files unconditionally and list every
/// Cohere Transcribe 2.0 / Qwen3-ASR 1.7B / Parakeet / VoxNexus model they carry; optional model
/// packs ("asr-model") only list the model files they contain and never touch
/// runtime files.
/// </summary>
public sealed partial class OfflinePackSelectionDialog : ContentDialog
{
    private readonly OfflinePackInfo _info;
    private readonly string _workerDirectory;
    private readonly AsrModelChoice _currentModel;
    private readonly AsrModelChoice _recommendedModel;
    private readonly List<OfflinePackModelOption> _asrOptions = [];
    private readonly List<OfflinePackModelOption> _translationOptions = [];
    private readonly int _runtimeFileCount;
    private readonly long _runtimeBytes;
    private readonly bool _isModelPack;
    private bool _refreshing;

    public IReadOnlyList<string> SelectedPaths => BuildSelectedPaths();

    public OfflinePackSelectionDialog(
        OfflinePackInfo info,
        string workerDirectory,
        AsrModelChoice currentModel,
        AsrModelChoice recommendedModel)
    {
        ArgumentNullException.ThrowIfNull(info);
        ArgumentException.ThrowIfNullOrWhiteSpace(workerDirectory);
        InitializeComponent();
        _info = info;
        _workerDirectory = workerDirectory;
        _currentModel = currentModel;
        _recommendedModel = recommendedModel;
        _isModelPack = info.IsModelPack;

        var runtimeFiles = info.Files.Where(file => OfflinePackService.IsRuntimeFile(file.Path)).ToArray();
        _runtimeFileCount = runtimeFiles.Length;
        _runtimeBytes = runtimeFiles.Sum(file => file.Bytes);
        Title = L("OfflinePackSelectTitle");
        CloseButtonText = L("CancelButtonText");
        DefaultButton = ContentDialogButton.Primary;
        PackSummaryText.Text = _isModelPack
            ? F("OfflinePackModelPackSummary", info.Version, info.Files.Count, FormatSize(info.TotalBytes), workerDirectory)
            : F("OfflinePackSelectPackSummary", info.Version, info.Files.Count, FormatSize(info.TotalBytes), workerDirectory);
        if (_isModelPack) SubtitleText.Text = L("OfflinePackModelPackSubtitle");
        RuntimeSummaryText.Text = _isModelPack
            ? L("OfflinePackModelPackDetail")
            : F("OfflinePackRuntimeDetail", _runtimeFileCount, FormatSize(_runtimeBytes));

        AddAsrOptionIfPresent(AsrModelChoice.CohereTranscribe2B, AsrModels.Cohere2BFileName,
            L("OfflinePackModelCohere2BTitle"), L("OfflinePackModelCohere2BDescription"));
        AddAsrOptionIfPresent(AsrModelChoice.Qwen3Asr17B, AsrModels.Qwen3Asr17BFileName,
            L("OfflinePackModelQwen17Title"), L("OfflinePackModelQwen17Description"));
        AddAsrOptionIfPresent(AsrModelChoice.ParakeetTdt06B, AsrModels.ParakeetFileName,
            L("OfflinePackModelParakeetTitle"), L("OfflinePackModelParakeetDescription"));

        var voxNexusInPack = FindPackFile(VoxNexusRuntimePaths.ModelFileName) is not null;
        if (!_isModelPack || voxNexusInPack)
        {
            _translationOptions.Add(CreateOption(
                choice: null,
                VoxNexusRuntimePaths.ModelFileName,
                L("OfflinePackModelVoxNexusTitle"),
                L("OfflinePackModelVoxNexusDescription")));
        }

        AsrSectionTitle.Visibility = _asrOptions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TranslationSectionTitle.Visibility = _translationOptions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        AsrOptionsList.ItemsSource = _asrOptions;
        TranslationOptionsList.ItemsSource = _translationOptions;
        ApplyDefaultSelection();
    }

    private void AddAsrOptionIfPresent(AsrModelChoice choice, string fileName, string title, string description)
    {
        if (_isModelPack && FindPackFile(fileName) is null) return;
        _asrOptions.Add(CreateOption(choice, fileName, title, description));
    }

    private OfflinePackModelOption CreateOption(
        AsrModelChoice? choice,
        string fileName,
        string title,
        string description)
    {
        var file = FindPackFile(fileName);
        var available = file is not null;
        string status;
        if (file is null)
            status = L("OfflinePackModelMissingBadge");
        else
        {
            var installed = IsInstalledBySize(fileName, file.Bytes);
            status = installed ? L("OfflinePackModelInstalledBadge") : L("OfflinePackModelWillInstallBadge");
        }
        if (choice == _recommendedModel && available)
            status = L("OfflinePackModelRecommendedBadge") + " · " + status;

        return new OfflinePackModelOption(choice, file?.Path ?? string.Empty, file?.Bytes ?? 0,
            title, description, status, available, onChanged: OnOptionChanged);
    }

    private OfflinePackFile? FindPackFile(string fileName)
        => _info.Files.FirstOrDefault(file =>
            string.Equals(Path.GetFileName(file.Path), fileName, StringComparison.OrdinalIgnoreCase));

    private bool IsInstalledBySize(string fileName, long expectedBytes)
    {
        try
        {
            var packPath = $"asr-worker/models/{fileName}";
            var relative = packPath[OfflinePackService.WorkerPrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
            var destination = Path.Combine(_workerDirectory, relative);
            var file = new FileInfo(destination);
            return file.Exists && file.Length == expectedBytes;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private void ApplyDefaultSelection()
    {
        _refreshing = true;
        try
        {
            foreach (var option in _asrOptions) option.SetSelectedSilently(false);
            if (_isModelPack)
            {
                foreach (var option in _asrOptions.Where(option => option.IsAvailable)) option.SetSelectedSilently(true);
            }
            else
            {
                var preferred = new[]
                {
                    _currentModel, _recommendedModel,
                    AsrModelChoice.CohereTranscribe2B, AsrModelChoice.Qwen3Asr17B, AsrModelChoice.ParakeetTdt06B
                };
                foreach (var choice in preferred)
                {
                    var match = _asrOptions.FirstOrDefault(option => option.AsrChoice == choice && option.IsAvailable);
                    if (match is null) continue;
                    match.SetSelectedSilently(true);
                    break;
                }
            }
            foreach (var option in _translationOptions)
                option.SetSelectedSilently(option.IsAvailable);
        }
        finally
        {
            _refreshing = false;
        }
        RefreshSelection();
    }

    private void OnOptionChanged() => RefreshSelection();

    private void OnRecommendedClick(object sender, RoutedEventArgs e)
    {
        _refreshing = true;
        try
        {
            foreach (var option in _asrOptions) option.SetSelectedSilently(false);
            if (_isModelPack)
            {
                foreach (var option in _asrOptions.Where(option => option.IsAvailable)) option.SetSelectedSilently(true);
            }
            else
            {
                var preferred = new[]
                {
                    _recommendedModel, AsrModelChoice.CohereTranscribe2B,
                    AsrModelChoice.Qwen3Asr17B, AsrModelChoice.ParakeetTdt06B
                };
                foreach (var choice in preferred)
                {
                    var match = _asrOptions.FirstOrDefault(option => option.AsrChoice == choice && option.IsAvailable);
                    if (match is null) continue;
                    match.SetSelectedSilently(true);
                    break;
                }
            }
            foreach (var option in _translationOptions)
                option.SetSelectedSilently(option.IsAvailable);
        }
        finally
        {
            _refreshing = false;
        }
        RefreshSelection();
    }

    private void OnSelectAllClick(object sender, RoutedEventArgs e)
    {
        _refreshing = true;
        try
        {
            foreach (var option in _asrOptions.Where(option => option.IsAvailable)) option.SetSelectedSilently(true);
            foreach (var option in _translationOptions.Where(option => option.IsAvailable)) option.SetSelectedSilently(true);
        }
        finally
        {
            _refreshing = false;
        }
        RefreshSelection();
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (SelectedPaths.Count == 0) args.Cancel = true;
    }

    private void RefreshSelection()
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var selectedOptions = _asrOptions.Concat(_translationOptions)
                .Where(option => option.IsAvailable && option.IsSelected)
                .ToList();
            var selectedBytes = _runtimeBytes + selectedOptions.Sum(option => option.Bytes);
            var selectedFiles = _runtimeFileCount + selectedOptions.Count;

            SelectionSummaryText.Text = F("OfflinePackSelectionSummary", selectedOptions.Count, selectedFiles, FormatSize(selectedBytes));
            SelectionHintText.Text = selectedOptions.Count > 0
                ? (_isModelPack ? L("OfflinePackModelPackSelectionHint") : F("OfflinePackSelectionHint", FormatSize(_runtimeBytes)))
                : L("OfflinePackNoSelectionHint");
            PrimaryButtonText = F("OfflinePackImportSelectedButton", selectedFiles);
            IsPrimaryButtonEnabled = selectedOptions.Count > 0;
        }
        finally
        {
            _refreshing = false;
        }
    }

    private IReadOnlyList<string> BuildSelectedPaths()
    {
        var selectedFilePaths = _asrOptions.Concat(_translationOptions)
            .Where(option => option.IsAvailable && option.IsSelected)
            .Select(option => option.FilePath)
            .Where(path => !string.IsNullOrEmpty(path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return _info.Files
            .Where(file => OfflinePackService.IsRuntimeFile(file.Path) || selectedFilePaths.Contains(file.Path))
            .Select(file => file.Path)
            .ToArray();
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024 * 1024):0.00} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024d * 1024):0.0} MB";
        if (bytes >= 1024L) return $"{bytes / 1024d:0} KB";
        return $"{bytes} B";
    }

    private static string L(string key) => LocalizationService.Get(key);

    private static string F(string key, params object[] arguments)
        => string.Format(System.Globalization.CultureInfo.CurrentCulture, L(key), arguments);
}

public sealed class OfflinePackModelOption : INotifyPropertyChanged
{
    private readonly Action _onChanged;
    private bool _isSelected;

    public OfflinePackModelOption(
        AsrModelChoice? asrChoice,
        string filePath,
        long bytes,
        string title,
        string description,
        string statusText,
        bool isAvailable,
        Action onChanged)
    {
        AsrChoice = asrChoice;
        FilePath = filePath;
        Bytes = bytes;
        Title = title;
        Description = description;
        StatusText = statusText;
        IsAvailable = isAvailable;
        CanToggle = isAvailable;
        _onChanged = onChanged;
        SizeText = bytes > 0 ? FormatSize(bytes) : string.Empty;
    }

    public AsrModelChoice? AsrChoice { get; }
    public string FilePath { get; }
    public long Bytes { get; }
    public string Title { get; }
    public string Description { get; }
    public string StatusText { get; }
    public string SizeText { get; }
    public bool IsAvailable { get; }
    public bool CanToggle { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
            _onChanged();
        }
    }

    public void SetSelectedSilently(bool selected)
    {
        if (_isSelected == selected) return;
        _isSelected = selected;
        OnPropertyChanged(nameof(IsSelected));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024 * 1024):0.00} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024d * 1024):0.0} MB";
        if (bytes >= 1024L) return $"{bytes / 1024d:0} KB";
        return $"{bytes} B";
    }
}