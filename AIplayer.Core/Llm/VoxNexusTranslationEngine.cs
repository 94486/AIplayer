using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using AIplayer.Hardware;
using AIplayer.Asr;
using AIplayer.Settings;

namespace AIplayer.Llm;

/// <summary>Resolved locations and acceleration choice for the VoxNexus runtime.</summary>
public sealed class VoxNexusRuntimeOptions
{
    public string? RuntimeDirectory { get; init; }
    public string? ModelPath { get; init; }
    public VoxNexusAcceleration Acceleration { get; init; } = VoxNexusAcceleration.Auto;
    public int? Threads { get; init; }
}

public static class VoxNexusRuntimePaths
{
    public const string ModelFileName = "VoxNexus-MT-0.6B-Q4_0.gguf";
    public const string ExecutableFileName = "voxnexus-mt-cli.exe";
    public const string AlternateExecutableFileName = "voxnexus-cli.exe";
    public const string ModelDownloadUrl =
        "https://huggingface.co/voxnexusai/VoxNexus-MT-0.6B-GGUF/resolve/main/VoxNexus-MT-0.6B-Q4_0.gguf?download=true";

    public static string DefaultRuntimeDirectory => Path.Combine(AsrRuntimePaths.WorkerDirectory, "voxnexus");

    public static string ResolveRuntimeDirectory(string? customDirectory)
    {
        if (string.IsNullOrWhiteSpace(customDirectory)) return DefaultRuntimeDirectory;
        var trimmed = customDirectory.Trim();
        return Path.GetFullPath(Path.IsPathRooted(trimmed)
            ? trimmed
            : Path.Combine(AppContext.BaseDirectory, trimmed));
    }

    public static string? FindExecutable(string runtimeDirectory)
    {
        foreach (var candidate in new[]
                 {
                     Path.Combine(runtimeDirectory, ExecutableFileName),
                     Path.Combine(runtimeDirectory, "bin", ExecutableFileName),
                     Path.Combine(runtimeDirectory, AlternateExecutableFileName),
                     Path.Combine(runtimeDirectory, "bin", AlternateExecutableFileName)
                 })
        {
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>
    /// True when the VoxNexus runtime directory contains a CUDA backend
    /// (ggml-cuda*.dll). The bundled CLI is CPU-only; telling the user "GPU"
    /// without this check would be misleading because llama.cpp silently stays
    /// on CPU when no GPU backend is present.
    /// </summary>
    public static bool HasGpuBackend(string? customDirectory)
    {
        try
        {
            var runtimeDirectory = ResolveRuntimeDirectory(customDirectory);
            foreach (var directory in new[] { runtimeDirectory, Path.Combine(runtimeDirectory, "bin") })
            {
                if (!Directory.Exists(directory)) continue;
                if (Directory.EnumerateFiles(directory, "ggml-cuda*.dll").Any()) return true;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { }
        return false;
    }

    public static string ResolveModelPath(string? customModelPath, string? modelsDirectory = null)
    {
        var resolvedModels = modelsDirectory ?? AsrRuntimePaths.ModelsDirectory;
        if (string.IsNullOrWhiteSpace(customModelPath))
            return Path.Combine(resolvedModels, ModelFileName);
        var trimmed = customModelPath.Trim();
        if (Path.IsPathRooted(trimmed)) return Path.GetFullPath(trimmed);
        var besideModels = Path.Combine(resolvedModels, trimmed);
        if (File.Exists(besideModels)) return besideModels;
        return string.IsNullOrEmpty(Path.GetDirectoryName(trimmed))
            ? Path.Combine(resolvedModels, trimmed)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, trimmed));
    }
}

/// <summary>
/// VoxNexus-MT language codes and lightweight source-language detection.
/// Ported from HYMP's LangGuess / VoxNexusEngine mapping.
/// </summary>
public static class VoxNexusLanguages
{
    private static readonly Regex French = new(@"\b(le|la|les|des|une|est|dans|pour|que|qui|pas|avec|vous|nous|je|il|elle|et)\b", RegexOptions.Compiled);
    private static readonly Regex German = new(@"\b(der|die|das|und|ist|nicht|ich|du|wir|sie|mit|für|ein|eine|auf|von|zu)\b", RegexOptions.Compiled);
    private static readonly Regex Spanish = new(@"\b(el|la|los|las|que|de|en|un|una|es|por|para|con|no|se|del|al|como)\b", RegexOptions.Compiled);
    private static readonly Regex Italian = new(@"\b(il|lo|la|gli|le|che|di|un|una|è|per|con|non|sono|questo|della|del)\b", RegexOptions.Compiled);
    private static readonly Regex Portuguese = new(@"\b(o|a|os|as|que|de|em|um|uma|é|para|com|não|do|da|dos|das|se)\b", RegexOptions.Compiled);
    private static readonly Regex Dutch = new(@"\b(de|het|een|en|van|is|niet|ik|je|we|zijn|met|voor|op|dat|die)\b", RegexOptions.Compiled);
    private static readonly Regex Indonesian = new(@"\b(dan|yang|di|ke|dari|ini|itu|untuk|dengan|tidak|saya|kamu|akan|pada|adalah)\b", RegexOptions.Compiled);
    private static readonly Regex Malaysian = new(@"\b(dan|yang|di|ke|dari|ini|itu|untuk|dengan|tidak|saya|awak|akan|pada|ialah)\b", RegexOptions.Compiled);
    private static readonly Regex Turkish = new(@"\b(ve|bir|bu|için|ile|değil|çok|ama|gibi|daha|var|yok|ben|sen|o)\b", RegexOptions.Compiled);
    private static readonly Regex Czech = new(@"\b(a|je|v|na|se|že|to|není|jsem|jsi|jsou|pro|jak|ale|jak|který)\b", RegexOptions.Compiled);

    public static string ToVoxSource(string? language)
    {
        var l = (language ?? string.Empty).Replace("<|", " ").Replace("|>", " ").Trim().ToLowerInvariant().Replace('_', '-');
        if (l.Length == 0) return string.Empty;
        var token = Regex.Split(l, @"[\s,;]+").FirstOrDefault(part => Regex.IsMatch(part, @"^[a-z]{2,3}(-[a-z0-9]+)?$"));
        if (string.IsNullOrEmpty(token)) return string.Empty;
        if (token.StartsWith("cmn", StringComparison.Ordinal)) return "zh-Hans";
        return token switch
        {
            "zh" or "zh-cn" or "zh-hans" => "zh-Hans",
            "yue" or "zh-tw" or "zh-hant" or "zh-hk" or "cantonese" => "zh-Hant",
            "tl" or "fil" or "tl-ph" => "fil",
            _ => token
        };
    }

    public static string ToVoxTarget(string? targetLanguage)
    {
        var text = targetLanguage?.Trim();
        if (string.IsNullOrEmpty(text)) return "en";
        if (TranslationLanguageCodes.TryResolve(text, out var code) || TryResolveVoxName(text, out code))
            return FromShortCode(code);
        // Already a VoxNexus/HuggingFace language tag such as zh-Hans or zho_Hant.
        var direct = text.Replace('_', '-').ToLowerInvariant();
        return direct switch
        {
            "zho-hans" or "zh-hans" or "zh-cn" or "zh" => "zh-Hans",
            "zho-hant" or "zh-hant" or "zh-tw" or "yue" => "zh-Hant",
            "eng-latn" or "en" => "en",
            "jpn-jpan" or "ja" => "ja",
            "kor-hang" or "ko" => "ko",
            _ => Regex.IsMatch(direct, "^[a-z]{2,3}(-[a-z0-9]+)?$") ? ToVoxSource(direct) : "en"
        };
    }

    private static bool TryResolveVoxName(string text, out string code)
    {
        code = text.ToLowerInvariant() switch
        {
            "filipino" or "tagalog" => "fil",
            "urdu" => "ur",
            "persian" or "farsi" => "fa",
            "marathi" => "mr",
            "gujarati" => "gu",
            "telugu" => "te",
            "tamil" => "ta",
            "bengali" => "bn",
            "burmese" => "my",
            "khmer" => "km",
            "hebrew" => "he",
            "czech" => "cs",
            "malay" => "ms",
            _ => string.Empty
        };
        return code.Length > 0;
    }

    private static string FromShortCode(string code) => code.ToLowerInvariant() switch
    {
        "zh" or "zh-cn" or "zh-hans" => "zh-Hans",
        "zh-tw" or "zh-hant" or "yue" => "zh-Hant",
        "tl" or "fil" => "fil",
        _ => code.ToLowerInvariant()
    };

    /// <summary>
    /// Approximates the source language from the text itself. Models like
    /// Parakeet return text only, so translation backends need a hint to pick
    /// the correct VoxNexus source/target pair.
    /// </summary>
    public static string DetectSourceLanguage(string? text)
    {
        var raw = text?.Trim() ?? string.Empty;
        if (raw.Length == 0) return string.Empty;
        if (raw.Any(c => c is >= '\u3040' and <= '\u30ff')) return "ja";
        if (raw.Any(c => c is >= '\uac00' and <= '\ud7af')) return "ko";
        if (raw.Any(c => c is >= '\u4e00' and <= '\u9fff')) return "zh-Hans";
        if (raw.Any(c => c is >= '\u0400' and <= '\u04ff'))
            return raw.IndexOfAny(['і', 'ї', 'є', 'ґ', 'І', 'Ї', 'Є', 'Ґ']) >= 0 ? "uk" : "ru";
        if (raw.Any(c => c is >= '\u0590' and <= '\u05ff')) return "he";
        if (raw.Any(c => c is >= '\u0600' and <= '\u06ff')) return raw.Any(c => c is >= '\u06a9' and <= '\u06af') ? "fa" : "ar";
        if (raw.Any(c => c is >= '\u0900' and <= '\u097f')) return "hi";
        if (raw.Any(c => c is >= '\u0980' and <= '\u09ff')) return "bn";
        if (raw.Any(c => c is >= '\u0b80' and <= '\u0bff')) return "ta";
        if (raw.Any(c => c is >= '\u0c00' and <= '\u0c7f')) return "te";
        if (raw.Any(c => c is >= '\u0a80' and <= '\u0aff')) return "gu";
        if (raw.Any(c => c is >= '\u0e00' and <= '\u0e7f')) return "th";
        if (raw.Any(c => c is >= '\u1780' and <= '\u17ff')) return "km";
        if (raw.Any(c => c is >= '\u1000' and <= '\u109f')) return "my";
        if (raw.Contains('ß') || raw.Contains('ä') || raw.Contains('ö') || raw.Contains('ü') || raw.Contains('Ä') || raw.Contains('Ö') || raw.Contains('Ü')) return "de";
        if (raw.Contains('ñ') || raw.Contains('¿') || raw.Contains('¡')) return "es";
        if (raw.Contains('ã') || raw.Contains('õ') || raw.Contains('ç')) return "pt";
        if (raw.Contains('ł') || raw.Contains('ą') || raw.Contains('ę') || raw.Contains('ś') || raw.Contains('ż')) return "pl";
        if (raw.Contains('ř') || raw.Contains('ě') || raw.Contains('ů')) return "cs";
        if (raw.Contains('ă') || raw.Contains('ș') || raw.Contains('ț')) return "ro";
        if (raw.Contains('ğ') || raw.Contains('ı') || raw.Contains('ş')) return "tr";
        if (raw.Contains('ơ') || raw.Contains('ư') || raw.Contains('đ')) return "vi";
        var lower = raw.ToLowerInvariant();
        var words = string.Join(' ', Regex.Split(lower, @"[^\p{L}']+").Where(word => word.Length > 0).Take(80));
        var scores = new Dictionary<string, int>
        {
            ["fr"] = French.Matches(words).Count,
            ["de"] = German.Matches(words).Count,
            ["es"] = Spanish.Matches(words).Count,
            ["it"] = Italian.Matches(words).Count,
            ["pt"] = Portuguese.Matches(words).Count,
            ["nl"] = Dutch.Matches(words).Count,
            ["id"] = Indonesian.Matches(words).Count,
            ["ms"] = Malaysian.Matches(words).Count,
            ["tr"] = Turkish.Matches(words).Count,
            ["cs"] = Czech.Matches(words).Count
        };
        var best = scores.MaxBy(pair => pair.Value);
        if (best.Value >= 2)
        {
            // Indonesian and Malay share many function words; prefer Indonesian
            // unless the Malay-only markers are present.
            if (best.Key == "ms" && !lower.Contains("awak") && !lower.Contains("ialah")) return "id";
            return best.Key;
        }
        return "en";
    }
}

internal sealed record VoxNexusLaunchOptions(string ExecutablePath, string ModelPath, string Source, string Target, bool UseGpu, int Threads)
{
    public IReadOnlyList<string> BuildArguments()
    {
        var args = new List<string>
        {
            "-m", ModelPath,
            "-s", Source,
            "-t", Target,
            "--max-input-tokens", "512",
            "--max-output-tokens", "512",
            "--threads", Threads.ToString(),
            "--threads-batch", Threads.ToString()
        };
        // voxnexus-mt.cpp exposes CUDA/GPU backends through the usual llama.cpp
        // offload switch; CPU-only builds may silently ignore the flag, so the
        // preset service checks for ggml-cuda*.dll and the engine retries on CPU
        // if a GPU worker fails.
        if (UseGpu) { args.Add("--n-gpu-layers"); args.Add("-1"); }
        return args;
    }
}

internal interface IVoxNexusWorkerProcess : IDisposable
{
    bool HasExited { get; }
    bool WaitForExit(int milliseconds);
    void Kill();
    StreamWriter StandardInput { get; }
    TextReader StandardOutput { get; }
    TextReader StandardError { get; }
}

internal sealed class SystemVoxNexusWorkerProcess : IVoxNexusWorkerProcess
{
    private readonly Process _process;

    public SystemVoxNexusWorkerProcess(VoxNexusLaunchOptions launch)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = launch.ExecutablePath,
            WorkingDirectory = Path.GetDirectoryName(launch.ExecutablePath) ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in launch.BuildArguments()) startInfo.ArgumentList.Add(argument);
        var runtimeDirectory = Path.GetDirectoryName(launch.ExecutablePath) ?? startInfo.WorkingDirectory;
        startInfo.Environment["GGML_BACKEND_PATH"] = runtimeDirectory;
        var path = startInfo.Environment.TryGetValue("PATH", out var existing) ? existing : Environment.GetEnvironmentVariable("PATH");
        startInfo.Environment["PATH"] = string.IsNullOrEmpty(path) ? runtimeDirectory : $"{runtimeDirectory}{Path.PathSeparator}{path}";
        _process = Process.Start(startInfo) ?? throw new InvalidOperationException($"Could not start {launch.ExecutablePath}.");
        AIplayer.Diagnostics.ChildProcessJob.TryAttach(_process);
    }

    public bool HasExited => _process.HasExited;
    public bool WaitForExit(int milliseconds) => _process.WaitForExit(milliseconds);
    public void Kill() { try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); } }
    public StreamWriter StandardInput => _process.StandardInput;
    public TextReader StandardOutput => _process.StandardOutput;
    public TextReader StandardError => _process.StandardError;
    public void Dispose()
    {
        try { StandardInput.Dispose(); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        try { _process.Dispose(); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
    }
}

internal interface IVoxNexusTranslator
{
    string AccelerationLabel { get; }
    Task<string> TranslateAsync(string text, string? sourceLanguage, string targetLanguage, Action<string>? onDelta, CancellationToken cancellationToken);
}

/// <summary>
/// VoxNexus-MT worker pool modelled on HYMP's VoxNexusEngine. The upstream CLI
/// keeps one process per source/target language pair and speaks a line-based
/// stdin/stdout protocol. Workers are reused across batches and seeks, capped
/// at three language pairs, idle-released, and transparently respawned after a
/// cancelled request or a GPU startup failure falls back to CPU.
/// </summary>
internal sealed class VoxNexusTranslationEngine : IVoxNexusTranslator, IDisposable
{
    private const int MaximumWorkers = 3;
    private static readonly TimeSpan WorkerTimeout = TimeSpan.FromSeconds(60);
    internal static readonly TimeSpan IdleReleaseDelay = TimeSpan.FromMinutes(12);
    private static readonly object Eof = new();

    private readonly VoxNexusRuntimeOptions _options;
    private readonly Func<VoxNexusLaunchOptions, IVoxNexusWorkerProcess> _processFactory;
    private readonly object _gate = new();
    private readonly Dictionary<string, Worker> _workers = new(StringComparer.Ordinal);
    private readonly Timer _idleTimer;
    private string? _resolvedExecutable;
    private string? _resolvedModel;
    private bool _gpuFallback;
    private DateTime _lastActivityUtc = DateTime.UtcNow;
    private volatile bool _disposed;

    internal VoxNexusTranslationEngine(VoxNexusRuntimeOptions options, Func<VoxNexusLaunchOptions, IVoxNexusWorkerProcess>? processFactory = null)
    {
        _options = options;
        _processFactory = processFactory ?? (launch => new SystemVoxNexusWorkerProcess(launch));
        _idleTimer = new Timer(_ => ReleaseIdleWorkers(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public string AccelerationLabel
    {
        get
        {
            var gpu = UsesGpu();
            if (gpu) return "GPU (CUDA)";
            return _options.Acceleration switch
            {
                VoxNexusAcceleration.Cpu => "CPU",
                VoxNexusAcceleration.Gpu => "CPU (GPU unavailable)",
                _ => "CPU (auto fallback)"
            };
        }
    }

    internal bool LastLaunchUsedGpu { get; private set; }

    private bool UsesGpu() => _options.Acceleration switch
    {
        VoxNexusAcceleration.Gpu => !_gpuFallback,
        VoxNexusAcceleration.Cpu => false,
        _ => !_gpuFallback && ThreadBudget.CudaAvailable
    };

    public async Task<string> TranslateAsync(string text, string? sourceLanguage, string targetLanguage, Action<string>? onDelta, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var clean = NormalizeLine(text);
        if (clean.Length == 0) return string.Empty;
        cancellationToken.ThrowIfCancellationRequested();

        var target = VoxNexusLanguages.ToVoxTarget(targetLanguage);
        var source = !string.IsNullOrWhiteSpace(sourceLanguage) &&
                     !sourceLanguage.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? VoxNexusLanguages.ToVoxSource(sourceLanguage)
            : string.Empty;
        if (source.Length == 0) source = VoxNexusLanguages.DetectSourceLanguage(clean);
        // Same-language input (e.g. an auto-detected Chinese line with a Chinese
        // target) and unsupported hints avoid spawning a redundant worker.
        if (source.Length == 0) source = target.StartsWith("zh", StringComparison.Ordinal) ? "en" : "zh-Hans";
        if (source == target)
        {
            onDelta?.Invoke(clean);
            return clean;
        }

        var stopwatch = Stopwatch.StartNew();
        var join = target is "zh-Hans" or "zh-Hant" or "ja" ? string.Empty : " ";
        var pieces = SplitLine(clean);
        var builder = new StringBuilder();
        for (var index = 0; index < pieces.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var translated = await TranslatePieceAsync(pieces[index], source, target, cancellationToken).ConfigureAwait(false);
            if (index > 0) builder.Append(join);
            builder.Append(translated);
        }
        stopwatch.Stop();
        var result = Regex.Replace(builder.ToString(), @"\r?\n+", " ").Trim();
        InferenceMetrics.RecordMt(stopwatch.ElapsedMilliseconds, result.Length);
        onDelta?.Invoke(result);
        return result;
    }

    private async Task<string> TranslatePieceAsync(string piece, string source, string target, CancellationToken cancellationToken, bool retry = true)
    {
        string? error;
        try
        {
            (var translation, error) = await TranslateOneAsync(piece, source, target, cancellationToken).ConfigureAwait(false);
            if (translation is not null) return translation;
        }
        catch (IOException exception)
        {
            error = $"VoxNexus process communication failed: {exception.Message}";
        }

        var message = string.IsNullOrWhiteSpace(error) ? "VoxNexus translation failed" : error!;
        // A fresh GPU worker may exit before producing any output when the
        // installed build or driver lacks CUDA. In Auto or explicit GPU mode
        // switch the pool to CPU and retry once, mirroring HYMP's automatic CPU
        // fallback instead of failing translation outright.
        var workerFailed = IsDeadWorkerError(message) || message.Contains("timed out", StringComparison.OrdinalIgnoreCase);
        if (retry && workerFailed && _options.Acceleration != VoxNexusAcceleration.Cpu && UsesGpu())
        {
            _gpuFallback = true;
            DestroyAllWorkers();
            RuntimeResourceStatus.ReportTranslation("VoxNexus", AccelerationLabel, 0, "VoxNexus GPU worker failed; switched to CPU.");
            return await TranslatePieceAsync(piece, source, target, cancellationToken, retry: false).ConfigureAwait(false);
        }
        if (retry && workerFailed)
            return await TranslatePieceAsync(piece, source, target, cancellationToken, retry: false).ConfigureAwait(false);
        if (piece.Length > 24 && Regex.IsMatch(message, "too long|token|length|exceed|length|exceeded|limit", RegexOptions.IgnoreCase))
        {
            var middle = piece.Length / 2;
            var first = await TranslatePieceAsync(piece[..middle], source, target, cancellationToken).ConfigureAwait(false);
            var second = await TranslatePieceAsync(piece[middle..], source, target, cancellationToken).ConfigureAwait(false);
            var join = target is "zh-Hans" or "zh-Hant" or "ja" ? string.Empty : " ";
            return first + join + second;
        }
        throw new LlmProviderException("VoxNexus", message);
    }

    private async Task<(string? Translation, string? Error)> TranslateOneAsync(string line, string source, string target, CancellationToken cancellationToken)
    {
        var worker = ObtainWorker(source, target);
        try
        {
            // One request per worker at a time: the CLI answers one stdout line per
            // stdin line, so interleaved writes would mismatch responses.
            await worker.RequestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                lock (worker.SyncRoot) worker.LastError = string.Empty;
                try
                {
                    var stdin = worker.Process.StandardInput;
                    await stdin.WriteLineAsync(line).ConfigureAwait(false);
                    await stdin.FlushAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or ObjectDisposedException)
                {
                    DropWorker(worker, kill: true);
                    return (null, $"VoxNexus process communication failed: {exception.Message}");
                }

                return await AwaitResponseAsync(worker, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                worker.RequestGate.Release();
            }
        }
        finally
        {
            ReleaseWorker(worker);
        }
    }

    private async Task<(string? Translation, string? Error)> AwaitResponseAsync(Worker worker, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + WorkerTimeout;
        while (true)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                DropWorker(worker, kill: true);
                cancellationToken.ThrowIfCancellationRequested();
            }
            object? item;
            try
            {
                // Bounded queue poll, matching the HYMP worker protocol.
                if (!worker.Lines.TryTake(out item, 100, cancellationToken))
                {
                    if (DateTime.UtcNow > deadline)
                    {
                        DropWorker(worker, kill: true);
                        return (null, "VoxNexus translation timed out");
                    }
                    if (worker.Process.HasExited && worker.Lines.Count == 0)
                    {
                        var exitError = worker.LastError.Length > 0 ? worker.LastError : "VoxNexus engine exited";
                        DropWorker(worker, kill: false);
                        return (null, exitError);
                    }
                    continue;
                }
            }
            catch (OperationCanceledException)
            {
                DropWorker(worker, kill: true);
                throw;
            }

            if (ReferenceEquals(item, Eof))
            {
                var eofError = worker.LastError.Length > 0 ? worker.LastError : "VoxNexus engine exited";
                DropWorker(worker, kill: true);
                return (null, eofError);
            }
            var output = ((string)item).Trim();
            if (output.Length == 0)
            {
                // The CLI signals an empty failed translation by printing a blank
                // line; stderr carries the actual reason.
                await Task.Delay(60, cancellationToken).ConfigureAwait(false);
                var detail = worker.LastError.Length > 0 ? worker.LastError : "VoxNexus translation failed";
                DropWorker(worker, kill: true);
                return (null, detail);
            }
            lock (worker.SyncRoot) worker.HasSucceeded = true;
            return (output, null);
        }
    }

    private static bool IsDeadWorkerError(string message) =>
        message.Contains("exited", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("communication failed", StringComparison.OrdinalIgnoreCase) ||
        message.Contains("已退出", StringComparison.Ordinal) ||
        message.Contains("进程通信失败", StringComparison.Ordinal);

    private Worker ObtainWorker(string source, string target)
    {
        var key = $"{source}->{target}";
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            TouchActivity();
            if (_workers.TryGetValue(key, out var existing))
            {
                if (!existing.Process.HasExited)
                {
                    existing.LastUsedUtc = DateTime.UtcNow;
                    existing.InUse++;
                    return existing;
                }
                _workers.Remove(key);
                RetireWorker(existing, kill: false);
            }
            // Prefer an idle language pair when the pool is full. Never kill a
            // worker that still has queued or running requests: briefly holding
            // one extra pair is safer than failing active translations.
            while (_workers.Count >= MaximumWorkers)
            {
                var idle = _workers
                    .Where(pair => pair.Value.InUse == 0)
                    .OrderBy(pair => pair.Value.LastUsedUtc)
                    .Select(pair => pair.Key)
                    .FirstOrDefault();
                if (idle is null) break;
                var victim = _workers[idle];
                _workers.Remove(idle);
                RetireWorker(victim, kill: true);
            }
            var worker = SpawnWorker(source, target);
            worker.InUse = 1;
            _workers[key] = worker;
            ReportTranslationState();
            return worker;
        }
    }

    private void ReleaseWorker(Worker worker)
    {
        lock (_gate)
        {
            worker.InUse = Math.Max(0, worker.InUse - 1);
            worker.LastUsedUtc = DateTime.UtcNow;
            if (!worker.Retired || worker.InUse > 0) return;
            foreach (var pair in _workers.Where(pair => ReferenceEquals(pair.Value, worker)).ToArray())
                _workers.Remove(pair.Key);
            DisposeWorker(worker);
        }
    }

    private Worker SpawnWorker(string source, string target)
    {
        EnsureResolvedPaths();
        var useGpu = UsesGpu();
        var threads = _options.Threads ?? ThreadBudget.TranslationThreads(useGpu);
        var launch = new VoxNexusLaunchOptions(_resolvedExecutable!, _resolvedModel!, source, target, useGpu, threads);
        LastLaunchUsedGpu = useGpu;
        IVoxNexusWorkerProcess process;
        try
        {
            process = _processFactory(launch);
        }
        catch (Exception exception)
        {
            throw new LlmProviderException("VoxNexus", $"Could not start VoxNexus ({launch.ExecutablePath}): {exception.Message}", innerException: exception);
        }

        var worker = new Worker(process);
        _ = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                    worker.Lines.Add(line);
            }
            catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
            worker.Lines.Add(Eof);
        });
        _ = Task.Run(async () =>
        {
            try
            {
                while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    if (Regex.IsMatch(line, "error|failed|exceed|invalid|unsupported|不|失败", RegexOptions.IgnoreCase))
                    {
                        lock (worker.SyncRoot) worker.LastError = line.Trim().Length > 240 ? line.Trim()[..240] : line.Trim();
                    }
                }
            }
            catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        });
        return worker;
    }

    private void EnsureResolvedPaths()
    {
        if (_resolvedExecutable is null)
        {
            var runtimeDirectory = VoxNexusRuntimePaths.ResolveRuntimeDirectory(_options.RuntimeDirectory);
            _resolvedExecutable = VoxNexusRuntimePaths.FindExecutable(runtimeDirectory)
                ?? throw new LlmProviderException("VoxNexus",
                    $"The VoxNexus runtime executable was not found in '{runtimeDirectory}'. " +
                    $"Place {VoxNexusRuntimePaths.ExecutableFileName} and its DLLs in asr-worker\\voxnexus (or set the VoxNexus runtime folder in Settings).");
        }
        if (_resolvedModel is null)
        {
            _resolvedModel = VoxNexusRuntimePaths.ResolveModelPath(_options.ModelPath);
            if (!File.Exists(_resolvedModel) || !CrispAsrModelFormat.IsGgufFile(_resolvedModel))
                throw new LlmProviderException("VoxNexus", $"The VoxNexus translation model was not found or is invalid: {_resolvedModel}. Run the ASR installer or set the VoxNexus model path in Settings.");
        }
    }

    private void DropWorker(Worker worker, bool kill)
    {
        lock (_gate)
        {
            foreach (var pair in _workers.Where(pair => ReferenceEquals(pair.Value, worker)).ToArray())
                _workers.Remove(pair.Key);
            RetireWorker(worker, kill);
        }
    }

    // Caller must hold _gate.
    private void RetireWorker(Worker worker, bool kill)
    {
        worker.Retired = true;
        if (kill) KillWorkerProcess(worker);
        if (worker.InUse == 0) DisposeWorker(worker);
    }

    // Caller must hold _gate. Killing is safe while a request is still in
    // flight, but the streams/gate are only disposed once InUse reaches zero.
    private static void KillWorkerProcess(Worker worker)
    {
        if (worker.Disposed) return;
        try { worker.Process.Kill(); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
    }

    // Caller must hold _gate.
    private static void DisposeWorker(Worker worker)
    {
        if (worker.Disposed) return;
        worker.Disposed = true;
        try { worker.Process.Dispose(); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        try { worker.RequestGate.Dispose(); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
    }

    private void DestroyAllWorkers()
    {
        lock (_gate)
        {
            var workers = _workers.Values.ToList();
            _workers.Clear();
            foreach (var worker in workers) RetireWorker(worker, kill: true);
            ReportTranslationState();
        }
    }

    private void ReportTranslationState(string? fallbackReason = null)
    {
        RuntimeResourceStatus.ReportTranslation("VoxNexus", AccelerationLabel, _workers.Count,
            fallbackReason ?? (_gpuFallback ? "VoxNexus GPU worker unavailable; using CPU." : null));
    }

    private void ReleaseIdleWorkers()
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (DateTime.UtcNow - _lastActivityUtc < IdleReleaseDelay)
            {
                _idleTimer.Change(IdleReleaseDelay, Timeout.InfiniteTimeSpan);
                return;
            }
            var released = 0;
            foreach (var pair in _workers.Where(pair => pair.Value.InUse == 0).ToArray())
            {
                _workers.Remove(pair.Key);
                RetireWorker(pair.Value, kill: true);
                released++;
            }
            // Busy workers are not killed mid-request; check again soon.
            if (released < MaximumWorkers && _workers.Count > 0)
                _idleTimer.Change(TimeSpan.FromMinutes(1), Timeout.InfiniteTimeSpan);
        }
    }

    private void TouchActivity()
    {
        _lastActivityUtc = DateTime.UtcNow;
        try { _idleTimer.Change(IdleReleaseDelay, Timeout.InfiniteTimeSpan); } catch (ObjectDisposedException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { _idleTimer.Dispose(); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        DestroyAllWorkers();
    }

    internal static string NormalizeLine(string? text) =>
        (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();

    /// <summary>Keeps each CLI request at most 120 characters on natural boundaries (HYMP splitVoxLine).</summary>
    internal static IReadOnlyList<string> SplitLine(string line, int maxLength = 120)
    {
        var result = new List<string>();
        var rest = line.Trim();
        if (rest.Length == 0) return result;
        const string stops = "。！？!?；;，,、. ";
        while (rest.Length > maxLength)
        {
            var cut = -1;
            for (var i = Math.Min(maxLength, rest.Length) - 1; i >= 12; i--)
            {
                if (stops.IndexOf(rest[i]) >= 0) { cut = i + 1; break; }
            }
            if (cut <= 0) cut = maxLength;
            var head = rest[..cut].Trim();
            if (head.Length > 0) result.Add(head);
            rest = rest[cut..].Trim();
        }
        if (rest.Length > 0) result.Add(rest);
        return result;
    }

    private sealed class Worker(IVoxNexusWorkerProcess process)
    {
        public IVoxNexusWorkerProcess Process { get; } = process;
        public SemaphoreSlim RequestGate { get; } = new(1, 1);
        public object SyncRoot { get; } = new();
        public BlockingCollection<object> Lines { get; } = new(new ConcurrentQueue<object>());
        public string LastError { get; set; } = string.Empty;
        public bool HasSucceeded { get; set; }
        public DateTime LastUsedUtc { get; set; } = DateTime.UtcNow;
        public int InUse { get; set; }
        public bool Retired { get; set; }
        public bool Disposed { get; set; }
    }
}
