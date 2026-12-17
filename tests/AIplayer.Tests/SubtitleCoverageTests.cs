using AIplayer.Subtitle;

namespace AIplayer.Tests;

public sealed class SubtitleCoverageTests
{
    [Fact]
    public void EmptyMapReportsNothingCovered()
    {
        var map = new SubtitleCoverageMap();

        Assert.False(map.IsCovered(0));
        Assert.False(map.IsCovered(TimeSpan.FromMinutes(5).Ticks / 10));
        Assert.False(map.IsRangeCovered(0, 1));
    }

    [Fact]
    public void RunReachingEndCoversLaterPositionsButNotEarlierGaps()
    {
        var map = new SubtitleCoverageMap();
        var seekStart = TimeSpan.FromMinutes(10).Ticks / 10;

        map.Add(seekStart, null);

        // Regression for the seek bug: the first run started at 10:00 and reached
        // EOF; seeking back to 05:00 must still be treated as uncovered.
        Assert.False(map.IsCovered(TimeSpan.FromMinutes(5).Ticks / 10));
        Assert.False(map.IsCovered(seekStart - 1));
        Assert.True(map.IsCovered(seekStart));
        Assert.True(map.IsCovered(TimeSpan.FromHours(2).Ticks / 10));
    }

    [Fact]
    public void PartialSegmentsAccumulateCoverage()
    {
        var map = new SubtitleCoverageMap();

        map.Add(0, TimeSpan.FromSeconds(5).Ticks / 10);
        map.Add(0, TimeSpan.FromSeconds(5.5).Ticks / 10);

        Assert.True(map.IsCovered(0));
        Assert.True(map.IsCovered(TimeSpan.FromSeconds(5.4).Ticks / 10));
        Assert.False(map.IsCovered(TimeSpan.FromSeconds(6).Ticks / 10));
    }

    [Fact]
    public void OverlappingAndAdjacentRangesMerge()
    {
        var map = new SubtitleCoverageMap();
        var minute = TimeSpan.FromMinutes(1).Ticks / 10;

        map.Add(minute * 4, minute * 6);
        map.Add(0, minute * 4);
        map.Add(minute * 5, minute * 8);

        Assert.True(map.IsCovered(0));
        Assert.True(map.IsCovered(minute * 3 + minute / 2));
        Assert.True(map.IsCovered(minute * 7 + minute / 2));
        Assert.False(map.IsCovered(minute * 8));
        Assert.True(map.IsRangeCovered(minute, minute * 7));
        Assert.False(map.IsRangeCovered(minute, minute * 9));
    }

    [Fact]
    public void ZeroLengthRangeIsIgnored()
    {
        var map = new SubtitleCoverageMap();

        map.Add(100, 100);
        map.Add(200, 100);

        Assert.False(map.IsCovered(100));
        Assert.False(map.IsCovered(150));
    }

    [Fact]
    public void ClearResetsCoverageForNextMedia()
    {
        var map = new SubtitleCoverageMap();
        map.Add(0, null);

        map.Clear();

        Assert.False(map.IsCovered(0));
    }
}