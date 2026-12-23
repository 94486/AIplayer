using AIplayer.Timeline;

namespace AIplayer.Tests;

public sealed class TimelineTests
{
    [Fact]
    public void ZoomKeepsAnchorTimeStable()
    {
        var transform = new TimelineTransform();
        transform.PanTo(5_000_000);
        var before = transform.XToTime(400);
        transform.ZoomAt(2, 400);
        Assert.Equal(before, transform.XToTime(400));
    }

    [Fact]
    public void EnsureVisiblePansWhenPlaybackLeavesViewportMargin()
    {
        var transform = new TimelineTransform();

        Assert.True(transform.EnsureVisible(9_500_000, 1_000));
        Assert.Equal(4_500_000, transform.ViewStartMicroseconds);
        Assert.Equal(500, transform.TimeToX(9_500_000), 6);
    }

    [Fact]
    public void ResetReturnsTimelineToTheSameAbsoluteZeroAsPlayback()
    {
        var transform = new TimelineTransform();
        transform.PanTo(18_000_000);
        transform.ZoomAt(2, 300);

        transform.Reset();

        Assert.Equal(0, transform.ViewStartMicroseconds);
        Assert.Equal(100, transform.PixelsPerSecond);
        Assert.Equal(0, transform.XToTime(0));
    }

    [Fact]
    public void FitToRangeScalesAllCuesIntoTheViewport()
    {
        var transform = new TimelineTransform();

        transform.FitToRange(0, 60_000_000, 1_000);

        Assert.True(transform.PixelsPerSecond < 100);
        Assert.Equal(0, transform.ViewStartMicroseconds);
        var x = transform.TimeToX(60_000_000);
        Assert.InRange(x, 850, 1_000);
    }

    [Fact]
    public void ZoomFractionMapsLogarithmicallyAcrossTheSupportedRange()
    {
        Assert.Equal(0, TimelineTransform.PixelsPerSecondToZoomFraction(TimelineTransform.MinimumPixelsPerSecond), 6);
        Assert.Equal(1, TimelineTransform.PixelsPerSecondToZoomFraction(TimelineTransform.MaximumPixelsPerSecond), 6);

        foreach (var pps in new[] { 1d, 12.5, 100, 480, 2_000 })
            Assert.Equal(pps, TimelineTransform.ZoomFractionToPixelsPerSecond(TimelineTransform.PixelsPerSecondToZoomFraction(pps)), 6);

        Assert.Equal(TimelineTransform.MinimumPixelsPerSecond, TimelineTransform.ZoomFractionToPixelsPerSecond(-1), 6);
        Assert.Equal(TimelineTransform.MaximumPixelsPerSecond, TimelineTransform.ZoomFractionToPixelsPerSecond(2), 6);
    }

    [Fact]
    public void SetPixelsPerSecondKeepsAnchorTimeAndReportsZoomPercent()
    {
        var transform = new TimelineTransform();
        transform.PanTo(5_000_000);
        var anchor = transform.XToTime(400);

        transform.SetPixelsPerSecond(250, 400);

        Assert.Equal(250, transform.PixelsPerSecond);
        Assert.Equal(250, transform.ZoomPercent);
        Assert.Equal(anchor, transform.XToTime(400));

        transform.SetPixelsPerSecond(10_000, 400);
        Assert.Equal(TimelineTransform.MaximumPixelsPerSecond, transform.PixelsPerSecond);
        transform.SetPixelsPerSecond(0.01, 400);
        Assert.Equal(TimelineTransform.MinimumPixelsPerSecond, transform.PixelsPerSecond);
    }

    [Fact]
    public void EnsureRangeVisibleCentersSelectionWhenItLeavesTheMargin()
    {
        var transform = new TimelineTransform();

        Assert.True(transform.EnsureRangeVisible(30_000_000, 32_000_000, 1_000));

        Assert.Equal(500, transform.TimeToX(31_000_000), 3);
        Assert.False(transform.EnsureRangeVisible(31_000_000, 32_000_000, 1_000));
    }
}
