using AIplayer.Settings;

namespace AIplayer.Llm;

/// <summary>
/// VoxNexus-MT provider. It is an offline dedicated translation model, so the
/// general LLM generation surface is intentionally unsupported; LlmService routes
/// translation calls directly to the translator.
/// </summary>
public sealed class VoxNexusProvider : ILlmProvider
{
    private readonly IVoxNexusTranslator _translator;
    private readonly VoxNexusRuntimeOptions _options;

    internal VoxNexusProvider(IVoxNexusTranslator translator, VoxNexusRuntimeOptions? options = null)
    {
        _translator = translator;
        _options = options ?? new VoxNexusRuntimeOptions();
    }

    public VoxNexusProvider(VoxNexusRuntimeOptions? options = null)
    {
        _options = options ?? new VoxNexusRuntimeOptions();
        _translator = VoxNexusEngineCache.Acquire(_options);
    }

    public string Id => "VoxNexus";
    public string DisplayName => "VoxNexus";
    public string AccelerationLabel => _translator.AccelerationLabel;
    internal IVoxNexusTranslator Translator => _translator;
    public LlmProviderCapabilities Capabilities { get; } = new(false, false, false, false, false, false);

    public Task<IReadOnlyList<LlmModel>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        var modelId = string.IsNullOrWhiteSpace(_options.ModelPath) ? LlmSettings.DefaultVoxNexusModel : Path.GetFileNameWithoutExtension(_options.ModelPath);
        LlmModel[] models = [new LlmModel(modelId, "VoxNexus-MT-0.6B Q4_0")];
        return Task.FromResult<IReadOnlyList<LlmModel>>(models);
    }

    public Task<string> TranslateAsync(string text, string? sourceLanguage, string targetLanguage, Action<string>? onDelta, CancellationToken cancellationToken) =>
        _translator.TranslateAsync(text, sourceLanguage, targetLanguage, onDelta, cancellationToken);

    public Task<string> GenerateAsync(string model, string systemPrompt, string userPrompt, LlmGenerationOptions options, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("VoxNexus is a dedicated translation model. Select it for subtitle translation; summaries, OCR and general chat need a general LLM provider.");
}

internal static class VoxNexusEngineCache
{
    private static readonly object Gate = new();
    private static readonly List<(string Key, VoxNexusTranslationEngine Engine)> Engines = [];

    public static VoxNexusTranslationEngine Acquire(VoxNexusRuntimeOptions options)
    {
        var model = VoxNexusRuntimePaths.ResolveModelPath(options.ModelPath);
        var runtime = VoxNexusRuntimePaths.ResolveRuntimeDirectory(options.RuntimeDirectory);
        var key = $"{runtime}|{model}|{options.Acceleration}|{options.Threads?.ToString() ?? "auto"}";
        lock (Gate)
        {
            foreach (var item in Engines)
                if (string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase)) return item.Engine;
            var normalized = new VoxNexusRuntimeOptions
            {
                RuntimeDirectory = runtime,
                ModelPath = model,
                Acceleration = options.Acceleration,
                Threads = options.Threads
            };
            var engine = new VoxNexusTranslationEngine(normalized);
            Engines.Add((key, engine));
            // Keep the cache tiny: old configurations are disposed once idle
            // workers have been released or immediately here.
            while (Engines.Count > 4)
            {
                Engines[0].Engine.Dispose();
                Engines.RemoveAt(0);
            }
            return engine;
        }
    }

    public static void ShutdownAll()
    {
        lock (Gate)
        {
            foreach (var item in Engines) item.Engine.Dispose();
            Engines.Clear();
        }
    }
}
