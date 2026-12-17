using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using AIplayer.Diagnostics;
using AIplayer.Settings;
using AIplayer.Subtitle.Writing;

namespace AIplayer.Playback;

public sealed partial class MpvPlaybackEngine
{
    private async Task EnsureEditorSubtitleSelectedAsync(string fullPath, CancellationToken cancellationToken)
    {
        try
        {
            // mpv processes sub-add asynchronously. Retry briefly so an existing native
            // subtitle cannot remain selected simply because track-list has not caught up
            // when UpdateEditorSubtitle returns.
            for (var attempt = 0; attempt < 30; attempt++)
            {
                await Task.Delay(attempt == 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
                lock (_subtitleCommandSync)
                {
                    if (_disposed || _context == 0 || !PathsEqual(_editorSubtitlePath ?? string.Empty, fullPath)) return;
                    var trackIds = FindExternalSubtitleTrackIds(fullPath);
                    if (trackIds.Count == 0) continue;

                    SetProperty("secondary-sid", "no");
                    foreach (var duplicateId in trackIds.Skip(1).OrderByDescending(id => id))
                        MpvInterop.CommandAsync(_context, NextCommandId(), "no-osd", "sub-remove", duplicateId.ToString(CultureInfo.InvariantCulture));
                    SetProperty("sid", trackIds[0].ToString(CultureInfo.InvariantCulture));
                    RestoreSubtitleVisibility();
                    return;
                }
            }
        }
        catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        catch (Exception exception) when (!_disposed)
        {
            RaiseError("PLAYBACK_ERROR", "The editor subtitle could not be selected.", exception);
        }
    }

    private void CancelPendingEditorSubtitleSelection()
    {
        var cancellation = Interlocked.Exchange(ref _editorSubtitleSelectionCancellation, null);
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private List<int> FindExternalSubtitleTrackIds(string fullPath, bool selectedOnly = false)
    {
        var result = new List<int>();
        var count = GetInt("track-list/count") ?? 0;
        for (var i = 0; i < count; i++)
        {
            var prefix = $"track-list/{i}/";
            if (!string.Equals(GetString(prefix + "type"), "sub", StringComparison.OrdinalIgnoreCase) ||
                selectedOnly && !GetBool(prefix + "selected")) continue;

            var externalFilename = GetString(prefix + "external-filename");
            if (externalFilename is not null && PathsEqual(externalFilename, fullPath) && GetInt(prefix + "id") is { } id)
                result.Add(id);
        }
        return result;
    }

    private int? FindSubtitleTrackId(int? preferredTrackId)
    {
        var count = GetInt("track-list/count") ?? 0;
        var ids = new List<int>(count);
        for (var i = 0; i < count; i++)
        {
            var prefix = $"track-list/{i}/";
            if (string.Equals(GetString(prefix + "type"), "sub", StringComparison.OrdinalIgnoreCase) && GetInt(prefix + "id") is { } id)
                ids.Add(id);
        }

        if (preferredTrackId is { } preferred && ids.Contains(preferred)) return preferred;
        if (GetInt("sid") is { } current && ids.Contains(current)) return current;
        return ids.Count > 0 ? ids[0] : null;
    }

    private static bool PathsEqual(string first, string second)
    {
        try { return string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return string.Equals(first, second, StringComparison.OrdinalIgnoreCase); }
    }
}
