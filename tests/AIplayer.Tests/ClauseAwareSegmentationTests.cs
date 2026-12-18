using AIplayer.Asr;

namespace AIplayer.Tests;

public sealed class ClauseAwareSegmentationTests
{
    [Fact]
    public void SplitsLongCueAtClausePunctuationInsteadOfMidClause()
    {
        // 12 tokens, max cue 5s and 12 characters. A comma appears after token 6.
        // The hard limit is crossed at token 11; the planner should break at
        // the comma instead of pushing the tail of the clause into the next cue.
        var words = new List<AsrWord>();
        var textTokens = new[] { "今天", "我们", "先", "讲", "第一", "点", "，", "然后", "再", "解释", "第二", "部分" };
        long time = 0;
        foreach (var text in textTokens)
        {
            words.Add(new AsrWord { Text = text, StartMicroseconds = time, EndMicroseconds = time + 400_000 });
            time += 400_000;
        }
        var segment = new AsrSegment
        {
            StartMicroseconds = 0, EndMicroseconds = time + 400_000,
            Text = string.Concat(textTokens), Words = words
        };
        var options = new AsrSegmentationOptions(
            MinimumCueSeconds: 1, MaximumCueSeconds: 5, MaximumLines: 2,
            TargetCharactersPerLine: 6, SilenceSplitSeconds: 0.6, MaximumCharactersPerSecond: 20);

        var cues = AsrSubtitleSegmenter.Segment([segment], options);

        Assert.True(cues.Count >= 2);
        Assert.EndsWith("，", cues[0].Text, StringComparison.Ordinal);
        Assert.StartsWith("然后", cues[1].Text, StringComparison.Ordinal);
    }
}