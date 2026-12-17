using AIplayer.Diagnostics;
using AIplayer.Playback;
using AIplayer.Settings;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace AIplayer.Views;

/// <summary>Owns native window placement, title-bar styling, theme, and themed chrome icons.</summary>
internal sealed class WindowChromeController
{
    private readonly AppWindow? _appWindow;
    private readonly WindowChromeViewElements _view;
    private readonly Func<PlaybackState> _getPlaybackState;
    private readonly Func<bool> _getMuted;
    private readonly Func<string> _getRepeatIconName;
    private readonly Func<bool> _getRightPanelVisible;
    private readonly Func<bool> _getBottomPanelVisible;
    private readonly Func<bool> _getStatusPanelVisible;

    public WindowChromeController(
        AppWindow? appWindow,
        WindowChromeViewElements view,
        Func<PlaybackState> getPlaybackState,
        Func<bool> getMuted,
        Func<string> getRepeatIconName,
        Func<bool> getRightPanelVisible,
        Func<bool> getBottomPanelVisible,
        Func<bool> getStatusPanelVisible)
    {
        _appWindow = appWindow;
        _view = view;
        _getPlaybackState = getPlaybackState;
        _getMuted = getMuted;
        _getRepeatIconName = getRepeatIconName;
        _getRightPanelVisible = getRightPanelVisible;
        _getBottomPanelVisible = getBottomPanelVisible;
        _getStatusPanelVisible = getStatusPanelVisible;
    }

    public void ApplySavedWindowPlacement(WindowLayoutSettings layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (_appWindow is null || !layout.HasPlacement) return;
        var display = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary);
        var workArea = display.WorkArea;
        var handle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(_appWindow.Id);
        var scale = GetWindowScale(handle);
        var maxWidth = Math.Max(1, workArea.Width - 32);
        var maxHeight = Math.Max(1, workArea.Height - 32);
        // Saved bounds are physical pixels. Enforce a useful minimum in DIPs so a
        // placement captured on a 100% display cannot reopen as a tiny window on a
        // 150-200% laptop panel.
        var minWidth = Math.Min((int)Math.Round(900 * scale), maxWidth);
        var minHeight = Math.Min((int)Math.Round(560 * scale), maxHeight);
        var width = Math.Clamp(layout.Width, minWidth, maxWidth);
        var height = Math.Clamp(layout.Height, minHeight, maxHeight);
        var x = Math.Clamp(layout.X, workArea.X, workArea.X + workArea.Width - width);
        var y = Math.Clamp(layout.Y, workArea.Y, workArea.Y + workArea.Height - height);
        _appWindow.MoveAndResize(new RectInt32(x, y, width, height));
        if (layout.IsMaximized && _appWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
    }

    public void ResizeToAvailableWorkArea(int preferredWidth, int preferredHeight)
    {
        if (_appWindow is null) return;
        var workArea = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        // Preferred sizes are expressed in device-independent pixels. AppWindow
        // works in physical pixels, so scale by the monitor DPI; otherwise a
        // 1280x820 window on a 150-200% display becomes too small for the
        // layout and the panel rows collide.
        var scale = GetWindowScale(Microsoft.UI.Win32Interop.GetWindowFromWindowId(_appWindow.Id));
        var width = (int)Math.Min(Math.Round(preferredWidth * scale), Math.Max(1, workArea.Width - 32));
        var height = (int)Math.Min(Math.Round(preferredHeight * scale), Math.Max(1, workArea.Height - 32));
        _appWindow.Resize(new SizeInt32(width, height));
        _ = AppLog.WriteAsync("info", "window", "WINDOW_SIZE_APPLIED",
            $"preferred={preferredWidth}x{preferredHeight} scale={scale:0.##} workArea={workArea.Width}x{workArea.Height} applied={width}x{height}");
    }

    internal static double GetWindowScale(nint windowHandle)
    {
        try
        {
            var dpi = GetDpiForWindow(windowHandle);
            // Before the first activation WinUI can report no monitor DPI yet; fall
            // back to the system DPI instead of silently treating 200% as 100%.
            if (dpi < 96) dpi = GetDpiForSystem();
            if (dpi >= 96) return dpi / 96.0;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException) { }
        return 1.0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint windowHandle);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    public static void CaptureWindowPlacement(AppWindow window, OverlappedPresenter presenter, WindowLayoutSettings layout)
    {
        layout.IsMaximized = presenter.State == OverlappedPresenterState.Maximized;
        if (presenter.State != OverlappedPresenterState.Restored) return;
        layout.HasPlacement = true;
        layout.X = window.Position.X;
        layout.Y = window.Position.Y;
        layout.Width = window.Size.Width;
        layout.Height = window.Size.Height;
    }

    public void ApplyTheme(AppTheme theme)
    {
        _view.Root.RequestedTheme = theme switch
        {
            AppTheme.Light => ElementTheme.Light,
            AppTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        ApplyTitleBarTheme(_view.Root.ActualTheme);
        UpdateIcons();
    }

    public SvgImageSource PlaybackIconSource(string name) => new()
    {
        UriSource = new Uri($"ms-appx:///Assets/Playback/{name}{(_view.Root.ActualTheme == ElementTheme.Dark ? "-dark" : string.Empty)}.svg")
    };

    public void UpdateIcons()
    {
        UpdatePlaybackIcon(_view.BeginningIcon, "beginning");
        UpdatePlaybackIcon(_view.PreviousIcon, "previous");
        UpdatePlaybackIcon(_view.SeekBackIcon, "seek-back");
        UpdatePlaybackIcon(_view.PlayPauseIcon, _getPlaybackState() == PlaybackState.Playing ? "pause" : "play");
        UpdatePlaybackIcon(_view.StopIcon, "stop");
        UpdatePlaybackIcon(_view.SeekForwardIcon, "seek-forward");
        UpdatePlaybackIcon(_view.NextIcon, "next");
        UpdatePlaybackIcon(_view.MuteIcon, _getMuted() ? "mute" : "volume");
        UpdatePlaybackIcon(_view.RepeatIcon, _getRepeatIconName());
        UpdatePanelToggleIcons();
    }

    public void UpdatePanelToggleIcons()
    {
        UpdatePanelToggleIcon(_view.BottomPanelToggleIcon, "bottom-panel", _getBottomPanelVisible());
        UpdatePanelToggleIcon(_view.StatusPanelToggleIcon, "status-panel", _getStatusPanelVisible());
        UpdatePanelToggleIcon(_view.RightPanelToggleIcon, "right-panel", _getRightPanelVisible());
    }

    public void ActualThemeChanged(ElementTheme theme)
    {
        ApplyTitleBarTheme(theme);
        UpdateIcons();
    }

    public void UpdateTitleBarDragRegion()
    {
        if (_appWindow?.TitleBar is not { } titleBar) return;
        var scale = _view.Root.XamlRoot?.RasterizationScale ?? 1.0;
        var left = 0.0;
        var top = 0.0;
        var right = 0.0;
        if (_appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized })
        {
            var border = 8 * scale;
            left = border;
            top = border;
            right = border;
        }
        var width = _view.TitleBarArea.ActualWidth * scale;
        var height = _view.TitleBarArea.ActualHeight * scale;
        var dragWidth = Math.Max(0, width - left - right - titleBar.RightInset);
        var dragHeight = Math.Max(0, height - top);
        titleBar.SetDragRectangles([new RectInt32((int)left, (int)top, (int)dragWidth, (int)dragHeight)]);
    }

    private SvgImageSource PanelToggleIconSource(string name, bool isOpen) => new()
    {
        UriSource = new Uri($"ms-appx:///Assets/Panels/{name}{(isOpen ? string.Empty : "-closed")}{(_view.Root.ActualTheme == ElementTheme.Dark ? "-dark" : string.Empty)}.svg")
    };

    private void UpdatePlaybackIcon(Image image, string name)
    {
        var source = PlaybackIconSource(name);
        SetIconSourceIfChanged(image, source);
    }

    private void UpdatePanelToggleIcon(Image image, string name, bool isOpen)
    {
        var source = PanelToggleIconSource(name, isOpen);
        SetIconSourceIfChanged(image, source);
    }

    private static void SetIconSourceIfChanged(Image image, SvgImageSource source)
    {
        if (image.Source is SvgImageSource current && current.UriSource == source.UriSource) return;
        image.Source = source;
    }

    private void ApplyTitleBarTheme(ElementTheme theme)
    {
        if (_appWindow?.TitleBar is not { } titleBar) return;
        var dark = theme == ElementTheme.Dark;
        // Mirrors TitleBarBrush and text tones in App.xaml so the custom title
        // bar blends into the redesigned header instead of showing a gray band.
        var background = dark ? Windows.UI.Color.FromArgb(255, 16, 20, 29) : Windows.UI.Color.FromArgb(255, 251, 252, 254);
        var foreground = dark ? Windows.UI.Color.FromArgb(255, 244, 246, 255) : Windows.UI.Color.FromArgb(255, 20, 24, 38);
        var inactiveForeground = dark ? Windows.UI.Color.FromArgb(255, 143, 152, 176) : Windows.UI.Color.FromArgb(255, 127, 134, 155);
        var hover = dark ? Windows.UI.Color.FromArgb(255, 30, 37, 53) : Windows.UI.Color.FromArgb(255, 238, 241, 248);
        var pressed = dark ? Windows.UI.Color.FromArgb(255, 40, 49, 73) : Windows.UI.Color.FromArgb(255, 227, 231, 242);
        _view.TitleBarArea.Background = new SolidColorBrush(background);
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
}

internal sealed record WindowChromeViewElements(
    FrameworkElement Root,
    Grid TitleBarArea,
    Image BeginningIcon,
    Image PreviousIcon,
    Image SeekBackIcon,
    Image PlayPauseIcon,
    Image StopIcon,
    Image SeekForwardIcon,
    Image NextIcon,
    Image MuteIcon,
    Image RepeatIcon,
    Image BottomPanelToggleIcon,
    Image StatusPanelToggleIcon,
    Image RightPanelToggleIcon);
