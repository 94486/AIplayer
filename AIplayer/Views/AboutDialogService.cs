using AIplayer.Diagnostics;
using AIplayer.Localization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AIplayer.Views;

/// <summary>
/// Product identity and attribution dialog. AIplayer is derived from the
/// open-source AIMediaWorker project; both credits stay visible here.
/// </summary>
internal sealed class AboutDialogService
{
    private readonly WindowDialogService _dialogs;

    public AboutDialogService(WindowDialogService dialogs) => _dialogs = dialogs;

    public async Task ShowAsync()
    {
        try
        {
            var root = new StackPanel { Spacing = 14, Width = 480 };

            // Brand header with icon badge.
            var header = new Grid { ColumnSpacing = 16 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var badge = new Border
            {
                Width = 72,
                Height = 72,
                CornerRadius = new CornerRadius(20),
                Background = Brush("BrandAccentSoftBrush", Windows.UI.Color.FromArgb(22, 91, 91, 240), Windows.UI.Color.FromArgb(41, 124, 134, 255)),
                Child = new Image
                {
                    Source = new BitmapImage(new Uri("ms-appx:///Assets/app.png")),
                    Width = 52,
                    Height = 52
                }
            };
            header.Children.Add(badge);
            var nameVersion = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
            nameVersion.Children.Add(new TextBlock { Text = "AIplayer", FontSize = 24, FontWeight = FontWeights.SemiBold });
            nameVersion.Children.Add(new TextBlock { Text = Format("AboutVersion", GetAppVersion()), Opacity = 0.72, FontSize = 12 });
            nameVersion.Children.Add(new TextBlock { Text = L("AboutTagline"), Opacity = 0.86, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(nameVersion, 1);
            header.Children.Add(nameVersion);
            root.Children.Add(header);

            // Attribution card: author + upstream project.
            var creditCard = new Border
            {
                Padding = new Thickness(14, 12, 14, 12),
                CornerRadius = new CornerRadius(12),
                Background = Brush("RightPanelSubtleFillBrush", Windows.UI.Color.FromArgb(255, 243, 245, 251), Windows.UI.Color.FromArgb(255, 27, 33, 48)),
                BorderBrush = Brush("CardStrokeBrush", Windows.UI.Color.FromArgb(20, 11, 18, 38), Windows.UI.Color.FromArgb(31, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = L("AboutAuthor"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = L("AboutUpstream"), Opacity = 0.76, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = L("AboutTechStack"), Opacity = 0.64, FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            root.Children.Add(creditCard);

            // VoxNexus-MT model license card: the VoxNexus MT Community License 1.0
            // requires "Powered by VoxNexus" attribution for commercial use and passing
            // on the license, NOTICE and Gemma Terms with every copy of the model.
            var voxNexusCard = new Border
            {
                Padding = new Thickness(14, 12, 14, 12),
                CornerRadius = new CornerRadius(12),
                Background = Brush("RightPanelSubtleFillBrush", Windows.UI.Color.FromArgb(255, 243, 245, 251), Windows.UI.Color.FromArgb(255, 27, 33, 48)),
                BorderBrush = Brush("CardStrokeBrush", Windows.UI.Color.FromArgb(20, 11, 18, 38), Windows.UI.Color.FromArgb(31, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Spacing = 6,
                    Children =
                    {
                        new TextBlock { Text = L("AboutVoxNexusTitle"), FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = L("AboutVoxNexusAttribution"), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Opacity = 0.9, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = L("AboutVoxNexusSummary"), Opacity = 0.72, FontSize = 11.5, TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            root.Children.Add(voxNexusCard);

            var voxNexusRequirements = new Expander
            {
                Header = L("AboutVoxNexusRequirements"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = L("AboutVoxNexusTerms"),
                            TextWrapping = TextWrapping.Wrap,
                            FontSize = 11.5,
                            Opacity = 0.82
                        },
                        new TextBlock
                        {
                            Text = L("AboutVoxNexusGemmaNotice"),
                            TextWrapping = TextWrapping.Wrap,
                            FontFamily = new FontFamily("Consolas"),
                            FontSize = 11,
                            Opacity = 0.82
                        }
                    }
                }
            };
            root.Children.Add(voxNexusRequirements);

            root.Children.Add(new TextBlock
            {
                Text = L("AboutLicense"),
                Opacity = 0.68,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap
            });

            var licenses = new Expander
            {
                Header = L("AboutThirdPartyLicenses"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new ScrollViewer
                {
                    MaxHeight = 200,
                    Content = new TextBlock
                    {
                        Text = ThirdPartyLicensesText,
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = new FontFamily("Consolas"),
                        FontSize = 11.5,
                        Opacity = 0.82
                    }
                }
            };
            root.Children.Add(licenses);

            await _dialogs.ShowAsync(new ContentDialog
            {
                Title = L("AboutTitle"),
                Content = root,
                CloseButtonText = L("CloseButton")
            });
        }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "about", "ABOUT_DIALOG_ERROR", exception.Message, exception);
        }
    }

    private static Brush Brush(string key, Windows.UI.Color light, Windows.UI.Color dark)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush) return brush;
        var isLight = Application.Current.RequestedTheme == ApplicationTheme.Light;
        return new SolidColorBrush(isLight ? light : dark);
    }

    private static string GetAppVersion()
    {
        try
        {
            var version = Windows.ApplicationModel.Package.Current.Id.Version;
            return $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}";
        }
        catch
        {
            return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "2.0.0.0";
        }
    }

    private static string L(string key) => LocalizationService.Get(key);
    private static string Format(string key, params object[] arguments) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, L(key), arguments);

    private const string ThirdPartyLicensesText =
        "AIplayer — GNU General Public License v2.0 or later\n" +
        "Derived from AIMediaWorker (Copyright (C) 2026 kirinonakar)\n\n" +
        "VoxNexus-MT 0.6B — VoxNexus MT Community License 1.0 + Gemma Terms of Use\n" +
        "Powered by VoxNexus · https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF\n" +
        "Gemma is provided under and subject to the Gemma Terms of Use found at gemma.ai/resources/terms.\n" +
        "License texts: licenses/VoxNexus-MT/ (LICENSE, NOTICE, GEMMA_TERMS)\n\n" +
        "CrispASR native runtime — MIT License (ggml authors)\nhttps://github.com/CrispStrobe/CrispASR\n\n" +
        "Qwen3-ASR 1.7B / 0.6B, Qwen3-ForcedAligner 0.6B — Apache License 2.0\nhttps://huggingface.co/cstr/qwen3-asr-1.7b-GGUF\n\n" +
        "Parakeet TDT 0.6B v3 — CC-BY-4.0 (NVIDIA)\nhttps://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF\n\n" +
        "libmpv / mpv — GPLv2+ or LGPLv2.1+ (build-dependent)\nhttps://github.com/mpv-player/mpv\n\n" +
        "FFmpeg 2024-04-04-git-478d97f303 full_build (Gyan.dev) — GPLv3\nhttps://ffmpeg.org\n\n" +
        "NAudio 3.3.0 — MIT License\nhttps://github.com/naudio/NAudio\n\n" +
        "TagLibSharp 2.3.0 — LGPL-2.1-only\nhttps://github.com/mono/taglib-sharp\n\n" +
        "Microsoft.WindowsAppSDK / WinUI 3 — Microsoft Software License Terms\n" +
        "System.Security.Cryptography.ProtectedData — MIT License\n\n" +
        "Full license texts: licenses/ folder in the portable package";
}
