using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using AIplayer.Diagnostics;
using AIplayer.Settings;
using AIplayer.Subtitle.Writing;

namespace AIplayer.Playback;

public sealed partial class MpvPlaybackEngine
{
    private void EventLoop(CancellationToken cancellationToken)
    {
        var nextPoll = DateTime.UtcNow.AddMilliseconds(200);
        var nextMetadataPoll = DateTime.MinValue;
        try
        {
            while (!cancellationToken.IsCancellationRequested && _context != 0)
            {
                var eventPointer = MpvInterop.mpv_wait_event(_context, 0.1);
                if (eventPointer != 0)
                {
                    var mpvEvent = Marshal.PtrToStructure<MpvInterop.MpvEvent>(eventPointer);
                    HandleEvent(mpvEvent);
                }
                if (_state is PlaybackState.Playing or PlaybackState.Paused && DateTime.UtcNow >= nextPoll)
                {
                    var includeMetadata = DateTime.UtcNow >= nextMetadataPoll;
                    PollProperties(includeMetadata);
                    if (includeMetadata) nextMetadataPoll = DateTime.UtcNow.AddSeconds(1);
                    nextPoll = DateTime.UtcNow.AddMilliseconds(200);
                }
            }
        }
        catch (Exception exception) when (!_disposed)
        {
            SetState(PlaybackState.Failed);
            RaiseError("PLAYBACK_ERROR", "The libmpv event loop stopped unexpectedly.", exception);
        }
    }

    private void HandleEvent(MpvInterop.MpvEvent mpvEvent)
    {
        switch (mpvEvent.EventId)
        {
            case MpvInterop.MpvEventId.CommandReply:
                if (mpvEvent.Error < 0) RaiseError("PLAYBACK_ERROR", MpvInterop.ErrorString(mpvEvent.Error));
                break;
            case MpvInterop.MpvEventId.StartFile:
                if (_loadfileIssued) StartupProfiler.Mark("start-file");
                _firstFrameReady = false;
                break;
            case MpvInterop.MpvEventId.FileLoaded:
                StartupProfiler.Mark("file-loaded");
                ApplyDolbyVisionCompatibilityFallbackIfNeeded();
                // libmpv can restore per-file subtitle state when a new source is
                // loaded. Reapply the user's preference after the file is ready so
                // the menu checkmark and the renderer cannot drift apart.
                RestoreSubtitleVisibility();
                SetState(GetBool("pause") ? PlaybackState.Paused : PlaybackState.Playing);
                break;
            case MpvInterop.MpvEventId.EndFile:
                var endedNaturally = true;
                if (mpvEvent.Data != 0)
                {
                    var end = Marshal.PtrToStructure<MpvInterop.MpvEventEndFile>(mpvEvent.Data);
                    endedNaturally = end.Reason == 0;
                    if (end.Error < 0)
                    {
                        var network = CurrentSource is not null && Uri.TryCreate(CurrentSource, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
                        RaiseError(network ? "NETWORK_ERROR" : "PLAYBACK_ERROR", MpvInterop.ErrorString(end.Error));
                    }
                }
                if (endedNaturally)
                    RaiseMediaEnded();
                break;
            case MpvInterop.MpvEventId.Seek:
                Seeked?.Invoke(this, EventArgs.Empty);
                break;
            case MpvInterop.MpvEventId.VideoReconfig:
                if (_loadfileIssued) StartupProfiler.Mark("video-reconfig");
                if (_firstFrameReady) ScheduleTrackRefresh();
                break;
            case MpvInterop.MpvEventId.AudioReconfig:
                if (_loadfileIssued) StartupProfiler.Mark("audio-reconfig");
                if (_firstFrameReady) ScheduleTrackRefresh();
                break;
            case MpvInterop.MpvEventId.PlaybackRestart:
                Volatile.Read(ref _smoothSeekRestart)?.TrySetResult();
                ApplyDolbyVisionCompatibilityFallbackIfNeeded();
                if (!_firstFrameReady)
                {
                    _firstFrameReady = true;
                    var codec = GetString("video-codec");
                    var decoder = GetString("hwdec-current") ?? "software";
                    DecoderDescription = FormatDecoderDescription(codec, decoder);
                    StartupProfiler.CompleteAtFirstFrame(DecoderDescription);
                    FirstFrameReady?.Invoke(this, EventArgs.Empty);
                    ScheduleTrackRefresh();
                }
                // Apply after FirstFrameReady has been raised so AV1 can use its
                // D3D11 hardware surface without delaying the first visible frame.
                ApplyRtxVideoSuperResolutionFilter();
                break;
            case MpvInterop.MpvEventId.Shutdown:
                return;
        }
    }

    private void ScheduleTrackRefresh()
    {
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _trackRefreshCancellation, cancellation);
        previous?.Cancel();
        previous?.Dispose();
        _ = RefreshTracksAfterFirstFrameAsync(cancellation);
    }

    private async Task RefreshTracksAfterFirstFrameAsync(CancellationTokenSource cancellation)
    {
        try
        {
            // Track metadata uses many synchronous property reads. Keep those reads away from
            // file loading and the renderer's first-frame setup, then coalesce reconfigure events.
            await Task.Delay(300, cancellation.Token).ConfigureAwait(false);
            if (!cancellation.IsCancellationRequested && _context != 0)
            {
                // Some MPEG-TS sources expose Dolby Vision track metadata only after
                // the decoder has produced a frame. Retry here after the initial events.
                ApplyDolbyVisionCompatibilityFallbackIfNeeded();
                ReadTracks();
            }
        }
        catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        finally
        {
            if (Interlocked.CompareExchange(ref _trackRefreshCancellation, null, cancellation) == cancellation)
                cancellation.Dispose();
        }
    }

    private void PollProperties(bool includeMetadata)
    {
        if (_context == 0) return;
        var position = GetDouble("time-pos");
        // keep-open leaves the current file loaded at EOF, so mpv does not always
        // emit MPV_EVENT_END_FILE. Convert the eof-reached property into the same
        // one-shot event used by the normal end-file path.
        SetBuffering(GetBool("paused-for-cache"));
        var eofReached = GetBool("eof-reached");
        var changed = false;
        if (position is not null)
        {
            Position = TimeSpan.FromSeconds(Math.Max(0, position.Value));
            changed = true;
        }
        if (includeMetadata)
        {
            if (GetDouble("duration") is { } duration) Duration = TimeSpan.FromSeconds(Math.Max(0, duration));
            VideoWidth = GetInt("dwidth") ?? GetInt("width");
            VideoHeight = GetInt("dheight") ?? GetInt("height");
            var frameRate = GetDouble("container-fps") ?? GetDouble("estimated-vf-fps");
            VideoFrameRate = frameRate is > 0 && double.IsFinite(frameRate.Value) ? frameRate : null;
            var videoBitrate = GetDouble("video-bitrate") ?? GetDouble("current-tracks/video/demux-bitrate");
            VideoBitrate = videoBitrate is > 0 && double.IsFinite(videoBitrate.Value) ? videoBitrate : null;
            var audioBitrate = GetDouble("audio-bitrate") ?? GetDouble("current-tracks/audio/demux-bitrate");
            AudioBitrate = audioBitrate is > 0 && double.IsFinite(audioBitrate.Value) ? audioBitrate : null;
            DecoderDescription = FormatDecoderDescription(GetString("video-codec"), GetString("hwdec-current") ?? "software");
        }
        if (changed) PositionChanged?.Invoke(this, EventArgs.Empty);
        if (eofReached) RaiseMediaEnded();
        else _eofReached = false;
    }

    private void SetBuffering(bool value)
    {
        if (_isBuffering == value) return;
        _isBuffering = value;
        BufferingChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseMediaEnded()
    {
        if (_eofReached) return;
        _eofReached = true;
        SetBuffering(false);
        SetState(PlaybackState.Ended);
        MediaEnded?.Invoke(this, EventArgs.Empty);
    }

    private void ReadTracks()
    {
        var count = GetInt("track-list/count") ?? 0;
        var result = new List<MediaTrack>(count);
        for (var i = 0; i < count; i++)
        {
            var prefix = $"track-list/{i}/";
            var type = GetString(prefix + "type") switch { "video" => MediaTrackType.Video, "audio" => MediaTrackType.Audio, "sub" => MediaTrackType.Subtitle, _ => MediaTrackType.Unknown };
            result.Add(new MediaTrack(GetInt(prefix + "id") ?? -1, type, GetString(prefix + "lang"), GetString(prefix + "title"), GetString(prefix + "codec"), GetBool(prefix + "default"), GetBool(prefix + "forced"), GetBool(prefix + "selected"))
            {
                FfmpegStreamIndex = GetInt(prefix + "ff-index"),
                IsExternal = GetBool(prefix + "external"),
                ExternalFilename = GetString(prefix + "external-filename")
            });
        }
        lock (_sync) { _tracks.Clear(); _tracks.AddRange(result); }
        RestoreSubtitleVisibility();
        TracksChanged?.Invoke(this, EventArgs.Empty);
    }

    private static string FormatDecoderDescription(string? codec, string decoder) =>
        string.IsNullOrWhiteSpace(codec) ? decoder : $"{ShortenVideoCodec(codec)} / {decoder}";

    private static string ShortenVideoCodec(string codec)
    {
        var name = codec.Trim();
        var detailsStart = name.IndexOf(" (", StringComparison.Ordinal);
        if (detailsStart > 0) name = name[..detailsStart];
        else
        {
            var aliasStart = name.IndexOf(" / ", StringComparison.Ordinal);
            if (aliasStart > 0) name = name[..aliasStart];
        }

        return name.ToLowerInvariant() switch
        {
            "h264" or "avc" => "H.264",
            "h265" or "hevc" => "H.265",
            "av1" => "AV1",
            "vp9" => "VP9",
            "vp8" => "VP8",
            "mpeg2video" => "MPEG-2",
            "mpeg4" => "MPEG-4",
            "vc1" => "VC-1",
            "prores" => "ProRes",
            _ => name
        };
    }
}
