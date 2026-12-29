using AIplayer.Asr;

namespace AIplayer.Tests;

public sealed class AsrHallucinationFilterTests
{
    private const int SampleRate = 16_000;

    [Fact]
    public void DropsKnownHallucinationOnSilentShortChunk()
    {
        var samples = new float[(int)(0.48 * SampleRate)];
        var segment = Segment(1_520_000, 2_000_000, "Thank you.");

        Assert.True(AsrHallucinationFilter.IsSilenceHallucination(segment, samples, 1_520_000));
        var filtered = AsrHallucinationFilter.Filter([segment], samples, 1_520_000);
        Assert.Empty(filtered);
    }

    [Fact]
    public void KeepsThankYouWhenAudioHasSpeechEnergy()
    {
        var samples = Sine(1.2, 0.12);
        var segment = Segment(0, 1_200_000, "Thank you.");

        Assert.False(AsrHallucinationFilter.IsSilenceHallucination(segment, samples, 0));
        Assert.Single(AsrHallucinationFilter.Filter([segment], samples, 0));
    }

    [Fact]
    public void KeepsNormalShortUtteranceEvenWithLowerEnergy()
    {
        var samples = new float[(int)(0.6 * SampleRate)];
        FillSpeech(samples, 0.0, 0.6, 0.02);
        var segment = Segment(0, 600_000, "Yes.");

        Assert.False(AsrHallucinationFilter.IsSilenceHallucination(segment, samples, 0));
    }

    [Fact]
    public void DropsAnyVeryShortSegmentOnSilence()
    {
        var samples = new float[(int)(0.5 * SampleRate)];
        var segment = Segment(1_000_000, 1_500_000, "random noise");

        Assert.True(AsrHallucinationFilter.IsSilenceHallucination(segment, samples, 1_000_000));
    }

    [Fact]
    public void DropsKnownChineseHallucinationOnSilence()
    {
        var samples = new float[(int)(1.5 * SampleRate)];
        var segment = Segment(0, 1_500_000, "谢谢观看。");

        Assert.True(AsrHallucinationFilter.IsSilenceHallucination(segment, samples, 0));
    }

    private static AsrSegment Segment(long startMicroseconds, long endMicroseconds, string text) =>
        new() { StartMicroseconds = startMicroseconds, EndMicroseconds = endMicroseconds, Text = text };

    private static float[] Sine(double seconds, double amplitude)
    {
        var samples = new float[(int)(seconds * SampleRate)];
        for (var index = 0; index < samples.Length; index++)
            samples[index] = (float)(amplitude * Math.Sin(2 * Math.PI * 220 * index / SampleRate));
        return samples;
    }

    private static void FillSpeech(float[] samples, double startSeconds, double endSeconds, double amplitude)
    {
        var start = (int)(startSeconds * SampleRate);
        var end = Math.Min(samples.Length, (int)(endSeconds * SampleRate));
        for (var index = start; index < end; index++)
            samples[index] = (float)(amplitude * Math.Sin(2 * Math.PI * 180 * index / SampleRate));
    }
}