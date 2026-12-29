using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AIplayer.Settings;

namespace AIplayer.Diagnostics;

/// <summary>One line in Logs/performance.jsonl. Flat on purpose for easy grep/export.</summary>
public sealed record PerformanceEvent
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
    public string Event { get; init; } = string.Empty; // asr_sample | translation_sample | session
    public string? SessionId { get; init; }
    public string? Kind { get; init; } // subtitle_pipeline | translation_retry | summary | batch
    public bool? Success { get; init; }
    public bool? Cancelled { get; init; }
    public long? DurationMs { get; init; }
    public double? MediaDurationSeconds { get; init; }
    public string? AsrModel { get; init; }
    public string? AsrDevice { get; init; }
    public string? AlignerDevice { get; init; }
    public long? AsrMs { get; init; }
    public double? AsrRtf { get; init; }
    public string? TranslationProvider { get; init; }
    public string? TranslationBackend { get; init; }
    public long? TranslationMs { get; init; }
    public double? TranslationCharsPerSecond { get; init; }
    public int? Cues { get; init; }
    public int? TranslatedCues { get; init; }
    public long? WorkingSetMb { get; init; }
    public long? PrivateMb { get; init; }
    public long? GpuTotalMb { get; init; }
    public long? GpuUsedMb { get; init; }
    public long? GpuFreeMb { get; init; }
    public string? FallbackReason { get; init; }
    public string? ErrorCode { get; init; }
}

public sealed record PerformanceSummary(
    int SessionCount,
    int AsrSampleCount,
    int TranslationSampleCount,
    double? AverageAsrRtf,
    double? AverageTranslationCharsPerSecond,
    long? LatestWorkingSetMb,
    long? LatestGpuUsedMb,
    DateTimeOffset? LastRecordAt,
    string LogPath);

/// <summary>
/// Append-only performance history beside app.jsonl. Records runtime model/device choices,
/// RTF/translation speed, process memory and sampled GPU memory without media names or paths.
/// </summary>
public static class PerformanceTelemetry
{
    private const long MaximumBytes = 5 * 1024 * 1024;
    private static readonly object Gate = new();
    private static readonly ConcurrentQueue<PerformanceEvent> Pending = new();
    private static int _writerScheduled;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };
    private static long _lastAsrSampleTick;
    private static long _lastTranslationSampleTick;
    private static string? _directoryOverride;

    public static bool Enabled { get; set; } = true;

    public static string LogPath => Path.Combine(_directoryOverride ?? AppLog.DirectoryPath, "performance.jsonl");

    public static void RecordAsrSample(long durationMs, double audioMs)
    {
        if (!Enabled || durationMs <= 0 || audioMs <= 0 || !ShouldSample(ref _lastAsrSampleTick)) return;
        // Real-time factor: decode seconds / audio seconds (0.03 ≈ 33x realtime).
        var rtf = durationMs / audioMs;
        Append(new PerformanceEvent
        {
            Event = "asr_sample",
            DurationMs = durationMs,
            AsrRtf = Math.Round(rtf, 4),
            MediaDurationSeconds = Math.Round(audioMs / 1000.0, 3),
            WorkingSetMb = ProcessWorkingSetMb()
        });
    }

    public static void RecordTranslationSample(long durationMs, int characters)
    {
        if (!Enabled || durationMs <= 0 || characters <= 0 || !ShouldSample(ref _lastTranslationSampleTick)) return;
        Append(new PerformanceEvent
        {
            Event = "translation_sample",
            DurationMs = durationMs,
            TranslationCharsPerSecond = Math.Round(characters * 1000.0 / durationMs, 1),
            WorkingSetMb = ProcessWorkingSetMb()
        });
    }

    public static void RecordSession(PerformanceEvent session)
    {
        if (!Enabled) return;
        Append(session with
        {
            Event = "session",
            WorkingSetMb = session.WorkingSetMb ?? ProcessWorkingSetMb(),
            PrivateMb = session.PrivateMb ?? ProcessPrivateMb()
        });
    }

    public static Task<IReadOnlyList<PerformanceEvent>> ReadRecentAsync(int maxEntries = 30)
    {
        return Task.Run<IReadOnlyList<PerformanceEvent>>(() =>
        {
            FlushPending();
            lock (Gate)
            {
                if (!File.Exists(LogPath)) return [];
                try
                {
                    // Logs rotate at 5 MiB; reading the current file is bounded.
                    var lines = File.ReadLines(LogPath).TakeLast(Math.Clamp(maxEntries * 4, maxEntries, 2000)).ToArray();
                    var events = new List<PerformanceEvent>(maxEntries);
                    for (var i = lines.Length - 1; i >= 0 && events.Count < maxEntries; i--)
                    {
                        try
                        {
                            var item = JsonSerializer.Deserialize<PerformanceEvent>(lines[i], JsonOptions);
                            if (item is not null) events.Add(item);
                        }
                        catch (JsonException) { }
                    }
                    events.Reverse();
                    return events;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return [];
                }
            }
        });
    }

    public static Task<PerformanceSummary> GetSummaryAsync()
    {
        return Task.Run(() =>
        {
            FlushPending();
            lock (Gate)
            {
                var sessions = 0;
                var asrSamples = 0;
                var mtSamples = 0;
                var rtfSum = 0.0;
                var cpsSum = 0.0;
                long? latestWorkingSet = null;
                long? latestGpuUsed = null;
                DateTimeOffset? last = null;
                if (File.Exists(LogPath))
                {
                    try
                    {
                        foreach (var line in File.ReadLines(LogPath))
                        {
                            PerformanceEvent? item;
                            try { item = JsonSerializer.Deserialize<PerformanceEvent>(line, JsonOptions); }
                            catch (JsonException) { continue; }
                            if (item is null) continue;
                            if (last is null || item.Timestamp > last) last = item.Timestamp;
                            if (item.WorkingSetMb is { } ws) latestWorkingSet = ws;
                            if (item.GpuUsedMb is { } gpu) latestGpuUsed = gpu;
                            if (item.Event == "session") sessions++;
                            else if (item.Event == "asr_sample" && item.AsrRtf is { } rtf) { asrSamples++; rtfSum += rtf; }
                            else if (item.Event == "translation_sample" && item.TranslationCharsPerSecond is { } cps) { mtSamples++; cpsSum += cps; }
                        }
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
                return new PerformanceSummary(
                    sessions, asrSamples, mtSamples,
                    asrSamples == 0 ? null : Math.Round(rtfSum / asrSamples, 4),
                    mtSamples == 0 ? null : Math.Round(cpsSum / mtSamples, 1),
                    latestWorkingSet, latestGpuUsed, last, LogPath);
            }
        });
    }

    public static Task<string?> ExportDiagnosticsAsync(string destinationDirectory)
    {
        return Task.Run<string?>(() =>
        {
            try
            {
                Directory.CreateDirectory(destinationDirectory);
                var stamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                var target = Path.Combine(destinationDirectory, $"AIplayer-diagnostics-{stamp}");
                Directory.CreateDirectory(target);
                FlushPending();
                lock (Gate)
                {
                    if (File.Exists(LogPath)) File.Copy(LogPath, Path.Combine(target, "performance.jsonl"), true);
                    if (File.Exists(AppLog.CurrentPath))
                    {
                        // Keep diagnostic codes and errors, but never ship local media paths.
                        var lines = File.ReadLines(AppLog.CurrentPath).Select(RedactLogLine);
                        File.WriteAllLines(Path.Combine(target, "app.jsonl"), lines);
                    }
                }
                var settings = SettingsService.CreateDefault().Load();
                var preflight = PortablePreflight.Check(settings);
                var summary = new
                {
                    GeneratedAtUtc = DateTimeOffset.UtcNow,
                    AppVersion = typeof(PerformanceTelemetry).Assembly.GetName().Version?.ToString() ?? "unknown",
                    OperatingSystem = RuntimeInformation.OSDescription,
                    Framework = RuntimeInformation.FrameworkDescription,
                    Hardware = new
                    {
                        settings.DevicePreset.GpuName,
                        settings.DevicePreset.VramMegabytes,
                        settings.DevicePreset.CudaAvailable,
                        settings.DevicePreset.Tier
                    },
                    Asr = new
                    {
                        Model = settings.Asr.Model.ToString(),
                        settings.Asr.Device,
                        settings.Asr.AlignerDevice,
                        settings.Asr.Language,
                        PlaybackCaptions = settings.Asr.PlaybackCaptions.ToString()
                    },
                    Translation = new
                    {
                        settings.Llm.Provider,
                        settings.Llm.Model,
                        Engine = settings.Llm.TranslationEngine.ToString(),
                        Quality = settings.Llm.TranslationQuality.ToString(),
                        TargetLanguage = settings.Llm.TranslationLanguage,
                        settings.Llm.VoxNexusAcceleration
                    },
                    Preflight = new
                    {
                        Healthy = preflight.IsHealthy,
                        Issues = preflight.Issues.Select(issue => new { issue.Component, issue.Path }).ToArray()
                    },
                    Privacy = "Settings are summarized, not copied. API keys are omitted and local paths in app.jsonl are redacted."
                };
                File.WriteAllText(Path.Combine(target, "summary.json"),
                    JsonSerializer.Serialize(summary, SummaryJsonOptions));
                File.WriteAllText(Path.Combine(target, "README.txt"),
                    "AIplayer diagnostics bundle\n" +
                    "summary.json: app version, hardware/model/runtime summary and preflight issues.\n" +
                    "performance.jsonl: RTF/memory/session metrics (no media names).\n" +
                    "app.jsonl: diagnostic log with absolute paths redacted.\n" +
                    "No media files, settings.json or API keys are included.\n");
                return target;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        });
    }

    private static readonly JsonSerializerOptions SummaryJsonOptions = new() { WriteIndented = true };

    private static readonly Regex AbsolutePathPattern = new(
        @"(?:[A-Za-z]:\\[^\s""']+|file:///[^\s""']+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string RedactLogLine(string line) => AbsolutePathPattern.Replace(line, "<path>");

    private static bool ShouldSample(ref long lastTick)
    {
        var now = Environment.TickCount64;
        var previous = Volatile.Read(ref lastTick);
        if (now - previous < 1000) return false;
        if (Interlocked.CompareExchange(ref lastTick, now, previous) != previous) return false;
        return true;
    }

    private static long ProcessWorkingSetMb()
    {
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            return process.WorkingSet64 / (1024 * 1024);
        }
        catch (InvalidOperationException) { return 0; }
    }

    private static long ProcessPrivateMb()
    {
        try
        {
            using var process = System.Diagnostics.Process.GetCurrentProcess();
            return process.PrivateMemorySize64 / (1024 * 1024);
        }
        catch (InvalidOperationException) { return 0; }
    }

    private static void Append(PerformanceEvent entry)
    {
        Pending.Enqueue(entry);
        if (Interlocked.Exchange(ref _writerScheduled, 1) == 0)
            _ = Task.Run(FlushPending);
    }

    // File I/O stays off the inference/UI thread; readers call FlushPending first so
    // diagnostics and tests observe every queued event deterministically.
    private static void FlushPending()
    {
        while (true)
        {
            try
            {
                lock (Gate)
                {
                    while (Pending.TryDequeue(out var entry)) WriteEntry(entry);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }

            Interlocked.Exchange(ref _writerScheduled, 0);
            if (Pending.IsEmpty) return;
            if (Interlocked.CompareExchange(ref _writerScheduled, 1, 0) != 0) return;
        }
    }

    private static void WriteEntry(PerformanceEvent entry)
    {
        try
        {
            var directory = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length >= MaximumBytes)
                File.Move(LogPath, Path.Combine(Path.GetDirectoryName(LogPath)!, "performance.previous.jsonl"), true);
            File.AppendAllText(LogPath, JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    internal static void SetDirectoryForTests(string? directory) => _directoryOverride = directory;

    internal static void ResetSamplingForTests()
    {
        _lastAsrSampleTick = 0;
        _lastTranslationSampleTick = 0;
        _directoryOverride = null;
    }
}