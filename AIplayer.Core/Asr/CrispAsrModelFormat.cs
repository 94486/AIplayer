using System.Text;

namespace AIplayer.Asr;

/// <summary>
/// Reads only the GGUF header/metadata needed to distinguish a CrispASR
/// Cohere Transcribe 2.0 model (architecture=cohere_v2), Qwen3-ASR 1.7B
/// (architecture=qwen3asr) from Parakeet (architecture=parakeet*) and
/// unrelated GGUF models.
/// </summary>
internal static class CrispAsrModelFormat
{
    private const uint GgufMagic = 0x46554747; // ASCII "GGUF" in little endian.
    private const uint GgufVersion2 = 2;
    private const uint GgufVersion3 = 3;
    private const ulong MaxMetadataEntries = 100_000;
    private const ulong MaxStringBytes = 16 * 1024 * 1024;

    public static bool IsGgufFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[4];
            return stream.Read(header) == 4 && BitConverter.ToUInt32(header) == GgufMagic;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsCohereTranscribeModel(string path) => DetectKind(path) == AsrModelKind.CohereTranscribe2;

    public static bool IsParakeetModel(string path) => DetectKind(path) == AsrModelKind.Parakeet;

    public static bool IsModelFor(string path, AsrModelChoice choice) => DetectKind(path) == AsrModels.KindOf(choice);

    public static AsrModelKind DetectKind(string path)
    {
        try { return KindFromArchitecture(ReadArchitecture(path)); }
        catch { return AsrModelKind.Unknown; }
    }

    public static void ValidateCrispAsrCohereModel(string path) => ValidateModel(path, AsrModelChoice.CohereTranscribe2B);

    /// <summary>
    /// Validates that a GGUF file is supported by CrispASR and matches the
    /// selected model family. The native runtime still auto-detects its backend
    /// from the same architecture metadata.
    /// </summary>
    public static AsrModelKind ValidateModel(string path, AsrModelChoice? expected = null)
    {
        string architecture;
        try
        {
            architecture = ReadArchitecture(path);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or EndOfStreamException)
        {
            throw new InvalidDataException($"The speech recognition model is not a readable GGUF file: {path}", exception);
        }

        var kind = KindFromArchitecture(architecture);
        if (kind == AsrModelKind.Unknown)
        {
            throw new InvalidOperationException(
                $"The model '{path}' has unsupported GGUF architecture '{architecture}'. " +
                "CrispASR supports Cohere Transcribe 2.0 (architecture=cohere_v2), Qwen3-ASR 1.7B (architecture=qwen3asr) and Parakeet (architecture=parakeet).");
        }

        if (expected is { } choice)
        {
            var expectedKind = AsrModels.KindOf(choice);
            if (kind != expectedKind)
            {
                var expectedName = choice switch
                {
                    AsrModelChoice.ParakeetTdt06B => "Parakeet TDT 0.6B v3 Q4",
                    AsrModelChoice.Qwen3Asr17B => "Qwen3-ASR 1.7B Q4",
                    _ => "Cohere Transcribe 2.0 2B Q4"
                };
                var actualName = kind switch
                {
                    AsrModelKind.Parakeet => "Parakeet",
                    AsrModelKind.Qwen3Asr => "Qwen3-ASR",
                    _ => "Cohere Transcribe 2.0"
                };
                throw new InvalidOperationException(
                    $"The selected speech recognition model is {expectedName}, but '{path}' is a {actualName} GGUF. " +
                    "Select the matching model in Settings or run the ASR installer again.");
            }
        }

        return kind;
    }

    private static AsrModelKind KindFromArchitecture(string architecture)
    {
        if (architecture.StartsWith("cohere", StringComparison.OrdinalIgnoreCase))
            return AsrModelKind.CohereTranscribe2;
        if (architecture.StartsWith("qwen3", StringComparison.OrdinalIgnoreCase))
            return AsrModelKind.Qwen3Asr;
        if (architecture.StartsWith("parakeet", StringComparison.OrdinalIgnoreCase))
            return AsrModelKind.Parakeet;
        return AsrModelKind.Unknown;
    }

    public static string ReadArchitecture(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A GGUF path is required.", nameof(path));

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.SequentialScan);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: false);

        if (reader.ReadUInt32() != GgufMagic)
            throw new InvalidDataException("The file does not have a GGUF header.");

        var version = reader.ReadUInt32();
        if (version is not GgufVersion2 and not GgufVersion3)
            throw new InvalidDataException($"Unsupported GGUF version {version}.");

        _ = reader.ReadUInt64(); // tensor count
        var metadataCount = reader.ReadUInt64();
        if (metadataCount > MaxMetadataEntries)
            throw new InvalidDataException($"The GGUF metadata count is invalid: {metadataCount}.");

        for (ulong index = 0; index < metadataCount; index++)
        {
            var key = ReadString(reader);
            var type = reader.ReadUInt32();
            if (key.Equals("general.architecture", StringComparison.Ordinal))
            {
                if (type != 8) throw new InvalidDataException("GGUF general.architecture is not a string.");
                return ReadString(reader);
            }

            SkipValue(reader, type);
        }

        throw new InvalidDataException("GGUF metadata does not contain general.architecture.");
    }

    private static string ReadString(BinaryReader reader)
    {
        var length = reader.ReadUInt64();
        if (length > MaxStringBytes || length > int.MaxValue)
            throw new InvalidDataException($"GGUF string length is invalid: {length}.");

        var bytes = reader.ReadBytes((int)length);
        if (bytes.Length != (int)length) throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes);
    }

    private static void SkipString(BinaryReader reader)
    {
        var length = reader.ReadUInt64();
        if (length > (ulong)long.MaxValue) throw new InvalidDataException("GGUF string length is invalid.");
        SkipBytes(reader, (long)length);
    }

    private static void SkipValue(BinaryReader reader, uint type)
    {
        switch (type)
        {
            case 0: _ = reader.ReadByte(); break;    // uint8
            case 1: _ = reader.ReadSByte(); break;   // int8
            case 2: _ = reader.ReadUInt16(); break; // uint16
            case 3: _ = reader.ReadInt16(); break;  // int16
            case 4: _ = reader.ReadUInt32(); break; // uint32
            case 5: _ = reader.ReadInt32(); break;  // int32
            case 6: _ = reader.ReadSingle(); break; // float32
            case 7: _ = reader.ReadBoolean(); break;
            case 8: SkipString(reader); break;
            case 9:
            {
                var elementType = reader.ReadUInt32();
                var count = reader.ReadUInt64();
                if (count > MaxMetadataEntries * 10) throw new InvalidDataException("GGUF array length is invalid.");
                for (ulong index = 0; index < count; index++) SkipValue(reader, elementType);
                break;
            }
            case 10: _ = reader.ReadUInt64(); break; // uint64
            case 11: _ = reader.ReadInt64(); break;  // int64
            case 12: _ = reader.ReadDouble(); break; // float64
            default: throw new InvalidDataException($"Unknown GGUF metadata value type {type}.");
        }
    }

    private static void SkipBytes(BinaryReader reader, long count)
    {
        if (count < 0 || reader.BaseStream.Position > reader.BaseStream.Length - count)
            throw new EndOfStreamException();
        reader.BaseStream.Seek(count, SeekOrigin.Current);
    }
}
