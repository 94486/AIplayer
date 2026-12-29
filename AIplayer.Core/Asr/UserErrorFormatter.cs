using AIplayer.Playback;

namespace AIplayer.Asr;

/// <summary>
/// Maps technical failures to stable localization keys so raw exception text and
/// developer codes such as LLM_ERROR never leak into normal user-facing status or dialogs.
/// The original exception is still written to app.jsonl by the caller.
/// </summary>
public static class UserErrorFormatter
{
    public static string AsrStatusKey(AsrWorkerException exception) => exception.Code switch
    {
        "MODEL_NOT_FOUND" => "ErrorAsrModelMissing",
        "MODEL_FORMAT_ERROR" => "ErrorAsrModelFormat",
        "MODEL_LOAD_ERROR" or "MODEL_LOAD_OOM" => "ErrorAsrLoad",
        "MODEL_LOAD_BACKEND" => "ErrorAsrLoadBackend",
        "UNSUPPORTED_DEVICE" or "UNSUPPORTED_PRECISION" => "ErrorAsrConfiguration",
        "TRANSCRIBE_ERROR" => "ErrorAsrTranscribe",
        _ => "ErrorAsrGeneric"
    };

    public static string PlaybackStatusKey(string? code) => code switch
    {
        PlaybackErrorCodes.Network => "ErrorPlaybackNetwork",
        PlaybackErrorCodes.LibraryMissing => "ErrorPlaybackLibraryMissing",
        PlaybackErrorCodes.LibraryArchitecture => "ErrorPlaybackLibraryArchitecture",
        _ => "ErrorPlaybackGeneric"
    };

    public static string MessageKey(Exception exception) => exception switch
    {
        AsrWorkerException asr => AsrStatusKey(asr),
        AIplayer.Llm.LlmProviderException => "ErrorTranslationProvider",
        HttpRequestException or TaskCanceledException => "ErrorNetworkOrTimeout",
        IOException or UnauthorizedAccessException => "ErrorFileAccess",
        _ => "ErrorAiGeneric"
    };
}