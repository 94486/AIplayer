namespace AIplayer.Asr;

/// <summary>A decoded 16 kHz mono PCM window with its position relative to the decode start.</summary>
internal readonly record struct DecodedSpeechChunk(
    float[] Samples,
    long StartSample,
    long StreamEndSample,
    bool HasSpeech);

/// <summary>
/// Splits a streaming 16 kHz mono waveform into contiguous transcription windows
/// at natural speech pauses instead of fixed 30-second cuts. The output always
/// covers every input sample so absolute subtitle timestamps stay exact.
/// </summary>
internal sealed class SpeechActivityChunker
{
    internal const int SampleRate = 16_000;
    internal const int FrameSamples = 320; // 20 ms at 16 kHz
    private const int HangoverFrames = 18; // 360 ms pause closes an utterance
    private const double MinimumSpeechRms = 0.004;
    private const double MaximumNoiseThreshold = 0.06;
    private const int BatchFrames = 5; // at most 100 ms of audio per decoder read

    private readonly int _chunkSamples;
    private readonly int _firstChunkSamples;
    private readonly int _minimumFirstCutSamples;
    private readonly int _minimumCutSamples;
    private readonly List<float> _pending = new(16_000 * 32);
    private readonly List<DecodedSpeechChunk> _emitted = new(4);

    private long _pendingStartSample;
    private long _emittedSamples;
    private int _scannedSamples;
    private bool _inSpeech;
    private int _speechRunFrames;
    private int _silenceFrames;
    private int _lastVoiceEndSample;
    private bool _hasSpeech;
    private bool _first = true;
    private double _noiseFloor;

    public SpeechActivityChunker(int chunkSamples, int firstChunkSamples)
    {
        if (chunkSamples <= 0) throw new ArgumentOutOfRangeException(nameof(chunkSamples));
        if (firstChunkSamples <= 0 || firstChunkSamples > chunkSamples)
            throw new ArgumentOutOfRangeException(nameof(firstChunkSamples));
        _chunkSamples = chunkSamples;
        _firstChunkSamples = firstChunkSamples;
        _minimumFirstCutSamples = Math.Min(firstChunkSamples, SampleRate * 8 / 10);
        _minimumCutSamples = Math.Min(chunkSamples, SampleRate * 3);
    }

    public long TotalSamples => _emittedSamples + _pending.Count;

    /// <summary>Feeds decoded samples and returns any windows completed by this input.</summary>
    public IReadOnlyList<DecodedSpeechChunk> Append(ReadOnlySpan<float> samples)
    {
        _emitted.Clear();
        if (!samples.IsEmpty)
        {
            _pending.AddRange(samples);
            ProcessPending();
        }
        return _emitted.Count == 0 ? [] : _emitted.ToArray();
    }

    /// <summary>Emits the remaining partial window at end of stream.</summary>
    public IReadOnlyList<DecodedSpeechChunk> Flush()
    {
        _emitted.Clear();
        if (_pending.Count > 0)
        {
            // Scan complete frames so a short final utterance still counts as speech.
            ProcessPending(allowCut: false);
            Emit(_pending.Count);
        }
        return _emitted.Count == 0 ? [] : _emitted.ToArray();
    }

    internal static async IAsyncEnumerable<DecodedSpeechChunk> ReadAsync(
        Stream pcm,
        int chunkSamples,
        int firstChunkSamples,
        long skipSamples = 0,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var chunker = new SpeechActivityChunker(chunkSamples, firstChunkSamples);
        var sampleBatch = FrameSamples * BatchFrames;
        await foreach (var samples in AsrAudioDecoder.ReadChunksAsync(pcm, sampleBatch, skipSamples, cancellationToken)
            .ConfigureAwait(false))
        {
            foreach (var chunk in chunker.Append(samples))
                yield return chunk;
        }
        foreach (var chunk in chunker.Flush())
            yield return chunk;
    }

    private void ProcessPending(bool allowCut = true)
    {
        while (_scannedSamples + FrameSamples <= _pending.Count)
        {
            var rms = ComputeFrameRms(_pending, _scannedSamples, FrameSamples);
            var enterThreshold = Math.Clamp(Math.Max(MinimumSpeechRms, _noiseFloor * 2.2 + 0.001), MinimumSpeechRms, MaximumNoiseThreshold);
            var exitThreshold = Math.Max(MinimumSpeechRms * 0.75, enterThreshold * 0.65);
            // A zero-crossing gate keeps steady hiss/room noise from being
            // mistaken for speech before the adaptive noise floor catches up.
            var zeroCrossingRate = ComputeZeroCrossingRate(_pending, _scannedSamples, FrameSamples);
            var isVoice = rms >= (_inSpeech ? exitThreshold : enterThreshold) &&
                (_inSpeech || zeroCrossingRate <= 0.32);

            if (isVoice)
            {
                _speechRunFrames++;
                if (_speechRunFrames >= 2) _hasSpeech = true;
                _inSpeech = true;
                _silenceFrames = 0;
                _lastVoiceEndSample = _scannedSamples + FrameSamples;
            }
            else
            {
                _speechRunFrames = 0;
                UpdateNoiseFloor(rms);
                if (_inSpeech)
                {
                    _silenceFrames++;
                }
                else if (_hasSpeech)
                {
                    // A chunk already marked as speech but not yet cut at its
                    // pause keeps the speech state so the pause cut can fire.
                    _silenceFrames++;
                }
            }
            _scannedSamples += FrameSamples;
            if (!allowCut) continue;

            var maximum = CurrentMaximumSamples();
            if (_inSpeech && _silenceFrames >= HangoverFrames)
            {
                var pauseEnd = _scannedSamples;
                var pauseLength = Math.Max(FrameSamples, pauseEnd - _lastVoiceEndSample);
                var cut = _lastVoiceEndSample + Math.Min(pauseLength, HangoverFrames * FrameSamples / 2);
                cut = Math.Min(cut, _pending.Count);
                if (cut >= CurrentMinimumCutSamples())
                {
                    Emit(cut);
                    break;
                }
            }
            if (_scannedSamples >= maximum)
            {
                var cut = SelectForcedCut(maximum);
                Emit(cut);
                break;
            }
        }
    }

    private int CurrentMaximumSamples() => _first
        ? Math.Min(_firstChunkSamples, _chunkSamples)
        : _chunkSamples;

    private int CurrentMinimumCutSamples() => _first
        ? _minimumFirstCutSamples
        : _minimumCutSamples;

    /// <summary>
    /// Continuous speech can reach the hard window limit without a pause. Pick
    /// the quietest frame near the end (within the final 1.5 s) instead of an
    /// arbitrary sample boundary, reducing split words while keeping latency bounded.
    /// </summary>
    private int SelectForcedCut(int maximum)
    {
        var upper = Math.Min(maximum, _pending.Count);
        var frameLimit = upper / FrameSamples;
        if (frameLimit < 2) return Math.Max(FrameSamples, upper);
        var searchFrames = Math.Min(frameLimit, SampleRate * 3 / 2 / FrameSamples);
        var firstCandidateFrame = Math.Max(1, frameLimit - searchFrames);
        var bestFrame = frameLimit - 1;
        var bestRms = double.MaxValue;
        for (var frame = firstCandidateFrame; frame < frameLimit; frame++)
        {
            var rms = ComputeFrameRms(_pending, frame * FrameSamples, FrameSamples);
            if (rms <= bestRms)
            {
                bestRms = rms;
                bestFrame = frame;
            }
        }
        var cut = (bestFrame + 1) * FrameSamples;
        if (cut < CurrentMinimumCutSamples() || cut > _pending.Count) cut = Math.Min(maximum, _pending.Count);
        return Math.Max(FrameSamples, cut);
    }

    private void Emit(int cutSamples)
    {
        cutSamples = Math.Clamp(cutSamples, 1, _pending.Count);
        var samples = _pending.GetRange(0, cutSamples).ToArray();
        var start = _pendingStartSample;
        _emittedSamples += cutSamples;
        _pending.RemoveRange(0, cutSamples);
        _pendingStartSample = _emittedSamples;
        _emitted.Add(new DecodedSpeechChunk(samples, start, _emittedSamples, _hasSpeech));
        if (_hasSpeech) _first = false;
        ResetAnalysis();
    }

    private void ResetAnalysis()
    {
        _scannedSamples = 0;
        _inSpeech = false;
        _speechRunFrames = 0;
        _silenceFrames = 0;
        _lastVoiceEndSample = 0;
        _hasSpeech = false;
    }

    private void UpdateNoiseFloor(double rms)
    {
        // Fast initial adaptation handles recordings that begin with steady room
        // noise; afterwards a slow EMA tracks drifting background without swallowing speech.
        _noiseFloor = _noiseFloor <= 0 ? rms : _noiseFloor * 0.95 + rms * 0.05;
    }

    internal static double ComputeZeroCrossingRate(IReadOnlyList<float> samples, int start, int count)
    {
        if (count <= 1) return 0;
        var end = Math.Min(samples.Count, start + count);
        var crossings = 0;
        var compared = 0;
        var previous = start < end ? samples[start] : 0f;
        for (var index = start + 1; index < end; index++)
        {
            var current = samples[index];
            if ((previous < 0 && current >= 0) || (previous >= 0 && current < 0)) crossings++;
            previous = current;
            compared++;
        }
        return compared == 0 ? 0 : (double)crossings / compared;
    }

    internal static double ComputeFrameRms(IReadOnlyList<float> samples, int start, int count)
    {
        if (count <= 0) return 0;
        double sum = 0;
        var end = Math.Min(samples.Count, start + count);
        for (var index = start; index < end; index++)
        {
            var value = samples[index];
            sum += value * value;
        }
        var length = Math.Max(1, end - start);
        return Math.Sqrt(sum / length);
    }
}