using AIplayer.Llm.Providers;
using AIplayer.Network;

namespace AIplayer.Llm;

/// <summary>
/// Creates providers for local inference endpoints only. Legacy cloud provider
/// names are migrated to VoxNexus by <see cref="Settings.SettingsService"/> and
/// are intentionally rejected here.
/// </summary>
public sealed class LlmProviderFactory(ICredentialService credentials)
{
    public ILlmProvider Create(string provider, string? explicitApiKey = null, string? baseUrl = null,
        string? voxNexusModelPath = null, string? voxNexusRuntimeDirectory = null,
        Settings.VoxNexusAcceleration? voxNexusAcceleration = null)
    {
        var isUnsloth = provider.Equals("Unsloth Desktop", StringComparison.OrdinalIgnoreCase) || provider.Equals("Unsloth", StringComparison.OrdinalIgnoreCase);
        var isLlamaCpp = provider.Equals("llama.cpp", StringComparison.OrdinalIgnoreCase) || provider.Equals("LlamaCpp", StringComparison.OrdinalIgnoreCase);
        var isHyMt3 = provider.Equals("Hy-MT3", StringComparison.OrdinalIgnoreCase) || provider.Equals("HyMT3", StringComparison.OrdinalIgnoreCase);
        var isVoxNexus = provider.Equals("VoxNexus", StringComparison.OrdinalIgnoreCase) || provider.Equals("VoxNexus MT", StringComparison.OrdinalIgnoreCase);
        var isOllama = provider.Equals("Ollama", StringComparison.OrdinalIgnoreCase);
        var isLmStudio = provider.Equals("LM Studio", StringComparison.OrdinalIgnoreCase);
        if (!isUnsloth && !isLlamaCpp && !isHyMt3 && !isVoxNexus && !isOllama && !isLmStudio)
            throw new InvalidOperationException($"Unsupported local LLM provider: {provider}.");

        var key = explicitApiKey;
        if (key is null) key = credentials.Read(CredentialIdentifier.ForLlm(provider))?.Secret;
        if (key is null && isUnsloth && !provider.Equals("Unsloth", StringComparison.OrdinalIgnoreCase))
            key = credentials.Read(CredentialIdentifier.ForLlm("Unsloth"))?.Secret;

        if (isVoxNexus)
            return new VoxNexusProvider(new VoxNexusRuntimeOptions
            {
                ModelPath = voxNexusModelPath,
                RuntimeDirectory = voxNexusRuntimeDirectory,
                Acceleration = voxNexusAcceleration ?? Settings.VoxNexusAcceleration.Auto
            });

        var baseUri = ParseBaseUri(baseUrl);
        if (isLlamaCpp) return new LlamaCppProvider(key, baseUri);
        if (isHyMt3) return new HyMt3Provider(key, baseUri);
        if (isOllama) return new OllamaProvider(key, baseUri);
        if (isLmStudio) return new LmStudioProvider(key, baseUri);
        return new UnslothProvider(key, baseUri);
    }

    public ILlmProvider Create(Settings.LlmSettings settings, string? explicitApiKey = null) =>
        Create(settings.Provider, explicitApiKey, settings.BaseUrl,
            settings.VoxNexusModelPath, settings.VoxNexusRuntimeDirectory, settings.VoxNexusAcceleration);

    private static Uri? ParseBaseUri(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        // Accept "127.0.0.1:8080/v1/" the same way as a full URL.
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            ? uri
            : null;
    }
}