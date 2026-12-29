namespace AIplayer.Asr;

/// <summary>
/// Speech recognition models supported by AIplayer 3.5. The two complete
/// offline resource packs ship either Cohere Transcribe 2.0 2B or Qwen3-ASR
/// 1.7B, both alongside Parakeet TDT 0.6B v3. Legacy Qwen3-ASR 0.6B is retired;
/// old settings referencing it migrate to the installed main model/Parakeet.
/// </summary>
public enum AsrModelChoice
{
    // Keep the historical numeric values so numeric legacy settings.json files
    // still deserialize to the model they meant on 3.4.x.
    Qwen3Asr17B = 0,
    ParakeetTdt06B = 1,
    CohereTranscribe2B = 2
}

/// <summary>Native backend family detected from GGUF metadata.</summary>
public enum AsrModelKind
{
    Unknown,
    CohereTranscribe2,
    Qwen3Asr,
    Parakeet
}

public sealed record AsrModelDescriptor(
    AsrModelChoice Choice,
    string FileName,
    string DisplayName,
    string Description,
    string DownloadUrl,
    long MinimumFileBytes)
{
    public string ShortLabel => Choice switch
    {
        AsrModelChoice.CohereTranscribe2B => "Cohere 2.0 2B Q4",
        AsrModelChoice.Qwen3Asr17B => "Qwen3-ASR 1.7B Q4",
        AsrModelChoice.ParakeetTdt06B => "Parakeet TDT 0.6B v3 Q4",
        _ => DisplayName
    };
}

public static class AsrModels
{
    public const string Cohere2BFileName = "cohere-transcribe-2-q4_k.gguf";
    public const string Qwen3Asr17BFileName = "Qwen3-ASR-1.7B-Q4_K_M.gguf";
    public const string ParakeetFileName = "parakeet-tdt-0.6b-v3-Q4_K_M.gguf";

    public static AsrModelDescriptor Cohere2B { get; } = new(
        AsrModelChoice.CohereTranscribe2B,
        Cohere2BFileName,
        "Cohere Transcribe 2.0 2B Q4_K",
        "14 languages incl. Mandarin, English, Japanese and Korean; native word timestamps.",
        "https://huggingface.co/cstr/cohere-transcribe-2.0-GGUF/resolve/main/cohere-transcribe-2-q4_k.gguf?download=true",
        MinimumFileBytes: 1024L * 1024 * 1024);

    public static AsrModelDescriptor Qwen3Asr17B { get; } = new(
        AsrModelChoice.Qwen3Asr17B,
        Qwen3Asr17BFileName,
        "Qwen3-ASR 1.7B Q4_K_M",
        "30 languages and Chinese dialects; segment-level timestamps with automatic sentence segmentation.",
        "https://huggingface.co/cstr/qwen3-asr-1.7b-GGUF/resolve/main/qwen3-asr-1.7b-q4_k.gguf?download=true",
        MinimumFileBytes: 1200L * 1024 * 1024);

    public static AsrModelDescriptor Parakeet { get; } = new(
        AsrModelChoice.ParakeetTdt06B,
        ParakeetFileName,
        "Parakeet TDT 0.6B v3 Q4_K_M",
        "25 European languages with automatic language detection and native word timestamps.",
        "https://huggingface.co/cstr/parakeet-tdt-0.6b-v3-GGUF/resolve/main/parakeet-tdt-0.6b-v3-q4_k.gguf?download=true",
        MinimumFileBytes: 300L * 1024 * 1024);

    private static readonly AsrModelDescriptor[] AllModels = [Cohere2B, Qwen3Asr17B, Parakeet];
    public static IReadOnlyList<AsrModelDescriptor> All => AllModels;

    public static AsrModelDescriptor Get(AsrModelChoice choice) => choice switch
    {
        AsrModelChoice.Qwen3Asr17B => Qwen3Asr17B,
        AsrModelChoice.ParakeetTdt06B => Parakeet,
        _ => Cohere2B
    };

    public static AsrModelKind KindOf(AsrModelChoice choice) => choice switch
    {
        AsrModelChoice.ParakeetTdt06B => AsrModelKind.Parakeet,
        AsrModelChoice.Qwen3Asr17B => AsrModelKind.Qwen3Asr,
        _ => AsrModelKind.CohereTranscribe2
    };

    public static AsrModelChoice FromFileName(string? pathOrFileName)
    {
        var fileName = Path.GetFileName(pathOrFileName ?? string.Empty);
        if (fileName.Contains("parakeet", StringComparison.OrdinalIgnoreCase))
            return AsrModelChoice.ParakeetTdt06B;
        if (fileName.Contains("qwen", StringComparison.OrdinalIgnoreCase))
        {
            // Qwen3-ASR 0.6B is retired; a legacy 0.6B path migrates to Cohere 2B,
            // the default main model carried by the Cohere pack.
            if (fileName.Contains("0.6b", StringComparison.OrdinalIgnoreCase) ||
                fileName.Contains("0_6b", StringComparison.OrdinalIgnoreCase))
                return AsrModelChoice.CohereTranscribe2B;
            return AsrModelChoice.Qwen3Asr17B;
        }
        if (fileName.Contains("nano", StringComparison.OrdinalIgnoreCase))
            return AsrModelChoice.CohereTranscribe2B;
        return AsrModelChoice.CohereTranscribe2B;
    }

    public static string FileNameFor(AsrModelChoice choice) => Get(choice).FileName;

    public static string ResolvePath(AsrModelChoice choice, string? modelsDirectory = null) =>
        Path.Combine(modelsDirectory ?? AsrRuntimePaths.ModelsDirectory, FileNameFor(choice));
}