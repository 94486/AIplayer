namespace AIplayer.Subtitle;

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