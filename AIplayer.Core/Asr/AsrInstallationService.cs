using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http;
using AIplayer.Llm;

namespace AIplayer.Asr;

public sealed record AsrInstallationProgress(string Stage, string Message, double? Progress = null, long DownloadedBytes = 0, long TotalBytes = 0);

/// <summary>
/// Provisions the CrispASR runtime, FFmpeg and all bundled models in one pass:
/// Qwen3-ASR 1.7B / 0.6B (Q4_K_M), Qwen3 ForcedAligner 0.6B (Q8_0),
/// Parakeet TDT 0.6B v3 (Q4_K_M) and VoxNexus-MT 0.6B (Q4_0).
/// </summary>
public sealed class AsrInstallationService
{
    private const string AlignerModelUrl = "https://huggingface.co/cstr/qwen3-forced-aligner-0.6b-GGUF/resolve/main/qwen3-forced-aligner-0.6b-q8_0.gguf?download=true";

    // Keep the native runtime version aligned with the prebuilt runtime already
    // shipped by the application. The archive contains the complete bin folder,
    // including the CUDA and ggml DLLs required by crispasr.dll.
    private const string CrispAsrArchiveUrl = "https://github.com/CrispStrobe/CrispASR/releases/download/v0.8.29/libcrispasr-windows-x86_64-cuda.tar.gz";

    // Mismatch to resolve: this URL points to Gyan.dev's 9.0.1 essentials build,
    // whereas dependencies.json pins 2024-04-04-git-478d97f303 full_build (GPLv3).
    // VerifyRuntimeFiles rejects the 9.0.1 ZIP, so in-app FFmpeg setup currently
    // requires the pinned build (for example via the v1.1.0 offline resource pack).
    // See docs/COMPLIANCE_AUDIT.md §4.
    private const string FfmpegArchiveUrl = "https://www.gyan.dev/ffmpeg/builds/packages/ffmpeg-9.0.1-essentials_build.zip";

    private static readonly HttpClient SharedHttp = AIplayer.Network.SharedHttpClient.Create(Timeout.InfiniteTimeSpan);

    private readonly string _modelsDirectory;
    private readonly ResumableFileDownloader _downloader;

    /// <summary>The asr-worker folder the runtime, FFmpeg, and models are installed into.</summary>
    public string WorkerDirectory { get; }

    public AsrInstallationService(string? workerDirectory = null, HttpClient? httpClient = null)
    {
        WorkerDirectory = Path.GetFullPath(workerDirectory ?? AsrRuntimePaths.WorkerDirectory);
        _modelsDirectory = Path.Combine(WorkerDirectory, "models");
        _downloader = new ResumableFileDownloader(httpClient ?? SharedHttp);
    }

    public async Task InstallAsync(IProgress<AsrInstallationProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(WorkerDirectory);

        await EnsureCrispAsrAsync(0.0, 0.16, progress, cancellationToken).ConfigureAwait(false);
        progress?.Report(new("runtime-complete", "CrispASR", 0.16));

        await EnsureFfmpegAsync(0.16, 0.24, progress, cancellationToken).ConfigureAwait(false);
        progress?.Report(new("requirements-complete", "FFmpeg", 0.24));

        Directory.CreateDirectory(_modelsDirectory);
        await DownloadModelAsync("asr", AsrModels.Qwen3.DownloadUrl, AsrModels.Qwen3FileName, 0.24, 0.42, progress, cancellationToken,
            path => ModelFileIsValid(path, AsrModelChoice.Qwen3Asr17B, AsrModels.Qwen3.MinimumFileBytes)).ConfigureAwait(false);
        await DownloadModelAsync("asr-lite", AsrModels.Qwen3Lite.DownloadUrl, AsrModels.Qwen3LiteFileName, 0.42, 0.54, progress, cancellationToken,
            path => ModelFileIsValid(path, AsrModelChoice.Qwen3Asr06B, AsrModels.Qwen3Lite.MinimumFileBytes)).ConfigureAwait(false);
        await DownloadModelAsync("aligner", AlignerModelUrl, AsrRuntimePaths.AlignerModelFileName, 0.54, 0.60, progress, cancellationToken,
            path => new FileInfo(path).Length > 500L * 1024 * 1024 && CrispAsrModelFormat.IsGgufFile(path)).ConfigureAwait(false);
        await DownloadModelAsync("parakeet", AsrModels.Parakeet.DownloadUrl, AsrModels.ParakeetFileName, 0.60, 0.76, progress, cancellationToken,
            path => ModelFileIsValid(path, AsrModelChoice.ParakeetTdt06B, AsrModels.Parakeet.MinimumFileBytes)).ConfigureAwait(false);
        await DownloadModelAsync("voxnexus", VoxNexusRuntimePaths.ModelDownloadUrl, VoxNexusRuntimePaths.ModelFileName, 0.76, 0.94, progress, cancellationToken,
            path => CrispAsrModelFormat.IsGgufFile(path) && new FileInfo(path).Length > 100L * 1024 * 1024).ConfigureAwait(false);
        progress?.Report(new("complete", _modelsDirectory, 1.0));
    }

    private static bool ModelFileIsValid(string path, AsrModelChoice choice, long minimumBytes) =>
        new FileInfo(path).Length >= minimumBytes && CrispAsrModelFormat.IsModelFor(path, choice);

    private async Task EnsureCrispAsrAsync(double rangeStart, double rangeEnd,
                                           IProgress<AsrInstallationProgress>? progress,
                                           CancellationToken cancellationToken)
    {
        var runtimeDirectory = Path.Combine(WorkerDirectory, "crispasr");
        var library = Path.Combine(runtimeDirectory, "crispasr.dll");
        if (IsNonEmptyFile(library))
        {
            try
            {
                VerifyRuntimeFiles("crispasr", runtimeDirectory);
                progress?.Report(new("runtime-skipped", "CrispASR", rangeEnd));
                return;
            }
            catch (InvalidDataException)
            {
                // A partially extracted or mismatched runtime is repaired by reinstalling below.
            }
        }

        var archivePath = Path.Combine(WorkerDirectory, $".crispasr-{Guid.NewGuid():N}.tar.gz");
        var extractionDirectory = Path.Combine(WorkerDirectory, $".crispasr-extract-{Guid.NewGuid():N}");
        var stagingDirectory = Path.Combine(WorkerDirectory, $".crispasr-stage-{Guid.NewGuid():N}");
        try
        {
            await DownloadArchiveAsync("runtime", "CrispASR", CrispAsrArchiveUrl, archivePath,
                rangeStart, rangeEnd, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            Directory.CreateDirectory(extractionDirectory);
            ExtractTarGZip(archivePath, extractionDirectory);
            InstallCrispAsrFiles(extractionDirectory, stagingDirectory);
            if (!IsNonEmptyFile(Path.Combine(stagingDirectory, "crispasr.dll")))
                throw new InvalidOperationException("The downloaded CrispASR archive did not contain crispasr.dll.");
            VerifyRuntimeFiles("crispasr", stagingDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            CopyDirectory(stagingDirectory, runtimeDirectory);
        }
        finally
        {
            TryDeleteFile(archivePath);
            TryDeleteDirectory(extractionDirectory);
            TryDeleteDirectory(stagingDirectory);
        }
    }

    private async Task EnsureFfmpegAsync(double rangeStart, double rangeEnd,
                                         IProgress<AsrInstallationProgress>? progress,
                                         CancellationToken cancellationToken)
    {
        var existingPath = FindInstalledFfmpegPath(WorkerDirectory);
        if (existingPath is not null && IsNonEmptyFile(Path.Combine(WorkerDirectory, "ffmpeg", "ffmpeg.exe")))
        {
            try
            {
                VerifyRuntimeFiles("ffmpeg", Path.Combine(WorkerDirectory, "ffmpeg"));
                progress?.Report(new("requirements-skipped", "FFmpeg", rangeEnd));
                return;
            }
            catch (InvalidDataException)
            {
                // Repair a mismatched local runtime instead of trusting it.
            }
        }
        else if (existingPath is not null || FindFfmpegOnPath() is not null)
        {
            progress?.Report(new("requirements-skipped", "FFmpeg", rangeEnd));
            return;
        }

        var archivePath = Path.Combine(WorkerDirectory, $".ffmpeg-{Guid.NewGuid():N}.zip");
        var extractionDirectory = Path.Combine(WorkerDirectory, $".ffmpeg-extract-{Guid.NewGuid():N}");
        var stagingDirectory = Path.Combine(WorkerDirectory, $".ffmpeg-stage-{Guid.NewGuid():N}");
        var ffmpegDirectory = Path.Combine(WorkerDirectory, "ffmpeg");
        try
        {
            await DownloadArchiveAsync("requirements", "FFmpeg", FfmpegArchiveUrl, archivePath,
                rangeStart, rangeEnd, progress, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            Directory.CreateDirectory(extractionDirectory);
            ZipFile.ExtractToDirectory(archivePath, extractionDirectory, overwriteFiles: true);
            InstallFfmpegFiles(extractionDirectory, stagingDirectory);
            if (!IsNonEmptyFile(Path.Combine(stagingDirectory, "ffmpeg.exe")))
                throw new InvalidOperationException("The downloaded FFmpeg archive did not contain ffmpeg.exe.");
            VerifyRuntimeFiles("ffmpeg", stagingDirectory);
            cancellationToken.ThrowIfCancellationRequested();
            CopyDirectory(stagingDirectory, ffmpegDirectory);
        }
        finally
        {
            TryDeleteFile(archivePath);
            TryDeleteDirectory(extractionDirectory);
            TryDeleteDirectory(stagingDirectory);
        }
    }

    private async Task DownloadArchiveAsync(string stage, string displayName, string url, string destination,
                                             double rangeStart, double rangeEnd,
                                             IProgress<AsrInstallationProgress>? progress,
                                             CancellationToken cancellationToken)
    {
        await DownloadFileAsync(stage, displayName, url, destination, rangeStart, rangeEnd, progress, cancellationToken).ConfigureAwait(false);
    }

    private async Task DownloadFileAsync(string stage, string displayName, string url, string destination,
                                         double rangeStart, double rangeEnd,
                                         IProgress<AsrInstallationProgress>? progress,
                                         CancellationToken cancellationToken)
    {
        var temporary = destination + ".download";
        try
        {
            progress?.Report(new(stage, displayName, rangeStart));
            var result = await _downloader.DownloadAsync(
                url, destination, temporary, allowResume: false, expectedBytes: 0,
                validateBeforePublish: null,
                (downloaded, total) =>
                {
                    var fileProgress = total > 0 ? Math.Clamp((double)downloaded / total, 0, 1) : 0;
                    progress?.Report(new(stage, displayName,
                        rangeStart + (rangeEnd - rangeStart) * fileProgress, downloaded, total));
                },
                cancellationToken).ConfigureAwait(false);
            progress?.Report(new(stage, displayName, rangeEnd, result.Bytes, result.TotalBytes));
        }
        finally
        {
            TryDeleteFile(temporary);
        }
    }

    private static void ExtractTarGZip(string archivePath, string destinationDirectory)
    {
        using var archive = File.OpenRead(archivePath);
        using var gzip = new GZipStream(archive, CompressionMode.Decompress);
        TarFile.ExtractToDirectory(gzip, destinationDirectory, overwriteFiles: true);
    }

    private static void InstallCrispAsrFiles(string extractionDirectory, string runtimeDirectory)
    {
        var library = FindFile(extractionDirectory, "crispasr.dll")
            ?? throw new InvalidOperationException("The downloaded CrispASR archive did not contain crispasr.dll.");
        var sourceDirectory = Directory.GetParent(library)?.FullName ?? extractionDirectory;
        CopyDirectory(sourceDirectory, runtimeDirectory);
        CopyRuntimeNotices(Directory.GetParent(sourceDirectory)?.FullName ?? sourceDirectory, runtimeDirectory);
    }

    private static void InstallFfmpegFiles(string extractionDirectory, string ffmpegDirectory)
    {
        var executable = FindFile(extractionDirectory, "ffmpeg.exe")
            ?? throw new InvalidOperationException("The downloaded FFmpeg archive did not contain ffmpeg.exe.");
        var sourceDirectory = Directory.GetParent(executable)?.FullName ?? extractionDirectory;
        CopyDirectory(sourceDirectory, ffmpegDirectory);
        CopyRuntimeNotices(Directory.GetParent(sourceDirectory)?.FullName ?? sourceDirectory, ffmpegDirectory);
    }

    private static string? FindFile(string rootDirectory, string fileName) =>
        Directory.EnumerateFiles(rootDirectory, "*", SearchOption.AllDirectories)
            .FirstOrDefault(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase));

    private static void CopyDirectory(string sourceDirectory, string destinationDirectory)
    {
        Directory.CreateDirectory(destinationDirectory);
        foreach (var sourceFile in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
        {
            var relativePath = Path.GetRelativePath(sourceDirectory, sourceFile);
            var destinationFile = Path.Combine(destinationDirectory, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFile)!);
            File.Copy(sourceFile, destinationFile, overwrite: true);
        }
    }

    private static void CopyRuntimeNotices(string packageDirectory, string destinationDirectory)
    {
        if (!Directory.Exists(packageDirectory)) return;

        foreach (var sourceFile in Directory.EnumerateFiles(packageDirectory, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(sourceFile);
            if (!name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("THIRD_PARTY", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("README", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(sourceFile, Path.Combine(destinationDirectory, name), overwrite: true);
        }
    }

    private async Task DownloadModelAsync(string stage, string url, string fileName, double rangeStart, double rangeEnd,
                                          IProgress<AsrInstallationProgress>? progress, CancellationToken cancellationToken,
                                          Func<string, bool>? existingFileValidator = null)
    {
        var destination = Path.Combine(_modelsDirectory, fileName);
        var expected = ModelIntegrity.Find(fileName);
        if (IsNonEmptyFile(destination) &&
            (expected is null || ModelIntegrity.Matches(destination, expected)) &&
            (existingFileValidator is null || existingFileValidator(destination)))
        {
            progress?.Report(new($"{stage}-skipped", fileName, rangeEnd));
            return;
        }
        // An installed file that fails its pinned digest is corrupt: remove it so the
        // download below replaces it instead of trusting the stale copy.
        if (IsNonEmptyFile(destination) && expected is not null && !ModelIntegrity.Matches(destination, expected))
            TryDeleteFile(destination);

        var temporary = destination + ".download";
        // Resume an interrupted download when the server supports Range requests. The
        // partial file is intentionally kept on cancellation/network failure; stale or
        // corrupt partials are discarded and retried once from zero by the downloader.
        progress?.Report(new(stage, fileName, rangeStart));
        var result = await _downloader.DownloadAsync(
            url, destination, temporary, allowResume: true, expected?.Bytes ?? 0,
            path =>
            {
                if (expected is not null && !ModelIntegrity.Matches(path, expected))
                    throw new InvalidDataException($"The downloaded file for {fileName} failed SHA-256 verification.");
                if (existingFileValidator is not null && !existingFileValidator(path))
                    throw new InvalidDataException($"The downloaded file for {fileName} failed GGUF validation.");
            },
            (downloaded, total) =>
            {
                var fileProgress = total > 0 ? Math.Clamp((double)downloaded / total, 0, 1) : 0;
                progress?.Report(new(stage, fileName,
                    rangeStart + (rangeEnd - rangeStart) * fileProgress, downloaded, total));
            },
            cancellationToken).ConfigureAwait(false);
        progress?.Report(new(stage, fileName, rangeEnd, result.Bytes, result.TotalBytes));
    }

    /// <summary>
    /// Verifies unpacked runtime files against the embedded pinned dependency
    /// manifest so an upstream archive change or a partial extraction cannot
    /// silently leave mismatched DLLs or executables behind.
    /// </summary>
    internal static void VerifyRuntimeFiles(
        string component,
        string rootDirectory,
        IReadOnlyDictionary<string, DependencyFile>? manifest = null)
    {
        manifest ??= DependencyManifest.LoadEmbedded();
        var prefix = $"asr-worker/{component}/";
        var verified = 0;
        foreach (var file in manifest.Values)
        {
            if (!string.Equals(file.Component, component, StringComparison.OrdinalIgnoreCase)) continue;
            if (!file.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var relative = file.Path[prefix.Length..];
            if (relative.Length == 0) continue;
            var path = Path.Combine(rootDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                throw new InvalidDataException($"The extracted {component} runtime is missing '{relative}'.");
            if (new FileInfo(path).Length != file.Bytes ||
                !string.Equals(ModelIntegrity.ComputeSha256(path), file.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"The extracted {component} file '{relative}' failed dependency integrity verification.");
            }
            verified++;
        }
        if (verified == 0)
            throw new InvalidDataException($"No pinned dependency files are registered for component '{component}'.");
    }

    private static bool IsNonEmptyFile(string path) => File.Exists(path) && new FileInfo(path).Length > 0;

    private static string? FindInstalledFfmpegPath(string workerDirectory)
    {
        var localPath = Path.Combine(workerDirectory, "ffmpeg", "ffmpeg.exe");
        if (IsNonEmptyFile(localPath)) return localPath;

        var legacyPath = Path.Combine(workerDirectory, "ffmpeg.exe");
        return IsNonEmptyFile(legacyPath) ? legacyPath : null;
    }

    private static string? FindFfmpegOnPath()
    {
        var pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVariable)) return null;

        foreach (var pathEntry in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = pathEntry.Trim().Trim('"');
            if (directory.Length == 0) continue;

            var executable = Path.Combine(directory, "ffmpeg.exe");
            if (IsNonEmptyFile(executable)) return executable;
        }

        return null;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
    }
}
