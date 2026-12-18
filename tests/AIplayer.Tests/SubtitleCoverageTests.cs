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

    [Fact]
    public void MissingRangesClipCoverageToDuration()
    {
        var map = new SubtitleCoverageMap();
        map.Add(0, 100);
        map.Add(300, null);

        var missing = map.GetMissingRanges(500);

        Assert.Equal([new SubtitleTimeRange(100, 300)], missing);
        Assert.Equal(300, map.GetCoveredMicroseconds(500));
        Assert.False(map.CoversAll(500));
    }

    [Fact]
    public void MissingRangesAreReturnedChronologicallyForSeveralGaps()
    {
        var map = new SubtitleCoverageMap();
        map.Add(200, 300);
        map.Add(500, 600);

        var missing = map.GetMissingRanges(700);

        Assert.Equal([
            new SubtitleTimeRange(0, 200),
            new SubtitleTimeRange(300, 500),
            new SubtitleTimeRange(600, 700)
        ], missing);
    }

    [Fact]
    public void ExistingCuesCountAsCoverageSoManualOrGeneratedCaptionsLeaveNoFalseHole()
    {
        var map = new SubtitleCoverageMap();
        map.Add(0, 100);
        map.Add(300, null);
        var cue = new SubtitleCue { StartMicroseconds = 100, EndMicroseconds = 300, Text = "bridge" };

        Assert.True(map.CoversAll(500, [cue]));
        Assert.Empty(map.GetMissingRanges(500, [cue]));
        Assert.Equal(500, map.GetCoveredMicroseconds(500, [cue]));
    }

    [Fact]
    public void CueOverlapExtendsBeyondCoverageAndStillMerges()
    {
        var map = new SubtitleCoverageMap();
        map.Add(400, 500);
        var cues = new[]
        {
            new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 250, Text = "a" },
            new SubtitleCue { StartMicroseconds = 240, EndMicroseconds = 420, Text = "b" }
        };

        Assert.True(map.CoversAll(500, cues));
        Assert.Empty(map.GetMissingRanges(500, cues));
    }

    [Fact]
    public void SeekInterruptionLeavesGapThatBoundedFillCompletes()
    {
        var map = new SubtitleCoverageMap();
        var duration = TimeSpan.FromSeconds(120).Ticks / 10;
        map.Add(0, TimeSpan.FromSeconds(30).Ticks / 10);
        // The user dragged to 01:00 and that run reached EOF.
        map.Add(TimeSpan.FromSeconds(60).Ticks / 10, null);
        var cues = new[]
        {
            new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 29_000_000, Text = "before seek" },
            new SubtitleCue { StartMicroseconds = 60_000_000, EndMicroseconds = 119_000_000, Text = "after seek" }
        };

        var gap = Assert.Single(map.GetMissingRanges(duration, cues));
        Assert.Equal(TimeSpan.FromSeconds(30).Ticks / 10, gap.StartMicroseconds);
        Assert.Equal(TimeSpan.FromSeconds(60).Ticks / 10, gap.EndMicroseconds);
        Assert.False(map.CoversAll(duration, cues));

        // The automatic bounded fill decodes only the missing [00:30, 01:00) slice.
        map.Add(gap.StartMicroseconds, gap.EndMicroseconds);

        Assert.True(map.CoversAll(duration, cues));
        Assert.Empty(map.GetMissingRanges(duration, cues));
    }

    [Fact]
    public void UnknownZeroDurationIsNeverConsideredComplete()
    {
        var map = new SubtitleCoverageMap();
        map.Add(0, null);

        Assert.False(map.CoversAll(0));
        Assert.Empty(map.GetMissingRanges(0));
    }
}