using AIplayer.Settings;

namespace AIplayer.Asr;

/// <summary>
/// Unified CPU thread budget for ASR + translation, adapted from the HYMP
/// player's ThreadBudget. The player keeps at least one core for mpv decoding
/// and UI composition while a CPU-bound ASR or translation worker is active,
/// and lets GPU-accelerated work use a small fixed number of host threads.
/// </summary>
public static class ThreadBudget
{
    private static readonly Lazy<bool> CudaAvailableProbe = new(DetectCudaDriver, isThreadSafe: true);

    /// <summary>True when an NVIDIA CUDA driver is present on this machine.</summary>
    public static bool CudaAvailable => CudaAvailableProbe.Value;

    public static int Cores => Math.Max(2, Environment.ProcessorCount);

    /// <summary>
    /// ASR worker threads. Cohere Transcribe 2.0, Qwen3-ASR 1.7B and Parakeet create native
    /// ggml worker threads. On GPU only a few host threads are used; on CPU leave
    /// headroom for mpv and for a CPU translation worker running next to ASR.
    /// </summary>
    public static int AsrThreads(AsrModelKind kind, bool asrOnGpu, bool translationActive, bool translationOnGpu) =>
        AsrThreads(Cores, kind, asrOnGpu, translationActive, translationOnGpu);

    public static int AsrThreads(int cores, AsrModelKind kind, bool asrOnGpu, bool translationActive, bool translationOnGpu)
    {
        cores = Math.Max(2, cores);
        if (asrOnGpu) return Math.Clamp(cores / 2, 2, 4);

        var cpuTranslation = translationActive && !translationOnGpu;
        var raw = kind == AsrModelKind.Parakeet
            ? cpuTranslation ? 4 : cores >= 8 ? 6 : cores >= 6 ? 4 : Math.Clamp(cores - 1, 1, 4)
            // Cohere Transcribe 2.0 has a heavier audio encoder; give it (and Qwen3-ASR) half of an
            // 8+ core desktop CPU even next to a CPU translator (still leaving headroom).
            : cpuTranslation ? Math.Clamp(cores / 2, 2, 4) : cores >= 6 ? 4 : Math.Clamp(cores - 1, 1, 4);
        // Leave at least one core for the player/UI while CPU translation runs.
        var maximum = cpuTranslation ? Math.Max(1, cores - 1) : cores;
        return Math.Clamp(raw, 1, Math.Min(8, maximum));
    }

    /// <summary>CPU threads for the translation backend.</summary>
    public static int TranslationThreads(bool translationOnGpu) => TranslationThreads(Cores, translationOnGpu);

    public static int TranslationThreads(int cores, bool translationOnGpu)
    {
        cores = Math.Max(2, cores);
        if (translationOnGpu) return 2;
        return Math.Clamp(cores >= 8 ? 4 : 3, 1, Math.Max(1, cores - 1));
    }

    /// <summary>Bounded pre-processing queue capacity while a CPU translator competes for cores.</summary>
    public static int PreprocessQueueCapacity(bool translationActive, bool translationOnGpu) =>
        translationActive && !translationOnGpu ? 4 : 12;

    public static bool IsTranslationCpuBound(bool translationActive, bool translationOnGpu) =>
        translationActive && !translationOnGpu;

    public static string Describe(AsrModelKind kind, bool asrOnGpu, bool translationActive, bool translationOnGpu)
    {
        var cpuTranslation = IsTranslationCpuBound(translationActive, translationOnGpu);
        return $"cores={Cores} cuda={CudaAvailable} asr={AsrThreads(kind, asrOnGpu, translationActive, translationOnGpu)} " +
               $"mt={TranslationThreads(translationOnGpu)} mtCpu={cpuTranslation} queue={PreprocessQueueCapacity(translationActive, translationOnGpu)}";
    }

    private static bool DetectCudaDriver()
    {
        try
        {
            var systemDirectory = Environment.SystemDirectory;
            if (!string.IsNullOrEmpty(systemDirectory) && File.Exists(Path.Combine(systemDirectory, "nvcuda.dll"))) return true;
            // User-mode CUDA driver may also be deployed beside the runtime.
            foreach (var directory in new[] { AsrRuntimePaths.CrispAsrRuntimeDirectory, AsrRuntimePaths.WorkerDirectory })
            {
                if (directory is not null && File.Exists(Path.Combine(directory, "nvcuda.dll"))) return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException) { }
        return false;
    }
}
