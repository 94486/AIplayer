using System.Diagnostics;
using AIplayer.Asr;
using AIplayer.Diagnostics;
using AIplayer.Llm;
using AIplayer.Network;

namespace AIplayer.Tests;

public sealed class ModelIntegrityTests
{
    [Theory]
    [InlineData("cohere-transcribe-2-q4_k.gguf", 1_251_917_792L, "1d20179c4e6a1025b88be8b688e0fd3889064d81e78ba035c5dc9d1e1a722960")]
    [InlineData("Qwen3-ASR-1.7B-Q4_K_M.gguf", 1_607_208_832L, "c63ddb13133829495c8317f5135b2b3a81dd5e4c5f9e3691f5e18c1b87ed8626")]
    [InlineData("parakeet-tdt-0.6b-v3-Q4_K_M.gguf", 417_894_912L, "addef407ab841eef45739e78920fd8c00e63f78eaa823c490e600e0ab58080a1")]
    [InlineData("VoxNexus-MT-0.6B-Q4_0.gguf", 362_850_848L, "8e5bb02399d158d5d4ddf0f9a705115b60d8c2af4f301de43d2bcea7e2b9cd97")]
    public void FindReturnsPinnedIdentity(string fileName, long bytes, string sha256)
    {
        var expected = ModelIntegrity.Find(fileName);
        Assert.NotNull(expected);
        Assert.Equal(bytes, expected.Bytes);
        Assert.Equal(sha256, expected.Sha256);
    }

    [Fact]
    public void FindAcceptsFullPathsAndRejectsUnknownOrNull()
    {
        Assert.Equal(ModelIntegrity.Find(AsrModels.Cohere2BFileName), ModelIntegrity.Find(@"D:\asr-worker\models\" + AsrModels.Cohere2BFileName));
        Assert.Equal(ModelIntegrity.Find(VoxNexusRuntimePaths.ModelFileName), ModelIntegrity.Find("/models/" + VoxNexusRuntimePaths.ModelFileName));
        Assert.Null(ModelIntegrity.Find("not-a-pinned-model.gguf"));
        Assert.Null(ModelIntegrity.Find(""));
        Assert.Null(ModelIntegrity.Find(null!));
    }

    [Fact]
    public void MatchesChecksSizeAndSha256IgnoringCase()
    {
        var directory = Path.Combine(Path.GetTempPath(), "aiplayer-integrity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "sample.bin");
            File.WriteAllBytes(path, [1, 2, 3, 4, 5]);
            var sha = ModelIntegrity.ComputeSha256(path);
            Assert.Equal(64, sha.Length);
            Assert.Equal(sha.ToLowerInvariant(), sha);

            Assert.True(ModelIntegrity.Matches(path, new ExpectedFile(5, sha)));
            Assert.True(ModelIntegrity.Matches(path, new ExpectedFile(5, sha.ToUpperInvariant())));
            Assert.False(ModelIntegrity.Matches(path, new ExpectedFile(6, sha)));
            Assert.False(ModelIntegrity.Matches(path, new ExpectedFile(5, new string('0', 64))));
            Assert.False(ModelIntegrity.Matches(Path.Combine(directory, "missing.bin"), new ExpectedFile(5, sha)));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

public sealed class ChildProcessJobTests
{
    [Fact]
    public void TryAttachRejectsNull()
    {
        Assert.False(ChildProcessJob.TryAttach(null));
    }

    [Fact]
    public void TryAttachBindsRunningWindowsChildProcess()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 6 127.0.0.1 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        });
        Assert.NotNull(process);
        try
        {
            Assert.True(ChildProcessJob.TryAttach(process));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
    }
}

public sealed class SharedHttpClientTests
{
    [Fact]
    public void DefaultClientUsesFiveMinuteTimeoutAndNoBaseAddress()
    {
        using var client = SharedHttpClient.Create();
        Assert.Equal(TimeSpan.FromMinutes(5), client.Timeout);
        Assert.Null(client.BaseAddress);
    }

    [Fact]
    public void CustomTimeoutAndBaseAddressAreApplied()
    {
        using var client = SharedHttpClient.Create(TimeSpan.FromSeconds(12), new Uri("https://example.invalid/api/"));
        Assert.Equal(TimeSpan.FromSeconds(12), client.Timeout);
        Assert.Equal(new Uri("https://example.invalid/api/"), client.BaseAddress);
    }

    [Fact]
    public void ClientsKeepIndependentHeadersAndSurviveDisposal()
    {
        using (var first = SharedHttpClient.Create())
        {
            first.DefaultRequestHeaders.Add("X-AIplayer-Test", "first");
            using var second = SharedHttpClient.Create();
            Assert.False(second.DefaultRequestHeaders.Contains("X-AIplayer-Test"));
        }

        // Disposing a client must not dispose the process-wide handler.
        using var afterDispose = SharedHttpClient.Create();
        Assert.Equal(TimeSpan.FromMinutes(5), afterDispose.Timeout);
    }
}