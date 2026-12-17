using System.Text.Json;

namespace AIplayer.Asr;

internal sealed record DependencyFile(string Component, string Path, long Bytes, string Sha256);

internal static class DependencyManifest
{
    internal const string ResourceName = "AIplayer.Core.dependencies.json";

    internal static IReadOnlyDictionary<string, DependencyFile> LoadEmbedded()
    {
        using var stream = typeof(DependencyManifest).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded dependency manifest '{ResourceName}' was not found.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    internal static IReadOnlyDictionary<string, DependencyFile> Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("schemaVersion", out var schema) || !schema.TryGetInt32(out var schemaVersion) || schemaVersion != 1)
            throw new FormatException("Unsupported dependencies manifest schemaVersion.");
        if (!document.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            throw new FormatException("Dependencies manifest is missing the files array.");

        var result = new Dictionary<string, DependencyFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in files.EnumerateArray())
        {
            var component = item.TryGetProperty("component", out var componentProperty) ? componentProperty.GetString() ?? string.Empty : string.Empty;
            var path = item.TryGetProperty("path", out var pathProperty) ? pathProperty.GetString() : null;
            if (string.IsNullOrWhiteSpace(path)) throw new FormatException("Dependency entry is missing its path.");
            if (!item.TryGetProperty("bytes", out var bytesProperty) || !bytesProperty.TryGetInt64(out var bytes) || bytes <= 0)
                throw new FormatException($"Dependency entry '{path}' has an invalid byte length.");
            var sha256 = item.TryGetProperty("sha256", out var shaProperty) ? shaProperty.GetString() ?? string.Empty : string.Empty;
            if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
                throw new FormatException($"Dependency entry '{path}' has an invalid sha256.");
            if (!result.TryAdd(path, new DependencyFile(component, path, bytes, sha256.ToLowerInvariant())))
                throw new FormatException($"Dependency manifest contains duplicate path '{path}'.");
        }
        return result;
    }
}