using System.Globalization;
using AIplayer.Controls;
using AIplayer.Subtitle.Parsing;
using AIplayer.Subtitle.Writing;
using AIplayer.Timeline;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace AIplayer.Subtitle.Editing;

/// <summary>
/// Owns subtitle editing, selection, undo history, and timeline interaction.
/// The window supplies playback and dialog callbacks, but does not implement editor behavior.
/// </summary>
internal sealed class SubtitleEditorController
{
    private const double RulerHeight = 26;
    private const double CueTop = 32;
    private const double CueBottomGap = 6;
    private const double EdgeGrabWidth = 7;
    private const double MinimumCueWidth = 3;
    private const long MinimumCueDurationMicroseconds = 10_000;
    private const long NudgeStepMicroseconds = 100_000;

    private readonly ListView _subtitleList;
    private readonly Canvas _timelineCanvas;
    private readonly Func<SubtitleDocument> _document;
    private readonly Func<long> _playbackPositionMicroseconds;
    private readonly Action<TimeSpan> _seek;
    private readonly Action<TimeSpan> _scrubSeek;
    private readonly Action _contentChanged;
    private readonly Action<IReadOnlyList<SubtitleCue>, bool> _sourceEdited;
    private readonly Action<string> _setStatus;
    private readonly Func<string, string> _localize;
    private readonly Func<string, object, string, Task<ContentDialogResult>> _showDialog;
    private readonly Func<string, string, Task> _showMessage;
    private readonly Action<long, long> _setCueLoopBounds;
    private readonly Action _clearCueLoop;
    private readonly Action<bool> _syncCueLoopState;
    private readonly Action _startPlaybackIfPaused;
    private readonly Action<double> _timelineZoomChanged;
    private readonly SubtitleCommandHistory _history = new();
    private readonly TimelineTransform _timelineTransform = new();
    private readonly Dictionary<Guid, string> _textBeforeEdit = [];
    private readonly Dictionary<Guid, (long Start, long End)> _timesBeforeEdit = [];
    private readonly HashSet<Guid> _composingCueIds = [];
    private SubtitleCue? _dragCue;
    private (SubtitleCue Cue, long Start, long End)[] _dragGroup = [];
    private TimelineDragMode _dragMode;
    private double _dragStartX;
    private long _dragOldStart;
    private long _dragOldEnd;
    private long _scrubPositionMicroseconds;
    private long? _snapGuideMicroseconds;
    private Rectangle? _timelinePlayhead;
    private Rectangle? _timelinePlayheadHandle;
    private Guid? _playbackLinkedCueId;
    private Guid? _selectionAnchorCueId;
    private bool _collapseSelectionOnRelease;
    private SubtitleCue? _dragReleaseCue;
    private long? _manualSelectionPosition;
    private InputSystemCursorShape _cursorShape = InputSystemCursorShape.Arrow;
    private bool _cueLoopEnabled;
    private bool _suspendSelectionSync;

    public SubtitleEditorController(
        ListView subtitleList,
        Canvas timelineCanvas,
        Func<SubtitleDocument> document,
        Func<long> playbackPositionMicroseconds,
        Action<TimeSpan> seek,
        Action<TimeSpan> scrubSeek,
        Action contentChanged,
        Action<IReadOnlyList<SubtitleCue>, bool> sourceEdited,
        Action<string> setStatus,
        Func<string, string> localize,
        Func<string, object, string, Task<ContentDialogResult>> showDialog,
        Func<string, string, Task> showMessage,
        Action<long, long> setCueLoopBounds,
        Action clearCueLoop,
        Action<bool> syncCueLoopState,
        Action startPlaybackIfPaused,
        Action<double> timelineZoomChanged)
    {
        _subtitleList = subtitleList;
        _timelineCanvas = timelineCanvas;
        _document = document;
        _playbackPositionMicroseconds = playbackPositionMicroseconds;
        _seek = seek;
        _scrubSeek = scrubSeek;
        _contentChanged = contentChanged;
        _sourceEdited = sourceEdited;
        _setStatus = setStatus;
        _localize = localize;
        _showDialog = showDialog;
        _showMessage = showMessage;
        _setCueLoopBounds = setCueLoopBounds;
        _clearCueLoop = clearCueLoop;
        _syncCueLoopState = syncCueLoopState;
        _startPlaybackIfPaused = startPlaybackIfPaused;
        _timelineZoomChanged = timelineZoomChanged;
        _subtitleList.SelectionChanged += OnSubtitleSelectionChanged;
    }

    public bool HasFocus { get; private set; }

    public bool CueLoopEnabled => _cueLoopEnabled;

    public void BindDocument(SubtitleDocument document)
    {
        var track = document.EnsureTrack();
        _suspendSelectionSync = true;
        try
        {
            _subtitleList.ItemsSource = track.Cues;
        }
        finally
        {
            _suspendSelectionSync = false;
        }
        _history.Clear();
        _playbackLinkedCueId = null;
        _manualSelectionPosition = null;
        DisableCueLoop();
        DrawTimeline();
    }

    public void ResetTimeline()
    {
        DisableCueLoop();
        _timelineTransform.Reset();
        DrawTimeline();
    }

    public void Execute(IUndoableSubtitleCommand command)
    {
        _history.Execute(command);
        NotifyContentChanged();
    }

    public void AddCue()
    {
        var document = _document();
        var track = document.EnsureTrack();
        var start = _playbackPositionMicroseconds();
        var cue = new SubtitleCue
        {
            StartMicroseconds = start,
            EndMicroseconds = start + 2_000_000,
            Text = string.Empty,
            Source = SubtitleCueSource.Manual
        };
        _history.Execute(new AddSubtitleCommand(document, track.Cues, cue));
        SelectSingleCue(cue);
        _selectionAnchorCueId = cue.Id;
        NotifyContentChanged();
        FocusCueText(cue);
    }

    public void DeleteSelectedCues()
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null) return;
        var selected = _subtitleList.SelectedItems.Cast<SubtitleCue>().ToArray();
        if (selected.Length == 0) return;
        _history.Execute(new DeleteSubtitleCommand(document, track.Cues, selected));
        NotifyContentChanged();
    }

    public void DeleteAllCues()
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null || track.Cues.Count == 0) return;
        _history.Execute(new DeleteSubtitleCommand(document, track.Cues, track.Cues.ToArray()));
        NotifyContentChanged();
    }

    public void SplitSelectedCue()
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null || PrimarySelectedCue is not { } cue)
        {
            _setStatus(_localize("StatusSelectCueToSplit"));
            return;
        }
        var index = track.Cues.IndexOf(cue);
        if (index < 0) return;
        var playhead = _playbackPositionMicroseconds();
        var split = playhead > cue.StartMicroseconds && playhead < cue.EndMicroseconds
            ? playhead
            : cue.StartMicroseconds + cue.DurationMicroseconds / 2;
        if (split <= cue.StartMicroseconds || split >= cue.EndMicroseconds)
        {
            _setStatus(_localize("StatusSelectCueToSplit"));
            return;
        }
        var hadTranslation = !string.IsNullOrWhiteSpace(cue.TranslatedText);
        _history.Execute(new SplitSubtitleCommand(document, track.Cues, cue, split));
        SelectSingleCue(cue);
        _selectionAnchorCueId = cue.Id;
        NotifyContentChanged();
        _setStatus(_localize("StatusSubtitleSplit"));
        var second = index + 1 < track.Cues.Count ? track.Cues[index + 1] : null;
        _sourceEdited(second is null ? new[] { cue } : new[] { cue, second }, hadTranslation);
    }

    public void MergeSelectedCues()
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null)
        {
            _setStatus(_localize("StatusSelectCuesToMerge"));
            return;
        }
        var selected = _subtitleList.SelectedItems.Cast<SubtitleCue>().Distinct().ToArray();
        if (selected.Length == 0 && _subtitleList.SelectedItem is SubtitleCue current) selected = [current];
        var indices = selected.Select(track.Cues.IndexOf).Where(index => index >= 0).Distinct().OrderBy(index => index).ToArray();
        if (indices.Length == 0)
        {
            _setStatus(_localize("StatusSelectCuesToMerge"));
            return;
        }

        SubtitleCue[] cues;
        if (indices.Length == 1)
        {
            var index = indices[0];
            if (index + 1 >= track.Cues.Count)
            {
                _setStatus(_localize("StatusNoNextCueToMerge"));
                return;
            }
            cues = [track.Cues[index], track.Cues[index + 1]];
        }
        else
        {
            for (var i = 1; i < indices.Length; i++)
            {
                if (indices[i] == indices[i - 1] + 1) continue;
                _setStatus(_localize("StatusSelectConsecutiveCues"));
                return;
            }
            cues = indices.Select(index => track.Cues[index]).ToArray();
        }

        var hadTranslation = cues.Any(cue => !string.IsNullOrWhiteSpace(cue.TranslatedText));
        _history.Execute(new MergeSubtitleCommand(document, track.Cues, cues));
        SelectSingleCue(cues[0]);
        _selectionAnchorCueId = cues[0].Id;
        NotifyContentChanged();
        _setStatus(_localize("StatusSubtitlesMerged"));
        _sourceEdited(new[] { cues[0] }, hadTranslation);
    }

    public void Undo()
    {
        _history.Undo();
        NotifyContentChanged();
    }

    public void Redo()
    {
        _history.Redo();
        NotifyContentChanged();
    }

    public void CueTextGotFocus(object sender)
    {
        HasFocus = true;
        if (sender is not TextBox { DataContext: SubtitleCue cue } box) return;
        _composingCueIds.Remove(cue.Id);
        _textBeforeEdit[cue.Id] = cue.Text;
        SelectCueForFocus(cue);
    }

    public void CueTextLostFocus(object sender)
    {
        HasFocus = false;
        if (sender is TextBox box)
        {
            if (box.DataContext is SubtitleCue cue) _composingCueIds.Remove(cue.Id);
            CommitCueText(box);
        }
    }

    public void CueTextCompositionStarted(object sender)
    {
        if (sender is TextBox { DataContext: SubtitleCue cue }) _composingCueIds.Add(cue.Id);
    }

    public void CueTextCompositionEnded(object sender)
    {
        if (sender is TextBox { DataContext: SubtitleCue cue }) _composingCueIds.Remove(cue.Id);
    }

    public void CueTextPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: SubtitleCue cue } box) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (_textBeforeEdit.Remove(cue.Id, out var before)) box.Text = before;
            FocusCueList();
            return;
        }
        if (e.Key != VirtualKey.Enter || IsKeyDown(VirtualKey.Shift)) return;
        // IME candidate confirmation also uses Enter; leave it to the IME while composing.
        if (_composingCueIds.Contains(cue.Id)) return;
        // Enter confirms the cue and moves straight to the next cue, like a subtitle editor's
        // rapid proofreading flow; Shift+Enter still inserts a line break. PreviewKeyDown runs
        // before the multiline TextBox turns Enter into a newline.
        e.Handled = true;
        CommitCueText(box);
        FocusRelativeCueText(cue, 1);
    }

    public void CueTimeGotFocus(object sender)
    {
        HasFocus = true;
        if (sender is TextBox { DataContext: SubtitleCue cue } box)
        {
            _timesBeforeEdit[cue.Id] = (cue.StartMicroseconds, cue.EndMicroseconds);
            SelectCueForFocus(cue);
        }
    }

    public void CueTimeLostFocus(object sender)
    {
        HasFocus = false;
        if (sender is TextBox box) CommitCueTime(box);
    }

    public void CueTimePreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: SubtitleCue cue } box) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            if (_timesBeforeEdit.Remove(cue.Id, out var before)) RestoreTimeText(box, before);
            FocusCueList();
            return;
        }
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        CommitCueTime(box);
        FocusCueList();
    }

    public void DuplicateSelectedCues()
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null) return;
        var selected = _subtitleList.SelectedItems.Cast<SubtitleCue>().OrderBy(cue => cue.StartMicroseconds).ToArray();
        if (selected.Length == 0) return;
        var copies = selected.Select(cue =>
        {
            var copy = cue.Clone(false);
            copy.StartMicroseconds += 100_000;
            copy.EndMicroseconds += 100_000;
            return copy;
        }).ToArray();
        var commands = copies.Select(copy => (IUndoableSubtitleCommand)new AddSubtitleCommand(document, track.Cues, copy)).ToArray();
        _history.Execute(new CompositeSubtitleCommand("Duplicate subtitles", commands));
        _subtitleList.SelectedItems.Clear();
        foreach (var copy in copies) _subtitleList.SelectedItems.Add(copy);
        NotifyContentChanged();
    }

    public async Task ShiftCuesAsync()
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null || track.Cues.Count == 0) return;
        var input = new NumberBox
        {
            Header = _localize("ShiftSecondsHeader"),
            Value = 0,
            SmallChange = 0.1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            MinWidth = 320
        };
        if (await _showDialog(_localize("ShiftSubtitlesTitle"), input, _localize("ShiftButton")) != ContentDialogResult.Primary) return;
        var selected = _subtitleList.SelectedItems.Cast<SubtitleCue>().ToArray();
        var cues = selected.Length > 0 ? selected : track.Cues.ToArray();
        try
        {
            _history.Execute(new BatchShiftCommand(document, cues, checked((long)Math.Round(input.Value * 1_000_000))));
            NotifyContentChanged();
        }
        catch (Exception exception)
        {
            await _showMessage(_localize("InvalidShiftTitle"), exception.Message);
        }
    }

    public async Task AdjustSynchronizationAsync()
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null || track.Cues.Count == 0)
        {
            await _showMessage(_localize("SubtitleSyncTitle"), _localize("LoadSubtitlesFirst"));
            return;
        }

        var referenceCue = _subtitleList.SelectedItems.Cast<SubtitleCue>().OrderBy(cue => cue.StartMicroseconds).FirstOrDefault();
        var offsetInput = new NumberBox
        {
            Header = _localize("SubtitleSyncOffsetHeader"),
            Value = 0,
            SmallChange = 0.1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
            MinWidth = 320
        };
        var alignButton = new Button
        {
            Content = _localize("SyncToCurrentPositionButton"),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = referenceCue is not null
        };
        alignButton.Click += (_, _) =>
        {
            if (referenceCue is not null)
                offsetInput.Value = (_playbackPositionMicroseconds() - referenceCue.StartMicroseconds) / 1_000_000d;
        };
        var content = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock { Text = _localize("SubtitleSyncOffsetHint"), TextWrapping = TextWrapping.Wrap },
                offsetInput,
                alignButton
            }
        };

        if (await _showDialog(_localize("SubtitleSyncTitle"), content, _localize("ApplySyncButton")) != ContentDialogResult.Primary) return;
        if (!double.IsFinite(offsetInput.Value))
        {
            await _showMessage(_localize("InvalidShiftTitle"), _localize("SubtitleSyncInvalidValue"));
            return;
        }

        try
        {
            var delta = checked((long)Math.Round(offsetInput.Value * 1_000_000d, MidpointRounding.AwayFromZero));
            if (delta == 0) return;
            _history.Execute(new BatchShiftCommand(document, track.Cues.ToArray(), delta));
            NotifyContentChanged();
        }
        catch (Exception exception)
        {
            await _showMessage(_localize("InvalidShiftTitle"), exception.Message);
        }
    }

    public void SelectAll() => _subtitleList.SelectAll();

    public void CopySelectedCues()
    {
        var selected = _subtitleList.SelectedItems.Cast<SubtitleCue>().OrderBy(cue => cue.StartMicroseconds).ToArray();
        if (selected.Length == 0) return;
        var track = new SubtitleTrack();
        foreach (var cue in selected) track.Cues.Add(cue.Clone(false));
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(SrtWriter.Write(track));
        Clipboard.SetContent(package);
    }

    public async Task PasteCuesAsync()
    {
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text)) return;
        try
        {
            var text = await content.GetTextAsync();
            var document = _document();
            var track = document.EnsureTrack();
            SubtitleCue[] cues;
            if (text.Contains("-->", StringComparison.Ordinal))
                cues = SrtParser.Parse(text).ActiveTrack?.Cues.Select(cue => cue.Clone(false)).ToArray() ?? [];
            else
            {
                var start = _playbackPositionMicroseconds();
                cues = text.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                    .Select((line, index) => new SubtitleCue
                    {
                        StartMicroseconds = start + index * 2_000_000,
                        EndMicroseconds = start + (index + 1) * 2_000_000,
                        Text = line,
                        Source = SubtitleCueSource.Manual
                    }).ToArray();
            }
            var commands = cues.Select(cue => (IUndoableSubtitleCommand)new AddSubtitleCommand(document, track.Cues, cue)).ToArray();
            _history.Execute(new CompositeSubtitleCommand("Paste subtitles", commands));
            NotifyContentChanged();
        }
        catch (Exception exception)
        {
            await _showMessage(_localize("PasteErrorTitle"), exception.Message);
        }
    }

    public void SubtitleItemClicked(ItemClickEventArgs args)
    {
        if (args.ClickedItem is SubtitleCue cue)
        {
            SelectCue(cue, seekToCue: true);
            EnsureTimelineShows(cue);
        }
    }

    public void SelectRelativeCue(int delta)
    {
        var cues = _document().ActiveTrack?.Cues;
        if (cues is null || cues.Count == 0) return;
        var index = _subtitleList.SelectedItem is SubtitleCue selected ? cues.IndexOf(selected) : 0;
        index = Math.Clamp(index + delta, 0, cues.Count - 1);
        var cue = cues[index];
        SelectCue(cue, seekToCue: true);
        _subtitleList.ScrollIntoView(cue);
        FocusCueList();
        EnsureTimelineShows(cue);
    }

    /// <summary>Moves keyboard focus into the selected cue's text box for immediate typing.</summary>
    public void FocusSelectedCueText()
    {
        var cues = _document().ActiveTrack?.Cues;
        if (cues is null || cues.Count == 0) return;
        var cue = PrimarySelectedCue ?? _document().FindActiveCue(_playbackPositionMicroseconds()) ?? cues[0];
        SelectCue(cue, seekToCue: false);
        FocusCueText(cue);
    }

    /// <summary>Selects a cue and opens its text for editing (double-click in list or timeline).</summary>
    public void EditCue(SubtitleCue cue)
    {
        SelectCue(cue, seekToCue: true);
        FocusCueText(cue);
    }

    public void FocusCueText(SubtitleCue cue)
    {
        _subtitleList.ScrollIntoView(cue);
        _subtitleList.UpdateLayout();
        if (FindCueTextBox(_subtitleList.ContainerFromItem(cue)) is { } box)
        {
            FocusTextBox(box);
            return;
        }

        // Virtualized rows realize after layout; retry once at low priority.
        _subtitleList.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _subtitleList.UpdateLayout();
            if (FindCueTextBox(_subtitleList.ContainerFromItem(cue)) is { } realized) FocusTextBox(realized);
        });
    }

    public void SetSelectedCueStartToPlayhead() => SetSelectedCueBoundary(toStart: true);

    public void SetSelectedCueEndToPlayhead() => SetSelectedCueBoundary(toStart: false);

    public void NudgeSelectedCuesBackward() => NudgeSelectedCues(-NudgeStepMicroseconds);

    public void NudgeSelectedCuesForward() => NudgeSelectedCues(NudgeStepMicroseconds);

    public void NudgeSelectedCues(long deltaMicroseconds)
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null || track.Cues.Count == 0) return;
        var selected = _subtitleList.SelectedItems.Cast<SubtitleCue>().Where(track.Cues.Contains).Distinct().ToArray();
        if (selected.Length == 0) selected = PrimarySelectedCue is { } current && track.Cues.Contains(current) ? [current] : [];
        if (selected.Length == 0)
        {
            _setStatus(_localize("StatusSelectCueFirst"));
            return;
        }
        try
        {
            _history.Execute(new BatchShiftCommand(document, selected, deltaMicroseconds));
            NotifyContentChanged();
            var milliseconds = deltaMicroseconds / 1_000;
            _setStatus(string.Format(
                CultureInfo.CurrentCulture,
                _localize("StatusCuesNudged"),
                milliseconds.ToString("+0;-0;0", CultureInfo.InvariantCulture)));
        }
        catch (InvalidOperationException)
        {
            _setStatus(_localize("StatusCuesNudgeBlocked"));
        }
        catch (Exception exception)
        {
            _setStatus(exception.Message);
        }
    }

    public void ToggleCueLoop()
    {
        if (_cueLoopEnabled)
        {
            DisableCueLoop();
            _setStatus(_localize("StatusCueLoopOff"));
            return;
        }
        if (PrimarySelectedCue is not { } cue)
        {
            _setStatus(_localize("StatusSelectCueForLoop"));
            _syncCueLoopState(false);
            return;
        }
        _cueLoopEnabled = true;
        ApplyCueLoopBounds();
        _syncCueLoopState(true);
        _seek(TimeSpan.FromTicks(cue.StartMicroseconds * 10));
        _startPlaybackIfPaused();
        _setStatus(_localize("StatusCueLoopOn"));
    }

    public void DisableCueLoop()
    {
        if (!_cueLoopEnabled)
        {
            _syncCueLoopState(false);
            return;
        }
        _cueLoopEnabled = false;
        _clearCueLoop();
        _syncCueLoopState(false);
    }

    public void ZoomTimeline(double factor)
    {
        var width = _timelineCanvas.ActualWidth;
        if (width <= 0) return;
        _timelineTransform.ZoomAt(factor, width / 2);
        DrawTimeline();
    }

    /// <summary>Applies the timeline zoom slider position (0..1, logarithmic pixels-per-second scale).</summary>
    public void SetTimelineZoomFraction(double fraction)
    {
        var width = _timelineCanvas.ActualWidth;
        if (width <= 0) return;
        _timelineTransform.SetPixelsPerSecond(TimelineTransform.ZoomFractionToPixelsPerSecond(fraction), width / 2);
        DrawTimeline();
    }

    /// <summary>Selects the cue under the pointer for a context menu without clearing an existing multi-selection.</summary>
    public bool TrySelectTimelineCueAt(double x, double y)
    {
        if (HitCue(x, y) is not { } hit) return false;
        if (!_subtitleList.SelectedItems.Contains(hit.Cue))
        {
            SelectSingleCue(hit.Cue);
            _selectionAnchorCueId = hit.Cue.Id;
        }
        _dragMode = TimelineDragMode.None;
        _dragCue = null;
        _dragGroup = [];
        FocusCueList();
        return true;
    }

    public void FitTimeline()
    {
        var width = _timelineCanvas.ActualWidth;
        if (width <= 0) return;
        long end = 0;
        if (_document().ActiveTrack?.Cues is { Count: > 0 } cues) end = cues.Max(cue => cue.EndMicroseconds);
        if (end <= 0) end = Math.Max(60_000_000, _playbackPositionMicroseconds());
        _timelineTransform.FitToRange(0, end, width);
        DrawTimeline();
    }

    public void TimelinePointerPressed(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(_timelineCanvas);
        if (!point.Properties.IsLeftButtonPressed) return;
        if (FindCueElement(args.OriginalSource as DependencyObject, _timelineCanvas) is { Tag: SubtitleCue cue } block)
        {
            var ctrl = IsKeyDown(VirtualKey.Control);
            var shift = IsKeyDown(VirtualKey.Shift);
            var local = args.GetCurrentPoint(block).Position.X;
            var edge = Math.Min(EdgeGrabWidth, Math.Max(3, block.ActualWidth / 3));
            var onEdge = local <= edge || local >= block.ActualWidth - edge;
            _collapseSelectionOnRelease = false;
            _dragReleaseCue = null;
            // Set the drag mode before changing selection so the selection handler does not
            // recenter the viewport under the pointer mid-press.
            _dragMode = TimelineDragMode.Move;
            if (ctrl)
            {
                ToggleCueSelection(cue);
                _selectionAnchorCueId = cue.Id;
                if (!_subtitleList.SelectedItems.Contains(cue))
                {
                    _dragMode = TimelineDragMode.None;
                    FocusCueList();
                    args.Handled = true;
                    return;
                }
            }
            else if (shift)
            {
                var anchor = _selectionAnchorCueId is { } anchorId
                    ? _document().ActiveTrack?.Cues.FirstOrDefault(item => item.Id == anchorId)
                    : null;
                SelectCueRange(anchor ?? PrimarySelectedCue ?? cue, cue);
                if (anchor is null) _selectionAnchorCueId = cue.Id;
            }
            else
            {
                // Pressing an already-selected cue inside a multi-selection keeps the group
                // so the whole selection can be dragged together; a plain click without any
                // movement collapses back to that single cue on release.
                var keepGroup = _subtitleList.SelectedItems.Count > 1 && _subtitleList.SelectedItems.Contains(cue);
                if (keepGroup && !onEdge)
                {
                    _collapseSelectionOnRelease = true;
                    _dragReleaseCue = cue;
                    _dragMode = TimelineDragMode.Move;
                }
                else
                {
                    SelectSingleCue(cue);
                    _selectionAnchorCueId = cue.Id;
                    _dragMode = onEdge ? (local <= edge ? TimelineDragMode.ResizeStart : TimelineDragMode.ResizeEnd) : TimelineDragMode.Move;
                }
            }
            BeginCueDrag(cue, point.Position.X);
            _subtitleList.ScrollIntoView(cue);
            FocusCueList();
            _timelineCanvas.CapturePointer(args.Pointer);
            SetPointerCursor(_dragMode == TimelineDragMode.Move ? InputSystemCursorShape.Hand : InputSystemCursorShape.SizeWestEast);
            args.Handled = true;
            return;
        }

        // Empty track or ruler: drag the playhead and preview positions while scrubbing.
        var scrubPosition = Math.Max(0, _timelineTransform.XToTime(point.Position.X));
        _dragCue = null;
        _dragMode = TimelineDragMode.Scrub;
        _scrubPositionMicroseconds = scrubPosition;
        FocusCueList();
        _timelineCanvas.CapturePointer(args.Pointer);
        _scrubSeek(TimeSpan.FromTicks(scrubPosition * 10));
        UpdateTimelinePlayhead(scrubPosition);
        SetPointerCursor(InputSystemCursorShape.Hand);
        args.Handled = true;
    }

    public void TimelinePointerMoved(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(_timelineCanvas);
        if (_dragMode == TimelineDragMode.Scrub)
        {
            if (!point.Properties.IsLeftButtonPressed) return;
            var position = Math.Max(0, _timelineTransform.XToTime(point.Position.X));
            _scrubPositionMicroseconds = position;
            _scrubSeek(TimeSpan.FromTicks(position * 10));
            UpdateTimelinePlayhead(position);
            args.Handled = true;
            return;
        }
        if (_dragCue is not null && point.Properties.IsLeftButtonPressed)
        {
            var currentX = point.Position.X;
            var delta = _timelineTransform.XToTime(currentX) - _timelineTransform.XToTime(_dragStartX);
            var trackCues = _document().ActiveTrack?.Cues;
            (SubtitleCue Cue, long Start, long End)[] group = _dragGroup.Length > 0
                ? _dragGroup
                : [(_dragCue, _dragOldStart, _dragOldEnd)];
            var draggedCues = group.Select(item => item.Cue).ToHashSet();
            var candidates = (trackCues is null ? Enumerable.Empty<long>() : trackCues.Where(cue => !draggedCues.Contains(cue)).SelectMany(cue => new[] { cue.StartMicroseconds, cue.EndMicroseconds }))
                .Append(_playbackPositionMicroseconds());
            var tolerance = Math.Max(1L, _timelineTransform.XToTime(EdgeGrabWidth) - _timelineTransform.XToTime(0));
            _snapGuideMicroseconds = null;
            switch (_dragMode)
            {
                case TimelineDragMode.Move:
                    var minStart = group.Min(item => item.Start);
                    var rawStart = Math.Max(minStart, _dragOldStart + delta);
                    var snappedStart = SnapWithGuide(rawStart, candidates, tolerance);
                    var appliedDelta = Math.Max(-minStart, snappedStart - _dragOldStart);
                    if (appliedDelta != snappedStart - _dragOldStart) _snapGuideMicroseconds = null;
                    foreach (var item in group)
                    {
                        item.Cue.StartMicroseconds = item.Start + appliedDelta;
                        item.Cue.EndMicroseconds = item.End + appliedDelta;
                    }
                    break;
                case TimelineDragMode.ResizeStart:
                    var maxStart = _dragCue.EndMicroseconds - MinimumCueDurationMicroseconds;
                    var snappedStartBound = SnapWithGuide(Math.Clamp(_dragOldStart + delta, 0, maxStart), candidates, tolerance);
                    _dragCue.StartMicroseconds = Math.Clamp(snappedStartBound, 0, maxStart);
                    break;
                case TimelineDragMode.ResizeEnd:
                    var minEnd = _dragCue.StartMicroseconds + MinimumCueDurationMicroseconds;
                    var snappedEnd = SnapWithGuide(Math.Max(minEnd, _dragOldEnd + delta), candidates, tolerance);
                    _dragCue.EndMicroseconds = Math.Max(minEnd, snappedEnd);
                    break;
            }
            DrawTimeline();
            args.Handled = true;
            return;
        }
        UpdateHoverCursor(point.Position.X, point.Position.Y);
    }

    public void TimelinePointerReleased(PointerRoutedEventArgs args)
    {
        if (_dragMode == TimelineDragMode.Scrub)
        {
            _timelineCanvas.ReleasePointerCapture(args.Pointer);
            _dragMode = TimelineDragMode.None;
            _seek(TimeSpan.FromTicks(_scrubPositionMicroseconds * 10));
            args.Handled = true;
            return;
        }
        if (_dragCue is null) return;
        _timelineCanvas.ReleasePointerCapture(args.Pointer);
        (SubtitleCue Cue, long Start, long End)[] group = _dragGroup.Length > 0
            ? _dragGroup
            : [(_dragCue, _dragOldStart, _dragOldEnd)];
        var moved = new List<(SubtitleCue Cue, long OldStart, long OldEnd, long NewStart, long NewEnd)>(group.Length);
        foreach (var item in group)
            moved.Add((item.Cue, item.Start, item.End, item.Cue.StartMicroseconds, item.Cue.EndMicroseconds));
        foreach (var item in moved)
        {
            item.Cue.StartMicroseconds = item.OldStart;
            item.Cue.EndMicroseconds = item.OldEnd;
        }
        _dragCue = null;
        _dragGroup = [];
        _dragMode = TimelineDragMode.None;
        _snapGuideMicroseconds = null;
        var collapseCue = _collapseSelectionOnRelease ? _dragReleaseCue : null;
        _collapseSelectionOnRelease = false;
        _dragReleaseCue = null;
        var commands = moved
            .Where(item => item.NewStart != item.OldStart || item.NewEnd != item.OldEnd)
            .Select(item => (IUndoableSubtitleCommand)new MoveSubtitleCommand(_document(), item.Cue, item.NewStart, item.NewEnd))
            .ToList();
        if (commands.Count > 0)
        {
            try
            {
                if (commands.Count == 1) _history.Execute(commands[0]);
                else _history.Execute(new CompositeSubtitleCommand("Move subtitles", commands));
            }
            catch (InvalidOperationException exception)
            {
                _setStatus(exception.Message);
            }
            catch (ArgumentOutOfRangeException exception)
            {
                _setStatus(exception.Message);
            }
        }
        if (collapseCue is not null && commands.Count == 0) SelectSingleCue(collapseCue);
        NotifyContentChanged();
        args.Handled = true;
    }

    private void BeginCueDrag(SubtitleCue grabbed, double pointerX)
    {
        _dragCue = grabbed;
        _dragStartX = pointerX;
        _dragOldStart = grabbed.StartMicroseconds;
        _dragOldEnd = grabbed.EndMicroseconds;
        _snapGuideMicroseconds = null;
        var trackCues = _document().ActiveTrack?.Cues;
        if (_dragMode == TimelineDragMode.Move && trackCues is not null)
        {
            _dragGroup = _subtitleList.SelectedItems.OfType<SubtitleCue>().Where(trackCues.Contains).Distinct()
                .Select(cue => (Cue: cue, Start: cue.StartMicroseconds, End: cue.EndMicroseconds)).ToArray();
        }
        if (_dragGroup.Length == 0) _dragGroup = [(grabbed, grabbed.StartMicroseconds, grabbed.EndMicroseconds)];
    }

    public void TimelinePointerExited(PointerRoutedEventArgs args)
    {
        if (_dragMode != TimelineDragMode.None) return;
        SetPointerCursor(InputSystemCursorShape.Arrow);
    }

    public void TimelineDoubleTapped(DoubleTappedRoutedEventArgs args)
    {
        var point = args.GetPosition(_timelineCanvas);
        if (HitCue(point.X, point.Y) is not { } hit) return;
        args.Handled = true;
        EditCue(hit.Cue);
    }

    public void TimelinePointerWheelChanged(PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(_timelineCanvas);
        var delta = point.Properties.MouseWheelDelta;
        var ctrl = IsKeyDown(VirtualKey.Control);
        if (ctrl) _timelineTransform.ZoomAt(delta > 0 ? 1.25 : 0.8, point.Position.X);
        else
        {
            var visible = _timelineTransform.VisibleRange(_timelineCanvas.ActualWidth);
            var shift = (visible.End - visible.Start) / 8;
            _timelineTransform.PanTo(_timelineTransform.ViewStartMicroseconds + (delta > 0 ? -shift : shift));
        }
        DrawTimeline();
        args.Handled = true;
    }

    public void DrawTimeline(long? positionMicroseconds = null)
    {
        _timelineCanvas.Children.Clear();
        _timelinePlayhead = null;
        _timelinePlayheadHandle = null;
        _timelineZoomChanged(_timelineTransform.PixelsPerSecond);
        var canvasWidth = Math.Max(0, _timelineCanvas.ActualWidth);
        var canvasHeight = Math.Max(0, _timelineCanvas.ActualHeight);
        if (canvasWidth <= 0 || canvasHeight <= 0) return;

        _timelineCanvas.Children.Add(new Rectangle
        {
            Width = canvasWidth,
            Height = RulerHeight,
            Fill = ThemeBrush("TimelineRulerBrush", Color(255, 237, 240, 246), Color(255, 18, 23, 34)),
            IsHitTestVisible = false
        });

        var visibleRange = _timelineTransform.VisibleRange(canvasWidth);
        var tickInterval = ChooseTickInterval(visibleRange.End - visibleRange.Start, canvasWidth);
        var firstTick = (long)Math.Ceiling(visibleRange.Start / (double)tickInterval) * tickInterval;
        for (var tick = firstTick; tick <= visibleRange.End; tick += tickInterval)
        {
            var x = _timelineTransform.TimeToX(tick);
            _timelineCanvas.Children.Add(new Line
            {
                X1 = x,
                X2 = x,
                Y1 = RulerHeight,
                Y2 = canvasHeight,
                Stroke = ThemeBrush("TimelineGridLineBrush", Color(20, 0, 0, 0), Color(22, 255, 255, 255)),
                StrokeThickness = 1,
                IsHitTestVisible = false
            });

            var label = new TextBlock
            {
                Text = FormatTimelineTick(tick),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                Foreground = ThemeBrush("TextFillColorSecondaryBrush", Color(153, 0, 0, 0), Color(166, 255, 255, 255)),
                IsHitTestVisible = false
            };
            Canvas.SetLeft(label, x + 6);
            Canvas.SetTop(label, 5);
            _timelineCanvas.Children.Add(label);
        }

        _timelineCanvas.Children.Add(new Line
        {
            X1 = 0,
            X2 = canvasWidth,
            Y1 = RulerHeight,
            Y2 = RulerHeight,
            Stroke = ThemeBrush("TimelineGridLineBrush", Color(20, 0, 0, 0), Color(22, 255, 255, 255)),
            StrokeThickness = 1,
            IsHitTestVisible = false
        });

        if (_document().ActiveTrack?.Cues is { } cues)
        {
            var cueHeight = Math.Max(20, canvasHeight - CueTop - CueBottomGap);
            var maxLines = Math.Clamp((int)((cueHeight - 8) / 15), 1, 3);
            foreach (var cue in cues)
            {
                var left = _timelineTransform.TimeToX(cue.StartMicroseconds);
                var right = _timelineTransform.TimeToX(cue.EndMicroseconds);
                if (right < 0) continue;
                if (left > canvasWidth) break;
                var width = Math.Max(MinimumCueWidth, right - left);
                var selected = _subtitleList.SelectedItems.Contains(cue);
                var content = new Grid { IsHitTestVisible = false };
                if (width >= 28)
                {
                    content.Children.Add(new TextBlock
                    {
                        Text = cue.GetDisplayText(SubtitleDisplayMode.OriginalAndTranslation),
                        TextWrapping = TextWrapping.Wrap,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = maxLines,
                        Margin = new Thickness(8, 4, 8, 4),
                        FontSize = 12,
                        LineHeight = 15,
                        Foreground = ThemeBrush("TextFillColorPrimaryBrush", Color(228, 0, 0, 0), Color(255, 255, 255, 255)),
                        IsHitTestVisible = false
                    });
                }
                if (selected)
                {
                    content.Children.Add(new Border
                    {
                        Width = 4,
                        Height = 18,
                        Margin = new Thickness(3, 0, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = ThemeBrush("BrandAccentBrush", Color(255, 84, 98, 240), Color(255, 124, 134, 255)),
                        CornerRadius = new CornerRadius(2),
                        IsHitTestVisible = false
                    });
                    content.Children.Add(new Border
                    {
                        Width = 4,
                        Height = 18,
                        Margin = new Thickness(0, 0, 3, 0),
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center,
                        Background = ThemeBrush("BrandAccentBrush", Color(255, 84, 98, 240), Color(255, 124, 134, 255)),
                        CornerRadius = new CornerRadius(2),
                        IsHitTestVisible = false
                    });
                }
                var border = new Border
                {
                    Width = width,
                    Height = cueHeight,
                    Background = selected
                        ? ThemeBrush("TimelineCueSelectedFillBrush", Color(255, 191, 203, 255), Color(255, 53, 80, 180))
                        : ThemeBrush("TimelineCueFillBrush", Color(255, 220, 228, 255), Color(255, 37, 52, 92)),
                    BorderBrush = ThemeBrush("TimelineCueBorderBrush", Color(255, 79, 95, 232), Color(255, 142, 154, 255)),
                    BorderThickness = new Thickness(selected ? 2 : 1),
                    CornerRadius = new CornerRadius(6),
                    Child = content,
                    Tag = cue
                };
                Canvas.SetLeft(border, left);
                Canvas.SetTop(border, CueTop);
                _timelineCanvas.Children.Add(border);
            }
        }

        if (_snapGuideMicroseconds is { } snap && _dragCue is not null)
        {
            var snapX = _timelineTransform.TimeToX(snap);
            _timelineCanvas.Children.Add(new Line
            {
                X1 = snapX,
                X2 = snapX,
                Y1 = RulerHeight,
                Y2 = canvasHeight,
                Stroke = ThemeBrush("BrandAccentBrush", Color(255, 84, 98, 240), Color(255, 124, 134, 255)),
                StrokeThickness = 1.5,
                Opacity = 0.9,
                IsHitTestVisible = false
            });
        }

        _timelinePlayhead = new Rectangle
        {
            Width = 2,
            Height = canvasHeight,
            Fill = ThemeBrush("TimelinePlayheadBrush", Color(255, 244, 63, 94), Color(255, 255, 90, 115)),
            IsHitTestVisible = false
        };
        Canvas.SetTop(_timelinePlayhead, 0);
        _timelineCanvas.Children.Add(_timelinePlayhead);
        _timelinePlayheadHandle = new Rectangle
        {
            Width = 10,
            Height = 9,
            RadiusX = 2,
            RadiusY = 2,
            Fill = ThemeBrush("TimelinePlayheadBrush", Color(255, 244, 63, 94), Color(255, 255, 90, 115)),
            IsHitTestVisible = false
        };
        Canvas.SetTop(_timelinePlayheadHandle, 0);
        _timelineCanvas.Children.Add(_timelinePlayheadHandle);
        UpdateTimelinePlayhead(positionMicroseconds ?? _playbackPositionMicroseconds());
    }

    public void UpdatePlaybackPosition(long positionMicroseconds)
    {
        if (_dragMode == TimelineDragMode.Scrub) return;
        var viewportChanged = _timelineCanvas.ActualWidth > 0 &&
            _timelineTransform.EnsureVisible(positionMicroseconds, _timelineCanvas.ActualWidth);
        var cue = _document().FindActiveCue(positionMicroseconds);
        var cueChanged = false;
        var positionChanged = _manualSelectionPosition is { } pinned && pinned != positionMicroseconds;
        if (positionChanged) _manualSelectionPosition = null;
        if (!HasFocus && !_cueLoopEnabled && _manualSelectionPosition != positionMicroseconds)
        {
            cueChanged = cue?.Id != _playbackLinkedCueId;
            _playbackLinkedCueId = cue?.Id;
            if (cue is not null)
            {
                if (!_subtitleList.SelectedItems.Contains(cue))
                {
                    _suspendSelectionSync = true;
                    try
                    {
                        SelectSingleCue(cue);
                    }
                    finally
                    {
                        _suspendSelectionSync = false;
                    }
                }
                if (cueChanged) CenterPlaybackCue(cue);
            }
        }
        if (viewportChanged || cueChanged) DrawTimeline(positionMicroseconds);
        else UpdateTimelinePlayhead(positionMicroseconds);
    }

    private SubtitleCue? PrimarySelectedCue
    {
        get
        {
            if (_subtitleList.SelectedItem is SubtitleCue primary && _subtitleList.SelectedItems.Contains(primary)) return primary;
            return _subtitleList.SelectedItems.OfType<SubtitleCue>().FirstOrDefault();
        }
    }

    private void SelectSingleCue(SubtitleCue cue)
    {
        // Pin the manual choice to the current playback position so a paused playhead does not
        // immediately re-select whichever cue happens to sit under it.
        _manualSelectionPosition = _playbackPositionMicroseconds();
        if (_subtitleList.SelectedItems.Count == 1 && _subtitleList.SelectedItems.Contains(cue)) return;
        _subtitleList.SelectedItems.Clear();
        _subtitleList.SelectedItems.Add(cue);
    }

    private void ToggleCueSelection(SubtitleCue cue)
    {
        if (_subtitleList.SelectedItems.Contains(cue))
        {
            if (_subtitleList.SelectedItems.Count > 1) _subtitleList.SelectedItems.Remove(cue);
        }
        else
        {
            _subtitleList.SelectedItems.Add(cue);
        }
    }

    private void SelectCueRange(SubtitleCue from, SubtitleCue to)
    {
        var cues = _document().ActiveTrack?.Cues;
        if (cues is null) return;
        var start = cues.IndexOf(from);
        var end = cues.IndexOf(to);
        if (start < 0 || end < 0)
        {
            SelectSingleCue(to);
            return;
        }
        if (start > end) (start, end) = (end, start);
        _subtitleList.SelectedItems.Clear();
        for (var index = start; index <= end; index++) _subtitleList.SelectedItems.Add(cues[index]);
    }

    private void OnSubtitleSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suspendSelectionSync) return;
        if (_cueLoopEnabled)
        {
            if (PrimarySelectedCue is { } loopCue) ApplyCueLoopBounds(loopCue);
            else DisableCueLoop();
        }
        if (_dragMode == TimelineDragMode.None && _timelineCanvas.ActualWidth > 0 && PrimarySelectedCue is { } selected)
            _timelineTransform.EnsureRangeVisible(selected.StartMicroseconds, selected.EndMicroseconds, _timelineCanvas.ActualWidth);
        DrawTimeline();
    }

    private void FocusCueList()
    {
        if (_subtitleList.Focus(FocusState.Programmatic)) return;
        // Some templates route keyboard focus to the selected row rather than the list itself.
        if (PrimarySelectedCue is { } cue && _subtitleList.ContainerFromItem(cue) is Control container)
            container.Focus(FocusState.Programmatic);
    }

    private void SelectCueForFocus(SubtitleCue cue)
    {
        if (!_subtitleList.SelectedItems.Contains(cue)) SelectSingleCue(cue);
        _selectionAnchorCueId = cue.Id;
        var position = _playbackPositionMicroseconds();
        if (position < cue.StartMicroseconds || position >= cue.EndMicroseconds)
            _seek(TimeSpan.FromTicks(cue.StartMicroseconds * 10));
    }

    private void SelectCue(SubtitleCue cue, bool seekToCue)
    {
        SelectSingleCue(cue);
        _selectionAnchorCueId = cue.Id;
        if (!seekToCue) return;
        var position = _playbackPositionMicroseconds();
        if (position < cue.StartMicroseconds || position >= cue.EndMicroseconds)
            _seek(TimeSpan.FromTicks(cue.StartMicroseconds * 10));
    }

    private void EnsureTimelineShows(SubtitleCue cue)
    {
        var width = _timelineCanvas.ActualWidth;
        if (width <= 0) return;
        if (_timelineTransform.EnsureRangeVisible(cue.StartMicroseconds, cue.EndMicroseconds, width)) DrawTimeline();
    }

    private void FocusRelativeCueText(SubtitleCue cue, int delta)
    {
        var cues = _document().ActiveTrack?.Cues;
        if (cues is null) return;
        var index = cues.IndexOf(cue);
        var nextIndex = index + delta;
        if (index < 0 || nextIndex < 0 || nextIndex >= cues.Count)
        {
            FocusCueList();
            return;
        }
        var next = cues[nextIndex];
        SelectCue(next, seekToCue: true);
        FocusCueText(next);
    }

    private void CommitCueText(TextBox box)
    {
        if (box.DataContext is not SubtitleCue cue || !_textBeforeEdit.Remove(cue.Id, out var before) || before == box.Text) return;
        var after = box.Text;
        var hadTranslation = !string.IsNullOrWhiteSpace(cue.TranslatedText);
        cue.Text = before;
        _history.Execute(new EditSubtitleTextCommand(_document(), cue, after));
        NotifyContentChanged();
        _sourceEdited(new[] { cue }, hadTranslation);
    }

    private void CommitCueTime(TextBox box)
    {
        if (box.DataContext is not SubtitleCue cue || !_timesBeforeEdit.Remove(cue.Id, out var before)) return;
        if (!SubtitleTime.TryParseFlexible(box.Text, out var value))
        {
            RestoreTimeText(box, before);
            _setStatus(_localize("StatusInvalidSubtitleTime"));
            return;
        }

        var start = before.Start;
        var end = before.End;
        try
        {
            switch (box.Tag?.ToString())
            {
                case "Start": start = value; break;
                case "End": end = value; break;
                default: end = checked(start + value); break;
            }
        }
        catch (OverflowException)
        {
            RestoreTimeText(box, before);
            _setStatus(_localize("StatusInvalidSubtitleTime"));
            return;
        }
        if (start < 0 || end <= start)
        {
            RestoreTimeText(box, before);
            _setStatus(_localize("StatusInvalidSubtitleTime"));
            return;
        }
        if (start == before.Start && end == before.End)
        {
            RestoreTimeText(box, before);
            return;
        }

        try
        {
            _history.Execute(new MoveSubtitleCommand(_document(), cue, start, end));
            NotifyContentChanged();
        }
        catch (Exception exception)
        {
            RestoreTimeText(box, before);
            _setStatus(exception.Message);
        }
    }

    private void SetSelectedCueBoundary(bool toStart)
    {
        var document = _document();
        var track = document.ActiveTrack;
        if (track is null || PrimarySelectedCue is not { } cue || !track.Cues.Contains(cue))
        {
            _setStatus(_localize("StatusSelectCueFirst"));
            return;
        }
        var position = _playbackPositionMicroseconds();
        long start;
        long end;
        if (toStart)
        {
            if (position >= cue.EndMicroseconds)
            {
                _setStatus(_localize("StatusPlayheadBeforeCueEnd"));
                return;
            }
            start = position;
            end = cue.EndMicroseconds;
        }
        else
        {
            if (position <= cue.StartMicroseconds)
            {
                _setStatus(_localize("StatusPlayheadAfterCueStart"));
                return;
            }
            start = cue.StartMicroseconds;
            end = position;
        }
        if (start == cue.StartMicroseconds && end == cue.EndMicroseconds) return;
        try
        {
            _history.Execute(new MoveSubtitleCommand(document, cue, start, end));
            NotifyContentChanged();
            _setStatus(_localize(toStart ? "StatusCueStartSet" : "StatusCueEndSet"));
        }
        catch (Exception exception)
        {
            _setStatus(exception.Message);
        }
    }

    private void ApplyCueLoopBounds() => ApplyCueLoopBounds(PrimarySelectedCue);

    private void ApplyCueLoopBounds(SubtitleCue? cue)
    {
        if (!_cueLoopEnabled || cue is null || cue.EndMicroseconds <= cue.StartMicroseconds) return;
        _setCueLoopBounds(cue.StartMicroseconds, cue.EndMicroseconds);
    }

    private long SnapWithGuide(long raw, IEnumerable<long> candidates, long tolerance)
    {
        var snapped = TimelineSnapper.Snap(raw, candidates, tolerance);
        _snapGuideMicroseconds = snapped != raw ? snapped : null;
        return snapped;
    }

    private (SubtitleCue Cue, double LocalX, double Width)? HitCue(double x, double y)
    {
        if (y < CueTop) return null;
        for (var i = _timelineCanvas.Children.Count - 1; i >= 0; i--)
        {
            if (_timelineCanvas.Children[i] is not FrameworkElement { Tag: SubtitleCue cue } element) continue;
            var left = Canvas.GetLeft(element);
            if (x >= left && x <= left + element.ActualWidth) return (cue, x - left, element.ActualWidth);
        }
        return null;
    }

    private void UpdateHoverCursor(double x, double y)
    {
        if (HitCue(x, y) is { } hit)
        {
            var edge = Math.Min(EdgeGrabWidth, Math.Max(3, hit.Width / 3));
            SetPointerCursor(hit.LocalX <= edge || hit.LocalX >= hit.Width - edge
                ? InputSystemCursorShape.SizeWestEast
                : InputSystemCursorShape.Hand);
        }
        else
        {
            SetPointerCursor(InputSystemCursorShape.Arrow);
        }
    }

    private void SetPointerCursor(InputSystemCursorShape shape)
    {
        if (_cursorShape == shape) return;
        _cursorShape = shape;
        if (_timelineCanvas is TimelineCanvasControl control) control.SetPointerCursor(shape);
    }

    private void UpdateTimelinePlayhead(long positionMicroseconds)
    {
        if (_timelinePlayhead is null) return;
        var playheadX = _timelineTransform.TimeToX(positionMicroseconds);
        var visible = playheadX >= 0 && playheadX <= _timelineCanvas.ActualWidth;
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        _timelinePlayhead.Height = _timelineCanvas.ActualHeight;
        _timelinePlayhead.Visibility = visibility;
        if (_timelinePlayheadHandle is not null)
        {
            _timelinePlayheadHandle.Visibility = visibility;
            if (visible) Canvas.SetLeft(_timelinePlayheadHandle, Math.Clamp(playheadX - _timelinePlayheadHandle.Width / 2, 0, Math.Max(0, _timelineCanvas.ActualWidth - _timelinePlayheadHandle.Width)));
        }
        if (visible) Canvas.SetLeft(_timelinePlayhead, playheadX);
    }

    private void CenterPlaybackCue(SubtitleCue cue)
    {
        if (_subtitleList.ContainerFromItem(cue) is FrameworkElement container)
        {
            CenterContainer(container);
            return;
        }

        // Realize virtualized items before requesting an aligned scroll.
        _subtitleList.ScrollIntoView(cue);
        _subtitleList.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (HasFocus || _playbackLinkedCueId != cue.Id) return;
            _subtitleList.UpdateLayout();
            if (_subtitleList.ContainerFromItem(cue) is FrameworkElement realizedContainer)
                CenterContainer(realizedContainer);
        });
    }

    private static void CenterContainer(FrameworkElement container) =>
        container.StartBringIntoView(new BringIntoViewOptions
        {
            VerticalAlignmentRatio = 0.5,
            AnimationDesired = false
        });

    private static TextBox? FindCueTextBox(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is TextBox box && (box.Name == "CueTextBox" || string.Equals(box.Tag?.ToString(), "Text", StringComparison.Ordinal))) return box;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindCueTextBox(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    private static void FocusTextBox(TextBox box)
    {
        box.Focus(FocusState.Programmatic);
        box.SelectionStart = box.Text.Length;
    }

    private static FrameworkElement? FindCueElement(DependencyObject? source, Canvas canvas)
    {
        var element = source;
        while (element is not null && element != canvas)
        {
            if (element is FrameworkElement { Tag: SubtitleCue } cueElement) return cueElement;
            element = VisualTreeHelper.GetParent(element);
        }
        return null;
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void NotifyContentChanged()
    {
        if (_cueLoopEnabled) ApplyCueLoopBounds();
        DrawTimeline();
        _contentChanged();
    }

    private static void RestoreTimeText(TextBox box, (long Start, long End) before) =>
        box.Text = box.Tag?.ToString() switch
        {
            "Start" => SubtitleTime.FormatCompact(before.Start),
            "End" => SubtitleTime.FormatCompact(before.End),
            _ => SubtitleTime.FormatCompact(before.End - before.Start)
        };

    private static long ChooseTickInterval(long visibleMicroseconds, double width)
    {
        var targetTicks = Math.Max(2, width / 120d);
        var ideal = Math.Max(1, visibleMicroseconds / targetTicks);
        long[] intervals = [100_000, 250_000, 500_000, 1_000_000, 2_000_000, 5_000_000, 10_000_000, 30_000_000, 60_000_000, 300_000_000, 600_000_000, 1_800_000_000, 3_600_000_000];
        return intervals.FirstOrDefault(interval => interval >= ideal, intervals[^1]);
    }

    private static string FormatTimelineTick(long microseconds)
    {
        var time = TimeSpan.FromTicks(microseconds * 10);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds / 100}";
    }

    private Brush ThemeBrush(string resourceKey, Windows.UI.Color lightFallback, Windows.UI.Color darkFallback)
    {
        var isLight = _timelineCanvas.ActualTheme == ElementTheme.Light;
        var themeKey = isLight ? "Light" : "Default";
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue(themeKey, out var themeResources) &&
            themeResources is ResourceDictionary dictionary &&
            dictionary.TryGetValue(resourceKey, out var value) && value is Brush brush)
            return brush;
        return new SolidColorBrush(isLight ? lightFallback : darkFallback);
    }

    private static Windows.UI.Color Color(byte a, byte r, byte g, byte b) =>
        Windows.UI.Color.FromArgb(a, r, g, b);

    private enum TimelineDragMode { None, Move, ResizeStart, ResizeEnd, Scrub }
}