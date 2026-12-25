using System.Diagnostics;
using System.Globalization;
using AIplayer.Asr;
using AIplayer.Diagnostics;
using AIplayer.Settings;

namespace AIplayer.Hardware;

/// <summary>Point-in-time NVIDIA memory reading (MiB).</summary>
public sealed record GpuMemorySnapshot(long TotalMegabytes, long UsedMegabytes, long FreeMegabytes, DateTimeOffset Timestamp);

/// <summary>Resolved runtime plan for one ASR session load.</summary>
public sealed record AsrRuntimePlan(
    bool UseGpu,
    bool AlignerUseGpu,
    long EstimatedVramMegabytes,
    string? FallbackReason,
    GpuMemorySnapshot? Gpu);

/// <summary>Snapshot of the currently active AI runtime for the status bar and diagnostics.</summary>
public sealed record RuntimeResourceSnapshot(
    string? AsrModel,
    string? AsrBackend,
    bool? AlignerOnGpu,
    string? FallbackReason,
    string? TranslationProvider,
    string? TranslationBackend,
    int ActiveTranslationWorkers,
    long WorkingSetMegabytes,
    long PrivateMemoryMegabytes,
    GpuMemorySnapshot? Gpu,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Shared runtime resource state updated by ASR/translation engines. Kept separate from
/// static presets so the UI can show what actually happened (including CPU fallbacks).
/// </summary>
public static class RuntimeResourceStatus
{
    private static readonly TimeSpan GpuStaleness = TimeSpan.FromSeconds(5);
    private const long GpuRefreshRetryMilliseconds = 5_000;
    private static readonly object Gate = new();
    private static int _gpuRefreshInFlight;
    private static long _lastGpuRefreshAttemptTick;
    private static int _generation;
    private static string? _asrModel;
    private static string? _asrBackend;
    private static bool? _alignerOnGpu;
    private static string? _fallbackReason;
    private static string? _translationProvider;
    private static string? _translationBackend;
    private static int _activeTranslationWorkers;
    private static GpuMemorySnapshot? _gpu;
    private static DateTimeOffset _updatedAt = DateTimeOffset.UtcNow;

    public static void ReportAsr(string model, bool useGpu, bool alignerOnGpu, string? fallbackReason, GpuMemorySnapshot? gpu)
    {
        lock (Gate)
        {
            _asrModel = model;
            _asrBackend = useGpu ? "CUDA" : "CPU";
            _alignerOnGpu = alignerOnGpu;
            if (!string.IsNullOrWhiteSpace(fallbackReason)) _fallbackReason = fallbackReason;
            if (gpu is not null) _gpu = gpu;
            _updatedAt = DateTimeOffset.UtcNow;
        }
    }

    public static void ReportTranslation(string provider, string backend, int activeWorkers, string? fallbackReason = null)
    {
        lock (Gate)
        {
            _translationProvider = provider;
            _translationBackend = backend;
            _activeTranslationWorkers = Math.Max(0, activeWorkers);
            if (!string.IsNullOrWhiteSpace(fallbackReason)) _fallbackReason = fallbackReason;
            _updatedAt = DateTimeOffset.UtcNow;
        }
    }

    public static void ReportFallback(string reason)
    {
        if (string.IsNullOrWhiteSpace(reason)) return;
        lock (Gate)
        {
            _fallbackReason = reason.Trim();
            _updatedAt = DateTimeOffset.UtcNow;
        }
    }

    public static void UpdateGpu(GpuMemorySnapshot? gpu)
    {
        if (gpu is null) return;
        lock (Gate)
        {
            _gpu = gpu;
            _updatedAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>Raised from a worker thread after a background GPU memory refresh was stored.</summary>
    public static event Action? GpuMemoryUpdated;

    /// <summary>
    /// Non-blocking status read for the UI thread. Cached values are returned immediately;
    /// when the GPU snapshot is missing or stale a single throttled background refresh is
    /// started and <see cref="GpuMemoryUpdated"/> fires when it completes.
    /// </summary>
    public static RuntimeResourceSnapshot Snapshot()
    {
        var (workingSetMb, privateMb, gpu) = ReadCore();
        if (IsGpuStale(gpu)) RequestGpuRefresh();
        return BuildSnapshot(workingSetMb, privateMb, gpu);
    }

    /// <summary>
    /// Status read that returns only cached values and never starts a GPU query. Use this
    /// for telemetry and other hot paths that must not spawn nvidia-smi as a side effect.
    /// </summary>
    public static RuntimeResourceSnapshot SnapshotCached()
    {
        var (workingSetMb, privateMb, gpu) = ReadCore();
        return BuildSnapshot(workingSetMb, privateMb, gpu);
    }

    /// <summary>
    /// Status read with a synchronous GPU query. Only safe from a background thread
    /// (for example the Diagnostics page); on the UI thread use <see cref="Snapshot()"/>.
    /// </summary>
    public static RuntimeResourceSnapshot Snapshot(bool refreshGpu)
    {
        if (!refreshGpu) return Snapshot();
        var (workingSetMb, privateMb, gpu) = ReadCore();
        var fresh = RuntimeResourceGovernor.QueryGpuMemory(forceRefresh: true);
        if (fresh is not null)
        {
            gpu = fresh;
            UpdateGpu(fresh);
        }
        return BuildSnapshot(workingSetMb, privateMb, gpu);
    }

    private static (long WorkingSetMb, long PrivateMb, GpuMemorySnapshot? Gpu) ReadCore()
    {
        long workingSetMb;
        long privateMb;
        using (var process = Process.GetCurrentProcess())
        {
            workingSetMb = Math.Max(0, process.WorkingSet64 / (1024 * 1024));
            privateMb = Math.Max(0, process.PrivateMemorySize64 / (1024 * 1024));
        }
        lock (Gate) return (workingSetMb, privateMb, _gpu);
    }

    private static RuntimeResourceSnapshot BuildSnapshot(long workingSetMb, long privateMb, GpuMemorySnapshot? gpu)
    {
        lock (Gate)
        {
            return new RuntimeResourceSnapshot(
                _asrModel, _asrBackend, _alignerOnGpu, _fallbackReason,
                _translationProvider, _translationBackend, _activeTranslationWorkers,
                workingSetMb, privateMb, gpu ?? _gpu, _updatedAt);
        }
    }

    private static bool IsGpuStale(GpuMemorySnapshot? gpu) =>
        gpu is null || DateTimeOffset.UtcNow - gpu.Timestamp > GpuStaleness;

    private static void RequestGpuRefresh()
    {
        if (Interlocked.CompareExchange(ref _gpuRefreshInFlight, 1, 0) != 0) return;
        var now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastGpuRefreshAttemptTick) < GpuRefreshRetryMilliseconds)
        {
            Volatile.Write(ref _gpuRefreshInFlight, 0);
            return;
        }
        Volatile.Write(ref _lastGpuRefreshAttemptTick, now);
        var generation = Volatile.Read(ref _generation);
        _ = Task.Run(() =>
        {
            try
            {
                var fresh = RuntimeResourceGovernor.QueryGpuMemory(forceRefresh: true);
                if (fresh is null || generation != Volatile.Read(ref _generation)) return;
                UpdateGpu(fresh);
                try { GpuMemoryUpdated?.Invoke(); }
                catch (Exception swallowed) { AppLog.Swallow(swallowed); }
            }
            catch (Exception swallowed) { AppLog.Swallow(swallowed); }
            finally
            {
                Volatile.Write(ref _gpuRefreshInFlight, 0);
            }
        });
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            _generation++;
            _gpuRefreshInFlight = 0;
            _lastGpuRefreshAttemptTick = 0;
            _asrModel = null; _asrBackend = null; _alignerOnGpu = null; _fallbackReason = null;
            _translationProvider = null; _translationBackend = null; _activeTranslationWorkers = 0;
            _gpu = null; _updatedAt = DateTimeOffset.UtcNow;
        }
    }
}

/// <summary>
/// Evaluates whether a requested CUDA load fits in currently free VRAM and degrades
/// to CPU (or moves the forced aligner to CPU) before CUDA initialization can OOM.
/// </summary>
public static class RuntimeResourceGovernor
{
    public const long AlignerVramMegabytes = 2400;
    public const long CudaHeadroomMegabytes = 512;
    public const long Qwen17BVramMegabytes = 5000;
    public const long Qwen06BVramMegabytes = 1800;
    public const long ParakeetVramMegabytes = 1500;

    private static readonly object GpuQueryGate = new();
    private static GpuMemorySnapshot? _cachedGpu;
    private static DateTimeOffset _cachedAt = DateTimeOffset.MinValue;

    /// <summary>Test seam replacing nvidia-smi; when set the real process is never started.</summary>
    internal static Func<bool, GpuMemorySnapshot?>? GpuQueryOverride { get; set; }

    public static long EstimateAsrVramMegabytes(string modelPath, AsrModelKind kind)
    {
        if (kind == AsrModelKind.Parakeet) return ParakeetVramMegabytes;
        var fileName = Path.GetFileName(modelPath);
        return fileName.Equals(AsrModels.Qwen3LiteFileName, StringComparison.OrdinalIgnoreCase)
            ? Qwen06BVramMegabytes
            : Qwen17BVramMegabytes;
    }

    /// <summary>
    /// Builds the effective ASR + aligner device plan. When free VRAM is unknown the
    /// requested device is kept (no false fallback); once queried, low VRAM moves the
    /// aligner to CPU first and then the ASR session itself.
    /// </summary>
    public static AsrRuntimePlan PlanAsrLoad(string modelPath, AsrModelKind kind, bool requestedUseGpu,
        bool usesForcedAligner, AsrAlignerDevice alignerDevice, GpuMemorySnapshot? gpuOverride = null)
    {
        var gpu = gpuOverride;
        var asrVram = EstimateAsrVramMegabytes(modelPath, kind);
        var wantsAlignerGpu = usesForcedAligner && alignerDevice switch
        {
            AsrAlignerDevice.Cpu => false,
            AsrAlignerDevice.Cuda => true,
            _ => requestedUseGpu
        };

        if (!requestedUseGpu)
        {
            // ASR is CPU. An explicitly CUDA aligner may still use the GPU if it fits.
            var alignerGpu = wantsAlignerGpu && ThreadBudget.CudaAvailable && Fits(gpu, AlignerVramMegabytes);
            var reason = wantsAlignerGpu && alignerDevice == AsrAlignerDevice.Cuda && !alignerGpu
                ? $"Aligner CUDA unavailable or insufficient free VRAM ({FormatGpu(gpu)}); using CPU."
                : null;
            return new AsrRuntimePlan(false, alignerGpu, alignerGpu ? AlignerVramMegabytes : 0, reason, gpu);
        }

        if (!ThreadBudget.CudaAvailable)
            return new AsrRuntimePlan(false, false, 0, "CUDA is unavailable; using CPU.", gpu);

        var reasons = new List<string>(2);
        if (gpu is not null && gpu.FreeMegabytes < asrVram + CudaHeadroomMegabytes)
        {
            reasons.Add($"Only {gpu.FreeMegabytes} MiB free VRAM (need about {asrVram + CudaHeadroomMegabytes} MiB for ASR); using CPU.");
            return new AsrRuntimePlan(false, false, 0, string.Join(" ", reasons), gpu);
        }

        long estimated = asrVram;
        var resolvedAlignerGpu = wantsAlignerGpu;
        if (resolvedAlignerGpu)
        {
            if (gpu is not null && gpu.FreeMegabytes < asrVram + AlignerVramMegabytes + CudaHeadroomMegabytes)
            {
                resolvedAlignerGpu = false;
                reasons.Add($"Free VRAM {gpu.FreeMegabytes} MiB is below the ASR + aligner budget; aligner moved to CPU.");
            }
            else
            {
                estimated += AlignerVramMegabytes;
            }
        }

        return new AsrRuntimePlan(true, resolvedAlignerGpu, estimated, reasons.Count == 0 ? null : string.Join(" ", reasons), gpu);
    }

    private static bool Fits(GpuMemorySnapshot? gpu, long requiredMegabytes) =>
        gpu is null || gpu.FreeMegabytes >= requiredMegabytes + CudaHeadroomMegabytes;

    private static string FormatGpu(GpuMemorySnapshot? gpu) =>
        gpu is null ? "VRAM unknown" : $"{gpu.FreeMegabytes} MiB free";

    /// <summary>
    /// Queries nvidia-smi with a short timeout and caches the result for four seconds.
    /// Callers must be background threads: the throttled status refresh, the Diagnostics
    /// page and ASR VRAM planning. Returns null when no NVIDIA tool is available or the
    /// query times out.
    /// </summary>
    public static GpuMemorySnapshot? QueryGpuMemory(bool forceRefresh = false)
    {
        lock (GpuQueryGate)
        {
            if (!forceRefresh && _cachedGpu is not null &&
                DateTimeOffset.UtcNow - _cachedAt < TimeSpan.FromSeconds(4))
                return _cachedGpu;

            var query = GpuQueryOverride;
            var snapshot = query is null ? QueryNvidiaSmi() : query(forceRefresh);
            if (snapshot is not null)
            {
                _cachedGpu = snapshot;
                _cachedAt = DateTimeOffset.UtcNow;
            }
            return snapshot;
        }
    }

    public static GpuMemorySnapshot? ParseNvidiaSmiLine(string? output, DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;
        var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim()).FirstOrDefault(item => item.Length > 0);
        if (line is null) return null;
        var parts = line.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 3) return null;
        if (!long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var total) ||
            !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var used) ||
            !long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var free))
            return null;
        if (total <= 0 || used < 0 || free < 0) return null;
        return new GpuMemorySnapshot(total, used, free, timestamp);
    }

    private static GpuMemorySnapshot? QueryNvidiaSmi()
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=memory.total,memory.used,memory.free --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            var outputTask = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(900))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception exception) { AIplayer.Diagnostics.AppLog.Swallow(exception); }
                return null;
            }
            if (process.ExitCode != 0) return null;
            string output;
            try { output = outputTask.WaitAsync(TimeSpan.FromMilliseconds(150)).GetAwaiter().GetResult(); }
            catch (TimeoutException) { return null; }
            return ParseNvidiaSmiLine(output, DateTimeOffset.UtcNow);
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}