using AIplayer.Subtitle;
using AIplayer.Subtitle.Editing;
using AIplayer.Subtitle.Parsing;
using AIplayer.Subtitle.Writing;
using System.Collections.Specialized;
using System.Text;

namespace AIplayer.Tests;

public sealed class SubtitleTests
{
    [Fact]
    public void SrtRoundTripPreservesTimesAndText()
    {
        const string input = "1\r\n00:00:01,250 --> 00:00:03,500\r\nHello\r\nworld\r\n\r\n2\r\n00:01:00,000 --> 00:01:01,100\r\nEnd\r\n";
        var document = SrtParser.Parse(input);
        Assert.Equal(2, document.ActiveTrack!.Cues.Count);
        Assert.Equal(1_250_000, document.ActiveTrack.Cues[0].StartMicroseconds);
        Assert.Equal("Hello\nworld", document.ActiveTrack.Cues[0].Text);
        var reparsed = SrtParser.Parse(SrtWriter.Write(document.ActiveTrack));
        Assert.Equal(document.ActiveTrack.Cues.Select(c => (c.StartMicroseconds, c.EndMicroseconds, c.Text)), reparsed.ActiveTrack!.Cues.Select(c => (c.StartMicroseconds, c.EndMicroseconds, c.Text)));
    }

    [Fact]
    public async Task SrtFileUsesUtf8AndPreservesKoreanText()
    {
        var path = Path.Combine(Path.GetTempPath(), $"aimw-utf8-{Guid.NewGuid():N}.srt");
        var track = new SubtitleTrack { Format = "srt" };
        track.Cues.Add(new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "안녕하세요, 한글 자막입니다." });
        try
        {
            await SrtWriter.WriteFileAsync(track, path);
            var bytes = await File.ReadAllBytesAsync(path);
            var text = new UTF8Encoding(false, true).GetString(bytes);

            Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
            Assert.Contains("안녕하세요, 한글 자막입니다.", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void VttParsesIdentifiersAndSettings()
    {
        var document = VttParser.Parse("WEBVTT\n\nintro\n00:00:01.000 --> 00:00:02.500 align:start\nHi\n");
        Assert.Single(document.ActiveTrack!.Cues);
        Assert.Equal(2_500_000, document.ActiveTrack.Cues[0].EndMicroseconds);
    }

    [Fact]
    public void SmiParsesSyncBlocksMarkupAndHtmlEntities()
    {
        const string input = "<SAMI><BODY><SYNC Start=1000><P Class=KRCC>첫 줄<br>둘째 &amp; 줄<SYNC Start='3500'><P Class=KRCC>&nbsp;<SYNC Start=5000><P>마지막</BODY></SAMI>";

        var document = SmiParser.Parse(input);

        Assert.Equal(2, document.ActiveTrack!.Cues.Count);
        Assert.Equal((1_000_000, 3_500_000, "첫 줄\n둘째 & 줄"), (document.ActiveTrack.Cues[0].StartMicroseconds, document.ActiveTrack.Cues[0].EndMicroseconds, document.ActiveTrack.Cues[0].Text));
        Assert.Equal((5_000_000, 7_000_000, "마지막"), (document.ActiveTrack.Cues[1].StartMicroseconds, document.ActiveTrack.Cues[1].EndMicroseconds, document.ActiveTrack.Cues[1].Text));
        Assert.Equal("smi", document.ActiveTrack.Format);
    }

    [Fact]
    public void SubtitleDecoderAutomaticallyDetectsEucKrSmi()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var eucKr = Encoding.GetEncoding("euc-kr");
        var bytes = eucKr.GetBytes("<SAMI><SYNC Start=0><P>한글 자막입니다");

        var decoded = SubtitleTextDecoder.Decode(bytes, new UTF8Encoding(false, true), detectKorean: true);

        Assert.Contains("한글 자막입니다", decoded);
    }

    [Fact]
    public void SubtitleDecoderFallsBackWhenInvalidUtf8BytesFollowUtf8Bom()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var gb2312 = Encoding.GetEncoding("GB2312");
        var payload = gb2312.GetBytes("中文字幕");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(payload).ToArray();

        var decoded = SubtitleTextDecoder.Decode(bytes, gb2312);

        Assert.Equal("中文字幕", decoded);
    }

    [Fact]
    public void AssOverlayKeepsIndependentCueTimings()
    {
        var track = new SubtitleTrack { Format = "ass" };
        track.Cues.Add(new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "첫 줄\n둘째 줄" });
        track.Cues.Add(new SubtitleCue { StartMicroseconds = 4_000_000, EndMicroseconds = 5_000_000, Text = "Second" });

        var content = AssWriter.Write(track, "Arial");
        var parsed = AssParser.Parse(content);

        Assert.Contains("Style: Default,Arial,", content);
        Assert.Equal(2, parsed.ActiveTrack!.Cues.Count);
        Assert.Equal((1_000_000, 2_000_000, $"첫 줄{Environment.NewLine}둘째 줄"), (parsed.ActiveTrack.Cues[0].StartMicroseconds, parsed.ActiveTrack.Cues[0].EndMicroseconds, parsed.ActiveTrack.Cues[0].Text));
        Assert.Equal((4_000_000, 5_000_000, "Second"), (parsed.ActiveTrack.Cues[1].StartMicroseconds, parsed.ActiveTrack.Cues[1].EndMicroseconds, parsed.ActiveTrack.Cues[1].Text));
    }

    [Fact]
    public void AssRoundTripPreservesNativeStyleDefinitions()
    {
        const string ass = "[Script Info]\nScriptType: v4.00+\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour\nStyle: Sign,Comic Sans MS,33,&H00ABCDEF\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:01.00,0:00:02.00,Sign,,0,0,0,,Hello";
        var document = AssParser.Parse(ass);
        var output = AssWriter.Write(document.ActiveTrack!);
        Assert.Contains("Style: Sign,Comic Sans MS,33,&H00ABCDEF", output);
        Assert.Contains("Dialogue: 0,0:00:01.00,0:00:02.00,Sign", output);
    }

    [Fact]
    public void SplitMergeAndUndoAreIncremental()
    {
        var document = new SubtitleDocument();
        var track = document.EnsureTrack();
        var cue = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 4_000_000, Text = "Hello world" };
        track.Cues.Add(cue);
        var history = new SubtitleCommandHistory();
        history.Execute(new SplitSubtitleCommand(document, track.Cues, cue, 2_000_000, 5));
        Assert.Equal(2, track.Cues.Count);
        history.Undo();
        Assert.Single(track.Cues);
        Assert.Equal("Hello world", cue.Text);
        history.Redo();
        history.Execute(new MergeSubtitleCommand(document, track.Cues, track.Cues[0], track.Cues[1]));
        Assert.Single(track.Cues);
        Assert.Equal("Hello world", track.Cues[0].Text);
    }

    [Fact]
    public void SplitChoosesBoundaryFromTimeIncludesTranslationsInvalidationAndUndoRestoresOriginal()
    {
        var document = new SubtitleDocument();
        var track = document.EnsureTrack();
        var cue = new SubtitleCue
        {
            StartMicroseconds = 0,
            EndMicroseconds = 4_000_000,
            Text = "Hello brave new world",
            TranslatedText = "旧译文"
        };
        track.Cues.Add(cue);
        var history = new SubtitleCommandHistory();

        history.Execute(new SplitSubtitleCommand(document, track.Cues, cue, 2_000_000));

        Assert.Equal(2, track.Cues.Count);
        Assert.Equal("Hello brave", cue.Text);
        Assert.Equal("new world", track.Cues[1].Text);
        Assert.Equal(2_000_000, cue.EndMicroseconds);
        Assert.Equal((2_000_000L, 4_000_000L), (track.Cues[1].StartMicroseconds, track.Cues[1].EndMicroseconds));
        Assert.Null(cue.TranslatedText);
        Assert.Null(track.Cues[1].TranslatedText);
        Assert.True(cue.WasSourceEdited);
        Assert.True(cue.CanRetranslate);
        Assert.True(track.Cues[1].WasSourceEdited);
        Assert.True(track.Cues[1].CanRetranslate);

        history.Undo();
        Assert.Single(track.Cues);
        Assert.Equal("Hello brave new world", cue.Text);
        Assert.Equal("旧译文", cue.TranslatedText);
        Assert.Equal(4_000_000, cue.EndMicroseconds);
        Assert.False(cue.WasSourceEdited);
        Assert.False(cue.CanRetranslate);

        history.Redo();
        Assert.Equal(2, track.Cues.Count);
        Assert.Equal("new world", track.Cues[1].Text);
        Assert.Null(cue.TranslatedText);
    }

    [Fact]
    public void SplitFindsChineseClauseBoundaryAndFallsBackToProportionalCharacter()
    {
        var document = new SubtitleDocument();
        var track = document.EnsureTrack();
        var punctuated = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 2_000_000, Text = "你好，世界" };
        track.Cues.Add(punctuated);
        new SplitSubtitleCommand(document, track.Cues, punctuated, 1_000_000).Execute();
        Assert.Equal("你好，", track.Cues[0].Text);
        Assert.Equal("世界", track.Cues[1].Text);

        var plainDocument = new SubtitleDocument();
        var plainTrack = plainDocument.EnsureTrack();
        var plain = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 2_000_000, Text = "你好世界" };
        plainTrack.Cues.Add(plain);
        new SplitSubtitleCommand(plainDocument, plainTrack.Cues, plain, 1_000_000).Execute();
        Assert.Equal("你好", plainTrack.Cues[0].Text);
        Assert.Equal("世界", plainTrack.Cues[1].Text);
    }

    [Fact]
    public void MergeMultipleCuesJoinsTextClearsTranslationAndUndoRestoresAll()
    {
        var document = new SubtitleDocument();
        var track = document.EnsureTrack();
        var first = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Hello", TranslatedText = "你好" };
        var second = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "brave", TranslatedText = "勇敢" };
        var third = new SubtitleCue { StartMicroseconds = 2_000_000, EndMicroseconds = 3_000_000, Text = "world", TranslatedText = "世界" };
        track.Cues.Add(first);
        track.Cues.Add(second);
        track.Cues.Add(third);
        var history = new SubtitleCommandHistory();

        history.Execute(new MergeSubtitleCommand(document, track.Cues, [first, second, third]));

        Assert.Single(track.Cues);
        Assert.Same(first, track.Cues[0]);
        Assert.Equal("Hello brave world", first.Text);
        Assert.Equal(3_000_000, first.EndMicroseconds);
        Assert.Null(first.TranslatedText);
        Assert.True(first.WasSourceEdited);
        Assert.True(first.CanRetranslate);

        history.Undo();
        Assert.Equal(3, track.Cues.Count);
        Assert.Equal(["Hello", "brave", "world"], track.Cues.Select(cue => cue.Text));
        Assert.Equal(["你好", "勇敢", "世界"], track.Cues.Select(cue => cue.TranslatedText));
        Assert.False(first.WasSourceEdited);
        Assert.Equal(1_000_000, first.EndMicroseconds);

        history.Redo();
        Assert.Single(track.Cues);
        Assert.Equal("Hello brave world", first.Text);
        Assert.Null(first.TranslatedText);
    }

    [Fact]
    public void TextJoinUsesLanguageAndPunctuationAwareSpacing()
    {
        Assert.Equal("Hello world", SubtitleTextEditing.Join("Hello", "world"));
        Assert.Equal("Hello. World", SubtitleTextEditing.Join("Hello.", "World"));
        Assert.Equal("Hello, world", SubtitleTextEditing.Join("Hello,", "world"));
        Assert.Equal("你好世界", SubtitleTextEditing.Join("你好", "世界"));
        Assert.Equal("你好，世界", SubtitleTextEditing.Join("你好，", "世界"));
        Assert.Equal("안녕하세요 반갑습니다", SubtitleTextEditing.Join("안녕하세요", "반갑습니다"));
        Assert.Equal("existing", SubtitleTextEditing.Join("  ", " existing "));
    }

    [Fact]
    public void BatchShiftMovesAllCuesAndUndoRestoresTheirOriginalTimes()
    {
        var document = new SubtitleDocument();
        var track = document.EnsureTrack();
        track.Cues.Add(new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "First" });
        track.Cues.Add(new SubtitleCue { StartMicroseconds = 4_000_000, EndMicroseconds = 5_000_000, Text = "Second" });
        var command = new BatchShiftCommand(document, track.Cues.ToArray(), 750_000);

        command.Execute();

        Assert.Equal([(1_750_000L, 2_750_000L), (4_750_000L, 5_750_000L)], track.Cues.Select(cue => (cue.StartMicroseconds, cue.EndMicroseconds)));

        command.Undo();

        Assert.Equal([(1_000_000L, 2_000_000L), (4_000_000L, 5_000_000L)], track.Cues.Select(cue => (cue.StartMicroseconds, cue.EndMicroseconds)));
    }

    [Fact]
    public void DisplayModesKeepOriginalTextAndSelectTranslationIndependently()
    {
        var cue = new SubtitleCue { Text = "おはよう", TranslatedText = "좋은 아침" };

        Assert.True(cue.HasDistinctTranslation);
        Assert.Equal("おはよう", cue.GetDisplayText(SubtitleDisplayMode.Original));
        Assert.Equal("좋은 아침", cue.GetDisplayText(SubtitleDisplayMode.Translation));
        Assert.Equal("おはよう\n좋은 아침", cue.GetDisplayText(SubtitleDisplayMode.OriginalAndTranslation));

        var duplicateCue = new SubtitleCue { Text = "おはよう", TranslatedText = "おはよう" };
        Assert.False(duplicateCue.HasDistinctTranslation);

        var document = new SubtitleDocument();
        var command = new SetSubtitleTranslationCommand(document, cue, "안녕하세요");
        command.Execute();
        Assert.Equal("おはよう", cue.Text);
        Assert.Equal("안녕하세요", cue.TranslatedText);
        command.Undo();
        Assert.Equal("좋은 아침", cue.TranslatedText);
    }

    [Fact]
    public void EditingSourceTextInvalidatesOldTranslationAndUndoRestoresIt()
    {
        var document = new SubtitleDocument();
        var track = document.EnsureTrack();
        var cue = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 2_000_000, Text = "Original", TranslatedText = "旧译文" };
        track.Cues.Add(cue);
        var history = new SubtitleCommandHistory();

        history.Execute(new EditSubtitleTextCommand(document, cue, "Corrected"));

        Assert.Equal("Corrected", cue.Text);
        Assert.Null(cue.TranslatedText);
        Assert.True(cue.NeedsTranslation);
        Assert.True(cue.CanRetranslate);
        Assert.False(cue.HasDistinctTranslation);

        history.Execute(new SetSubtitleTranslationCommand(document, cue, "新译文"));
        Assert.Equal("新译文", cue.TranslatedText);
        Assert.False(cue.NeedsTranslation);
        Assert.False(cue.CanRetranslate);

        history.Undo();
        Assert.Equal("Corrected", cue.Text);
        Assert.Null(cue.TranslatedText);
        Assert.True(cue.CanRetranslate);
        history.Undo();
        Assert.Equal("Original", cue.Text);
        Assert.Equal("旧译文", cue.TranslatedText);
        Assert.False(cue.NeedsTranslation);
        Assert.False(cue.CanRetranslate);
        Assert.False(cue.WasSourceEdited);

        history.Redo();
        Assert.Equal("Corrected", cue.Text);
        Assert.Null(cue.TranslatedText);
        Assert.True(cue.CanRetranslate);
        history.Redo();
        Assert.Equal("新译文", cue.TranslatedText);
        Assert.False(cue.CanRetranslate);
    }

    [Fact]
    public void NoOpSourceEditKeepsExistingTranslation()
    {
        var document = new SubtitleDocument();
        var track = document.EnsureTrack();
        var cue = new SubtitleCue { Text = "Original", TranslatedText = "旧译文" };
        track.Cues.Add(cue);

        new EditSubtitleTextCommand(document, cue, "Original").Execute();

        Assert.Equal("旧译文", cue.TranslatedText);
        Assert.False(cue.NeedsTranslation);
        Assert.False(cue.WasSourceEdited);
        Assert.False(cue.CanRetranslate);
    }

    [Fact]
    public void SubtitleWritersPersistTheSelectedTranslationDisplayMode()
    {
        var track = new SubtitleTrack { Format = "srt" };
        track.Cues.Add(new SubtitleCue
        {
            StartMicroseconds = 0,
            EndMicroseconds = 1_000_000,
            Text = "Hello",
            TranslatedText = "안녕하세요"
        });

        Assert.Contains("안녕하세요", SrtWriter.Write(track, SubtitleDisplayMode.Translation));
        Assert.Contains("안녕하세요", VttWriter.Write(track, SubtitleDisplayMode.Translation));
        Assert.Contains("안녕하세요", AssWriter.Write(track, SubtitleDisplayMode.Translation));
        Assert.DoesNotContain("Hello", SrtWriter.Write(track, SubtitleDisplayMode.Translation));
    }

    [Fact]
    public void SortingCuesMovesExistingItemsInsteadOfResettingTheCollection()
    {
        var track = new SubtitleTrack();
        var later = new SubtitleCue { StartMicroseconds = 2_000_000, EndMicroseconds = 3_000_000, Text = "later" };
        var earlier = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 1_500_000, Text = "earlier" };
        track.Cues.Add(later);
        track.Cues.Add(earlier);
        var actions = new List<NotifyCollectionChangedAction>();
        track.Cues.CollectionChanged += (_, args) => actions.Add(args.Action);

        SubtitleDocument.Sort(track);

        Assert.Equal([earlier, later], track.Cues);
        Assert.Equal([NotifyCollectionChangedAction.Move], actions);
    }

    [Fact]
    public void CompactTimecodeFormatsAndParsesEverydayEditingInput()
    {
        Assert.Equal("01:23.456", SubtitleTime.FormatCompact(83_456_000));
        Assert.Equal("01:02:03.004", SubtitleTime.FormatCompact(3_723_004_000));
        Assert.Equal("2.65s", SubtitleTime.FormatDurationCompact(2_650_000));
        Assert.Equal("1:23.4", SubtitleTime.FormatDurationCompact(83_400_000));

        Assert.True(SubtitleTime.TryParseFlexible("01:23.456", out var fromTimecode));
        Assert.Equal(83_456_000, fromTimecode);
        Assert.True(SubtitleTime.TryParseFlexible("1:02:03.5", out var fromHours));
        Assert.Equal(3_723_500_000, fromHours);
        Assert.True(SubtitleTime.TryParseFlexible("83.45", out var fromSeconds));
        Assert.Equal(83_450_000, fromSeconds);
        Assert.True(SubtitleTime.TryParseFlexible("90:00", out var overAnHour));
        Assert.Equal(5_400_000_000, overAnHour);
        Assert.True(SubtitleTime.TryParseFlexible(" 1：23,5 ", out var fullWidthSeparator));
        Assert.Equal(83_500_000, fullWidthSeparator);
        Assert.False(SubtitleTime.TryParseFlexible("abc", out _));
        Assert.False(SubtitleTime.TryParseFlexible("-1:00", out _));
        Assert.False(SubtitleTime.TryParseFlexible("00:75", out _));
        Assert.False(SubtitleTime.TryParseFlexible(string.Empty, out _));
    }

    [Fact]
    public void CueTimeTextPropertiesFollowTimingChanges()
    {
        var cue = new SubtitleCue { StartMicroseconds = 1_250_000, EndMicroseconds = 3_900_000 };
        var changed = new List<string>();
        cue.PropertyChanged += (_, args) => changed.Add(args.PropertyName ?? string.Empty);

        Assert.Equal("00:01.250", cue.StartTimeText);
        Assert.Equal("00:03.900", cue.EndTimeText);
        Assert.Equal("2.65s", cue.DurationText);

        cue.StartMicroseconds = 2_000_000;

        Assert.Equal("00:02.000", cue.StartTimeText);
        Assert.Equal("1.90s", cue.DurationText);
        Assert.Contains(nameof(SubtitleCue.StartTimeText), changed);
        Assert.Contains(nameof(SubtitleCue.EndTimeText), changed);
        Assert.Contains(nameof(SubtitleCue.DurationText), changed);
    }
}
