using AIplayer.Llm.Providers;
using AIplayer.Network;

namespace AIplayer.Llm;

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
        var isLocal = isUnsloth || isLlamaCpp || isHyMt3 || isVoxNexus || provider.Equals("Ollama", StringComparison.OrdinalIgnoreCase) || provider.Equals("LM Studio", StringComparison.OrdinalIgnoreCase);
        var isKeyOptional = provider.Equals("OpenCodeZen", StringComparison.OrdinalIgnoreCase);
        var key = explicitApiKey;
        if (key is null) key = credentials.Read(CredentialIdentifier.ForLlm(provider))?.Secret;
        if (key is null && isUnsloth && !provider.Equals("Unsloth", StringComparison.OrdinalIgnoreCase))
            key = credentials.Read(CredentialIdentifier.ForLlm("Unsloth"))?.Secret;
        if (!isLocal && !isKeyOptional && string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException($"No API key is stored for {provider}.");

        if (isVoxNexus)
            return new VoxNexusProvider(new VoxNexusRuntimeOptions
            {
                ModelPath = voxNexusModelPath,
                RuntimeDirectory = voxNexusRuntimeDirectory,
                Acceleration = voxNexusAcceleration ?? Settings.VoxNexusAcceleration.Auto
            });

        // A custom endpoint only applies to providers that run on this machine.
        var baseUri = isLocal ? ParseBaseUri(baseUrl) : null;
        var providerId = isLlamaCpp ? "llama.cpp" : isHyMt3 ? "Hy-MT3" : provider;
        return providerId switch
        {
            "Google" => new GoogleProvider(key!),
            "OllamaCloud" => new OllamaCloudProvider(key!),
            "OpenCodeGo" => new OpenCodeGoProvider(key!),
            "OpenCodeZen" => new OpenCodeZenProvider(key),
            "Ollama" => new OllamaProvider(key, baseUri),
            "LM Studio" => new LmStudioProvider(key, baseUri),
            "llama.cpp" => new LlamaCppProvider(key, baseUri),
            "Hy-MT3" => new HyMt3Provider(key, baseUri),
            _ => new UnslothProvider(key, baseUri)
        };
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
