namespace AIplayer.Subtitle;

/// <summary>Half-open media time range expressed in microseconds.</summary>
public readonly record struct SubtitleTimeRange(long StartMicroseconds, long EndMicroseconds)
{
    public long DurationMicroseconds => EndMicroseconds - StartMicroseconds;
}

/// <summary>
/// Tracks media ranges that already have generated subtitles so a seek only
/// restarts transcription where captions are actually missing. Positions are
/// expressed in microseconds and ranges are treated as [Start, End).
/// </summary>
public sealed class SubtitleCoverageMap
{
    private readonly List<Range> _ranges = [];

    public void Clear() => _ranges.Clear();

    public bool IsCovered(long positionMicroseconds)
    {
        var position = Math.Max(0, positionMicroseconds);
        foreach (var range in _ranges)
        {
            if (position < range.Start) break;
            if (position < range.End) return true;
        }
        return false;
    }

    public bool IsRangeCovered(long startMicroseconds, long endMicroseconds)
    {
        var cursor = Math.Max(0, startMicroseconds);
        var end = Math.Max(cursor, endMicroseconds);
        if (end == cursor) return true;
        foreach (var range in _ranges)
        {
            if (range.End <= cursor) continue;
            if (range.Start > cursor) return false;
            cursor = Math.Max(cursor, range.End);
            if (cursor >= end) return true;
        }
        return false;
    }

    /// <summary>
    /// Returns merged covered ranges clipped to the media duration. Optional subtitle cues
    /// count as coverage too, so manually supplied or previously generated captions never
    /// leave a false hole that would be transcribed again.
    /// </summary>
    public IReadOnlyList<SubtitleTimeRange> GetCoveredRanges(long durationMicroseconds, IEnumerable<SubtitleCue>? cues = null)
    {
        var raw = BuildRangeList(durationMicroseconds, cues);
        return Merge(raw);
    }

    /// <summary>Returns the uncovered gaps inside [0, duration) in chronological order.</summary>
    public IReadOnlyList<SubtitleTimeRange> GetMissingRanges(long durationMicroseconds, IEnumerable<SubtitleCue>? cues = null)
    {
        var duration = Math.Max(0, durationMicroseconds);
        if (duration == 0) return [];
        var covered = Merge(BuildRangeList(duration, cues));
        var missing = new List<SubtitleTimeRange>();
        var cursor = 0L;
        foreach (var range in covered)
        {
            if (range.StartMicroseconds > cursor)
                missing.Add(new SubtitleTimeRange(cursor, range.StartMicroseconds));
            cursor = Math.Max(cursor, range.EndMicroseconds);
            if (cursor >= duration) break;
        }
        if (cursor < duration) missing.Add(new SubtitleTimeRange(cursor, duration));
        return missing;
    }

    public bool CoversAll(long durationMicroseconds, IEnumerable<SubtitleCue>? cues = null)
    {
        var duration = Math.Max(0, durationMicroseconds);
        return duration > 0 && GetMissingRanges(duration, cues).Count == 0;
    }

    public long GetCoveredMicroseconds(long durationMicroseconds, IEnumerable<SubtitleCue>? cues = null)
    {
        long total = 0;
        foreach (var range in GetCoveredRanges(durationMicroseconds, cues)) total += range.DurationMicroseconds;
        return total;
    }

    /// <summary>
    /// Records a completed generation run. A null end means the run reached the
    /// end of the decoded media, which I/O-wise covers every later position.
    /// </summary>
    public void Add(long startMicroseconds, long? endMicroseconds)
    {
        var start = Math.Max(0, startMicroseconds);
        var end = endMicroseconds.HasValue ? Math.Max(start, endMicroseconds.Value) : long.MaxValue;
        if (end <= start) return;
        _ranges.Add(new Range(start, end));
        Normalize();
    }

    private List<Range> BuildRangeList(long durationMicroseconds, IEnumerable<SubtitleCue>? cues)
    {
        var duration = Math.Max(0, durationMicroseconds);
        var list = new List<Range>();
        if (duration == 0) return list;
        foreach (var range in _ranges)
        {
            var start = Math.Max(0, range.Start);
            var end = Math.Min(duration, range.End);
            if (end > start) list.Add(new Range(start, end));
        }
        if (cues is not null)
        {
            foreach (var cue in cues)
            {
                if (cue is null) continue;
                var start = Math.Max(0, cue.StartMicroseconds);
                var end = Math.Min(duration, cue.EndMicroseconds);
                if (end > start) list.Add(new Range(start, end));
            }
        }
        return list;
    }

    private static IReadOnlyList<SubtitleTimeRange> Merge(List<Range> ranges)
    {
        if (ranges.Count == 0) return [];
        ranges.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        var merged = new List<SubtitleTimeRange>(ranges.Count);
        foreach (var range in ranges)
        {
            if (merged.Count == 0)
            {
                merged.Add(new SubtitleTimeRange(range.Start, range.End));
                continue;
            }
            var last = merged[^1];
            if (range.Start <= last.EndMicroseconds)
            {
                merged[^1] = last with { EndMicroseconds = Math.Max(last.EndMicroseconds, range.End) };
                continue;
            }
            merged.Add(new SubtitleTimeRange(range.Start, range.End));
        }
        return merged;
    }

    
    private void Normalize()
    {
        _ranges.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        var merged = new List<Range>(_ranges.Count);
        foreach (var range in _ranges)
        {
            if (merged.Count == 0)
            {
                merged.Add(range);
                continue;
            }
            var last = merged[^1];
            if (range.Start <= last.End)
            {
                merged[^1] = new Range(last.Start, Math.Max(last.End, range.End));
                continue;
            }
            merged.Add(range);
        }
        _ranges.Clear();
        _ranges.AddRange(merged);
    }

    private readonly record struct Range(long Start, long End);
}