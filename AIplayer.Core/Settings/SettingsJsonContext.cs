using System.Text.Json.Serialization;

namespace AIplayer.Settings;

/// <summary>
/// Source-generated serializer metadata for the settings graph. Reflection-based
/// serialization of AppSettings costs ~70 ms of first-use metadata/JIT work on the
/// startup path; generating it at build time removes that cost from every launch
/// and keeps trimming/AOT compatibility open for the Core library.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}