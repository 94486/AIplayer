namespace AIplayer.Asr;

/// <summary>
/// Speech recognition models installed under asr-worker\models and executed by
/// the in-process CrispASR runtime. Both default to Q4 GGUF files so CPU fallback
/// stays fast while GPU acceleration remains available.
/// </summary>
public enum AsrModelChoice
{
    Qwen3Asr17B,
    ParakeetTdt06B,
    Qwen3Asr06B
}

/// <summary>Native backend family detected from GGUF metadata.</summary>
public enum AsrModelKind
{
    Unknown,
    Qwen3Asr,
    Parakeet
}

public sealed record AsrModelDescriptor(
    AsrModelChoice Choice,
    string FileName,
    string DisplayName,
    string Description,
    string DownloadUrl,
    bool UsesForcedAligner,
    string? AlignerFileName,
    long MinimumFileBytes)
{
    public string ShortLabel => Choice switch
    {
        AsrModelChoice.Qwen3Asr17B => "Qwen3-ASR 1.7B Q4",
        AsrModelChoice.ParakeetTdt06B => "Parakeet TDT 0.6B v3 Q4",
        AsrModelChoice.Qwen3Asr06B => "Qwen3-ASR 0.6B Q4",
        _ => DisplayName
    };
}

public static class AsrModels
{
    public const string Qwen3FileName = "Qwen3-ASR-1.7B-Q4_K_M.gguf";
    public const string Qwen3LiteFileName = "Qwen3-ASR-0.6B-Q4_K_M.gguf";
    public const string ParakeetFileName = "parakeet-tdt-0.6b-v3-Q4_K_M.gguf";
    public const string AlignerFileName = "qwen3-forced-aligner-0.6b-q8_0.gguf";

    public static AsrModelDescriptor Qwen3 { get; } = new(
        AsrModelChoice.Qwen3Asr17B,
        Qwen3FileName,
        "Qwen3-ASR 1.7B Q4_K_M",
        "30 languages + 22 Chinese dialects; forced alignment for word timestamps.",
        "https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF/resolve/main/qwen3-asr-1.7b-q4_k.gguf?download=true",
        UsesForcedAligner: true,
        AlignerFileName,
        MinimumFileBytes: 512L * 1024 * 1024);

    public static AsrModelDescriptor Parakeet { get; } = new(
        AsrModelChoice.ParakeetTdt06B,
        ParakeetFileName,
        "Parakeet TDT 0.6B v3 Q4_K_M",
        "25 European languages with automatic language detection and word timestamps.",
        "https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF/resolve/main/parakeet-tdt-0.6b-v3-q4_k.gguf?download=true",
        UsesForcedAligner: false,
        AlignerFileName: null,
        MinimumFileBytes: 300L * 1024 * 1024);

    public static AsrModelDescriptor Qwen3Lite { get; } = new(
        AsrModelChoice.Qwen3Asr06B,
        Qwen3LiteFileName,
        "Qwen3-ASR 0.6B Q4_K_M",
        "Lightweight multilingual Qwen3-ASR for 8 GB GPUs and CPU fallback; uses the Qwen3 forced aligner.",
        "https://huggingface.co/cstr/qwen3-asr-0.6b-GGUF/resolve/main/qwen3-asr-0.6b-q4_k.gguf?download=true",
        UsesForcedAligner: true,
        AlignerFileName,
        MinimumFileBytes: 300L * 1024 * 1024);

    private static readonly AsrModelDescriptor[] AllModels = [Qwen3, Parakeet, Qwen3Lite];
    public static IReadOnlyList<AsrModelDescriptor> All => AllModels;

    public static AsrModelDescriptor Get(AsrModelChoice choice) => choice switch
    {
        AsrModelChoice.ParakeetTdt06B => Parakeet,
        AsrModelChoice.Qwen3Asr06B => Qwen3Lite,
        _ => Qwen3
    };

    public static AsrModelKind KindOf(AsrModelChoice choice) =>
        choice == AsrModelChoice.ParakeetTdt06B ? AsrModelKind.Parakeet : AsrModelKind.Qwen3Asr;

    public static AsrModelChoice FromFileName(string? pathOrFileName)
    {
        var fileName = Path.GetFileName(pathOrFileName ?? string.Empty);
        if (fileName.Contains("parakeet", StringComparison.OrdinalIgnoreCase))
            return AsrModelChoice.ParakeetTdt06B;
        if (fileName.Contains("0.6b", StringComparison.OrdinalIgnoreCase))
            return AsrModelChoice.Qwen3Asr06B;
        return AsrModelChoice.Qwen3Asr17B;
    }

    public static string FileNameFor(AsrModelChoice choice) => Get(choice).FileName;

    public static string ResolvePath(AsrModelChoice choice, string? modelsDirectory = null) =>
        Path.Combine(modelsDirectory ?? AsrRuntimePaths.ModelsDirectory, FileNameFor(choice));
}
