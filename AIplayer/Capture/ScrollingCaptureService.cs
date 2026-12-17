using System.Runtime.InteropServices;

namespace AIplayer.Capture;

#if WINDOWS
internal sealed record ScrollingCaptureResult(byte[] Pixels, int Width, int Height);

/// <summary>Scrolls a selected window and joins newly exposed rows into one tall capture.</summary>
internal static class ScrollingCaptureService
{
    private const uint WmVScroll = 0x0115;
    private const uint WmMouseWheel = 0x020A;
    private const nuint SbTop = 6;
    private const uint GaRoot = 2;
    private const uint SmtoAbortIfHung = 0x0002;
    private const int WheelDelta = 120;
    private const int ScrollNotchesPerStep = 4;
    private const int MaximumFrames = 180;
    private const int MaximumPixels = 80_000_000;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageTimeout(
        nint windowHandle,
        uint message,
        nuint wParam,
        nint lParam,
        uint flags,
        uint timeoutMilliseconds,
        out nuint result);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint windowHandle, uint flags);

    public static async Task<ScrollingCaptureResult> CaptureAsync(
        nint windowHandle,
        RECT bounds,
        CancellationToken cancellationToken = default)
    {
        if (windowHandle == 0) throw new ArgumentException("A window handle is required.", nameof(windowHandle));
        if (bounds.Width <= 1 || bounds.Height <= 1) throw new ArgumentException("Valid capture bounds are required.", nameof(bounds));

        var centerX = bounds.Left + bounds.Width / 2;
        var centerY = bounds.Top + bounds.Height / 2;
        var recipient = WindowFromPoint(new POINT { X = centerX, Y = centerY });
        if (recipient == 0 || GetAncestor(recipient, GaRoot) != windowHandle) recipient = windowHandle;
        var pointParameter = MakePointParameter(centerX, centerY);

        try
        {
            await ScrollToTopAsync(windowHandle, recipient, pointParameter, cancellationToken).ConfigureAwait(false);
            var previous = await CaptureStableFrameAsync(bounds, cancellationToken).ConfigureAwait(false);
            var segments = new List<byte[]> { previous };
            var totalHeight = bounds.Height;
            var maximumHeight = Math.Max(bounds.Height, Math.Min(60_000, MaximumPixels / bounds.Width));
            var unchangedSteps = 0;

            for (var frame = 1; frame < MaximumFrames && totalHeight < maximumHeight; frame++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SendWheelStep(recipient, pointParameter, -WheelDelta);
                var current = await CaptureStableFrameAsync(bounds, cancellationToken).ConfigureAwait(false);
                if (ScrollingCaptureStitcher.AreEquivalent(previous, current, bounds.Width, bounds.Height))
                {
                    // A browser may drop one synthetic wheel message while compositing. Confirm
                    // the end on a second attempt instead of ending the capture immediately.
                    if (++unchangedSteps >= 2) break;
                    continue;
                }

                unchangedSteps = 0;
                var shift = ScrollingCaptureStitcher.FindVerticalShift(previous, current, bounds.Width, bounds.Height);
                if (shift <= 0) break;
                shift = Math.Min(shift, maximumHeight - totalHeight);
                segments.Add(ScrollingCaptureStitcher.CopyBottomRows(current, bounds.Width, bounds.Height, shift));
                totalHeight += shift;
                previous = current;
            }

            var result = new byte[checked(bounds.Width * totalHeight * 4)];
            var offset = 0;
            foreach (var segment in segments)
            {
                Buffer.BlockCopy(segment, 0, result, offset, segment.Length);
                offset += segment.Length;
            }

            return new ScrollingCaptureResult(result, bounds.Width, totalHeight);
        }
        finally
        {
            // Do not leave the selected browser parked at the bottom after a full-page capture.
            await ScrollToTopAsync(windowHandle, recipient, pointParameter, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task ScrollToTopAsync(
        nint windowHandle,
        nint recipient,
        nint pointParameter,
        CancellationToken cancellationToken)
    {
        SendMessage(windowHandle, WmVScroll, SbTop, 0);
        for (var index = 0; index < 64; index++)
            if (!SendMessage(recipient, WmMouseWheel, MakeWheelParameter(WheelDelta * 8), pointParameter)) break;
        await Task.Delay(250, cancellationToken).ConfigureAwait(false);
    }

    private static void SendWheelStep(nint recipient, nint pointParameter, int delta)
    {
        for (var notch = 0; notch < ScrollNotchesPerStep; notch++)
            if (!SendMessage(recipient, WmMouseWheel, MakeWheelParameter(delta), pointParameter)) break;
    }

    private static async Task<byte[]> CaptureStableFrameAsync(RECT bounds, CancellationToken cancellationToken)
    {
        var latest = Capture(bounds);
        for (var attempt = 0; attempt < 6; attempt++)
        {
            await Task.Delay(70, cancellationToken).ConfigureAwait(false);
            var next = Capture(bounds);
            if (ScrollingCaptureStitcher.AreEquivalent(latest, next, bounds.Width, bounds.Height)) return next;
            latest = next;
        }

        return latest;
    }

    private static byte[] Capture(RECT bounds) => ScreenCaptureInterop.CaptureRegion(bounds)
        ?? throw new InvalidOperationException("The selected window could not be captured while scrolling.");

    private static bool SendMessage(nint windowHandle, uint message, nuint wParam, nint lParam)
        => SendMessageTimeout(windowHandle, message, wParam, lParam, SmtoAbortIfHung, 100, out _) != 0;

    private static nuint MakeWheelParameter(int delta) => unchecked((nuint)(delta << 16));

    private static nint MakePointParameter(int x, int y) =>
        unchecked((nint)(((y & 0xffff) << 16) | (x & 0xffff)));
}
#endif
