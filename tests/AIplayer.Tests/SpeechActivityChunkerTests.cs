using System.Runtime.InteropServices;
using AIplayer.Asr;

namespace AIplayer.Tests;

public sealed class SpeechActivityChunkerTests
{
    private const int Rate = SpeechActivityChunker.SampleRate;

    [Fact]
    public async Task SplitsAtPauseAndKeepsContiguousTimeline()
    {
        // 1s silence, utterance 1s, 1s pause, utterance 1s, 1s silence
        var samples = new float[Rate * 5];
        WriteTone(samples, Rate, Rate, amplitude: 0.12f);
        WriteTone(samples, Rate * 3, Rate, amplitude: 0.12f);

        var chunks = await ReadAsync(samples, chunkSeconds: 30, firstSeconds: 5);

        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, chunk => Assert.True(chunk.HasSpeech));
        Assert.Equal(samples.Length, chunks.Sum(chunk => chunk.Samples.Length));
        Assert.Equal(0, chunks[0].StartSample);
        Assert.Equal(chunks[0].StreamEndSample, chunks[1].StartSample);
        Assert.Equal(samples.Length, chunks[^1].StreamEndSample);
        // The first cut lands inside the pause after the first utterance rather than at 5s.
        Assert.InRange(chunks[0].Samples.Length, Rate * 2, (int)(Rate * 2.5));
        Assert.Equal(chunks[0].Samples, samples[..chunks[0].Samples.Length]);
    }

    [Fact]
    public async Task FirstWindowIsShortAndContinuousSpeechSplitsAtWindowLimit()
    {
        var samples = new float[Rate * 7];
        WriteTone(samples, 0, samples.Length, amplitude: 0.1f);

        var chunks = await ReadAsync(samples, chunkSeconds: 30, firstSeconds: 5);

        Assert.Equal(2, chunks.Count);
        Assert.InRange(chunks[0].Samples.Length, Rate * 9 / 2, Rate * 5);
        Assert.Equal(samples.Length - chunks[0].Samples.Length, chunks[1].Samples.Length);
        Assert.Equal(chunks[0].Samples.Length, chunks[1].StartSample);
        Assert.Equal(samples.Length, chunks.Sum(chunk => chunk.Samples.Length));
    }

    [Fact]
    public async Task SuppressesSteadyNoiseAndKeepsSilenceContiguous()
    {
        var random = new Random(1234);
        var samples = new float[Rate * 4];
        for (var index = 0; index < samples.Length; index++)
            samples[index] = (float)((random.NextDouble() * 2 - 1) * 0.012);

        var chunks = await ReadAsync(samples, chunkSeconds: 30, firstSeconds: 5);

        Assert.NotEmpty(chunks);
        Assert.All(chunks, chunk => Assert.False(chunk.HasSpeech));
        Assert.Equal(samples.Length, chunks.Sum(chunk => chunk.Samples.Length));
    }

    [Fact]
    public async Task PreservesSkipPrefixAndTrailingPartialFrame()
    {
        float[] samples = [.. Enumerable.Repeat(0f, SpeechActivityChunker.FrameSamples * 2 + 17)];
        samples[^17] = 0.2f;
        using var pcm = new MemoryStream(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray());

        var chunks = new List<DecodedSpeechChunk>();
        await foreach (var chunk in AsrAudioDecoder.ReadSpeechChunksAsync(pcm, Rate * 30, Rate * 5, skipSamples: 100))
            chunks.Add(chunk);

        Assert.Single(chunks);
        Assert.Equal(samples.Length - 100, chunks[0].Samples.Length);
        Assert.Equal(0, chunks[0].StartSample);
        Assert.Equal(samples.Length - 100, chunks[0].StreamEndSample);
    }

    private static async Task<List<DecodedSpeechChunk>> ReadAsync(float[] samples, int chunkSeconds, int firstSeconds)
    {
        using var pcm = new MemoryStream(MemoryMarshal.AsBytes(samples.AsSpan()).ToArray());
        var chunks = new List<DecodedSpeechChunk>();
        await foreach (var chunk in AsrAudioDecoder.ReadSpeechChunksAsync(pcm, Rate * chunkSeconds, Rate * firstSeconds))
            chunks.Add(chunk);
        return chunks;
    }

    private static void WriteTone(float[] samples, int start, int length, float amplitude)
    {
        const double frequency = 220;
        for (var index = 0; index < length && start + index < samples.Length; index++)
            samples[start + index] = (float)(Math.Sin(2 * Math.PI * frequency * index / Rate) * amplitude);
    }
}