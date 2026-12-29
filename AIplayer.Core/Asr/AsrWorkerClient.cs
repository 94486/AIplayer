using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using AIplayer.Hardware;
using AIplayer.Settings;
using AIplayer.Subtitle;

namespace AIplayer.Asr;

/// <summary>
/// In-process WinUI3 C# client for the prebuilt CrispASR native runtime.
/// CrispASR owns ASR and forced alignment; this class only adapts its C ABI to
/// the application's asynchronous subtitle and live-caption interfaces.
/// </summary>
public sealed class AsrWorkerClient : IAsrEngine
{
    private const int SampleRate = 16_000;
    private const double FirstChunkSeconds = 5;
    private const int LiveDecodeIntervalSamples = SampleRate;
    private readonly object _lifecycleLock = new();
    private readonly SemaphoreSlim _inferenceLock = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _requests = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, LiveStream> _streams = new(StringComparer.Ordinal);
    private nint _session;
    private string? _runtimeDirectory;
    private string? _modelPath;
    private string? _alignerPath;
    private string? _sessionKey;
    private string _device = "auto";
    private AsrAlignerDevice _alignerDevice = AsrAlignerDevice.Auto;
    private bool _alignerUseGpu;
    private bool _sessionUsesGpu;
    private string? _lastFallbackReason;
    private AsrModelKind _modelKind = AsrModelKind.Unknown;
    private int _threadCount;
    private bool _disposed;
    // Set once when an Auto device GPU session fails to open; later loads skip
    // the failing GPU attempt and keep using the CPU session.
    private static volatile bool _gpuAutoFallback;

    /// <summary>Test hook: clears the process-wide "GPU session failed, stay on CPU" memo.</summary>
    internal static void ResetGpuAutoFallback() => _gpuAutoFallback = false;

    public AsrWorkerState State { get; private set; } = AsrWorkerState.NotStarted;
    public event EventHandler<AsrWorkerState>? StateChanged;
    public event EventHandler<string>? WorkerLog;
    public event EventHandler<AsrEvent>? LiveResultReceived;

    public string? ActiveModelName => _modelKind == AsrModelKind.Unknown ? null : ModelLabel(_modelKind);
    public bool SessionUsesGpu => _sessionUsesGpu;
    public bool AlignerUsesGpu => _alignerUseGpu;
    public AsrAlignerDevice ActiveAlignerDevice => _alignerDevice;
    public string? LastFallbackReason => _lastFallbackReason;
    public long EstimatedVramMegabytes { get; private set; }

    /// <summary>Releases cached forced-aligner memory without closing the ASR session.</summary>
    public void ReleaseAlignerCache() => CrispAsrNative.ReleaseAlignerCache();

    public Task StartAsync(string crispAsrRuntimeDirectory, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var runtimeDirectory = Path.GetFullPath(crispAsrRuntimeDirectory);
        if (State is AsrWorkerState.Ready or AsrWorkerState.Busy &&
            string.Equals(_runtimeDirectory, runtimeDirectory, StringComparison.OrdinalIgnoreCase))
            return Task.CompletedTask;

        return StartCoreAsync(runtimeDirectory, cancellationToken);
    }

    private async Task StartCoreAsync(string runtimeDirectory, CancellationToken cancellationToken)
    {
        if (State is not AsrWorkerState.NotStarted)
        {
            await ShutdownAsync(cancellationToken).ConfigureAwait(false);
        }

        SetState(AsrWorkerState.Starting);
        try
        {
            await Task.Run(() => CrispAsrNative.EnsureLoaded(runtimeDirectory), cancellationToken).ConfigureAwait(false);
            lock (_lifecycleLock) _runtimeDirectory = runtimeDirectory;
            SetState(AsrWorkerState.Ready);
        }
        catch
        {
            SetState(AsrWorkerState.Failed);
            throw;
        }
    }

    public async Task RestartAsync(CancellationToken cancellationToken = default)
    {
        var runtimeDirectory = _runtimeDirectory ?? throw new InvalidOperationException("The CrispASR runtime has not been configured.");
        var modelPath = _modelPath;
        var alignerPath = _alignerPath;
        var device = _device;

        await ShutdownAsync(cancellationToken).ConfigureAwait(false);
        await StartAsync(runtimeDirectory, cancellationToken).ConfigureAwait(false);
        if (modelPath is not null)
            await LoadModelAsync(modelPath, alignerPath, device, "auto", cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public Task LoadModelAsync(string modelPath, string? alignerPath, string device, string precision,
        IProgress<AsrEvent>? progress = null,
        CancellationToken cancellationToken = default) =>
        LoadModelAsync(modelPath, alignerPath, device, precision, AsrAlignerDevice.Auto, progress, cancellationToken);

    public async Task LoadModelAsync(string modelPath, string? alignerPath, string device, string precision,
                                     AsrAlignerDevice alignerDevice,
                                     IProgress<AsrEvent>? progress = null,
                                     CancellationToken cancellationToken = default)
    {
        var requestedUseGpu = CrispAsrNative.ResolveUseGpu(device, precision);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var runtimeDirectory = _runtimeDirectory ?? throw new InvalidOperationException("StartAsync must be called before loading an ASR model.");
        var resolvedModelPath = ResolveModelPath(modelPath, runtimeDirectory);

        var modelFile = new FileInfo(resolvedModelPath);
        if (!modelFile.Exists || modelFile.Length <= 0)
        {
            progress?.Report(new AsrEvent
            {
                Event = "progress",
                Stage = "loading",
                Progress = 0,
                Message = $"Model not found: {resolvedModelPath}"
            });
            SetState(AsrWorkerState.Ready);
            throw new AsrWorkerException("MODEL_NOT_FOUND", $"The speech recognition model was not found: {resolvedModelPath}");
        }

        AsrModelKind modelKind;
        try
        {
            // If the file name is one of the catalog defaults, enforce that the
            // GGUF metadata matches it so a renamed wrong file is never opened.
            var fileName = Path.GetFileName(resolvedModelPath);
            AsrModelChoice? expected = null;
            foreach (var descriptor in AsrModels.All)
            {
                if (fileName.Equals(descriptor.FileName, StringComparison.OrdinalIgnoreCase))
                {
                    expected = descriptor.Choice;
                    break;
                }
            }
            modelKind = CrispAsrModelFormat.ValidateModel(resolvedModelPath, expected);
        }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        {
            SetState(AsrWorkerState.Ready);
            throw new AsrWorkerException("MODEL_FORMAT_ERROR", exception.Message);
        }

        // Cohere Transcribe 2.0 and Parakeet carry native word timestamps; Qwen3-ASR
        // 1.7B ships without a separate forced aligner and uses segment timestamps.
        string? resolvedAlignerPath = null;

        var isAutoDevice = string.Equals(device, "auto", StringComparison.OrdinalIgnoreCase);
        var usesForcedAligner = false;

        // Fast path: the exact session is already resident. This avoids querying VRAM or
        // reloading a model on every seek/resume within the same playback pipeline.
        bool ExactSessionResident()
        {
            lock (_lifecycleLock)
                return _session != 0 && string.Equals(_modelPath, resolvedModelPath, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(_device, device, StringComparison.OrdinalIgnoreCase);
        }

        if (ExactSessionResident())
        {
            progress?.Report(new AsrEvent
            {
                Event = "progress",
                Stage = "loading",
                Progress = 1,
                ElapsedSeconds = 0,
                Message = $"{ModelLabel(modelKind)} session already resident."
            });
            if (State != AsrWorkerState.Failed) SetState(AsrWorkerState.Ready);
            return;
        }

        SetState(AsrWorkerState.Busy);
        var stopwatch = Stopwatch.StartNew();
        progress?.Report(new AsrEvent
        {
            Event = "progress",
            Stage = "loading",
            Progress = 0.05,
            ElapsedSeconds = 0,
            Message = $"Loading {Path.GetFileName(resolvedModelPath)} with CrispASR {ModelLabel(modelKind)}"
        });

        nint newSession = 0;
        var gpuFallbackReason = (string?)null;
        var useGpu = false;
        var alignerUseGpu = false;
        var threadCount = 0;
        var key = string.Empty;
        try
        {
            await _inferenceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (ExactSessionResident())
                {
                    progress?.Report(new AsrEvent
                    {
                        Event = "progress",
                        Stage = "loading",
                        Progress = 1,
                        ElapsedSeconds = 0,
                        Message = $"{ModelLabel(modelKind)} session already resident."
                    });
                    return;
                }

                // Release the previous session and aligner cache BEFORE planning and opening
                // the next model, so switching models on an 8 GB card does not hold two
                // resident copies (or a stale aligner context) at the same time.
                nint previousSession;
                lock (_lifecycleLock)
                {
                    previousSession = _session;
                    _session = 0;
                    _modelPath = null;
                    _alignerPath = null;
                    _sessionKey = null;
                    _modelKind = AsrModelKind.Unknown;
                }
                CrispAsrNative.CloseSession(previousSession);
                if (previousSession != 0 || !usesForcedAligner) CrispAsrNative.ReleaseAlignerCache();

                var effectiveRequestedGpu = requestedUseGpu && !(isAutoDevice && _gpuAutoFallback);
                var needsGpuCheck = effectiveRequestedGpu;
                var plan = RuntimeResourceGovernor.PlanAsrLoad(
                    resolvedModelPath, modelKind, effectiveRequestedGpu,
                    needsGpuCheck ? RuntimeResourceGovernor.QueryGpuMemory(forceRefresh: true) : null);
                useGpu = plan.UseGpu;
                alignerUseGpu = false;
                EstimatedVramMegabytes = plan.EstimatedVramMegabytes;
                gpuFallbackReason = plan.FallbackReason;
                if (!string.IsNullOrWhiteSpace(gpuFallbackReason))
                {
                    _lastFallbackReason = gpuFallbackReason;
                    RuntimeResourceStatus.ReportFallback(gpuFallbackReason);
                    progress?.Report(new AsrEvent
                    {
                        Event = "progress",
                        Stage = "loading",
                        Progress = 0.1,
                        ElapsedSeconds = (int)Math.Round(stopwatch.Elapsed.TotalSeconds),
                        Message = $"Runtime resource governor: {gpuFallbackReason}"
                    });
                }

                threadCount = ThreadBudget.AsrThreads(modelKind, useGpu, translationActive: true, translationOnGpu: ThreadBudget.CudaAvailable);
                var backendName = modelKind == AsrModelKind.Parakeet ? "parakeet" : null;
                key = BuildSessionKey(modelKind, resolvedModelPath, resolvedAlignerPath, useGpu, alignerUseGpu, threadCount, backendName);

                try
                {
                    newSession = await Task.Run(() =>
                        CrispAsrNative.OpenSession(resolvedModelPath, threadCount, useGpu, backendName), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception openException) when (useGpu && openException is not OperationCanceledException)
                {
                    // Graceful degradation: a CUDA/driver/OOM failure falls back to CPU and
                    // records the reason instead of crashing the pipeline. Auto also remembers
                    // the failure for subsequent loads until ResetGpuAutoFallback/restart.
                    if (isAutoDevice) _gpuAutoFallback = true;
                    gpuFallbackReason = $"CUDA session failed ({openException.Message}); using CPU.";
                    _lastFallbackReason = gpuFallbackReason;
                    RuntimeResourceStatus.ReportFallback(gpuFallbackReason);
                    useGpu = false;
                    alignerUseGpu = false;
                    threadCount = ThreadBudget.AsrThreads(modelKind, false, translationActive: true, translationOnGpu: ThreadBudget.CudaAvailable);
                    key = BuildSessionKey(modelKind, resolvedModelPath, resolvedAlignerPath, false, false, threadCount, backendName);
                    progress?.Report(new AsrEvent
                    {
                        Event = "progress",
                        Stage = "loading",
                        Progress = 0.1,
                        ElapsedSeconds = (int)Math.Round(stopwatch.Elapsed.TotalSeconds),
                        Message = $"GPU acceleration unavailable ({openException.Message}); falling back to CPU."
                    });
                    try
                    {
                        newSession = await Task.Run(() =>
                            CrispAsrNative.OpenSession(resolvedModelPath, threadCount, false, backendName), cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception cpuException)
                    {
                        throw new InvalidOperationException(
                            $"GPU session failed ({openException.Message}) and CPU fallback failed ({cpuException.Message}).", cpuException);
                    }
                }

                lock (_lifecycleLock)
                {
                    _session = newSession;
                    _modelPath = resolvedModelPath;
                    _alignerPath = resolvedAlignerPath;
                    _device = device;
                    _alignerDevice = alignerDevice;
                    _alignerUseGpu = alignerUseGpu;
                    _sessionUsesGpu = useGpu;
                    _modelKind = modelKind;
                    _threadCount = threadCount;
                    _sessionKey = key;
                    newSession = 0;
                }
            }
            finally
            {
                _inferenceLock.Release();
            }

            stopwatch.Stop();
            RuntimeResourceStatus.ReportAsr(
                ModelLabel(modelKind),
                useGpu,
                gpuFallbackReason,
                RuntimeResourceGovernor.QueryGpuMemory());
            progress?.Report(new AsrEvent
            {
                Event = "progress",
                Stage = "loading",
                Progress = 1,
                ElapsedSeconds = (int)Math.Round(stopwatch.Elapsed.TotalSeconds),
                Message = useGpu
                    ? (useGpu
                        ? $"CrispASR {ModelLabel(modelKind)} is ready ({threadCount} threads, GPU)."
                        : $"CrispASR {ModelLabel(modelKind)} is ready ({threadCount} threads, CPU{(gpuFallbackReason is null ? "" : " — " + gpuFallbackReason)}).")
                    : $"CrispASR {ModelLabel(modelKind)} is ready on CPU{(gpuFallbackReason is null ? "" : " — " + gpuFallbackReason)} ({threadCount} threads)."
            });
        }
        catch (OperationCanceledException)
        {
            CrispAsrNative.CloseSession(newSession);
            throw;
        }
        catch (AsrWorkerException)
        {
            CrispAsrNative.CloseSession(newSession);
            throw;
        }
        catch (Exception exception)
        {
            CrispAsrNative.CloseSession(newSession);
            throw new AsrWorkerException(ModelLoadErrorClassifier.Classify(exception), exception.Message);
        }
        finally
        {
            if (State != AsrWorkerState.Failed) SetState(AsrWorkerState.Ready);
        }
    }

    private static string ModelLabel(AsrModelKind kind) => kind switch
    {
        AsrModelKind.Parakeet => "Parakeet",
        AsrModelKind.Qwen3Asr => "Qwen3-ASR 1.7B",
        _ => "Cohere Transcribe 2.0"
    };

    private static string BuildSessionKey(AsrModelKind modelKind, string modelPath, string? alignerPath, bool useGpu, bool alignerUseGpu, int threadCount, string? backendName) =>
        $"{modelKind}|{modelPath}|{alignerPath ?? "-"}|gpu={useGpu}|alignerGpu={alignerUseGpu}|threads={threadCount}|backend={backendName ?? "auto"}";

    public async IAsyncEnumerable<AsrEvent> TranscribeFileAsync(
        string path,
        string language,
        double chunkDurationSeconds = 30,
        bool useVad = true,
        AsrSegmentationOptions? segmentation = null,
        long startMicroseconds = 0,
        [EnumeratorCancellation] CancellationToken cancellationToken = default,
        int? audioStreamIndex = null,
        long? durationMicroseconds = null,
        long? endMicroseconds = null)
    {
        if (!double.IsFinite(chunkDurationSeconds)) throw new ArgumentOutOfRangeException(nameof(chunkDurationSeconds));
        if (audioStreamIndex < 0) throw new ArgumentOutOfRangeException(nameof(audioStreamIndex));
        if (startMicroseconds < 0) throw new ArgumentOutOfRangeException(nameof(startMicroseconds));
        if (endMicroseconds is { } endBound && endBound < startMicroseconds) throw new ArgumentOutOfRangeException(nameof(endMicroseconds));
        var input = ResolveInput(path);
        var requestId = $"job-{Guid.NewGuid():N}";
        using var requestCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (!_requests.TryAdd(requestId, requestCancellation)) throw new InvalidOperationException($"Duplicate ASR request id: {requestId}");

        var token = requestCancellation.Token;
        SetState(AsrWorkerState.Busy);
        try
        {
            yield return new AsrEvent { Id = requestId, Event = "progress", Stage = "decode", Progress = 0, Message = "Decoding audio to 16 kHz mono PCM." };
            var chunkSamples = (int)Math.Round(Math.Clamp(chunkDurationSeconds, 5, 30) * SampleRate);
            // Keep the first chunk short so the first subtitle appears quickly; later chunks use the
            // configured length to preserve model context for the rest of the file.
            var firstChunkSamples = (int)Math.Round(Math.Min(Math.Clamp(chunkDurationSeconds, 5, 30), FirstChunkSeconds) * SampleRate);
            var segmenter = new AsrSubtitleStreamSegmenter(segmentation);
            long processedSamples = 0;
            var ffmpeg = AsrRuntimePaths.TryGetFfmpegPath(_runtimeDirectory) ?? "ffmpeg";
            if (useVad)
            {
                await foreach (var chunk in AsrAudioDecoder.DecodeSpeechAsync(ffmpeg, input, startMicroseconds,
                    chunkSamples, firstChunkSamples, audioStreamIndex, token, endMicroseconds).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    var chunkStart = startMicroseconds + SamplesToMicroseconds(chunk.StartSample);
                    var rawSegments = chunk.HasSpeech
                        ? await TranscribeChunkAsync(chunk.Samples, 0,
                            chunkStart, language, token).ConfigureAwait(false)
                        : [];
                    var segments = AsrHallucinationFilter.Filter(rawSegments, chunk.Samples, chunkStart);
                    if (segments.Count < rawSegments.Count)
                        _ = AIplayer.Diagnostics.AppLog.WriteAsync("info", "asr", "ASR_HALLUCINATION_FILTERED",
                            $"Dropped {rawSegments.Count - segments.Count} low-energy segment(s) at {chunkStart}us.");
                    foreach (var segment in segmenter.Append(segments))
                    {
                        token.ThrowIfCancellationRequested();
                        yield return new AsrEvent { Id = requestId, Event = "segment", Segment = segment };
                    }

                    processedSamples = Math.Max(processedSamples, chunk.StreamEndSample);
                    yield return new AsrEvent
                    {
                        Id = requestId,
                        Event = "progress",
                        Stage = "transcribe",
                        Progress = (endMicroseconds ?? durationMicroseconds) is { } progressEnd && progressEnd > startMicroseconds
                            ? Math.Clamp((double)SamplesToMicroseconds(processedSamples) / (progressEnd - startMicroseconds), 0, 0.999)
                            : null,
                        Message = chunk.HasSpeech ? "Transcribing with CrispASR." : "Skipping silence."
                    };
                }
            }
            else
            {
                await foreach (var chunk in AsrAudioDecoder.DecodeWithFirstChunkAsync(ffmpeg, input, startMicroseconds,
                    chunkSamples, firstChunkSamples, audioStreamIndex, token, endMicroseconds).ConfigureAwait(false))
                {
                    token.ThrowIfCancellationRequested();
                    var chunkStart = startMicroseconds + SamplesToMicroseconds(processedSamples);
                    var rawSegments = await TranscribeChunkAsync(chunk, processedSamples, startMicroseconds, language, token).ConfigureAwait(false);
                    var segments = AsrHallucinationFilter.Filter(rawSegments, chunk, chunkStart);
                    if (segments.Count < rawSegments.Count)
                        _ = AIplayer.Diagnostics.AppLog.WriteAsync("info", "asr", "ASR_HALLUCINATION_FILTERED",
                            $"Dropped {rawSegments.Count - segments.Count} low-energy segment(s) at {chunkStart}us.");
                    foreach (var segment in segmenter.Append(segments))
                    {
                        token.ThrowIfCancellationRequested();
                        yield return new AsrEvent { Id = requestId, Event = "segment", Segment = segment };
                    }

                    processedSamples += chunk.Length;
                    yield return new AsrEvent
                    {
                        Id = requestId,
                        Event = "progress",
                        Stage = "transcribe",
                        Progress = (endMicroseconds ?? durationMicroseconds) is { } progressEnd && progressEnd > startMicroseconds
                            ? Math.Clamp((double)SamplesToMicroseconds(processedSamples) / (progressEnd - startMicroseconds), 0, 0.999)
                            : null,
                        Message = "Transcribing with CrispASR."
                    };
                }
            }

            if (processedSamples == 0) throw new AsrWorkerException("AUDIO_EMPTY", "The media file contains no decodable audio samples.");
            foreach (var segment in segmenter.Flush())
            {
                token.ThrowIfCancellationRequested();
                yield return new AsrEvent { Id = requestId, Event = "segment", Segment = segment };
            }
            yield return new AsrEvent { Id = requestId, Event = "completed", Progress = 1 };
        }
        finally
        {
            _requests.TryRemove(requestId, out _);
            if (State != AsrWorkerState.Failed && _streams.IsEmpty) SetState(AsrWorkerState.Ready);
        }
    }

    public Task CancelAsync(string requestId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_requests.TryGetValue(requestId, out var cancellation)) cancellation.Cancel();
        return Task.CompletedTask;
    }

    public Task<string> StartStreamingAsync(string language, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureSessionLoaded();
        var streamId = $"stream-{Guid.NewGuid():N}";
        if (!_streams.TryAdd(streamId, new LiveStream(streamId, language)))
            throw new InvalidOperationException($"Duplicate ASR stream id: {streamId}");
        SetState(AsrWorkerState.Busy);
        return Task.FromResult(streamId);
    }

    public async Task PushAudioAsync(string streamId, ReadOnlyMemory<byte> pcm16, CancellationToken cancellationToken = default)
    {
        if (!_streams.TryGetValue(streamId, out var stream)) throw new InvalidOperationException($"Unknown ASR stream: {streamId}");
        if (pcm16.Length == 0) return;
        if ((pcm16.Length & 1) != 0) throw new ArgumentException("PCM16 data must contain complete samples.", nameof(pcm16));

        await stream.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        float[]? snapshot = null;
        long windowStartSample = 0;
        try
        {
            // A stopped/shut-down stream must ignore late audio packets instead
            // of appending them or starting a decode after the final result.
            if (stream.Closed) return;
            var kind = _modelKind;
            var stepSamples = InferenceMetrics.LiveDecodeIntervalMs(kind) * SampleRate / 1000;
            var windowSamples = InferenceMetrics.LiveWindowSamples(kind);
            stream.Append(pcm16.Span, windowSamples);
            if (stream.TotalSamples - stream.LastDecodedTotalSamples >= stepSamples)
            {
                // The rolling buffer already holds at most one model window
                // (4 s for Parakeet, 12 s for Qwen3), keeping every live
                // inference bounded instead of decoding an ever-growing stream.
                snapshot = stream.Samples.ToArray();
                windowStartSample = stream.WindowStartSample;
                stream.LastDecodedTotalSamples = stream.TotalSamples;
            }
        }
        finally
        {
            stream.Gate.Release();
        }

        if (snapshot is not null) await EmitLiveResultAsync(stream, snapshot, windowStartSample, "partial", cancellationToken).ConfigureAwait(false);
    }

    public async Task StopStreamingAsync(string streamId, CancellationToken cancellationToken = default)
    {
        if (!_streams.TryGetValue(streamId, out var stream)) return;
        float[]? finalSamples = null;
        long windowStartSample;
        await stream.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Mark the stream closed under its gate so no new partial decode can
            // start, then take a final snapshot. The final decode is serialized
            // with an in-flight partial through DecodeGate so a stale partial
            // can never be emitted after the final result.
            stream.Closed = true;
            _streams.TryRemove(streamId, out _);
            windowStartSample = stream.WindowStartSample;
            if (stream.Samples.Count > 0) finalSamples = stream.Samples.ToArray();
        }
        finally
        {
            stream.Gate.Release();
        }

        try
        {
            if (finalSamples is not null)
                await EmitLiveResultAsync(stream, finalSamples, windowStartSample, "final", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (_streams.IsEmpty && State != AsrWorkerState.Failed) SetState(AsrWorkerState.Ready);
        }
    }

    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (State == AsrWorkerState.NotStarted && _session == 0) return;
        SetState(AsrWorkerState.Stopping);
        foreach (var cancellation in _requests.Values) cancellation.Cancel();

        await _inferenceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            nint session;
            lock (_lifecycleLock)
            {
                session = _session;
                _session = 0;
            }
            CrispAsrNative.CloseSession(session);
            CrispAsrNative.ReleaseAlignerCache();
            _sessionUsesGpu = false;
            _alignerUseGpu = false;
            foreach (var stream in _streams.Values) stream.Closed = true;
            _streams.Clear();
            lock (_lifecycleLock)
            {
                _modelPath = null;
                _alignerPath = null;
                _sessionKey = null;
                _modelKind = AsrModelKind.Unknown;
            }
        }
        finally
        {
            _inferenceLock.Release();
        }

        if (!_disposed) SetState(AsrWorkerState.NotStarted);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await ShutdownAsync(cancellation.Token).ConfigureAwait(false); } catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        _disposed = true;
        foreach (var request in _requests.Values) request.Dispose();
        _requests.Clear();
        // A cancelled transcription may still be unwinding inside the inference lock;
        // SemaphoreSlim has no unmanaged wait handle unless requested, so let GC own it.
        GC.SuppressFinalize(this);
    }

    private async Task<IReadOnlyList<AsrSegment>> TranscribeChunkAsync(
        float[] samples,
        long absoluteSampleOffset,
        long startMicroseconds,
        string language,
        CancellationToken cancellationToken)
    {
        await _inferenceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var session = RequireSession();
            var alignerPath = _alignerPath;
            var alignerUseGpu = _alignerUseGpu;
            var normalizedLanguage = NormalizeLanguage(language);
            var threadCount = _threadCount;
            var kind = _modelKind;
            return await Task.Run(() =>
            {
                var stopwatch = Stopwatch.StartNew();
                var nativeSegments = CrispAsrNative.Transcribe(session, samples, normalizedLanguage);
                stopwatch.Stop();
                var audioMs = samples.Length * 1000.0 / SampleRate;
                InferenceMetrics.RecordAsr(stopwatch.ElapsedMilliseconds, audioMs);
                // Cohere Transcribe 2.0 and Parakeet return native word timestamps;
                // Qwen3-ASR 1.7B returns segment timestamps and sentence segmentation
                // subdivides the segment without a separate alignment model.
                return MapSegments(nativeSegments, samples, absoluteSampleOffset, startMicroseconds, null, threadCount,
                    exception => WorkerLog?.Invoke(this, $"CrispASR forced alignment fallback: {exception.Message}"),
                    alignerUseGpu: alignerUseGpu);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (AsrWorkerException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new AsrWorkerException("TRANSCRIBE_ERROR", exception.Message);
        }
        finally
        {
            _inferenceLock.Release();
        }
    }

    private async Task EmitLiveResultAsync(LiveStream stream, float[] samples, long windowStartSample, string eventName, CancellationToken cancellationToken)
    {
        var isFinal = eventName == "final";
        if (!isFinal && stream.Closed) return;
        await stream.DecodeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Drop queued partial work once the stream was stopped/finalized.
            if (!isFinal && stream.Closed) return;
            var segments = await TranscribeChunkAsync(samples, 0, SamplesToMicroseconds(windowStartSample), stream.Language, cancellationToken).ConfigureAwait(false);
            if (!isFinal && stream.Closed) return;
            var text = SubtitleTextFlow.Join(segments.Select(segment => segment.Text));
            if (text.Length == 0) return;

            var result = new AsrEvent
            {
                Id = stream.Id,
                Event = eventName,
                Text = text,
                Segment = segments.FirstOrDefault(),
                Segments = segments
            };
            LiveResultReceived?.Invoke(this, result);
        }
        finally
        {
            stream.DecodeGate.Release();
        }
    }

    internal static IReadOnlyList<AsrSegment> MapSegments(
        CrispAsrNative.NativeSegment[] nativeSegments,
        float[] chunkSamples,
        long absoluteSampleOffset,
        long startMicroseconds,
        string? alignerPath,
        int threadCount,
        Action<Exception>? alignmentLog,
        Func<string, float[], int, CrispAsrNative.NativeWord[]>? wordAligner = null,
        bool alignerUseGpu = true)
    {
        if (chunkSamples.Length == 0) return [];
        if (wordAligner is null && alignerPath is not null && File.Exists(alignerPath))
            wordAligner = (text, samples, threads) => CrispAsrNative.AlignWords(alignerPath, text, samples, threads, alignerUseGpu);
        var result = new List<AsrSegment>(nativeSegments.Length);
        var absoluteChunkStart = startMicroseconds + SamplesToMicroseconds(absoluteSampleOffset);
        foreach (var nativeSegment in nativeSegments)
        {
            var text = nativeSegment.Text.Trim();
            if (text.Length == 0) continue;

            var range = AsrTimestampMapper.SampleRange(nativeSegment.StartCentiseconds, nativeSegment.EndCentiseconds, chunkSamples.Length);
            var segmentStart = absoluteChunkStart + SamplesToMicroseconds(range.Start);
            var segmentEnd = absoluteChunkStart + SamplesToMicroseconds(range.End);
            var words = CreateWords(nativeSegment, text, chunkSamples, range, absoluteChunkStart,
                segmentStart, segmentEnd, wordAligner, threadCount, alignmentLog);
            var confidenceValues = nativeSegment.Words.Where(word => word.Probability is > 0).Select(word => (double)word.Probability!.Value).ToArray();

            result.Add(new AsrSegment
            {
                StartMicroseconds = segmentStart,
                EndMicroseconds = Math.Max(segmentStart + 1, segmentEnd),
                Text = text,
                Confidence = confidenceValues.Length == 0 ? null : confidenceValues.Average(),
                Words = words
            });
        }
        return result;
    }

    private static IReadOnlyList<AsrWord>? CreateWords(
        CrispAsrNative.NativeSegment nativeSegment,
        string text,
        float[] chunkSamples,
        (int Start, int End) range,
        long absoluteChunkStart,
        long segmentStart,
        long segmentEnd,
        Func<string, float[], int, CrispAsrNative.NativeWord[]>? wordAligner,
        int threadCount,
        Action<Exception>? alignmentLog)
    {
        if (wordAligner is not null)
        {
            try
            {
                var aligned = wordAligner(text, chunkSamples[range.Start..range.End], threadCount);
                // Aligner output is relative to this cropped PCM buffer.
                var words = AsrTimestampMapper.MapWords(aligned, segmentStart, segmentStart, segmentEnd);
                if (words is not null) return words;
                alignmentLog?.Invoke(new InvalidDataException("Forced alignment returned invalid or collapsed timestamps; using fallback timing."));
            }
            catch (Exception exception)
            {
                // Native timestamps are a usable fallback when a short or noisy
                // segment cannot be aligned by the optional second pass.
                alignmentLog?.Invoke(exception);
            }
        }

        // Session word timestamps already share the input chunk's origin.
        // Adding segmentStart here would count the segment offset twice.
        var nativeWords = AsrTimestampMapper.MapWords(nativeSegment.Words, absoluteChunkStart, segmentStart, segmentEnd);
        if (nativeWords is not null) return nativeWords;

        // Qwen3-ASR (and any other segment-level model) has no usable word
        // timestamps. Split CJK text into characters and Latin text into words
        // so AsrSubtitleSegmenter can still wrap cues and split at punctuation
        // instead of turning a whole 30 s segment into one oversized cue.
        var fallbackWords = SplitFallbackWords(text);
        if (fallbackWords.Count == 0) return null;
        var duration = Math.Max(1, segmentEnd - segmentStart);
        return fallbackWords.Select((word, index) => new AsrWord
        {
            Text = word,
            StartMicroseconds = segmentStart + duration * index / fallbackWords.Count,
            EndMicroseconds = segmentStart + duration * (index + 1) / fallbackWords.Count
        }).ToArray();
    }

    private static List<string> SplitFallbackWords(string text)
    {
        var words = new List<string>();
        var buffer = new System.Text.StringBuilder();
        void Flush()
        {
            if (buffer.Length == 0) return;
            words.Add(buffer.ToString());
            buffer.Clear();
        }

        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                Flush();
                continue;
            }
            if (IsCjkCharacter(character))
            {
                Flush();
                words.Add(character.ToString());
                continue;
            }
            buffer.Append(character);
        }
        Flush();
        return words;
    }

    private static bool IsCjkCharacter(char value) =>
        (value >= '\u2E80' && value <= '\u9FFF') ||
        (value >= '\uAC00' && value <= '\uD7AF') ||
        (value >= '\uF900' && value <= '\uFAFF');

    private static string ResolveInput(string path)
    {
        if (File.Exists(path)) return Path.GetFullPath(path);
        if (Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") return uri.AbsoluteUri;
        throw new FileNotFoundException("ASR input media was not found.", path);
    }

    private static string ResolveModelPath(string path, string runtimeDirectory)
    {
        var workerDirectory = AsrRuntimePaths.GetWorkerDirectory(runtimeDirectory);
        if (Path.IsPathRooted(path)) return Path.GetFullPath(path);
        return Path.Combine(AsrRuntimePaths.GetModelsDirectory(workerDirectory), Path.GetFileName(path));
    }

    private void EnsureSessionLoaded()
    {
        lock (_lifecycleLock)
        {
            if (_session == 0) throw new AsrWorkerException("MODEL_NOT_LOADED", "Load the speech recognition model before starting recognition.");
        }
    }

    private nint RequireSession()
    {
        lock (_lifecycleLock)
        {
            if (_session == 0) throw new AsrWorkerException("MODEL_NOT_LOADED", "Load the speech recognition model before starting recognition.");
            return _session;
        }
    }

    private static bool HasSpeech(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return false;
        double sum = 0;
        var peak = 0f;
        foreach (var sample in samples)
        {
            var absolute = Math.Abs(sample);
            peak = Math.Max(peak, absolute);
            sum += sample * sample;
        }
        var rms = Math.Sqrt(sum / samples.Length);
        return peak >= 0.01f || rms >= 0.004;
    }

    private static string? NormalizeLanguage(string? language) =>
        string.IsNullOrWhiteSpace(language) || string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase) ? null : language.Trim();

    private static long SamplesToMicroseconds(long samples) => samples * 1_000_000 / SampleRate;

    private void SetState(AsrWorkerState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, state);
    }

    // Kept as a named constant for tests and live-window policy; the actual
    // step is adaptive via InferenceMetrics.LiveDecodeIntervalMs.

    private sealed class LiveStream(string id, string language)
    {
        public string Id { get; } = id;
        public string Language { get; } = language;
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public SemaphoreSlim DecodeGate { get; } = new(1, 1);
        public volatile bool Closed;
        public List<float> Samples { get; } = [];
        public int SampleCount => Samples.Count;
        public long TotalSamples { get; private set; }
        public long LastDecodedTotalSamples { get; set; }
        public long WindowStartSample { get; private set; }

        public void Append(ReadOnlySpan<byte> pcm16, int maximumSamples)
        {
            for (var index = 0; index < pcm16.Length; index += 2)
            {
                var value = (short)(pcm16[index] | pcm16[index + 1] << 8);
                Samples.Add(value / 32768f);
            }

            TotalSamples += pcm16.Length / 2;

            // Keep live inference bounded while preserving enough context for a
            // rolling decode: Parakeet uses a 4 s window, Qwen3 up to 12 s.
            if (Samples.Count > maximumSamples)
            {
                var remove = Samples.Count - maximumSamples;
                Samples.RemoveRange(0, remove);
                WindowStartSample += remove;
            }
        }
    }
}

public sealed class AsrWorkerException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
