using AIplayer.Settings;

namespace AIplayer.Asr;

/// <summary>Effective model selection after checking installed model files.</summary>
public sealed record ResolvedAsrModel(
    AsrModelChoice Requested,
    AsrModelChoice Effective,
    string ModelPath)
{
    public bool FellBack => Requested != Effective;
}

/// <summary>
/// Resolves the ASR model that can actually run inside the current portable folder.
/// A folder may only contain the model from one of the two offline packs
/// (Cohere 2B pack or Qwen3 1.7B pack, both with Parakeet); falling back to an
/// installed main model — and only then to Parakeet — keeps subtitle generation
/// working instead of failing with MODEL_NOT_FOUND.
/// </summary>
public static class AsrModelAvailability
{
    public static bool IsModelFilePresent(string modelsDirectory, string fileName)
    {
        try
        {
            var file = new FileInfo(Path.Combine(modelsDirectory, fileName));
            return file.Exists && file.Length > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public static bool IsInstalled(AsrModelChoice choice, string modelsDirectory) =>
        IsModelFilePresent(modelsDirectory, AsrModels.FileNameFor(choice));

    public static AsrModelChoice[] FallbackOrder(bool preferCompact) =>
        [AsrModelChoice.CohereTranscribe2B, AsrModelChoice.Qwen3Asr17B, AsrModelChoice.ParakeetTdt06B];

    /// <summary>
    /// Chooses an installed usable model. Cohere 2B and Qwen3-ASR 1.7B are the two
    /// primary multilingual models; Parakeet is the European fallback shipped in
    /// both packs. Every supported model is self-contained.
    /// </summary>
    public static AsrModelChoice ResolveUsableChoice(
        AsrModelChoice requested,
        string modelsDirectory,
        bool preferCompact,
        Func<AsrModelChoice, bool>? modelInstalled = null)
    {
        modelInstalled ??= choice => IsInstalled(choice, modelsDirectory);
        if (modelInstalled(requested)) return requested;
        foreach (var candidate in FallbackOrder(preferCompact))
        {
            if (candidate != requested && modelInstalled(candidate)) return candidate;
        }
        return requested;
    }

    /// <summary>Kept for callers that need a compact tier hint; no compact main model is shipped in 3.5.</summary>
    public static bool PreferCompactModel(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.DevicePreset.VramMegabytes > 0)
            return settings.DevicePreset.VramMegabytes < AIplayer.Hardware.DevicePresetService.EightGigabyteThresholdMb;
        return !string.Equals(settings.DevicePreset.Tier, "nvidia-12gb-plus", StringComparison.OrdinalIgnoreCase);
    }

    public static ResolvedAsrModel ResolveForSettings(AppSettings settings, string workerDirectory)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var modelsDirectory = Path.Combine(workerDirectory, "models");
        var requested = settings.Asr.Model;
        var effective = ResolveUsableChoice(requested, modelsDirectory, PreferCompactModel(settings));
        if (!AsrLanguageSupport.SupportsLanguage(effective, settings.Asr.Language))
        {
            // Parakeet is English/European-only; when the user asks for Chinese,
            // Japanese or Korean, prefer an installed multilingual main model instead
            // of feeding CJK audio to Parakeet and returning garbage captions.
            foreach (var candidate in FallbackOrder(PreferCompactModel(settings)))
            {
                if (candidate == AsrModelChoice.ParakeetTdt06B || candidate == effective) continue;
                if (IsInstalled(candidate, modelsDirectory))
                {
                    effective = candidate;
                    break;
                }
            }
        }
        return new ResolvedAsrModel(requested, effective, AsrModels.FileNameFor(effective));
    }
}