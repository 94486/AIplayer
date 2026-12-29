using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIplayer.Asr;

/// <summary>
/// Persists the active ASR choice as a readable enum name while accepting legacy
/// 3.4.x Qwen3 enum names and numeric values so copied settings survive migration.
/// Legacy Qwen3-ASR 0.6B values map to Cohere 2B (the 0.6B model is retired).
/// </summary>
public sealed class AsrModelChoiceJsonConverter : JsonConverter<AsrModelChoice>
{
    public override AsrModelChoice Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var numeric))
        {
            return numeric switch
            {
                0 => AsrModelChoice.Qwen3Asr17B,
                1 => AsrModelChoice.ParakeetTdt06B,
                2 => AsrModelChoice.CohereTranscribe2B,
                _ => throw new JsonException($"Unknown speech recognition model value: {numeric}.")
            };
        }

        if (reader.TokenType == JsonTokenType.String)
        {
            var value = reader.GetString();
            return value?.Trim().ToLowerInvariant() switch
            {
                "coheretranscribe2b" or "cohere2b" or "cohere-transcribe-2b" => AsrModelChoice.CohereTranscribe2B,
                "coheretranscribenano" or "coherenano" or "cohere-nano" => AsrModelChoice.CohereTranscribe2B,
                "qwen3asr17b" or "qwen3asr" or "qwen3-asr-1.7b" => AsrModelChoice.Qwen3Asr17B,
                "qwen3asr06b" or "qwen3-asr-0.6b" => AsrModelChoice.CohereTranscribe2B,
                "parakeettdt06b" or "parakeet" => AsrModelChoice.ParakeetTdt06B,
                _ => throw new JsonException($"Unknown speech recognition model: '{value}'.")
            };
        }

        throw new JsonException($"Unexpected JSON token {reader.TokenType} for {nameof(AsrModelChoice)}.");
    }

    public override void Write(Utf8JsonWriter writer, AsrModelChoice value, JsonSerializerOptions options)
        => writer.WriteStringValue(value.ToString());
}