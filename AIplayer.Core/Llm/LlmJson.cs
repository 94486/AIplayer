using System.Text.Encodings.Web;
using System.Text.Json;

namespace AIplayer.Llm;

internal static class LlmJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
