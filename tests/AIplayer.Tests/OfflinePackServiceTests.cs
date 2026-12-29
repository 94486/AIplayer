using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIplayer.Asr;

namespace AIplayer.Tests;

public sealed class OfflinePackServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aiplayer-offlinepack-" + Guid.NewGuid().ToString("N"));
    private readonly string _worker;

    public OfflinePackServiceTests()
    {
        _worker = Path.Combine(_root, "asr-worker");
        Directory.CreateDirectory(_worker);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task ReadInfoAndImportInstallsVerifiedFilesThenSkipsThem()
    {
        var model = Encoding.UTF8.GetBytes("model-1");
        var runtime = Encoding.UTF8.GetBytes("crisp-runtime");
        var (service, manifest) = CreateService(("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));
        var pack = BuildPack("valid.zip", manifest, ("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));

        var info = service.ReadInfo(pack);

        Assert.Equal("asr-worker", info.Kind);
        Assert.Equal("1.2.3", info.Version);
        Assert.Equal(2, info.Files.Count);
        Assert.Equal(model.Length + runtime.Length, info.TotalBytes);

        var first = await service.ImportAsync(pack);
        Assert.Equal(2, first.InstalledFiles);
        Assert.Equal(0, first.SkippedFiles);
        Assert.Equal(model.Length + runtime.Length, first.InstalledBytes);
        Assert.Equal(model, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "model.gguf")));
        Assert.Equal(runtime, await File.ReadAllBytesAsync(Path.Combine(_worker, "crispasr", "runtime.dll")));
        Assert.Empty(Directory.GetDirectories(_worker, ".offline-import-*"));

        var second = await service.ImportAsync(pack);
        Assert.Equal(0, second.InstalledFiles);
        Assert.Equal(2, second.SkippedFiles);
        Assert.Equal(0, second.InstalledBytes);
    }

    [Fact]
    public async Task ImportReplacesCorruptedInstalledFileAndSkipsGoodOne()
    {
        var model = Encoding.UTF8.GetBytes("model-original");
        var runtime = Encoding.UTF8.GetBytes("runtime-original");
        var (service, manifest) = CreateService(("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));
        var pack = BuildPack("valid.zip", manifest, ("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));
        await service.ImportAsync(pack);
        await File.WriteAllBytesAsync(Path.Combine(_worker, "models", "model.gguf"), [1, 2, 3]);

        var result = await service.ImportAsync(pack);

        Assert.Equal(1, result.InstalledFiles);
        Assert.Equal(1, result.SkippedFiles);
        Assert.Equal(model, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "model.gguf")));
        Assert.Equal(runtime, await File.ReadAllBytesAsync(Path.Combine(_worker, "crispasr", "runtime.dll")));
    }

    [Fact]
    public async Task ImportRejectsManifestMismatch()
    {
        var model = Encoding.UTF8.GetBytes("model-1");
        var runtime = Encoding.UTF8.GetBytes("runtime-1");
        var (service, _) = CreateService(("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));
        var tamperedManifest = BuildManifestJson("2.0.0", ("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", Encoding.UTF8.GetBytes("different")));
        var wrongHashPack = BuildPack("mismatch-hash.zip", tamperedManifest, ("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));
        var missingFileManifest = BuildManifestJson("1.0.0", ("asr-worker/models/model.gguf", model));
        var missingFilePack = BuildPack("mismatch-missing.zip", missingFileManifest, ("asr-worker/models/model.gguf", model));

        var hashError = Assert.Throws<OfflinePackException>(() => service.ReadInfo(wrongHashPack));
        Assert.Equal("MANIFEST_MISMATCH", hashError.Code);
        var missingError = await Assert.ThrowsAsync<OfflinePackException>(() => service.ImportAsync(missingFilePack));
        Assert.Equal("MANIFEST_MISMATCH", missingError.Code);
        Assert.False(File.Exists(Path.Combine(_worker, "models", "model.gguf")));
    }

    [Theory]
    [InlineData("asr-worker/../evil.bin")]
    [InlineData("../evil.bin")]
    [InlineData("/asr-worker/models/model.gguf")]
    [InlineData("models/model.gguf")]
    [InlineData("asr-worker/models/../../evil.bin")]
    [InlineData("asr-worker/models/CON.gguf")]
    [InlineData("asr-worker/models/LPT1")]
    [InlineData("asr-worker/models/bad?.gguf")]
    [InlineData("asr-worker/models/trailing. ")]
    public void ReadInfoRejectsUnsafeOrForeignPaths(string badPath)
    {
        var bytes = Encoding.UTF8.GetBytes("abc");
        var (service, _) = CreateService(("asr-worker/models/model.gguf", bytes));
        var manifest = BuildManifestJson("1.0.0", (badPath, bytes));
        var pack = BuildPack("unsafe.zip", manifest, (badPath, bytes));

        var error = Assert.Throws<OfflinePackException>(() => service.ReadInfo(pack));

        Assert.Equal("INVALID_PACK", error.Code);
    }

    [Fact]
    public async Task ContentHashMismatchFailsAndKeepsExistingFilesAndCleansStaging()
    {
        var model = Encoding.UTF8.GetBytes("model-original");
        var runtime = Encoding.UTF8.GetBytes("runtime-original");
        var (service, manifest) = CreateService(("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));
        var goodPack = BuildPack("valid.zip", manifest, ("asr-worker/models/model.gguf", model), ("asr-worker/crispasr/runtime.dll", runtime));
        await service.ImportAsync(goodPack);

        // Corrupt the installed model so it is not skipped, and put wrong bytes inside the zip while keeping the pinned manifest.
        var corruptedOnDisk = new byte[] { 9, 9, 9 };
        await File.WriteAllBytesAsync(Path.Combine(_worker, "models", "model.gguf"), corruptedOnDisk);
        var badPack = BuildPack("bad-content.zip", manifest, ("asr-worker/models/model.gguf", corruptedOnDisk), ("asr-worker/crispasr/runtime.dll", runtime));

        var error = await Assert.ThrowsAsync<OfflinePackException>(() => service.ImportAsync(badPack));

        Assert.Equal("EXTRACT_FAILED", error.Code);
        Assert.Equal(corruptedOnDisk, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "model.gguf")));
        Assert.Equal(runtime, await File.ReadAllBytesAsync(Path.Combine(_worker, "crispasr", "runtime.dll")));
        Assert.Empty(Directory.GetDirectories(_worker, ".offline-import-*"));
    }

    [Fact]
    public async Task ImportRollsBackAlreadyReplacedFilesWhenCommitFailsMidway()
    {
        var oldRuntime = Encoding.UTF8.GetBytes("runtime-old");
        var oldModel = Encoding.UTF8.GetBytes("model-old");
        var (oldService, oldManifest) = CreateService(
            ("asr-worker/crispasr/runtime.dll", oldRuntime),
            ("asr-worker/models/model.gguf", oldModel));
        var oldPack = BuildPack("rollback-old.zip", oldManifest,
            ("asr-worker/crispasr/runtime.dll", oldRuntime),
            ("asr-worker/models/model.gguf", oldModel));
        await oldService.ImportAsync(oldPack);

        var newRuntime = Encoding.UTF8.GetBytes("runtime-new");
        var newModel = Encoding.UTF8.GetBytes("model-new");
        var (newService, newManifest) = CreateService(
            ("asr-worker/crispasr/runtime.dll", newRuntime),
            ("asr-worker/models/model.gguf", newModel));
        var newPack = BuildPack("rollback-new.zip", newManifest,
            ("asr-worker/crispasr/runtime.dll", newRuntime),
            ("asr-worker/models/model.gguf", newModel));

        var runtimePath = Path.Combine(_worker, "crispasr", "runtime.dll");
        var modelPath = Path.Combine(_worker, "models", "model.gguf");
        // Hold the second destination open without sharing so its swap fails after
        // the first file has already been replaced.
        OfflinePackException? error;
        using (new FileStream(modelPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            error = await Assert.ThrowsAsync<OfflinePackException>(() => newService.ImportAsync(newPack));
        }

        Assert.Equal("INSTALL_FAILED", error!.Code);
        Assert.Equal(oldRuntime, await File.ReadAllBytesAsync(runtimePath));
        Assert.Equal(oldModel, await File.ReadAllBytesAsync(modelPath));
        Assert.Empty(Directory.GetDirectories(_worker, ".offline-import-*"));
    }

    [Fact]
    public async Task ImportRejectsUnexpectedArchiveEntry()
    {
        var model = Encoding.UTF8.GetBytes("model-original");
        var (service, manifest) = CreateService(("asr-worker/models/model.gguf", model));
        var pack = BuildPack("extra.zip", manifest, ("asr-worker/models/model.gguf", model), ("asr-worker/models/extra.bin", [1, 2, 3]));

        var error = await Assert.ThrowsAsync<OfflinePackException>(() => service.ImportAsync(pack));

        Assert.Equal("INVALID_PACK", error.Code);
        Assert.False(File.Exists(Path.Combine(_worker, "models", "extra.bin")));
        Assert.False(File.Exists(Path.Combine(_worker, "models", "model.gguf")));
    }

    [Fact]
    public void ReadInfoRejectsUnsupportedSchemaKindAndMissingManifest()
    {
        var model = Encoding.UTF8.GetBytes("model-original");
        var (service, _) = CreateService(("asr-worker/models/model.gguf", model));

        var schema2 = BuildPack("schema2.zip", """{"schemaVersion":2,"kind":"asr-worker","version":"1.0.0","files":[]}""", ("asr-worker/models/model.gguf", model));
        Assert.Equal("UNSUPPORTED_PACK", Assert.Throws<OfflinePackException>(() => service.ReadInfo(schema2)).Code);

        var wrongKind = BuildPack("kind.zip", """{"schemaVersion":1,"kind":"something-else","version":"1.0.0","files":[]}""", ("asr-worker/models/model.gguf", model));
        Assert.Equal("UNSUPPORTED_PACK", Assert.Throws<OfflinePackException>(() => service.ReadInfo(wrongKind)).Code);

        var noManifest = Path.Combine(_root, "no-manifest.zip");
        using (var archive = ZipFile.Open(noManifest, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("asr-worker/models/model.gguf");
            using var stream = entry.Open();
            stream.Write(model);
        }
        Assert.Equal("INVALID_PACK", Assert.Throws<OfflinePackException>(() => service.ReadInfo(noManifest)).Code);
    }

    [Fact]
    public async Task ImportHonorsPreCancelledToken()
    {
        var model = Encoding.UTF8.GetBytes("model-original");
        var (service, manifest) = CreateService(("asr-worker/models/model.gguf", model));
        var pack = BuildPack("valid.zip", manifest, ("asr-worker/models/model.gguf", model));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ImportAsync(pack, cancellationToken: cts.Token));

        Assert.Empty(Directory.GetDirectories(_worker, ".offline-import-*"));
        Assert.False(File.Exists(Path.Combine(_worker, "models", "model.gguf")));
    }

    [Fact]
    public void EmbeddedDependencyManifestContainsAllAsrWorkerEntries()
    {
        var service = new OfflinePackService(_worker);

        var catalogRoot = FindRepositoryRoot();
        Assert.NotNull(catalogRoot);
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(catalogRoot!, "dependencies.json")));
        var workerPaths = document.RootElement.GetProperty("files").EnumerateArray()
            .Select(item => item.GetProperty("path").GetString()!)
            .Where(path => path.StartsWith("asr-worker/", StringComparison.Ordinal))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(24, workerPaths.Length);

        // A pack built from the real manifest paths but dummy content must still fail on content before it can be reported as missing entries.
        var dummy = new byte[] { 1 };
        var fakeManifest = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind = "asr-worker",
            version = "1.0.0",
            files = workerPaths.Select(path => new { path, bytes = 1L, sha256 = Convert.ToHexString(SHA256.HashData(dummy)).ToLowerInvariant() })
        });
        var pack = BuildPack("catalog.zip", fakeManifest, workerPaths.Select(path => (path, dummy)).ToArray());
        var error = Assert.Throws<OfflinePackException>(() => service.ReadInfo(pack));
        Assert.Equal("MANIFEST_MISMATCH", error.Code);
        Assert.Contains("does not match the pinned size or SHA-256", error.Message);
    }

    [Fact]
    public async Task ImportReportsProgressAndCompletes()
    {
        var model = Encoding.UTF8.GetBytes("model-progress");
        var (service, manifest) = CreateService(("asr-worker/models/model.gguf", model));
        var pack = BuildPack("valid.zip", manifest, ("asr-worker/models/model.gguf", model));
        var stages = new List<string>();
        var progress = new SynchronousProgress(update => stages.Add(update.Stage));

        var result = await service.ImportAsync(pack, progress);

        Assert.Equal(1, result.InstalledFiles);
        Assert.Contains("verify-existing", stages);
        Assert.Contains("extract", stages);
        Assert.Contains("complete", stages);
    }

    [Fact]
    public async Task ImportWithSelectionInstallsRuntimeAndSelectedModelsOnly()
    {
        var runtime = Encoding.UTF8.GetBytes("runtime");
        var modelA = Encoding.UTF8.GetBytes("model-a");
        var modelB = Encoding.UTF8.GetBytes("model-b");
        var (service, manifest) = CreateService(
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/a.gguf", modelA),
            ("asr-worker/models/b.gguf", modelB));
        var pack = BuildPack("selective.zip", manifest,
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/a.gguf", modelA),
            ("asr-worker/models/b.gguf", modelB));

        var first = await service.ImportAsync(pack, ["asr-worker/models/b.gguf"]);

        Assert.Equal(2, first.InstalledFiles);
        Assert.Equal(0, first.SkippedFiles);
        Assert.Equal(runtime.Length + modelB.Length, first.InstalledBytes);
        Assert.True(File.Exists(Path.Combine(_worker, "crispasr", "runtime.dll")));
        Assert.Equal(modelB, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "b.gguf")));
        Assert.False(File.Exists(Path.Combine(_worker, "models", "a.gguf")));

        var second = await service.ImportAsync(pack, ["asr-worker/models/a.gguf"]);
        Assert.Equal(1, second.InstalledFiles);
        Assert.Equal(1, second.SkippedFiles);
        Assert.Equal(modelA.Length, second.InstalledBytes);
        Assert.Equal(modelA, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "a.gguf")));
        Assert.Equal(modelB, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "b.gguf")));
    }

    [Fact]
    public async Task ImportSelectionRejectsEmptyOrUnknownPathsBeforeChangingFiles()
    {
        var runtime = Encoding.UTF8.GetBytes("runtime");
        var model = Encoding.UTF8.GetBytes("model");
        var (service, manifest) = CreateService(
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/model.gguf", model));
        var pack = BuildPack("selection-invalid.zip", manifest,
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/model.gguf", model));

        var empty = await Assert.ThrowsAsync<OfflinePackException>(() => service.ImportAsync(pack, []));
        Assert.Equal("NO_FILES_SELECTED", empty.Code);

        var unknown = await Assert.ThrowsAsync<OfflinePackException>(() => service.ImportAsync(pack, ["asr-worker/models/other.gguf"]));
        Assert.Equal("INVALID_SELECTION", unknown.Code);

        var outside = await Assert.ThrowsAsync<OfflinePackException>(() => service.ImportAsync(pack, ["../evil.bin"]));
        Assert.Equal("INVALID_SELECTION", outside.Code);

        Assert.False(File.Exists(Path.Combine(_worker, "crispasr", "runtime.dll")));
        Assert.False(File.Exists(Path.Combine(_worker, "models", "model.gguf")));
    }

    [Fact]
    public async Task ModelPackInstallsOnlyModelsAndNeverTouchesRuntime()
    {
        var runtime = Encoding.UTF8.GetBytes("runtime-original");
        var otherModel = Encoding.UTF8.GetBytes("model-other");
        var optionalModel = Encoding.UTF8.GetBytes("model-1.7b");
        var pinned = BuildManifestJson("2.0.0",
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/other.gguf", otherModel),
            ("asr-worker/models/optional.gguf", optionalModel));
        var service = new OfflinePackService(_worker, pinned);
        var baseManifest = BuildManifestJson("1.2.0",
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/other.gguf", otherModel));
        var basePack = BuildPack("base-resource.zip", baseManifest,
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/other.gguf", otherModel));
        await service.ImportAsync(basePack);

        var modelPackManifest = BuildManifestJson("1.0.0", "asr-model", ("asr-worker/models/optional.gguf", optionalModel));
        var modelPack = BuildPack("optional-model-pack.zip", modelPackManifest, ("asr-worker/models/optional.gguf", optionalModel));

        var info = service.ReadInfo(modelPack);
        Assert.Equal(OfflinePackService.ModelPackKind, info.Kind);
        Assert.True(info.IsModelPack);
        Assert.Equal("1.0.0", info.Version);
        Assert.Single(info.Files);

        var first = await service.ImportAsync(modelPack);
        Assert.Equal(1, first.InstalledFiles);
        Assert.Equal(0, first.SkippedFiles);
        Assert.Equal(optionalModel.Length, first.InstalledBytes);
        Assert.Equal(optionalModel, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "optional.gguf")));
        Assert.Equal(runtime, await File.ReadAllBytesAsync(Path.Combine(_worker, "crispasr", "runtime.dll")));
        Assert.Equal(otherModel, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "other.gguf")));

        var second = await service.ImportAsync(modelPack);
        Assert.Equal(0, second.InstalledFiles);
        Assert.Equal(1, second.SkippedFiles);
    }

    [Fact]
    public void ModelPackRejectsRuntimeFilesAndUnpinnedModels()
    {
        var runtime = Encoding.UTF8.GetBytes("runtime");
        var model = Encoding.UTF8.GetBytes("model");
        var pinned = BuildManifestJson("2.0.0",
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/model.gguf", model));
        var service = new OfflinePackService(_worker, pinned);

        var mixedManifest = BuildManifestJson("1.0.0", "asr-model",
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/model.gguf", model));
        var mixedPack = BuildPack("model-pack-with-runtime.zip", mixedManifest,
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/model.gguf", model));
        var mixedError = Assert.Throws<OfflinePackException>(() => service.ReadInfo(mixedPack));
        Assert.Equal("INVALID_PACK", mixedError.Code);

        var unknownBytes = Encoding.UTF8.GetBytes("unknown");
        var unknownManifest = BuildManifestJson("1.0.0", "asr-model", ("asr-worker/models/unknown.gguf", unknownBytes));
        var unknownPack = BuildPack("model-pack-unknown.zip", unknownManifest, ("asr-worker/models/unknown.gguf", unknownBytes));
        var unknownError = Assert.Throws<OfflinePackException>(() => service.ReadInfo(unknownPack));
        Assert.Equal("MANIFEST_MISMATCH", unknownError.Code);
    }

    [Fact]
    public async Task ModelPackSelectionInstallsOnlySelectedModels()
    {
        var modelA = Encoding.UTF8.GetBytes("model-a");
        var modelB = Encoding.UTF8.GetBytes("model-b");
        var pinned = BuildManifestJson("2.0.0",
            ("asr-worker/models/a.gguf", modelA),
            ("asr-worker/models/b.gguf", modelB));
        var service = new OfflinePackService(_worker, pinned);
        var manifest = BuildManifestJson("1.0.0", "asr-model",
            ("asr-worker/models/a.gguf", modelA),
            ("asr-worker/models/b.gguf", modelB));
        var pack = BuildPack("model-pack-selection.zip", manifest,
            ("asr-worker/models/a.gguf", modelA),
            ("asr-worker/models/b.gguf", modelB));

        var result = await service.ImportAsync(pack, ["asr-worker/models/b.gguf"]);

        Assert.Equal(1, result.InstalledFiles);
        Assert.Equal(modelB.Length, result.InstalledBytes);
        Assert.False(File.Exists(Path.Combine(_worker, "models", "a.gguf")));
        Assert.Equal(modelB, await File.ReadAllBytesAsync(Path.Combine(_worker, "models", "b.gguf")));

        var empty = await Assert.ThrowsAsync<OfflinePackException>(() => service.ImportAsync(pack, []));
        Assert.Equal("NO_FILES_SELECTED", empty.Code);
    }

    [Fact]
    public async Task ResourcePackMayOmitModelShippedAsSeparateModelPack()
    {
        var runtime = Encoding.UTF8.GetBytes("runtime");
        var bundledModel = Encoding.UTF8.GetBytes("bundled-model");
        var separateModel = Encoding.UTF8.GetBytes("separate-model");
        var pinned = BuildManifestJson("2.0.0",
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/bundled.gguf", bundledModel),
            ("asr-worker/models/separate.gguf", separateModel));
        var service = new OfflinePackService(_worker, pinned);
        var resourceManifest = BuildManifestJson("1.2.0",
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/bundled.gguf", bundledModel));
        var pack = BuildPack("resource-without-separate-model.zip", resourceManifest,
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/bundled.gguf", bundledModel));

        var info = service.ReadInfo(pack);
        Assert.Equal(OfflinePackService.PackKind, info.Kind);
        Assert.False(info.IsModelPack);

        var result = await service.ImportAsync(pack);
        Assert.Equal(2, result.InstalledFiles);
        Assert.True(File.Exists(Path.Combine(_worker, "crispasr", "runtime.dll")));
        Assert.True(File.Exists(Path.Combine(_worker, "models", "bundled.gguf")));
        Assert.False(File.Exists(Path.Combine(_worker, "models", "separate.gguf")));
    }

    [Fact]
    public async Task LegacyPackWithoutOptionalModelRemainsImportable()
    {
        var runtime = Encoding.UTF8.GetBytes("runtime");
        var model = Encoding.UTF8.GetBytes("model");
        var pinnedManifest = BuildManifestJson("2.0.0",
            ("asr-worker/crispasr/runtime.dll", runtime),
            ("asr-worker/models/model.gguf", model));
        var legacyManifest = BuildManifestJson("1.0.0", ("asr-worker/crispasr/runtime.dll", runtime));
        var legacyPack = BuildPack("legacy.zip", legacyManifest, ("asr-worker/crispasr/runtime.dll", runtime));
        var service = new OfflinePackService(_worker, pinnedManifest);

        var info = service.ReadInfo(legacyPack);
        Assert.Single(info.Files);
        Assert.Equal("1.0.0", info.Version);

        var result = await service.ImportAsync(legacyPack);
        Assert.Equal(1, result.InstalledFiles);
        Assert.Equal(runtime, await File.ReadAllBytesAsync(Path.Combine(_worker, "crispasr", "runtime.dll")));
        Assert.False(File.Exists(Path.Combine(_worker, "models", "model.gguf")));
    }

    private (OfflinePackService Service, string ManifestJson) CreateService(params (string Path, byte[] Bytes)[] files)
    {
        var manifest = BuildManifestJson("1.2.3", files);
        return (new OfflinePackService(_worker, manifest), manifest);
    }

    private static string BuildManifestJson(string version, params (string Path, byte[] Bytes)[] files)
        => BuildManifestJson(version, "asr-worker", files);

    private static string BuildManifestJson(string version, string kind, params (string Path, byte[] Bytes)[] files)
    {
        return JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            kind,
            version,
            createdAt = "2026-12-17T00:00:00Z",
            files = files.Select(file => new
            {
                path = file.Path,
                bytes = (long)file.Bytes.Length,
                sha256 = Convert.ToHexString(SHA256.HashData(file.Bytes)).ToLowerInvariant()
            })
        });
    }

    private string BuildPack(string name, string manifestJson, params (string Path, byte[] Bytes)[] entries)
    {
        var path = Path.Combine(_root, name);
        if (File.Exists(path)) File.Delete(path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        var manifestEntry = archive.CreateEntry("pack.json");
        using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
        {
            writer.Write(manifestJson);
        }
        foreach (var (entryPath, bytes) in entries)
        {
            var entry = archive.CreateEntry(entryPath);
            using var stream = entry.Open();
            stream.Write(bytes);
        }
        return path;
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "dependencies.json")) && Directory.Exists(Path.Combine(directory.FullName, "scripts")))
                return directory.FullName;
            directory = directory.Parent;
        }
        return null;
    }

    private sealed class SynchronousProgress(Action<OfflinePackProgress> onReport) : IProgress<OfflinePackProgress>
    {
        public void Report(OfflinePackProgress value) => onReport(value);
    }
}