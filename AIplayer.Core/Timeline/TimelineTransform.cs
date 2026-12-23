namespace AIplayer.Timeline;

public sealed class TimelineTransform
{
    public const double MinimumPixelsPerSecond = 1;
    public const double MaximumPixelsPerSecond = 2_000;
    public const double DefaultPixelsPerSecond = 100;

    public double PixelsPerSecond { get; private set; } = DefaultPixelsPerSecond;
    public long ViewStartMicroseconds { get; private set; }

    /// <summary>Scale shown in the UI relative to the default 100 px/s editing zoom.</summary>
    public double ZoomPercent => PixelsPerSecond / DefaultPixelsPerSecond * 100;

    public void Reset()
    {
        PixelsPerSecond = DefaultPixelsPerSecond;
        ViewStartMicroseconds = 0;
    }

    /// <summary>Maps pixels-per-second to a 0..1 slider fraction on a logarithmic scale.</summary>
    public static double PixelsPerSecondToZoomFraction(double pixelsPerSecond)
    {
        if (!double.IsFinite(pixelsPerSecond) || pixelsPerSecond <= 0) return 0;
        var clamped = Math.Clamp(pixelsPerSecond, MinimumPixelsPerSecond, MaximumPixelsPerSecond);
        return Math.Log(clamped / MinimumPixelsPerSecond) / Math.Log(MaximumPixelsPerSecond / MinimumPixelsPerSecond);
    }

    /// <summary>Maps a 0..1 slider fraction back to pixels-per-second on a logarithmic scale.</summary>
    public static double ZoomFractionToPixelsPerSecond(double zoomFraction)
    {
        if (!double.IsFinite(zoomFraction)) return DefaultPixelsPerSecond;
        var clamped = Math.Clamp(zoomFraction, 0d, 1d);
        return MinimumPixelsPerSecond * Math.Pow(MaximumPixelsPerSecond / MinimumPixelsPerSecond, clamped);
    }

    public double TimeToX(long microseconds) => ((microseconds - ViewStartMicroseconds) / 1_000_000d) * PixelsPerSecond;
    public long XToTime(double x) => Math.Max(0, ViewStartMicroseconds + checked((long)Math.Round(x / PixelsPerSecond * 1_000_000d)));

    public void PanTo(long startMicroseconds) => ViewStartMicroseconds = Math.Max(0, startMicroseconds);

    public bool EnsureVisible(long microseconds, double viewportWidth, double edgeMarginFraction = 0.1)
    {
        if (microseconds < 0) throw new ArgumentOutOfRangeException(nameof(microseconds));
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        if (!double.IsFinite(edgeMarginFraction) || edgeMarginFraction < 0 || edgeMarginFraction >= 0.5) throw new ArgumentOutOfRangeException(nameof(edgeMarginFraction));

        var visible = VisibleRange(viewportWidth);
        var span = Math.Max(1, visible.End - visible.Start);
        var margin = checked((long)Math.Round(span * edgeMarginFraction));
        if (microseconds >= visible.Start + margin && microseconds <= visible.End - margin) return false;

        var nextStart = Math.Max(0, microseconds - span / 2);
        if (nextStart == ViewStartMicroseconds) return false;
        ViewStartMicroseconds = nextStart;
        return true;
    }

    public bool EnsureRangeVisible(long startMicroseconds, long endMicroseconds, double viewportWidth, double marginFraction = 0.06)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        if (!double.IsFinite(marginFraction) || marginFraction < 0 || marginFraction >= 0.5) throw new ArgumentOutOfRangeException(nameof(marginFraction));

        var start = Math.Max(0, Math.Min(startMicroseconds, endMicroseconds));
        var end = Math.Max(start, Math.Max(startMicroseconds, endMicroseconds));
        var visible = VisibleRange(viewportWidth);
        var span = Math.Max(1, visible.End - visible.Start);
        if (end - start > span)
        {
            var nextStart = Math.Max(0, start - (long)Math.Round(span * marginFraction));
            if (nextStart == ViewStartMicroseconds) return false;
            ViewStartMicroseconds = nextStart;
            return true;
        }

        var margin = Math.Max(1, (long)Math.Round(span * marginFraction));
        if (start >= visible.Start + margin && end <= visible.End - margin) return false;
        var center = start + (end - start) / 2;
        var centeredStart = Math.Max(0, center - span / 2);
        if (centeredStart == ViewStartMicroseconds) return false;
        ViewStartMicroseconds = centeredStart;
        return true;
    }

    public void FitToRange(long startMicroseconds, long endMicroseconds, double viewportWidth, double paddingFraction = 0.03)
    {
        if (!double.IsFinite(viewportWidth) || viewportWidth <= 0) throw new ArgumentOutOfRangeException(nameof(viewportWidth));
        if (!double.IsFinite(paddingFraction) || paddingFraction < 0 || paddingFraction >= 0.4) throw new ArgumentOutOfRangeException(nameof(paddingFraction));

        var start = Math.Max(0, Math.Min(startMicroseconds, endMicroseconds));
        var end = Math.Max(start + 1_000_000, Math.Max(startMicroseconds, endMicroseconds));
        var spanSeconds = (end - start) / 1_000_000d;
        var usableWidth = viewportWidth * (1 - paddingFraction * 2);
        PixelsPerSecond = Math.Clamp(usableWidth / spanSeconds, MinimumPixelsPerSecond, 400);
        var paddingMicroseconds = (long)Math.Round(viewportWidth * paddingFraction / PixelsPerSecond * 1_000_000d);
        ViewStartMicroseconds = Math.Max(0, start - paddingMicroseconds);
    }

    public void ZoomAt(double factor, double anchorX)
    {
        if (!double.IsFinite(factor) || factor <= 0) throw new ArgumentOutOfRangeException(nameof(factor));
        SetPixelsPerSecond(PixelsPerSecond * factor, anchorX);
    }

    public void SetPixelsPerSecond(double pixelsPerSecond, double anchorX)
    {
        if (!double.IsFinite(pixelsPerSecond) || pixelsPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(pixelsPerSecond));
        var anchorTime = XToTime(anchorX);
        PixelsPerSecond = Math.Clamp(pixelsPerSecond, MinimumPixelsPerSecond, MaximumPixelsPerSecond);
        ViewStartMicroseconds = Math.Max(0, anchorTime - checked((long)Math.Round(anchorX / PixelsPerSecond * 1_000_000d)));
    }

    public (long Start, long End) VisibleRange(double width) => (ViewStartMicroseconds, XToTime(Math.Max(0, width)));
}
