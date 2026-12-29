using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AIplayer.Diagnostics;

namespace AIplayer.Asr;

public sealed record OfflinePackFile(string Path, long Bytes, string Sha256);

public sealed record OfflinePackInfo(string Kind, string Version, string? CreatedAt, long TotalBytes, IReadOnlyList<OfflinePackFile> Files)
{
    public bool IsModelPack => string.Equals(Kind, OfflinePackService.ModelPackKind, StringComparison.OrdinalIgnoreCase);
}

public sealed record OfflinePackProgress(string Stage, string Message, double? Progress, long ProcessedBytes, long TotalBytes);

public sealed record OfflinePackImportResult(string Version, int InstalledFiles, int SkippedFiles, long InstalledBytes);

public sealed class OfflinePackException : Exception
{
    public string Code { get; }

    public OfflinePackException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }
}

/// <summary>
/// Imports a self-contained offline pack (zip with pack.json at the root) into the configured
/// asr-worker directory. Two pack kinds are supported:
///  - "asr-worker": the full offline resource pack with runtime plus models. Runtime files are
///    always installed; model files can be selected individually.
///  - "asr-model": an optional model-only pack (for example Qwen3-ASR 1.7B) shipped separately
///    from the main resource pack. It must contain only files under asr-worker/models/ and never
///    touches runtime files.
/// Every selected archive entry is verified against the pinned hashes embedded from dependencies.json
/// before any file replaces an existing installation. Legacy packs that omit optional model files
/// remain importable.
/// </summary>
public sealed class OfflinePackService
{
    public const string PackKind = "asr-worker";
    public const string ModelPackKind = "asr-model";
    public const string WorkerPrefix = "asr-worker/";
    private const string ModelsPrefix = WorkerPrefix + "models/";
    private const int ManifestSchemaVersion = 1;
    private const string ManifestEntryName = "pack.json";
    private const int CopyBufferSize = 1024 * 1024;
    private const long ProgressReportBytes = 16L * 1024 * 1024;
    private const long FreeSpaceMarginBytes = 64L * 1024 * 1024;
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };
    private static readonly char[] InvalidFileNameCharacters = Path.GetInvalidFileNameChars();

    private readonly IReadOnlyDictionary<string, DependencyFile> _expected;
    private readonly IReadOnlyList<DependencyFile> _expectedWorkerFiles;

    public string WorkerDirectory { get; }

    public OfflinePackService(string? workerDirectory = null)
        : this(workerDirectory, dependencyManifestJson: null)
    {
    }

    internal OfflinePackService(string? workerDirectory, string? dependencyManifestJson)
    {
        WorkerDirectory = Path.GetFullPath(workerDirectory ?? AsrRuntimePaths.WorkerDirectory);
        _expected = dependencyManifestJson is null ? DependencyManifest.LoadEmbedded() : DependencyManifest.Parse(dependencyManifestJson);
        _expectedWorkerFiles = _expected.Values
            .Where(file => file.Path.StartsWith(WorkerPrefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (_expectedWorkerFiles.Count == 0)
            throw new InvalidOperationException("The dependency manifest contains no asr-worker entries.");
    }

    /// <summary>Parses and validates a pack's manifest without extracting any files.</summary>
    public OfflinePackInfo ReadInfo(string packPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packPath);
        try
        {
            using var archive = ZipFile.OpenRead(packPath);
            var info = ReadManifest(archive);
            ValidateAgainstPinnedManifest(info);
            return info;
        }
        catch (OfflinePackException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or FormatException or NotSupportedException)
        {
            throw new OfflinePackException("INVALID_PACK", $"The file is not a valid AIplayer offline resource pack: {exception.Message}", exception);
        }
    }

    /// <summary>
    /// Extracts and installs the whole pack. Files that already match the pinned size and SHA-256 are
    /// skipped; all extraction happens in a staging folder and is cleaned up on failure or cancel.
    /// </summary>
    public Task<OfflinePackImportResult> ImportAsync(string packPath, IProgress<OfflinePackProgress>? progress = null, CancellationToken cancellationToken = default)
        => ImportWithSelectionAsync(packPath, selectedPaths: null, progress, cancellationToken);

    /// <summary>
    /// Installs only the selected model files plus all runtime files in the pack. Every selected
    /// model file is still fully verified against the pinned manifest before anything is replaced.
    /// </summary>
    public Task<OfflinePackImportResult> ImportAsync(
        string packPath,
        IReadOnlyCollection<string> selectedPaths,
        IProgress<OfflinePackProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedPaths);
        return ImportWithSelectionAsync(packPath, selectedPaths, progress, cancellationToken);
    }

    private Task<OfflinePackImportResult> ImportWithSelectionAsync(
        string packPath,
        IReadOnlyCollection<string>? selectedPaths,
        IProgress<OfflinePackProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packPath);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.Run(() => ImportCoreAsync(packPath, selectedPaths, progress, cancellationToken), cancellationToken);
    }

    private async Task<OfflinePackImportResult> ImportCoreAsync(
        string packPath,
        IReadOnlyCollection<string>? selectedPaths,
        IProgress<OfflinePackProgress>? progress,
        CancellationToken cancellationToken)
    {
        ZipArchive archive;
        try
        {
            archive = ZipFile.OpenRead(packPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        {
            throw new OfflinePackException("INVALID_PACK", $"The file is not a valid AIplayer offline resource pack: {exception.Message}", exception);
        }

        using (archive)
        {
            OfflinePackInfo info;
            try
            {
                info = ReadManifest(archive);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or FormatException)
            {
                throw new OfflinePackException("INVALID_PACK", $"The offline resource pack manifest is invalid: {exception.Message}", exception);
            }
            ValidateAgainstPinnedManifest(info);
            var targetFiles = ResolveTargetFiles(info, selectedPaths);

            var entries = IndexEntries(archive, info);
            var targets = new List<(OfflinePackFile File, string Destination, ZipArchiveEntry Entry, bool Skip)>();
            progress?.Report(new OfflinePackProgress("verify-existing", string.Empty, null, 0, 0));
            foreach (var file in targetFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destination = ResolveDestination(file.Path);
                var skip = ExistingFileMatches(destination, file);
                targets.Add((file, destination, entries[file.Path], skip));
                progress?.Report(new OfflinePackProgress("verify-existing", Path.GetFileName(file.Path), null, 0, 0));
            }

            var pending = targets.Where(target => !target.Skip).ToList();
            var skippedCount = targets.Count - pending.Count;
            if (pending.Count == 0)
            {
                progress?.Report(new OfflinePackProgress("complete", string.Empty, 1, 0, 0));
                return new OfflinePackImportResult(info.Version, 0, skippedCount, 0);
            }

            var pendingBytes = pending.Sum(target => target.File.Bytes);
            CheckFreeSpace(pendingBytes);

            var stagingRoot = Path.Combine(WorkerDirectory, ".offline-import-" + Guid.NewGuid().ToString("N"));
            var preserveStaging = false;
            try
            {
                Directory.CreateDirectory(stagingRoot);
                var staged = new List<(string StagedPath, string Destination, long Bytes)>();
                var processedBytes = 0L;
                var buffer = new byte[CopyBufferSize];
                foreach (var target in pending)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var relativePath = target.File.Path[WorkerPrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
                    var stagedPath = Path.Combine(stagingRoot, relativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(stagedPath)!);
                    var displayName = Path.GetFileName(target.File.Path);
                    processedBytes = await ExtractAndVerifyAsync(target.Entry, target.File, stagedPath, buffer,
                        processedBytes, pendingBytes, displayName, progress, cancellationToken).ConfigureAwait(false);
                    staged.Add((stagedPath, target.Destination, target.File.Bytes));
                }

                cancellationToken.ThrowIfCancellationRequested();
                CommitStagedFiles(staged, stagingRoot, ref preserveStaging);

                progress?.Report(new OfflinePackProgress("complete", string.Empty, 1, pendingBytes, pendingBytes));
                return new OfflinePackImportResult(info.Version, pending.Count, skippedCount, pendingBytes);
            }
            catch (OfflinePackException)
            {
                throw;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new OfflinePackException("EXTRACT_FAILED", $"Could not extract the offline resource pack: {exception.Message}", exception);
            }
            finally
            {
                if (!preserveStaging) TryDeleteDirectory(stagingRoot);
            }
        }
    }

    private static OfflinePackInfo ReadManifest(ZipArchive archive)
    {
        var manifestEntry = archive.Entries.FirstOrDefault(entry =>
            !entry.FullName.EndsWith('/') && entry.FullName.Equals(ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            ?? throw new OfflinePackException("INVALID_PACK", "The archive does not contain pack.json at its root.");
        if (manifestEntry.Length > 8L * 1024 * 1024)
            throw new OfflinePackException("INVALID_PACK", "The pack.json manifest is unexpectedly large.");

        using var stream = manifestEntry.Open();
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        if (!root.TryGetProperty("schemaVersion", out var schemaProperty) || !schemaProperty.TryGetInt32(out var schemaVersion))
            throw new OfflinePackException("INVALID_PACK", "The pack manifest is missing schemaVersion.");
        if (schemaVersion != ManifestSchemaVersion)
            throw new OfflinePackException("UNSUPPORTED_PACK", $"Unsupported offline pack schemaVersion {schemaVersion}.");
        var kind = root.TryGetProperty("kind", out var kindProperty) ? kindProperty.GetString() : null;
        if (string.Equals(kind, PackKind, StringComparison.OrdinalIgnoreCase))
            kind = PackKind;
        else if (string.Equals(kind, ModelPackKind, StringComparison.OrdinalIgnoreCase))
            kind = ModelPackKind;
        else
            throw new OfflinePackException("UNSUPPORTED_PACK", $"Unsupported offline pack kind '{kind}'.");
        var version = root.TryGetProperty("version", out var versionProperty) ? versionProperty.GetString() : null;
        if (string.IsNullOrWhiteSpace(version))
            throw new OfflinePackException("INVALID_PACK", "The pack manifest is missing its version.");
        var createdAt = root.TryGetProperty("createdAt", out var createdProperty) ? createdProperty.GetString() : null;
        if (!root.TryGetProperty("files", out var filesProperty) || filesProperty.ValueKind != JsonValueKind.Array)
            throw new OfflinePackException("INVALID_PACK", "The pack manifest is missing its files array.");

        var files = new List<OfflinePackFile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        foreach (var element in filesProperty.EnumerateArray())
        {
            var path = element.TryGetProperty("path", out var pathProperty) ? pathProperty.GetString() : null;
            if (string.IsNullOrWhiteSpace(path)) throw new OfflinePackException("INVALID_PACK", "A pack file entry is missing its path.");
            path = NormalizePackPath(path);
            if (!seen.Add(path)) throw new OfflinePackException("INVALID_PACK", $"Duplicate pack file entry '{path}'.");
            if (!element.TryGetProperty("bytes", out var bytesProperty) || !bytesProperty.TryGetInt64(out var bytes) || bytes <= 0)
                throw new OfflinePackException("INVALID_PACK", $"Pack file '{path}' has an invalid byte length.");
            var sha256 = element.TryGetProperty("sha256", out var shaProperty) ? shaProperty.GetString() ?? string.Empty : string.Empty;
            if (sha256.Length != 64 || !sha256.All(Uri.IsHexDigit))
                throw new OfflinePackException("INVALID_PACK", $"Pack file '{path}' has an invalid sha256.");
            if (long.MaxValue - totalBytes < bytes) throw new OfflinePackException("INVALID_PACK", "The pack size overflows 64-bit integers.");
            totalBytes += bytes;
            files.Add(new OfflinePackFile(path, bytes, sha256.ToLowerInvariant()));
        }
        if (files.Count == 0) throw new OfflinePackException("INVALID_PACK", "The pack manifest lists no files.");
        return new OfflinePackInfo(kind, version.Trim(), createdAt, totalBytes, files);
    }

    /// <summary>True when the pack path is one of the selectable model files under asr-worker/models/.</summary>
    public static bool IsModelFile(string packPath)
        => packPath.StartsWith(ModelsPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Runtime files are mandatory and always installed regardless of the model selection.</summary>
    public static bool IsRuntimeFile(string packPath) => !IsModelFile(packPath);

    private static IReadOnlyList<OfflinePackFile> ResolveTargetFiles(OfflinePackInfo info, IReadOnlyCollection<string>? selectedPaths)
    {
        if (selectedPaths is null) return info.Files;
        if (selectedPaths.Count == 0)
            throw new OfflinePackException("NO_FILES_SELECTED", "Select at least one file to import from the offline resource pack.");

        var available = info.Files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var requested in selectedPaths)
        {
            string normalized;
            try
            {
                normalized = NormalizePackPath(requested ?? string.Empty);
            }
            catch (OfflinePackException exception)
            {
                throw new OfflinePackException("INVALID_SELECTION", $"Selected path '{requested}' is not valid in this pack.", exception);
            }
            if (!available.Contains(normalized))
                throw new OfflinePackException("INVALID_SELECTION", $"Selected file '{normalized}' is not part of this pack.");
            selected.Add(normalized);
        }

        return info.Files
            .Where(file => IsRuntimeFile(file.Path) || selected.Contains(file.Path))
            .ToArray();
    }

    private static string NormalizePackPath(string path)
    {
        var normalized = path.Trim().Replace('\\', '/');
        if (normalized.StartsWith('/') || normalized.Contains(':') || !normalized.StartsWith(WorkerPrefix, StringComparison.OrdinalIgnoreCase))
            throw new OfflinePackException("INVALID_PACK", $"Pack path '{path}' is outside the asr-worker folder.");
        var relative = normalized[WorkerPrefix.Length..];
        if (relative.Length == 0) throw new OfflinePackException("INVALID_PACK", $"Pack path '{path}' does not name a file.");
        foreach (var segment in normalized.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                throw new OfflinePackException("INVALID_PACK", $"Pack path '{path}' contains an unsafe segment.");
            if (segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(InvalidFileNameCharacters) >= 0)
                throw new OfflinePackException("INVALID_PACK", $"Pack path '{path}' contains a segment Windows cannot store.");
            var baseName = segment.Split('.')[0].TrimEnd(' ', '.');
            if (ReservedWindowsNames.Contains(baseName))
                throw new OfflinePackException("INVALID_PACK", $"Pack path '{path}' uses a reserved Windows device name.");
        }
        return normalized;
    }

    private void ValidateAgainstPinnedManifest(OfflinePackInfo info)
    {
        var expectedByPath = _expectedWorkerFiles.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var byPath = info.Files.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var isModelPack = info.IsModelPack;
        foreach (var actual in info.Files)
        {
            if (!expectedByPath.TryGetValue(actual.Path, out var expected))
                throw new OfflinePackException("MANIFEST_MISMATCH", $"The pack lists '{actual.Path}', which is not part of the pinned asr-worker manifest.");
            if (isModelPack && !IsModelFile(actual.Path))
                throw new OfflinePackException("INVALID_PACK", $"The model pack lists '{actual.Path}', which is not a model file under asr-worker/models/.");
            if (actual.Bytes != expected.Bytes || !string.Equals(actual.Sha256, expected.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new OfflinePackException("MANIFEST_MISMATCH", $"The pack entry '{expected.Path}' does not match the pinned size or SHA-256.");
        }

        // Model packs carry models only and must not be able to skip or replace runtime files.
        if (isModelPack) return;

        foreach (var expected in _expectedWorkerFiles)
        {
            // Model files remain optional for forward-compatible resource packs;
            // runtime and support files must match every pinned byte and SHA-256.
            // v2.0.0 is the first pack carrying the CrispASR 0.8.61 runtime and
            // Cohere Transcribe 2.0 / Qwen3-ASR 1.7B / Parakeet models.
            if (IsModelFile(expected.Path)) continue;
            if (!byPath.ContainsKey(expected.Path))
                throw new OfflinePackException("MANIFEST_MISMATCH", $"The pack is missing required runtime file '{expected.Path}'.");
        }
    }

    private static Dictionary<string, ZipArchiveEntry> IndexEntries(ZipArchive archive, OfflinePackInfo info)
    {
        var expectedPaths = info.Files.Select(file => file.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/')) continue;
            if (name.Equals(ManifestEntryName, StringComparison.OrdinalIgnoreCase)) continue;
            if (!expectedPaths.Contains(name))
                throw new OfflinePackException("INVALID_PACK", $"The archive contains unexpected entry '{name}'.");
            if (!entries.TryAdd(name, entry))
                throw new OfflinePackException("INVALID_PACK", $"The archive contains duplicate entry '{name}'.");
        }
        foreach (var file in info.Files)
        {
            if (!entries.ContainsKey(file.Path))
                throw new OfflinePackException("INVALID_PACK", $"The archive is missing '{file.Path}'.");
        }
        return entries;
    }

    private string ResolveDestination(string packPath)
    {
        var relative = packPath[WorkerPrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
        var destination = Path.GetFullPath(Path.Combine(WorkerDirectory, relative));
        var rootWithSeparator = Path.EndsInDirectorySeparator(WorkerDirectory)
            ? WorkerDirectory
            : WorkerDirectory + Path.DirectorySeparatorChar;
        if (!destination.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            throw new OfflinePackException("INVALID_PACK", $"Pack path '{packPath}' escapes the asr-worker folder.");
        return destination;
    }

    private static void CommitStagedFiles(
        IReadOnlyList<(string StagedPath, string Destination, long Bytes)> staged,
        string stagingRoot,
        ref bool preserveStaging)
    {
        var backupRoot = Path.Combine(stagingRoot, "backup");
        var journal = new List<(string Destination, string? BackupPath)>();
        try
        {
            // Catch obviously invalid destinations before touching the existing install.
            foreach (var item in staged)
            {
                if (Directory.Exists(item.Destination))
                    throw new IOException($"The destination '{item.Destination}' is a directory.");
                Directory.CreateDirectory(Path.GetDirectoryName(item.Destination)!);
            }

            foreach (var item in staged)
            {
                string? backup = null;
                if (File.Exists(item.Destination))
                {
                    Directory.CreateDirectory(backupRoot);
                    backup = Path.Combine(backupRoot, $"{journal.Count:D4}.bak");
                    File.Move(item.Destination, backup);
                }
                // Record the entry before the staged move: if that move fails, rollback
                // still knows where the previous file lives.
                journal.Add((item.Destination, backup));
                File.Move(item.StagedPath, item.Destination, overwrite: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            var rollbackErrors = new List<string>();
            for (var index = journal.Count - 1; index >= 0; index--)
            {
                var (destination, backup) = journal[index];
                try
                {
                    if (File.Exists(destination)) File.Delete(destination);
                    if (backup is not null && File.Exists(backup)) File.Move(backup, destination, overwrite: true);
                }
                catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                {
                    rollbackErrors.Add($"{destination}: {rollbackError.Message}");
                }
            }

            if (rollbackErrors.Count == 0)
            {
                throw new OfflinePackException("INSTALL_FAILED",
                    $"Could not write the offline resource pack. Existing files were restored. Close any running speech recognition task and retry: {exception.Message}", exception);
            }

            preserveStaging = true;
            var preservedPath = Directory.Exists(backupRoot) ? backupRoot : stagingRoot;
            throw new OfflinePackException("INSTALL_FAILED",
                $"Could not write the offline resource pack and rollback was incomplete. Previous files were preserved in '{preservedPath}': {exception.Message}; {string.Join("; ", rollbackErrors)}", exception);
        }
    }

    private static bool ExistingFileMatches(string path, OfflinePackFile file)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != file.Bytes) return false;
            using var stream = info.OpenRead();
            var hash = SHA256.HashData(stream);
            return string.Equals(Convert.ToHexString(hash), file.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void CheckFreeSpace(long requiredBytes)
    {
        try
        {
            var root = Path.GetPathRoot(WorkerDirectory);
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            if (!drive.IsReady) return;
            var needed = requiredBytes + FreeSpaceMarginBytes;
            if (drive.AvailableFreeSpace < needed)
            {
                var requiredGb = (needed / 1024d / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture);
                var availableGb = (drive.AvailableFreeSpace / 1024d / 1024d / 1024d).ToString("0.0", CultureInfo.InvariantCulture);
                throw new OfflinePackException("INSUFFICIENT_SPACE",
                    $"Not enough free disk space for the offline resource pack: {requiredGb} GB required, {availableGb} GB available.");
            }
        }
        catch (OfflinePackException)
        {
            throw;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // If the drive cannot be queried, let the extraction attempt report the concrete I/O error.
        }
    }

    private static async Task<long> ExtractAndVerifyAsync(
        ZipArchiveEntry entry,
        OfflinePackFile file,
        string stagedPath,
        byte[] buffer,
        long processedBefore,
        long totalBytes,
        string displayName,
        IProgress<OfflinePackProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (entry.Length != file.Bytes)
            throw new OfflinePackException("EXTRACT_FAILED", $"The archive entry '{file.Path}' has an unexpected size.");

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long written = 0;
        long lastReported = 0;
        try
        {
            await using var input = entry.Open();
            await using var output = new FileStream(stagedPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true);
            while (true)
            {
                var read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                written += read;
                if (written > file.Bytes)
                    throw new OfflinePackException("EXTRACT_FAILED", $"The archive entry '{file.Path}' is larger than declared.");
                if (written - lastReported >= ProgressReportBytes)
                {
                    lastReported = written;
                    var processed = processedBefore + written;
                    progress?.Report(new OfflinePackProgress("extract", displayName,
                        totalBytes > 0 ? Math.Clamp((double)processed / totalBytes, 0, 1) : 1,
                        processed, totalBytes));
                }
            }
        }
        catch (OfflinePackException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new OfflinePackException("EXTRACT_FAILED", $"Could not extract '{file.Path}': {exception.Message}", exception);
        }

        if (written != file.Bytes)
            throw new OfflinePackException("EXTRACT_FAILED", $"The archive entry '{file.Path}' ended after {written} bytes, expected {file.Bytes}.");
        var actualHash = Convert.ToHexString(hasher.GetHashAndReset());
        if (!string.Equals(actualHash, file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new OfflinePackException("EXTRACT_FAILED", $"SHA-256 mismatch for '{file.Path}'.");

        var completedProcessed = processedBefore + written;
        progress?.Report(new OfflinePackProgress("extract", displayName,
            totalBytes > 0 ? Math.Clamp((double)completedProcessed / totalBytes, 0, 1) : 1,
            completedProcessed, totalBytes));
        return completedProcessed;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (Exception swallowed) when (swallowed is IOException or UnauthorizedAccessException)
        {
            AppLog.Swallow(swallowed);
        }
    }
}