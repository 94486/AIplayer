using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace AIplayer.Asr;

internal static class AsrAudioDecoder
{
    internal const int SampleRate = 16_000;
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(300)];

    internal static IAsyncEnumerable<float[]> DecodeAsync(
        string ffmpeg, string input, long startMicroseconds, int chunkSamples, int? audioStreamIndex,
        CancellationToken cancellationToken = default, long? endMicroseconds = null) =>
        DecodeCoreAsync(ffmpeg, input, startMicroseconds, chunkSamples, chunkSamples, audioStreamIndex, endMicroseconds, cancellationToken);

    /// <summary>
    /// Decodes with a shorter first chunk so the first subtitle cue can be produced
    /// before a full-length chunk has been decoded, transcribed and aligned.
    /// </summary>
    internal static IAsyncEnumerable<float[]> DecodeWithFirstChunkAsync(
        string ffmpeg, string input, long startMicroseconds, int chunkSamples, int firstChunkSamples, int? audioStreamIndex,
        CancellationToken cancellationToken = default, long? endMicroseconds = null) =>
        DecodeCoreAsync(ffmpeg, input, startMicroseconds, chunkSamples, firstChunkSamples, audioStreamIndex, endMicroseconds, cancellationToken);

    private static async IAsyncEnumerable<float[]> DecodeCoreAsync(
        string ffmpeg, string input, long startMicroseconds, int chunkSamples, int firstChunkSamples, int? audioStreamIndex,
        long? endMicroseconds,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (startMicroseconds < 0) throw new ArgumentOutOfRangeException(nameof(startMicroseconds));
        if (endMicroseconds is { } endBound && endBound < startMicroseconds) throw new ArgumentOutOfRangeException(nameof(endMicroseconds));
        if (chunkSamples <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSamples));
        if (firstChunkSamples <= 0 || firstChunkSamples > chunkSamples) throw new ArgumentOutOfRangeException(nameof(firstChunkSamples));
        for (var attempt = 0; attempt <= RetryDelays.Length; attempt++)
        {
            var receivedAudio = false;
            await foreach (var chunk in DecodeOnceAsync(ffmpeg, input, startMicroseconds, chunkSamples, firstChunkSamples,
                audioStreamIndex, attempt > 0, false, endMicroseconds, cancellationToken).ConfigureAwait(false))
            {
                receivedAudio = true;
                yield return chunk;
            }
            // Never retry after publishing audio: that would duplicate subtitles.
            if (receivedAudio) yield break;
            if (attempt < RetryDelays.Length)
                await Task.Delay(RetryDelays[attempt], cancellationToken).ConfigureAwait(false);
        }

        if (startMicroseconds > 0)
        {
            // Preserve the WebM/Opus empty-seek fallback without retaining the prefix.
            await foreach (var chunk in DecodeOnceAsync(ffmpeg, input, startMicroseconds, chunkSamples, firstChunkSamples,
                audioStreamIndex, true, true, endMicroseconds, cancellationToken).ConfigureAwait(false))
                yield return chunk;
        }
    }

    private static async IAsyncEnumerable<float[]> DecodeOnceAsync(
        string ffmpeg, string input, long startMicroseconds, int chunkSamples, int firstChunkSamples, int? audioStreamIndex,
        bool probeMore, bool discardPrefix, long? endMicroseconds,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var process = CreateDecoderProcess(ffmpeg, input, discardPrefix ? 0 : startMicroseconds, probeMore, audioStreamIndex, endMicroseconds);
        // Cancellation must also kill a decoder blocked on a full stdout pipe while
        // the caller is running inference or has paused enumeration.
        using var registration = cancellationToken.Register(() => TryTerminate(process));
        var errorTask = ReadErrorTailAsync(process.StandardError);
        try
        {
            var skipSamples = discardPrefix ? (long)Math.Floor(startMicroseconds * (double)SampleRate / 1_000_000) : 0;
            await foreach (var chunk in ReadChunksCoreAsync(process.StandardOutput.BaseStream, chunkSamples, firstChunkSamples, skipSamples, cancellationToken).ConfigureAwait(false))
                yield return chunk;
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new AsrWorkerException("AUDIO_DECODE_ERROR", string.IsNullOrWhiteSpace(error) ? "FFmpeg could not decode the media." : error.Trim());
        }
        finally
        {
            TryTerminate(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await errorTask.ConfigureAwait(false);
        }
    }

    internal static IAsyncEnumerable<float[]> ReadChunksAsync(
        Stream pcm, int chunkSamples, long skipSamples = 0,
        CancellationToken cancellationToken = default) =>
        ReadChunksCoreAsync(pcm, chunkSamples, chunkSamples, skipSamples, cancellationToken);

    internal static IAsyncEnumerable<float[]> ReadChunksWithFirstChunkAsync(
        Stream pcm, int chunkSamples, int firstChunkSamples, long skipSamples = 0,
        CancellationToken cancellationToken = default) =>
        ReadChunksCoreAsync(pcm, chunkSamples, firstChunkSamples, skipSamples, cancellationToken);

    internal static IAsyncEnumerable<DecodedSpeechChunk> ReadSpeechChunksAsync(
        Stream pcm, int chunkSamples, int firstChunkSamples, long skipSamples = 0,
        CancellationToken cancellationToken = default) =>
        SpeechActivityChunker.ReadAsync(pcm, chunkSamples, firstChunkSamples, skipSamples, cancellationToken);

    /// <summary>
    /// Decodes audio and emits windows cut at detected speech pauses instead of
    /// hard-coded timestamps. Window offsets are relative to the decoded stream
    /// start so the caller can add the absolute media seek position.
    /// </summary>
    internal static async IAsyncEnumerable<DecodedSpeechChunk> DecodeSpeechAsync(
        string ffmpeg, string input, long startMicroseconds, int chunkSamples, int firstChunkSamples, int? audioStreamIndex,
        [EnumeratorCancellation] CancellationToken cancellationToken = default, long? endMicroseconds = null)
    {
        if (startMicroseconds < 0) throw new ArgumentOutOfRangeException(nameof(startMicroseconds));
        if (endMicroseconds is { } endBound && endBound < startMicroseconds) throw new ArgumentOutOfRangeException(nameof(endMicroseconds));
        if (chunkSamples <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSamples));
        if (firstChunkSamples <= 0 || firstChunkSamples > chunkSamples) throw new ArgumentOutOfRangeException(nameof(firstChunkSamples));
        for (var attempt = 0; attempt <= RetryDelays.Length; attempt++)
        {
            var receivedAudio = false;
            await foreach (var chunk in DecodeSpeechOnceAsync(ffmpeg, input, startMicroseconds, chunkSamples, firstChunkSamples,
                audioStreamIndex, attempt > 0, false, endMicroseconds, cancellationToken).ConfigureAwait(false))
            {
                receivedAudio = true;
                yield return chunk;
            }
            if (receivedAudio) yield break;
            if (attempt < RetryDelays.Length)
                await Task.Delay(RetryDelays[attempt], cancellationToken).ConfigureAwait(false);
        }

        if (startMicroseconds > 0)
        {
            await foreach (var chunk in DecodeSpeechOnceAsync(ffmpeg, input, startMicroseconds, chunkSamples, firstChunkSamples,
                audioStreamIndex, true, true, endMicroseconds, cancellationToken).ConfigureAwait(false))
                yield return chunk;
        }
    }

    private static async IAsyncEnumerable<DecodedSpeechChunk> DecodeSpeechOnceAsync(
        string ffmpeg, string input, long startMicroseconds, int chunkSamples, int firstChunkSamples, int? audioStreamIndex,
        bool probeMore, bool discardPrefix, long? endMicroseconds,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var process = CreateDecoderProcess(ffmpeg, input, discardPrefix ? 0 : startMicroseconds, probeMore, audioStreamIndex, endMicroseconds);
        using var registration = cancellationToken.Register(() => TryTerminate(process));
        var errorTask = ReadErrorTailAsync(process.StandardError);
        try
        {
            var skipSamples = discardPrefix ? (long)Math.Floor(startMicroseconds * (double)SampleRate / 1_000_000) : 0;
            var chunker = new SpeechActivityChunker(chunkSamples, firstChunkSamples);
            var sampleBatch = SpeechActivityChunker.FrameSamples * 5;
            await foreach (var samples in ReadChunksCoreAsync(process.StandardOutput.BaseStream, sampleBatch, sampleBatch, skipSamples, cancellationToken).ConfigureAwait(false))
            {
                foreach (var chunk in chunker.Append(samples))
                    yield return chunk;
            }
            foreach (var chunk in chunker.Flush())
                yield return chunk;
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw new AsrWorkerException("AUDIO_DECODE_ERROR", string.IsNullOrWhiteSpace(error) ? "FFmpeg could not decode the media." : error.Trim());
        }
        finally
        {
            TryTerminate(process);
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            await errorTask.ConfigureAwait(false);
        }
    }

    private static async IAsyncEnumerable<float[]> ReadChunksCoreAsync(
        Stream pcm, int chunkSamples, int firstChunkSamples, long skipSamples,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (chunkSamples <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSamples));
        if (firstChunkSamples <= 0 || firstChunkSamples > chunkSamples) throw new ArgumentOutOfRangeException(nameof(firstChunkSamples));
        var buffer = new byte[checked(chunkSamples * sizeof(float))];
        var first = true;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var readSize = first ? checked(firstChunkSamples * sizeof(float)) : buffer.Length;
            first = false;
            var count = await pcm.ReadAtLeastAsync(buffer.AsMemory(0, readSize), readSize, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
            if (count == 0) yield break;
            if (count % sizeof(float) != 0)
                throw new AsrWorkerException("AUDIO_DECODE_ERROR", "FFmpeg returned an incomplete float PCM frame.");
            var skipped = (int)Math.Min(skipSamples, count / sizeof(float));
            skipSamples -= skipped;
            if (skipped * sizeof(float) < count)
                yield return MemoryMarshal.Cast<byte, float>(buffer.AsSpan(skipped * sizeof(float), count - skipped * sizeof(float))).ToArray();
        }
    }

    private static Process CreateDecoderProcess(string ffmpeg, string input, long startMicroseconds, bool probeMore, int? audioStreamIndex, long? endMicroseconds = null)
    {
        var process = new Process
        {
            StartInfo = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            }
        };
        foreach (var argument in BuildArguments(input, startMicroseconds, probeMore, audioStreamIndex, endMicroseconds))
            process.StartInfo.ArgumentList.Add(argument);
        try
        {
            if (!process.Start()) throw new InvalidOperationException("FFmpeg did not start.");
            AIplayer.Diagnostics.ChildProcessJob.TryAttach(process);
            return process;
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            process.Dispose();
            throw new AsrWorkerException("AUDIO_DECODE_ERROR", $"FFmpeg is required to decode ASR input: {exception.Message}");
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    internal static IReadOnlyList<string> BuildArguments(string input, long startMicroseconds, bool probeMore, int? audioStreamIndex, long? endMicroseconds = null)
    {
        if (audioStreamIndex < 0) throw new ArgumentOutOfRangeException(nameof(audioStreamIndex));
        if (startMicroseconds < 0) throw new ArgumentOutOfRangeException(nameof(startMicroseconds));
        if (endMicroseconds is { } bound && bound < startMicroseconds) throw new ArgumentOutOfRangeException(nameof(endMicroseconds));
        var arguments = new List<string> { "-hide_banner", "-loglevel", "error", "-nostdin" };
        if (probeMore) CollectionExtensions.AddRange(arguments, ["-probesize", "100000000", "-analyzeduration", "10000000"]);
        CollectionExtensions.AddRange(arguments, ["-i", input]);
        if (startMicroseconds > 0)
            CollectionExtensions.AddRange(arguments, ["-ss", (startMicroseconds / 1_000_000d).ToString("0.######", CultureInfo.InvariantCulture)]);
        if (endMicroseconds is { } end && end > startMicroseconds)
            CollectionExtensions.AddRange(arguments, ["-t", ((end - startMicroseconds) / 1_000_000d).ToString("0.######", CultureInfo.InvariantCulture)]);
        // ff-index is an absolute stream index, not the mpv track ID or audio ordinal.
        CollectionExtensions.AddRange(arguments, ["-map", audioStreamIndex is { } index ? $"0:{index}" : "0:a:0?",
            "-vn", "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "f32le", "pipe:1"]);
        return arguments;
    }

    private static async Task<string> ReadErrorTailAsync(StreamReader reader)
    {
        const int maximum = 8192;
        var tail = new StringBuilder();
        var buffer = new char[2048];
        int count;
        while ((count = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            tail.Append(buffer, 0, count);
            if (tail.Length > maximum) tail.Remove(0, tail.Length - maximum);
        }
        return tail.ToString();
    }

    private static void TryTerminate(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
