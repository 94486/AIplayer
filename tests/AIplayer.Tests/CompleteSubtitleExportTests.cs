using AIplayer.Asr;
using AIplayer.Subtitle;
using AIplayer.Subtitle.Parsing;
using AIplayer.Subtitle.Writing;

namespace AIplayer.Tests;

public sealed class CompleteSubtitleExportTests
{
    [Fact]
    public void NormalizerSortsRemovesInvalidAndEmptyCues()
    {
        var track = Track(
            Cue(5_000, 6_000, "later"),
            Cue(1_000, 2_000, "earlier"),
            Cue(3_000, 3_000, "zero duration"),
            Cue(2_500, 4_000, "   "),
            Cue(-500, 500, "negative start"));

        var result = SubtitleTrackNormalizer.NormalizeInPlace(track);

        Assert.True(result.Reordered);
        Assert.Equal(2, result.RemovedCues);
        Assert.Equal(3, result.OutputCues);
        Assert.Equal(["negative start", "earlier", "later"], track.Cues.Select(cue => cue.Text).ToArray());
        Assert.Equal(0, track.Cues[0].StartMicroseconds);
        Assert.All(track.Cues, cue => cue.Validate());
    }

    [Fact]
    public void NormalizerMergesExactDuplicateAcrossSeekRestartAndKeepsLongerTail()
    {
        var track = Track(
            Cue(1_000, 5_000, "Hello   world"),
            Cue(3_000, 8_000, " hello world "));
        track.Cues[1].TranslatedText = "你好，世界";

        var result = SubtitleTrackNormalizer.NormalizeInPlace(track);

        var only = Assert.Single(track.Cues);
        Assert.Equal(1_000, only.StartMicroseconds);
        Assert.Equal(8_000, only.EndMicroseconds);
        Assert.Equal("你好，世界", only.TranslatedText);
        Assert.Equal(1, result.RemovedCues);
    }

    [Fact]
    public void NormalizerTrimsSmallBoundaryOverlapBetweenDistinctCues()
    {
        var track = Track(
            Cue(1_000, 6_000, "First sentence"),
            Cue(5_500, 8_000, "Second sentence"));

        var result = SubtitleTrackNormalizer.NormalizeInPlace(track);

        Assert.Equal(2, track.Cues.Count);
        Assert.Equal(6_000, track.Cues[1].StartMicroseconds);
        Assert.Equal(8_000, track.Cues[1].EndMicroseconds);
        Assert.Equal(1, result.AdjustedCues);
        AssertNoOverlap(track);
    }

    [Fact]
    public void NormalizerDropsDuplicateOrContainedRecognitionFragment()
    {
        var track = Track(
            Cue(5_000, 12_000, "This is the full recognized sentence"),
            Cue(6_000, 9_000, "full recognized"),
            Cue(7_000, 12_000, "a completely different overlapping line"));

        var result = SubtitleTrackNormalizer.NormalizeInPlace(track);

        var only = Assert.Single(track.Cues);
        Assert.Equal("This is the full recognized sentence", only.Text);
        Assert.Equal(2, result.RemovedCues);
    }

    [Fact]
    public void NormalizerKeepsLongerVersionWhenSameStartHasMoreAudio()
    {
        var track = Track(
            Cue(1_000, 2_000, "short"),
            Cue(1_000, 4_500, "longer corrected line"));

        SubtitleTrackNormalizer.NormalizeInPlace(track);

        var only = Assert.Single(track.Cues);
        Assert.Equal("longer corrected line", only.Text);
        Assert.Equal(4_500, only.EndMicroseconds);
    }

    [Fact]
    public void NormalizerPreservesTranslationWhenSameStartLongerCueReplacesShortOne()
    {
        var shorter = Cue(1_000, 2_000, "short");
        shorter.TranslatedText = "翻译";
        var longer = Cue(1_000, 4_500, "longer corrected line");

        var track = Track(shorter, longer);
        SubtitleTrackNormalizer.NormalizeInPlace(track);

        var only = Assert.Single(track.Cues);
        Assert.Equal("longer corrected line", only.Text);
        Assert.Equal("翻译", only.TranslatedText);
    }

    [Fact]
    public void NormalizedCopyWithExistingOverlapsDoesNotMutateLiveTrack()
    {
        var track = Track(
            Cue(5_000, 8_000, "B"),
            Cue(1_000, 5_000, "A"),
            Cue(1_000, 5_000, "A"));
        var originalOrder = track.Cues.Select(cue => cue.Id).ToArray();

        var copy = SubtitleTrackNormalizer.CreateNormalizedCopy(track, out var result);

        Assert.Equal(originalOrder, track.Cues.Select(cue => cue.Id));
        Assert.Equal(3, track.Cues.Count);
        Assert.Equal(2, copy.Cues.Count);
        Assert.Equal(1, result.RemovedCues);
        Assert.Equal(copy.Id, track.Id);
        Assert.Equal(copy.Name, track.Name);
    }

    [Fact]
    public void CompletedSrtRoundTripsInOrderWithoutOverlapOrDuplicates()
    {
        var track = Track(
            Cue(6_000_000, 9_000_000, "Third line"),
            Cue(1_000_000, 3_000_000, "First line"),
            Cue(2_500_000, 3_000_000, "First line"),
            Cue(3_500_000, 6_000_000, "Second line"),
            Cue(7_000_000, 8_000_000, "Third line"),
            Cue(9_000_000, 12_000_000, "Fourth line"));
        var normalized = SubtitleTrackNormalizer.CreateNormalizedCopy(track, out var normalization);

        var srt = SrtWriter.Write(normalized, SubtitleDisplayMode.Original);
        var reparsed = SrtParser.Parse(srt);

        var cues = reparsed.ActiveTrack!.Cues.ToList();
        Assert.Equal(4, cues.Count);
        Assert.Equal(normalization.OutputCues, cues.Count);
        Assert.Equal(["First line", "Second line", "Third line", "Fourth line"], cues.Select(cue => cue.Text).ToArray());
        Assert.Equal(1_000_000, cues[0].StartMicroseconds);
        Assert.Equal(6_000_000, cues[2].StartMicroseconds);
        Assert.Equal(9_000_000, cues[2].EndMicroseconds);
        Assert.Equal(12_000_000, cues[3].EndMicroseconds);
        AssertNoOverlap(reparsed.ActiveTrack!);
    }

    [Fact]
    public void BoundedDecodeArgumentsSeekAndLimitDuration()
    {
        var arguments = AsrAudioDecoder.BuildArguments("video.mkv", 2_000_000, false, null, 5_500_000);

        var seek = arguments.ToList().IndexOf("-ss");
        var duration = arguments.ToList().IndexOf("-t");
        Assert.True(seek >= 0 && duration == seek + 2);
        Assert.Equal("2", arguments[seek + 1]);
        Assert.Equal("3.5", arguments[duration + 1]);
    }

    private static SubtitleTrack Track(params SubtitleCue[] cues)
    {
        var track = new SubtitleTrack { Name = "Complete" };
        foreach (var cue in cues) track.Cues.Add(cue);
        return track;
    }

    private static SubtitleCue Cue(long startMicroseconds, long endMicroseconds, string text) => new()
    {
        StartMicroseconds = startMicroseconds,
        EndMicroseconds = endMicroseconds,
        Text = text,
        Source = SubtitleCueSource.AutomaticSpeechRecognition
    };

    private static void AssertNoOverlap(SubtitleTrack track)
    {
        for (var index = 1; index < track.Cues.Count; index++)
            Assert.True(track.Cues[index].StartMicroseconds >= track.Cues[index - 1].EndMicroseconds);
    }
}