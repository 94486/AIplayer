using System.Security.Cryptography;
using AIplayer.Llm;

namespace AIplayer.Asr;

/// <summary>Pinned identity of a model file: exact byte length plus lowercase SHA-256.</summary>
public sealed record ExpectedFile(long Bytes, string Sha256);

/// <summary>
/// Pinned sizes and SHA-256 digests for the models the installer provisions.
/// The digests match dependencies.json (the single source of truth for release
/// artifacts); update both together when a model is upgraded.
/// </summary>
public static class ModelIntegrity
{
    private const long Cohere2BBytes = 1_251_917_792;
    private const string Cohere2BSha256 = "1d20179c4e6a1025b88be8b688e0fd3889064d81e78ba035c5dc9d1e1a722960";

    private const long Qwen3Asr17BBytes = 1_607_208_832;
    private const string Qwen3Asr17BSha256 = "c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626";

    private const long ParakeetBytes = 417_894_912;
    private const string ParakeetSha256 = "addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1";

    private const long VoxNexusBytes = 362_850_848;
    private const string VoxNexusSha256 = "8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97";

    /// <summary>Returns the pinned identity for a model file name, or null when the file is not pinned.</summary>
    public static ExpectedFile? Find(string fileName) => Path.GetFileName(fileName) switch
    {
        AsrModels.Cohere2BFileName => new ExpectedFile(Cohere2BBytes, Cohere2BSha256),
        AsrModels.Qwen3Asr17BFileName => new ExpectedFile(Qwen3Asr17BBytes, Qwen3Asr17BSha256),
        AsrModels.ParakeetFileName => new ExpectedFile(ParakeetBytes, ParakeetSha256),
        VoxNexusRuntimePaths.ModelFileName => new ExpectedFile(VoxNexusBytes, VoxNexusSha256),
        _ => null
    };

    /// <summary>Checks that <paramref name="path"/> exists with the exact size and SHA-256 of <paramref name="expected"/>.</summary>
    public static bool Matches(string path, ExpectedFile expected)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != expected.Bytes) return false;
        return string.Equals(ComputeSha256(path), expected.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public static string ComputeSha256(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}