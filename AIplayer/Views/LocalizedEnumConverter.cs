using AIplayer.Asr;
using AIplayer.Localization;
using AIplayer.Playback;
using AIplayer.Settings;
using Microsoft.UI.Xaml.Data;

namespace AIplayer.Views;

/// <summary>Maps enum values (and caption position strings) to localized option labels.</summary>
public sealed class LocalizedEnumConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language) => value switch
    {
        AppTheme.System => L("SettingsOptionThemeSystem"),
        AppTheme.Light => L("SettingsOptionThemeLight"),
        AppTheme.Dark => L("SettingsOptionThemeDark"),
        HardwareDecoder.Auto => L("SettingsOptionDecoderAuto"),
        HardwareDecoder.D3D11VA => L("SettingsOptionDecoderD3D11VA"),
        HardwareDecoder.Nvdec => L("SettingsOptionDecoderNvdec"),
        HardwareDecoder.Off => L("SettingsOptionDecoderOff"),
        HdrOutputMode.Off or RtxVideoSuperResolutionMode.Off => L("SettingsOptionOff"),
        HdrOutputMode.Auto or RtxVideoSuperResolutionMode.Auto => L("SettingsOptionAuto"),
        HdrOutputMode.On or RtxVideoSuperResolutionMode.On => L("SettingsOptionOn"),
        AsrDevice.Auto or VoxNexusAcceleration.Auto or AsrPrecision.Auto => L("SettingsOptionAuto"),
        AsrAlignerDevice.Auto => L("SettingsOptionFollowAsr"),
        AsrDevice.Cpu or VoxNexusAcceleration.Cpu or AsrAlignerDevice.Cpu => "CPU",
        AsrDevice.Cuda or AsrAlignerDevice.Cuda => "CUDA",
        VoxNexusAcceleration.Gpu => L("SettingsOptionGpu"),
        AsrPrecision.Float32 => "FP32",
        AsrPrecision.Float16 => "FP16",
        AsrPrecision.BFloat16 => "BF16",
        AsrPrecision.Int8 => "INT8",
        ThinkingLevel.Default => L("SettingsOptionThinkingDefault"),
        ThinkingLevel.Off => L("SettingsOptionThinkingOff"),
        ThinkingLevel.Low => L("SettingsOptionThinkingLow"),
        ThinkingLevel.Medium => L("SettingsOptionThinkingMedium"),
        ThinkingLevel.High => L("SettingsOptionThinkingHigh"),
        ThinkingLevel.XHigh => L("SettingsOptionThinkingXHigh"),
        ThinkingLevel.Max => L("SettingsOptionThinkingMax"),
        "Top" => L("SettingsOptionPositionTop"),
        "Center" => L("SettingsOptionPositionCenter"),
        "Bottom" => L("SettingsOptionPositionBottom"),
        _ => value?.ToString() ?? string.Empty
    };

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();

    private static string L(string key) => LocalizationService.Get(key);
}