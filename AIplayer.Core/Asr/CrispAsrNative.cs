using System.Runtime.InteropServices;

namespace AIplayer.Asr;

/// <summary>
/// Minimal C# projection of the prebuilt CrispASR C ABI shipped under
/// asr-worker/crispasr. The WinUI process owns the native sessions;
/// no helper process is started.
/// </summary>
internal static class CrispAsrNative
{
    private const string LibraryName = "crispasr";
    private static readonly object LoadLock = new();
    private static readonly object NativeGpuPreferenceGate = new();
    private static nint _library;
    private static string? _runtimeDirectory;
    private static ReleaseAlignerCacheDelegate? _releaseAlignerCache;
    private static bool? _lastAlignerUseGpu;

    private delegate void ReleaseAlignerCacheDelegate();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void crispasr_set_gpu_backend([MarshalAs(UnmanagedType.LPUTF8Str)] string? name);

    [DllImport("kernel32.dll", EntryPoint = "SetDllDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDllDirectory(string? pathName);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint crispasr_session_open_with_params(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string modelPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? backendName,
        in OpenParams parameters);

    // CrispASR's versioned v1 ABI includes eight reserved int fields (48 bytes).
    [StructLayout(LayoutKind.Sequential, Size = 48)]
    internal struct OpenParams
    {
        public int AbiVersion;
        public int Threads;
        public int UseGpu;
        public int Verbosity;
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void crispasr_session_close(nint session);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint crispasr_session_transcribe_lang(
        nint session,
        [In] float[] pcm,
        int nSamples,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? language);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int crispasr_session_result_n_segments(nint result);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint crispasr_session_result_segment_text(nint result, int index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern long crispasr_session_result_segment_t0(nint result, int index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern long crispasr_session_result_segment_t1(nint result, int index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int crispasr_session_result_n_words(nint result, int segmentIndex);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint crispasr_session_result_word_text(nint result, int segmentIndex, int wordIndex);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern long crispasr_session_result_word_t0(nint result, int segmentIndex, int wordIndex);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern long crispasr_session_result_word_t1(nint result, int segmentIndex, int wordIndex);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern float crispasr_session_result_word_p(nint result, int segmentIndex, int wordIndex);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void crispasr_session_result_free(nint result);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint crispasr_align_words_abi(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string alignerModel,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string transcript,
        [In] float[] samples,
        int nSamples,
        long timeOffsetCentiseconds,
        int nThreads);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int crispasr_align_result_n_words(nint result);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint crispasr_align_result_word_text(nint result, int index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern long crispasr_align_result_word_t0(nint result, int index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern long crispasr_align_result_word_t1(nint result, int index);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void crispasr_align_result_free(nint result);

    public static string? LoadedRuntimeDirectory
    {
        get
        {
            lock (LoadLock) return _runtimeDirectory;
        }
    }

    /// <summary>
    /// Test hook: forgets the cached library handle so tests can load from another
    /// directory. The already-mapped native DLL stays loaded in the process until exit.
    /// </summary>
    internal static void ResetState()
    {
        lock (LoadLock)
        {
            _library = 0;
            _runtimeDirectory = null;
            _releaseAlignerCache = null;
            _lastAlignerUseGpu = null;
        }
    }

    private static void EnsureAlignerCacheExportLoaded()
    {
        if (_library == 0 || _releaseAlignerCache is not null) return;
        // CrispASR 0.8.29 exports the cache release helper with a C++ mangled name;
        // newer builds added a plain C alias. Resolve both without a hard link-time dependency.
        foreach (var name in new[] { "crispasr_free_aligner_cache", "crispasr_aligner_free_cache", "?crispasr_aligner_free_cache@@YAXXZ" })
        {
            if (NativeLibrary.TryGetExport(_library, name, out var address) && address != 0)
            {
                _releaseAlignerCache = Marshal.GetDelegateForFunctionPointer<ReleaseAlignerCacheDelegate>(address);
                return;
            }
        }
    }

    /// <summary>
    /// Releases the process-wide forced-aligner context cached inside CrispASR. Called when
    /// switching ASR models/devices or shutting down so the aligner no longer holds RAM/VRAM.
    /// </summary>
    internal static void ReleaseAlignerCache()
    {
        lock (NativeGpuPreferenceGate)
        {
            if (_library == 0) { _lastAlignerUseGpu = null; return; }
            EnsureAlignerCacheExportLoaded();
            try { _releaseAlignerCache?.Invoke(); }
            catch (Exception exception) { AIplayer.Diagnostics.AppLog.Swallow(exception); }
            _lastAlignerUseGpu = null;
        }
    }

    private static T WithGpuPreference<T>(bool useGpu, Func<T> action)
    {
        // The CrispASR backend preference is process-global. Serialising preference changes
        // keeps another ASR session/aligner call from observing the wrong backend mid-open.
        lock (NativeGpuPreferenceGate)
        {
            crispasr_set_gpu_backend(useGpu ? "cuda" : "cpu");
            return action();
        }
    }

    public static void EnsureLoaded(string runtimeDirectory)
    {
        var fullDirectory = Path.GetFullPath(runtimeDirectory);
        var libraryPath = Path.Combine(fullDirectory, "crispasr.dll");
        if (!File.Exists(libraryPath))
            throw new FileNotFoundException("The CrispASR native runtime was not found.", libraryPath);

        lock (LoadLock)
        {
            if (_library != 0)
            {
                if (!string.Equals(_runtimeDirectory, fullDirectory, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"CrispASR is already loaded from '{_runtimeDirectory}'.");
                return;
            }

            if (!SetDllDirectory(fullDirectory))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not configure the CrispASR DLL directory.");
            if (!NativeLibrary.TryLoad(libraryPath, out _library) || _library == 0)
                throw new DllNotFoundException($"Could not load the CrispASR native runtime: {libraryPath}");

            _runtimeDirectory = fullDirectory;
        }
    }

    internal static bool ResolveUseGpu(string device, string precision)
    {
        if (!string.Equals(precision, "auto", StringComparison.OrdinalIgnoreCase))
            throw new AsrWorkerException("UNSUPPORTED_PRECISION", "CrispASR precision is determined by the GGUF model. Select Auto.");
        return device.Trim().ToLowerInvariant() switch
        {
            "auto" => ThreadBudget.CudaAvailable,
            "cuda" or "gpu" => true,
            "cpu" => false,
            _ => throw new AsrWorkerException("UNSUPPORTED_DEVICE", "Select Auto, CPU, or CUDA for CrispASR.")
        };
    }

    public static nint OpenSession(string modelPath, int nThreads, bool useGpu, string? backendName = null)
    {
        // Auto-detect from general.architecture unless the caller names the
        // backend explicitly (Parakeet uses the "parakeet" backend). Qwen3 is
        // left without an alias to avoid passing a CLI-only name such as
        // qwen3-1.7b to the native dispatcher.
        var parameters = new OpenParams { AbiVersion = 1, Threads = nThreads, UseGpu = useGpu ? 1 : 0 };
        var session = WithGpuPreference(useGpu, () => crispasr_session_open_with_params(
            modelPath, string.IsNullOrWhiteSpace(backendName) ? null : backendName, in parameters));
        if (session == 0)
        {
            var label = string.IsNullOrWhiteSpace(backendName) ? "CrispASR" : $"CrispASR ({backendName})";
            throw new InvalidOperationException($"{label} could not open the speech recognition session for '{modelPath}' with {nThreads} threads (GPU={useGpu}). " +
                "If this is a CUDA build and no compatible GPU driver is available, select CPU in Settings.");
        }
        return session;
    }

    public static void CloseSession(nint session)
    {
        if (session != 0) crispasr_session_close(session);
    }

    public static NativeSegment[] Transcribe(nint session, float[] samples, string? language)
    {
        var result = crispasr_session_transcribe_lang(session, samples, samples.Length, language);
        if (result == 0) throw new InvalidOperationException("CrispASR transcription failed.");

        try
        {
            var segmentCount = Math.Max(0, crispasr_session_result_n_segments(result));
            var segments = new NativeSegment[segmentCount];
            for (var segmentIndex = 0; segmentIndex < segmentCount; segmentIndex++)
            {
                var wordCount = Math.Max(0, crispasr_session_result_n_words(result, segmentIndex));
                var words = new NativeWord[wordCount];
                for (var wordIndex = 0; wordIndex < wordCount; wordIndex++)
                {
                    words[wordIndex] = new NativeWord(
                        Utf8(crispasr_session_result_word_text(result, segmentIndex, wordIndex)),
                        crispasr_session_result_word_t0(result, segmentIndex, wordIndex),
                        crispasr_session_result_word_t1(result, segmentIndex, wordIndex),
                        crispasr_session_result_word_p(result, segmentIndex, wordIndex));
                }

                segments[segmentIndex] = new NativeSegment(
                    Utf8(crispasr_session_result_segment_text(result, segmentIndex)),
                    crispasr_session_result_segment_t0(result, segmentIndex),
                    crispasr_session_result_segment_t1(result, segmentIndex),
                    words);
            }

            return segments;
        }
        finally
        {
            crispasr_session_result_free(result);
        }
    }

    public static NativeWord[] AlignWords(string alignerModel, string transcript, float[] samples, int nThreads, bool useGpu = true)
    {
        nint result;
        lock (NativeGpuPreferenceGate)
        {
            // The aligner context is cached by model path inside CrispASR and does not carry
            // a device flag. Changing the requested device therefore requires evicting it,
            // then selecting the backend preference for the fresh context.
            if (_lastAlignerUseGpu != useGpu)
            {
                if (_library != 0)
                {
                    EnsureAlignerCacheExportLoaded();
                    try { _releaseAlignerCache?.Invoke(); }
                    catch (Exception exception) { AIplayer.Diagnostics.AppLog.Swallow(exception); }
                }
                _lastAlignerUseGpu = useGpu;
            }
            crispasr_set_gpu_backend(useGpu ? "cuda" : "cpu");
            result = crispasr_align_words_abi(alignerModel, transcript, samples, samples.Length, 0, nThreads);
        }
        if (result == 0) throw new InvalidOperationException("CrispASR forced alignment failed.");

        try
        {
            var count = Math.Max(0, crispasr_align_result_n_words(result));
            var words = new NativeWord[count];
            for (var index = 0; index < count; index++)
            {
                words[index] = new NativeWord(
                    Utf8(crispasr_align_result_word_text(result, index)),
                    crispasr_align_result_word_t0(result, index),
                    crispasr_align_result_word_t1(result, index),
                    null);
            }
            return words;
        }
        finally
        {
            crispasr_align_result_free(result);
        }
    }

    private static string Utf8(nint value) => value == 0 ? string.Empty : Marshal.PtrToStringUTF8(value) ?? string.Empty;

    public readonly record struct NativeWord(string Text, long StartCentiseconds, long EndCentiseconds, float? Probability);
    public readonly record struct NativeSegment(string Text, long StartCentiseconds, long EndCentiseconds, NativeWord[] Words);
}
