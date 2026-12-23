using System.Globalization;

namespace AIplayer.Subtitle;

public static class SubtitleTime
{
    public static long FromTimeSpan(TimeSpan value) => checked(value.Ticks / 10);
    public static TimeSpan ToTimeSpan(long microseconds) => TimeSpan.FromTicks(checked(microseconds * 10));

    public static long Parse(string value)
    {
        var text = value.Trim().Replace(',', '.');
        var parts = text.Split(':');
        if (parts.Length is < 2 or > 3) throw new FormatException($"Invalid subtitle timestamp: {value}");
        var hours = parts.Length == 3 ? int.Parse(parts[0], CultureInfo.InvariantCulture) : 0;
        var minutes = int.Parse(parts[^2], CultureInfo.InvariantCulture);
        var seconds = decimal.Parse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        if (minutes is < 0 or > 59 || seconds is < 0 or >= 60 || hours < 0) throw new FormatException($"Invalid subtitle timestamp: {value}");
        return checked((long)((hours * 3600m + minutes * 60m + seconds) * 1_000_000m));
    }

    /// <summary>Compact editable timecode: mm:ss.fff, or hh:mm:ss.fff once the value reaches an hour.</summary>
    public static string FormatCompact(long microseconds)
    {
        var ts = ToTimeSpan(Math.Max(0, microseconds));
        return ts.TotalHours >= 1
            ? $"{(long)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}";
    }

    /// <summary>Short duration label for cue cards, e.g. 2.65s or 1:23.4.</summary>
    public static string FormatDurationCompact(long microseconds)
    {
        var ts = ToTimeSpan(Math.Max(0, microseconds));
        return ts.TotalMinutes >= 1
            ? $"{(int)ts.TotalMinutes}:{ts.Seconds:00}.{ts.Milliseconds / 100}"
            : $"{ts.TotalSeconds:0.00}s";
    }

    /// <summary>
    /// Parses the formats people type while editing: mm:ss.fff, hh:mm:ss.fff, or plain seconds.
    /// </summary>
    public static bool TryParseFlexible(string? value, out long microseconds)
    {
        microseconds = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim().Replace('：', ':');
        try
        {
            if (text.Contains(':'))
            {
                microseconds = ParseColonFlexible(text);
                return true;
            }

            if (!decimal.TryParse(text.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) || seconds < 0)
                return false;
            microseconds = checked((long)Math.Round(seconds * 1_000_000m, MidpointRounding.AwayFromZero));
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException)
        {
            microseconds = 0;
            return false;
        }
    }

    private static long ParseColonFlexible(string text)
    {
        var parts = text.Replace(',', '.').Split(':');
        if (parts.Length is < 2 or > 3) throw new FormatException($"Invalid subtitle timestamp: {text}");
        long hours = 0;
        int minutes;
        if (parts.Length == 3)
        {
            if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours) || hours < 0) throw new FormatException();
            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes is < 0 or > 59) throw new FormatException();
        }
        else if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes < 0)
        {
            throw new FormatException();
        }
        if (!decimal.TryParse(parts[^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) || seconds < 0 || seconds >= 60)
            throw new FormatException();
        var totalSeconds = hours * 3600m + minutes * 60m + seconds;
        return checked((long)Math.Round(totalSeconds * 1_000_000m, MidpointRounding.AwayFromZero));
    }

    public static string FormatSrt(long microseconds)
    {
        var ts = ToTimeSpan(Math.Max(0, microseconds));
        return $"{(long)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00},{ts.Milliseconds:000}";
    }

    public static string FormatVtt(long microseconds) => FormatSrt(microseconds).Replace(',', '.');

    public static string FormatAss(long microseconds)
    {
        var ts = ToTimeSpan(Math.Max(0, microseconds));
        return $"{(long)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }
}
