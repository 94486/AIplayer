namespace AIplayer.Asr;

/// <summary>
/// Lightweight exponentially weighted moving averages for ASR/translation
/// latency, real-time factor (RTF) and translation throughput. Shared by live
/// caption pacing, the status bar and diagnostics. Adapted from the HYMP
/// player's PerfMetrics (EWMA = 0.75 * previous + 0.25 * sample).
/// </summary>
public static class InferenceMetrics
{
    private static readonly object Gate = new();
    private static double _asrMs;
    private static double _mtMs;
    private static double _asrRtf;
    private static double _mtCharsPerSecond;

    /// <summary>Raised (on the recording thread) after a valid timing sample is applied.</summary>
    public static event Action? Updated;

    public static void RecordAsr(long durationMs) => RecordAsrCore(durationMs, 0);

    /// <summary>Records an ASR decode together with the decoded audio length for RTF.</summary>
    public static void RecordAsr(long durationMs, double audioMs) => RecordAsrCore(durationMs, audioMs);

    public static void RecordMt(long durationMs) => RecordMtCore(durationMs, 0);

    /// <summary>Records a translation and the number of translated characters.</summary>
    public static void RecordMt(long durationMs, int characters) => RecordMtCore(durationMs, characters);

    public static long AsrMs { get { lock (Gate) return (long)Math.Round(_asrMs); } }
    public static long MtMs { get { lock (Gate) return (long)Math.Round(_mtMs); } }

    /// <summary>Decode time divided by audio duration; 0.1 means 10x faster than real time.</summary>
    public static double AsrRtf { get { lock (Gate) return _asrRtf; } }

    /// <summary>Smoothed translation throughput in characters per second; 0 when unknown.</summary>
    public static double MtCharactersPerSecond { get { lock (Gate) return _mtCharsPerSecond; } }

    public static (long AsrMs, long MtMs) Snapshot()
    {
        lock (Gate) return ((long)Math.Round(_asrMs), (long)Math.Round(_mtMs));
    }

    public static void Reset()
    {
        lock (Gate)
        {
            _asrMs = 0; _mtMs = 0; _asrRtf = 0; _mtCharsPerSecond = 0;
        }
        RaiseUpdated();
    }

    /// <summary>
    /// Adaptive live decode interval. Parakeet uses a 4 s rolling window and a
    /// slower base step; when inference slows down (latency or RTF rises) the
    /// interval grows so partial passes do not pile up into a backlog. Bounded
    /// to 3 s, like HYMP.
    /// </summary>
    public static int LiveDecodeIntervalMs(AsrModelKind kind)
    {
        var baseMs = kind == AsrModelKind.Parakeet ? 1_200 : 600;
        double ewma, rtf;
        lock (Gate) { ewma = _asrMs; rtf = _asrRtf; }
        if (ewma <= 0) return baseMs;
        var adaptive = ewma * 1.6;
        // High RTF means the worker is close to real-time; widen the step so
        // caption updates stay smooth instead of queueing behind old decodes.
        if (rtf > 0.25) adaptive = Math.Max(adaptive, baseMs * (rtf / 0.25));
        return (int)Math.Clamp(Math.Round(adaptive), baseMs, 3_000);
    }

    /// <summary>Rolling audio window kept for a live ASR stream.</summary>
    public static int LiveWindowSamples(AsrModelKind kind) =>
        kind == AsrModelKind.Parakeet ? 16_000 * 4 : 16_000 * 12;

    /// <summary>
    /// Adaptive play-ahead buffer used when resuming captions after a seek or
    /// buffering pause. Base 700 ms for Qwen3, 1800 ms for Parakeet; grows with
    /// measured ASR + translation latency and is capped at 3 s.
    /// </summary>
    public static long EstimatedResumeAheadMs(AsrModelKind kind, bool translationActive)
    {
        var baseMs = kind == AsrModelKind.Parakeet ? 1_800L : 700L;
        double asr, mt;
        lock (Gate) { asr = _asrMs; mt = translationActive ? _mtMs : 0; }
        if (asr <= 0 && mt <= 0) return baseMs;
        return (long)Math.Round(Math.Clamp(Math.Max(baseMs, (asr + mt) * 1.2), baseMs, 3_000));
    }

    private static void RecordAsrCore(long durationMs, double audioMs)
    {
        if (durationMs is < 1 or > 120_000) return;
        var updated = false;
        lock (Gate)
        {
            _asrMs = _asrMs <= 0 ? durationMs : _asrMs * 0.75 + durationMs * 0.25;
            if (audioMs > 0)
            {
                var rtf = Math.Clamp(durationMs / audioMs, 0.001, 10);
                _asrRtf = _asrRtf <= 0 ? rtf : _asrRtf * 0.75 + rtf * 0.25;
            }
            updated = true;
        }
        if (updated)
        {
            if (audioMs > 0) AIplayer.Diagnostics.PerformanceTelemetry.RecordAsrSample(durationMs, audioMs);
            RaiseUpdated();
        }
    }

    private static void RecordMtCore(long durationMs, int characters)
    {
        if (durationMs is < 1 or > 300_000) return;
        lock (Gate)
        {
            _mtMs = _mtMs <= 0 ? durationMs : _mtMs * 0.75 + durationMs * 0.25;
            if (characters > 0)
            {
                var cps = Math.Clamp(characters * 1000.0 / durationMs, 0.1, 100_000);
                _mtCharsPerSecond = _mtCharsPerSecond <= 0 ? cps : _mtCharsPerSecond * 0.75 + cps * 0.25;
            }
        }
        if (characters > 0) AIplayer.Diagnostics.PerformanceTelemetry.RecordTranslationSample(durationMs, characters);
        RaiseUpdated();
    }

    private static void RaiseUpdated()
    {
        try { Updated?.Invoke(); }
        catch { /* telemetry must never break inference */ }
    }
}
