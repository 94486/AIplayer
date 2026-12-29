namespace AIplayer.Asr;

/// <summary>
/// Separates genuine memory pressure from GPU/driver/runtime failures. CrispASR's
/// session-open API returns 0 without an error code, so the exception chain is the
/// only signal available; backend failures must not be presented as "out of memory".
/// </summary>
public static class ModelLoadErrorClassifier
{
    public const string OutOfMemory = "MODEL_LOAD_OOM";
    public const string Backend = "MODEL_LOAD_BACKEND";
    public const string Generic = "MODEL_LOAD_ERROR";

    private static readonly string[] MemoryMarkers =
    [
        "out of memory", "bad_alloc", "failed to allocate", "cannot allocate", "alloc failed",
        "cudamalloc", "insufficient memory", "not enough memory", "memory allocation",
        "显存不足", "内存不足", "显存或内存不足"
    ];

    public static bool IsMemoryPressureMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return false;
        return MemoryMarkers.Any(marker => message.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    public static string Classify(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (exception is OutOfMemoryException) return OutOfMemory;
        var message = exception.Message + " " + exception.InnerException?.Message;
        if (IsMemoryPressureMessage(message)) return OutOfMemory;
        if (message.Contains("could not open the speech recognition session", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("GPU session failed", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("CrispASR", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("CUDA", StringComparison.OrdinalIgnoreCase))
            return Backend;
        return Generic;
    }
}