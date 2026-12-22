using System.Collections.ObjectModel;

namespace AIplayer.Subtitle.Editing;

public sealed class EditSubtitleTextCommand(SubtitleDocument document, SubtitleCue cue, string newText) : IUndoableSubtitleCommand
{
    private readonly string _oldText = cue.Text;
    private readonly string? _oldTranslation = cue.TranslatedText;
    private readonly bool _oldWasSourceEdited = cue.WasSourceEdited;
    public string Description => "Edit subtitle text";
    public void Execute()
    {
        if (string.Equals(cue.Text, newText, StringComparison.Ordinal)) return;
        cue.WasSourceEdited = true;
        if (!string.IsNullOrWhiteSpace(cue.TranslatedText)) cue.TranslatedText = null;
        cue.Text = newText;
        document.MarkDirty();
    }
    public void Undo()
    {
        cue.Text = _oldText;
        cue.TranslatedText = _oldTranslation;
        cue.WasSourceEdited = _oldWasSourceEdited;
        document.MarkDirty();
    }
}

public sealed class SetSubtitleTranslationCommand(SubtitleDocument document, SubtitleCue cue, string newTranslation) : IUndoableSubtitleCommand
{
    private readonly string? _oldTranslation = cue.TranslatedText;
    public string Description => "Translate subtitle";
    public void Execute() { cue.TranslatedText = newTranslation; document.MarkDirty(); }
    public void Undo() { cue.TranslatedText = _oldTranslation; document.MarkDirty(); }
}

public sealed class AddSubtitleCommand(SubtitleDocument document, ObservableCollection<SubtitleCue> cues, SubtitleCue cue, int index = -1) : IUndoableSubtitleCommand
{
    private int _actualIndex;
    public string Description => "Add subtitle";
    public void Execute()
    {
        _actualIndex = index < 0 ? cues.Count : Math.Min(index, cues.Count);
        cues.Insert(_actualIndex, cue);
        document.Sort();
        _actualIndex = cues.IndexOf(cue);
        document.MarkDirty();
    }
    public void Undo() { cues.Remove(cue); document.MarkDirty(); }
}

public sealed class DeleteSubtitleCommand(SubtitleDocument document, ObservableCollection<SubtitleCue> cues, IReadOnlyCollection<SubtitleCue> selected) : IUndoableSubtitleCommand
{
    private readonly (int Index, SubtitleCue Cue)[] _items = selected.Select(c => (cues.IndexOf(c), c)).Where(x => x.Item1 >= 0).OrderBy(x => x.Item1).ToArray();
    public string Description => _items.Length == 1 ? "Delete subtitle" : $"Delete {_items.Length} subtitles";
    public void Execute()
    {
        foreach (var item in _items.Reverse()) cues.RemoveAt(item.Index);
        document.MarkDirty();
    }
    public void Undo()
    {
        foreach (var item in _items) cues.Insert(Math.Min(item.Index, cues.Count), item.Cue);
        document.MarkDirty();
    }
}

public sealed class MoveSubtitleCommand(SubtitleDocument document, SubtitleCue cue, long newStartMicroseconds, long newEndMicroseconds) : IUndoableSubtitleCommand
{
    private readonly long _oldStart = cue.StartMicroseconds;
    private readonly long _oldEnd = cue.EndMicroseconds;
    public string Description => "Move subtitle";
    public void Execute() { Set(newStartMicroseconds, newEndMicroseconds); }
    public void Undo() { Set(_oldStart, _oldEnd); }
    private void Set(long start, long end)
    {
        if (start < 0 || end <= start) throw new ArgumentOutOfRangeException(nameof(start));
        cue.StartMicroseconds = start;
        cue.EndMicroseconds = end;
        document.Sort();
        document.MarkDirty();
    }
}

public sealed class BatchShiftCommand(SubtitleDocument document, IReadOnlyCollection<SubtitleCue> cues, long deltaMicroseconds) : IUndoableSubtitleCommand
{
    public string Description => "Shift subtitles";
    public void Execute() => Shift(deltaMicroseconds);
    public void Undo() => Shift(-deltaMicroseconds);
    private void Shift(long delta)
    {
        var updates = new List<(SubtitleCue Cue, long Start, long End)>(cues.Count);
        foreach (var cue in cues)
        {
            long start;
            long end;
            try
            {
                start = checked(cue.StartMicroseconds + delta);
                end = checked(cue.EndMicroseconds + delta);
            }
            catch (OverflowException)
            {
                throw new InvalidOperationException("Shift exceeds the supported subtitle time range.");
            }
            if (start < 0 || end <= start) throw new InvalidOperationException("Shift would move a subtitle before zero.");
            updates.Add((cue, start, end));
        }
        foreach (var update in updates) { update.Cue.StartMicroseconds = update.Start; update.Cue.EndMicroseconds = update.End; }
        document.Sort();
        document.MarkDirty();
    }
}

public sealed class SplitSubtitleCommand : IUndoableSubtitleCommand
{
    private readonly SubtitleDocument _document;
    private readonly ObservableCollection<SubtitleCue> _cues;
    private readonly SubtitleCue _original;
    private readonly long _splitAt;
    private readonly string _oldText;
    private readonly string? _oldTranslation;
    private readonly long _oldEnd;
    private readonly bool _oldWasSourceEdited;
    private readonly string _firstText;
    private readonly string _secondText;
    private SubtitleCue? _second;

    public SplitSubtitleCommand(SubtitleDocument document, ObservableCollection<SubtitleCue> cues, SubtitleCue original, long splitAt, int? textIndex = null)
    {
        if (splitAt <= original.StartMicroseconds || splitAt >= original.EndMicroseconds) throw new ArgumentOutOfRangeException(nameof(splitAt));
        _document = document;
        _cues = cues;
        _original = original;
        _splitAt = splitAt;
        _oldText = original.Text;
        _oldTranslation = original.TranslatedText;
        _oldEnd = original.EndMicroseconds;
        _oldWasSourceEdited = original.WasSourceEdited;
        var index = Math.Clamp(
            textIndex ?? SubtitleTextEditing.FindSplitIndex(original.Text, original.StartMicroseconds, original.EndMicroseconds, splitAt),
            0, original.Text.Length);
        _firstText = original.Text[..index].TrimEnd();
        _secondText = original.Text[index..].TrimStart();
    }

    public string Description => "Split subtitle";
    public void Execute()
    {
        _second ??= new SubtitleCue
        {
            Style = _original.Style,
            Speaker = _original.Speaker,
            Confidence = _original.Confidence,
            Source = _original.Source
        };
        _second.StartMicroseconds = _splitAt;
        _second.EndMicroseconds = _oldEnd;
        _second.Text = _secondText;
        _second.TranslatedText = null;
        _second.WasSourceEdited = true;
        _original.EndMicroseconds = _splitAt;
        _original.Text = _firstText;
        _original.WasSourceEdited = true;
        if (!string.IsNullOrWhiteSpace(_original.TranslatedText)) _original.TranslatedText = null;
        _cues.Insert(_cues.IndexOf(_original) + 1, _second);
        _document.MarkDirty();
    }

    public void Undo()
    {
        if (_second is null) return;
        var index = _cues.IndexOf(_second);
        if (index >= 0) _cues.RemoveAt(index);
        _original.EndMicroseconds = _oldEnd;
        _original.Text = _oldText;
        _original.TranslatedText = _oldTranslation;
        _original.WasSourceEdited = _oldWasSourceEdited;
        _document.MarkDirty();
    }
}

public sealed class MergeSubtitleCommand : IUndoableSubtitleCommand
{
    private readonly SubtitleDocument _document;
    private readonly ObservableCollection<SubtitleCue> _cues;
    private readonly SubtitleCue _first;
    private readonly SubtitleCue[] _others;
    private readonly string _oldText;
    private readonly string? _oldTranslation;
    private readonly long _oldEnd;
    private readonly bool _oldWasSourceEdited;
    private (int Index, SubtitleCue Cue)[] _removed = [];

    public MergeSubtitleCommand(SubtitleDocument document, ObservableCollection<SubtitleCue> cues, SubtitleCue first, SubtitleCue second)
        : this(document, cues, [first, second])
    {
    }

    public MergeSubtitleCommand(SubtitleDocument document, ObservableCollection<SubtitleCue> cues, IReadOnlyList<SubtitleCue> orderedCues)
    {
        if (orderedCues.Count < 2) throw new ArgumentException("At least two subtitles are required to merge.", nameof(orderedCues));
        _document = document;
        _cues = cues;
        _first = orderedCues[0];
        _others = orderedCues.Skip(1).ToArray();
        _oldText = _first.Text;
        _oldTranslation = _first.TranslatedText;
        _oldEnd = _first.EndMicroseconds;
        _oldWasSourceEdited = _first.WasSourceEdited;
    }

    public string Description => "Merge subtitles";
    public void Execute()
    {
        _removed = _others
            .Select(cue => (Index: _cues.IndexOf(cue), Cue: cue))
            .OrderBy(item => item.Index)
            .ToArray();
        if (_cues.IndexOf(_first) < 0 || _removed.Any(item => item.Index < 0))
            throw new InvalidOperationException("Subtitle to merge is not in the track.");
        var mergedText = _first.Text;
        var mergedEnd = _first.EndMicroseconds;
        foreach (var cue in _others)
        {
            mergedText = SubtitleTextEditing.Join(mergedText, cue.Text);
            mergedEnd = Math.Max(mergedEnd, cue.EndMicroseconds);
        }
        _first.EndMicroseconds = Math.Max(_first.StartMicroseconds + 1, mergedEnd);
        _first.Text = mergedText;
        _first.WasSourceEdited = true;
        if (!string.IsNullOrWhiteSpace(_first.TranslatedText)) _first.TranslatedText = null;
        foreach (var item in _removed.Reverse()) _cues.RemoveAt(item.Index);
        _document.MarkDirty();
    }

    public void Undo()
    {
        _first.Text = _oldText;
        _first.TranslatedText = _oldTranslation;
        _first.EndMicroseconds = _oldEnd;
        _first.WasSourceEdited = _oldWasSourceEdited;
        foreach (var item in _removed) _cues.Insert(Math.Min(item.Index, _cues.Count), item.Cue);
        _document.MarkDirty();
    }
}
