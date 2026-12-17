using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using AIplayer.Diagnostics;
using AIplayer.Settings;
using AIplayer.Subtitle.Writing;

namespace AIplayer.Playback;

public sealed partial class MpvPlaybackEngine
{
    private void SeekCore(TimeSpan position, bool exact) =>
        Command("seek", Math.Max(0, position.TotalSeconds).ToString("0.######", CultureInfo.InvariantCulture), "absolute" + (exact ? "+exact" : "+keyframes"));

    private async Task SmoothSeekAsync(TimeSpan position, bool exact, CancellationTokenSource cancellation)
    {
        var lockTaken = false;
        TaskCompletionSource? restart = null;
        var cancellationToken = cancellation.Token;
        try
        {
            await _smoothSeekLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            lockTaken = true;

            await FadeSeekVolumeAsync(0, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            restart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _smoothSeekRestart, restart);
            SeekCore(position, exact);

            try
            {
                await restart.Task.WaitAsync(SeekRestartTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // Some audio-only streams do not report PlaybackRestart consistently.
                // Still use the same gentle fade-in instead of restoring volume abruptly.
            }
            await FadeSeekVolumeAsync(1, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
        catch (Exception exception) when (!_disposed)
        {
            RaiseError("PLAYBACK_ERROR", "The seek operation failed.", exception);
        }
        finally
        {
            if (restart is not null)
                Interlocked.CompareExchange(ref _smoothSeekRestart, null, restart);

            var restoreVolume = false;
            lock (_smoothSeekStateSync)
            {
                if (ReferenceEquals(_smoothSeekCancellation, cancellation))
                {
                    _smoothSeekCancellation = null;
                    restoreVolume = true;
                }
                else if (_smoothSeekCancellation is null)
                {
                    restoreVolume = true;
                }
            }
            if (restoreVolume) RestoreSeekVolume();
            if (lockTaken) _smoothSeekLock.Release();
            cancellation.Dispose();
        }
    }

    private async Task FadeSeekVolumeAsync(double targetScale, CancellationToken cancellationToken)
    {
        double startScale;
        lock (_volumeSync) startScale = _seekVolumeScale;

        for (var step = 1; step <= SeekFadeSteps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var progress = (double)step / SeekFadeSteps;
            var easedProgress = progress * progress * (3 - (2 * progress));
            ApplySeekVolumeScale(startScale + ((targetScale - startScale) * easedProgress));
            if (step < SeekFadeSteps)
                await Task.Delay(SeekFadeStepDuration, cancellationToken).ConfigureAwait(false);
        }
    }

    private void ApplySeekVolumeScale(double scale)
    {
        lock (_volumeSync)
        {
            _seekVolumeScale = Math.Clamp(scale, 0, 1);
            SetRawVolume(Volume * _seekVolumeScale);
        }
    }

    private void RestoreSeekVolume()
    {
        lock (_volumeSync)
        {
            _seekVolumeScale = 1;
            if (_disposed || _context == 0) return;
            try { SetRawVolume(Volume); }
            catch (Exception exception) when (exception is MpvException or ObjectDisposedException or InvalidOperationException) { }
        }
    }

    private void CancelSmoothSeek()
    {
        lock (_smoothSeekStateSync)
        {
            var cancellation = _smoothSeekCancellation;
            _smoothSeekCancellation = null;
            cancellation?.Cancel();
            if (cancellation is null && _seekVolumeScale < 1) RestoreSeekVolume();
        }
    }

    private void SetRawVolume(double volume) =>
        SetProperty("volume", Math.Clamp(volume, 0, 130).ToString("0.##", CultureInfo.InvariantCulture));
}
