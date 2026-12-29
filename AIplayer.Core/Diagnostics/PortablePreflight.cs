using AIplayer.Asr;
using AIplayer.Llm;
using AIplayer.Settings;

namespace AIplayer.Diagnostics;

public sealed record PortablePreflightIssue(string Component, string Path);

public sealed record PortablePreflightReport(IReadOnlyList<PortablePreflightIssue> Issues)
{
    public bool IsHealthy => Issues.Count == 0;

    public string Summary => string.Join("; ", Issues.Select(issue => $"{issue.Component}={issue.Path}"));
}

/// <summary>
/// Verifies that the files required by the current portable folder are present and
/// non-empty. Runs at startup so a copied directory with a missing runtime, model, or
/// translation binary is visible in Logs\app.jsonl before a user opens a video.
/// </summary>
public static class PortablePreflight
{
    public static PortablePreflightReport Check(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var issues = new List<PortablePreflightIssue>();
        try
        {
            var worker = AsrRuntimePaths.ResolveWorkerDirectory(settings.Asr.WorkerDirectory);
            var crispDll = Path.Combine(worker, "crispasr", "crispasr.dll");
            if (!IsNonEmptyFile(crispDll)) issues.Add(new("crispasr", crispDll));
            var legacyFfmpeg = Path.Combine(worker, "ffmpeg.exe");
            if (!IsNonEmptyFile(Path.Combine(worker, "ffmpeg", "ffmpeg.exe")) && !IsNonEmptyFile(legacyFfmpeg))
                issues.Add(new("ffmpeg", Path.Combine(worker, "ffmpeg", "ffmpeg.exe")));

            var models = Path.Combine(worker, "models");
            var resolved = AsrModelAvailability.ResolveForSettings(settings, worker);
            var modelPath = Path.Combine(models, resolved.ModelPath);
            if (!IsNonEmptyFile(modelPath)) issues.Add(new("asr-model", modelPath));

            if (settings.Llm.Provider.Equals(LlmSettings.DefaultLocalProvider, StringComparison.OrdinalIgnoreCase))
            {
                var voxRuntime = string.IsNullOrWhiteSpace(settings.Llm.VoxNexusRuntimeDirectory)
                    ? Path.Combine(worker, "voxnexus")
                    : VoxNexusRuntimePaths.ResolveRuntimeDirectory(settings.Llm.VoxNexusRuntimeDirectory);
                if (VoxNexusRuntimePaths.FindExecutable(voxRuntime) is null)
                    issues.Add(new("voxnexus-runtime", voxRuntime));
                var voxModel = VoxNexusRuntimePaths.ResolveModelPath(settings.Llm.VoxNexusModelPath, models);
                if (!IsNonEmptyFile(voxModel)) issues.Add(new("voxnexus-model", voxModel));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            issues.Add(new("preflight-exception", exception.Message));
        }
        return new PortablePreflightReport(issues);
    }

    private static bool IsNonEmptyFile(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length > 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return false;
        }
    }
}