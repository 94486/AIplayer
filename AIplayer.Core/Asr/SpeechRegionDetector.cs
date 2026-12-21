namespace AIplayer.Asr;

/// <summary>
/// Detects speech-like regions in 16 kHz mono PCM16 from short-term energy.
/// These regions can provide cue timelines when transcription offsets are unavailable.
/// </summary>
public static class SpeechRegionDetector
{
    private const int WindowSamples = 1_600; // 100 ms at 16 kHz
    internal const double SpeechRms = 400;
    internal const long HangoverMicroseconds = 300_000;
    internal const long MinimumRegionMicroseconds = 200_000;

    public static IReadOnlyList<(long StartMicroseconds, long EndMicroseconds)> Detect(ReadOnlySpan<byte> pcm)
    {
        var windowBytes = WindowSamples * sizeof(short);
        var count = pcm.Length / windowBytes;
        if (count == 0) return [];

        var regions = new List<(long Start, long End)>();
        var inSpeech = false;
        long start = 0, last = 0;
        for (var index = 0; index < count; index++)
        {
            var rms = ComputeRms(pcm.Slice(index * windowBytes, windowBytes));
            var time = index * 100_000L;
            if (rms >= SpeechRms)
            {
                if (!inSpeech)
                {
                    start = time;
                    inSpeech = true;
                }
                last = time + 100_000;
            }
            else if (inSpeech && time - last >= HangoverMicroseconds)
            {
                if (last - start >= MinimumRegionMicroseconds) regions.Add((start, last));
                inSpeech = false;
            }
        }
        if (inSpeech && last - start >= MinimumRegionMicroseconds) regions.Add((start, last));
        return regions;
    }

    internal static double ComputeRms(ReadOnlySpan<byte> window)
    {
        double sum = 0;
        var samples = 0;
        for (var index = 0; index + 1 < window.Length; index += 2)
        {
            var sample = (short)(window[index] | window[index + 1] << 8);
            sum += (double)sample * sample;
            samples++;
        }
        return samples == 0 ? 0 : Math.Sqrt(sum / samples);
    }
}
