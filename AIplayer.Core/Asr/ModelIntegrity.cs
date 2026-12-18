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
    private const long Qwen3Bytes = 1_607_208_832;
    private const string Qwen3Sha256 = "c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626";

    private const long Qwen3LiteBytes = 669_367_968;
    private const string Qwen3LiteSha256 = "968e5695eaa8a6cafa2da1e080869072fdba8f3509c4b8dc1f489d519629bc91";

    private const long AlignerBytes = 985_594_624;
    private const string AlignerSha256 = "539df5dd0fe1721e378ac13bfac9a26b1260dafb62d892c518c1f21244762636";

    private const long ParakeetBytes = 417_894_912;
    private const string ParakeetSha256 = "addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1";

    private const long VoxNexusBytes = 362_850_848;
    private const string VoxNexusSha256 = "8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97";

    /// <summary>Returns the pinned identity for a model file name, or null when the file is not pinned.</summary>
    public static ExpectedFile? Find(string fileName) => Path.GetFileName(fileName) switch
    {
        AsrModels.Qwen3FileName => new ExpectedFile(Qwen3Bytes, Qwen3Sha256),
        AsrModels.Qwen3LiteFileName => new ExpectedFile(Qwen3LiteBytes, Qwen3LiteSha256),
        AsrModels.AlignerFileName => new ExpectedFile(AlignerBytes, AlignerSha256),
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