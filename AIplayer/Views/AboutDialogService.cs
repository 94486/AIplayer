using AIplayer.Diagnostics;
using AIplayer.Localization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AIplayer.Views;

/// <summary>
/// Product identity and open-source credits dialog. The About page shows the
/// software name, author, repository and license; the Credits page lists every
/// other open-source module used by the app together with its license.
/// </summary>
internal sealed class AboutDialogService
{
    private const string RepositoryUrl = "https://github.com/94486/AIplayer";
    private const string LicenseName = "MITNC-1.0";

    private readonly WindowDialogService _dialogs;

    public AboutDialogService(WindowDialogService dialogs) => _dialogs = dialogs;

    public async Task ShowAsync()
    {
        try
        {
            var aboutTab = CreateTab(L("AboutTabAbout"), active: true);
            var creditsTab = CreateTab(L("AboutThirdPartyLicenses"), active: false);
            var page = new ContentControl
            {
                Content = BuildAboutPage(),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            void SelectTab(bool showAbout)
            {
                aboutTab.Background = TabBackground(showAbout);
                creditsTab.Background = TabBackground(!showAbout);
                aboutTab.FontWeight = showAbout ? FontWeights.SemiBold : FontWeights.Normal;
                creditsTab.FontWeight = showAbout ? FontWeights.Normal : FontWeights.SemiBold;
                page.Content = showAbout ? BuildAboutPage() : BuildCreditsPage();
            }
            aboutTab.Click += (_, _) => SelectTab(true);
            creditsTab.Click += (_, _) => SelectTab(false);

            var tabs = new StackPanel { Spacing = 12, MaxWidth = 480, HorizontalAlignment = HorizontalAlignment.Stretch };
            var tabBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            tabBar.Children.Add(aboutTab);
            tabBar.Children.Add(creditsTab);
            tabs.Children.Add(tabBar);
            tabs.Children.Add(page);

            await _dialogs.ShowAsync(new ContentDialog
            {
                Title = L("AboutTitle"),
                Content = tabs,
                CloseButtonText = L("CloseButton")
            });
        }
        catch (Exception exception)
        {
            await AppLog.WriteAsync("error", "about", "ABOUT_DIALOG_ERROR", exception.Message, exception);
        }
    }

    private static Button CreateTab(string label, bool active) => new()
    {
        Content = label,
        Padding = new Thickness(14, 6, 14, 6),
        MinHeight = 0,
        FontSize = 13,
        FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
        BorderThickness = new Thickness(0),
        CornerRadius = new CornerRadius(8),
        Background = TabBackground(active)
    };

    private static Brush TabBackground(bool active) => active
        ? Brush("BrandAccentSoftBrush", Windows.UI.Color.FromArgb(22, 91, 91, 240), Windows.UI.Color.FromArgb(41, 124, 134, 255))
        : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));

    private static UIElement BuildAboutPage()
    {
        var root = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Stretch };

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
        var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3 };
        identity.Children.Add(new TextBlock { Text = "AIplayer", FontSize = 24, FontWeight = FontWeights.SemiBold });
        identity.Children.Add(new TextBlock { Text = Format("AboutVersion", GetAppVersion()), Opacity = 0.72, FontSize = 12 });
        identity.Children.Add(new TextBlock { Text = L("AboutTagline"), Opacity = 0.86, FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(identity, 1);
        header.Children.Add(identity);
        root.Children.Add(header);

        var info = new StackPanel { Spacing = 8 };
        info.Children.Add(new TextBlock { Text = L("AboutAuthor"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        info.Children.Add(new StackPanel
        {
            Spacing = 8,
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = L("AboutRepository"), Opacity = 0.72, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                new HyperlinkButton
                {
                    Content = RepositoryUrl,
                    NavigateUri = new Uri(RepositoryUrl),
                    FontSize = 12.5,
                    Padding = new Thickness(0),
                    MinHeight = 0
                }
            }
        });
        info.Children.Add(new StackPanel
        {
            Spacing = 8,
            Orientation = Orientation.Horizontal,
            Children =
            {
                new TextBlock { Text = L("AboutLicenseLabel"), Opacity = 0.72, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = LicenseName, FontWeight = FontWeights.SemiBold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center }
            }
        });
        info.Children.Add(new TextBlock { Text = L("AboutLicense"), Opacity = 0.66, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });

        root.Children.Add(new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(12),
            Background = Brush("RightPanelSubtleFillBrush", Windows.UI.Color.FromArgb(255, 243, 245, 251), Windows.UI.Color.FromArgb(255, 27, 33, 48)),
            BorderBrush = Brush("CardStrokeBrush", Windows.UI.Color.FromArgb(20, 11, 18, 38), Windows.UI.Color.FromArgb(31, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = info
        });
        return root;
    }

    private static UIElement BuildCreditsPage()
    {
        var root = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch };

        var list = new StackPanel { Spacing = 8 };
        foreach (var (name, license) in CreditedModules)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var nameBlock = new TextBlock
            {
                Text = name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            var licenseBlock = new TextBlock
            {
                Text = license,
                FontSize = 11.5,
                Opacity = 0.74,
                MaxWidth = 210,
                TextAlignment = TextAlignment.Right,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameBlock, 0);
            Grid.SetColumn(licenseBlock, 1);
            row.Children.Add(nameBlock);
            row.Children.Add(licenseBlock);
            list.Children.Add(row);

            // VoxNexus MT Community License 1.0 requires the "Powered by VoxNexus"
            // attribution; the Gemma Terms require passing on the notice below.
            // Both stay on the credits page only, without expanding full clauses.
            if (name == "VoxNexus-MT 0.6B")
            {
                list.Children.Add(new TextBlock
                {
                    Text = L("AboutVoxNexusAttribution"),
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Opacity = 0.86,
                    TextWrapping = TextWrapping.Wrap
                });
                list.Children.Add(new TextBlock
                {
                    Text = L("AboutVoxNexusGemmaNotice"),
                    FontSize = 10.5,
                    Opacity = 0.62,
                    TextWrapping = TextWrapping.Wrap
                });
            }
        }

        root.Children.Add(new Border
        {
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(12),
            Background = Brush("RightPanelSubtleFillBrush", Windows.UI.Color.FromArgb(255, 243, 245, 251), Windows.UI.Color.FromArgb(255, 27, 33, 48)),
            BorderBrush = Brush("CardStrokeBrush", Windows.UI.Color.FromArgb(20, 11, 18, 38), Windows.UI.Color.FromArgb(31, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = list
        });
        root.Children.Add(new TextBlock
        {
            Text = L("AboutCreditsNote"),
            Opacity = 0.66,
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap
        });
        return root;
    }

    private static readonly (string Name, string License)[] CreditedModules =
    [
        ("AIMediaWorker", "GPL-2.0-or-later"),
        ("CrispASR / ggml", "MIT"),
        ("Cohere Transcribe 2.0", "Apache-2.0"),
        ("Qwen3-ASR 1.7B", "Apache-2.0"),
        ("Parakeet TDT 0.6B v3", "CC-BY-4.0"),
        ("VoxNexus-MT 0.6B", "VoxNexus MT Community License 1.0"),
        ("libmpv / mpv", "GPL-2.0-or-later"),
        ("FFmpeg (Gyan.dev full_build)", "GPL-3.0"),
        ("NAudio", "MIT"),
        ("TagLibSharp", "LGPL-2.1-only"),
        ("Microsoft Windows App SDK / WinUI 3", "Microsoft Software License Terms"),
        ("System.Security.Cryptography.ProtectedData", "MIT")
    ];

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
            return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0";
        }
    }

    private static string L(string key) => LocalizationService.Get(key);
    private static string Format(string key, params object[] arguments) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, L(key), arguments);
}
