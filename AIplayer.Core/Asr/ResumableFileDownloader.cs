using System.Net;
using System.Net.Http.Headers;

namespace AIplayer.Asr;

internal sealed record ResumableDownloadResult(long Bytes, long TotalBytes, bool Resumed);

/// <summary>
/// Downloads one file with optional HTTP Range resume, pinned-size checks,
/// inactivity timeouts, and a single clean retry when a resumed partial turns
/// out to be stale or corrupt. Fresh validation failures are never retried.
/// </summary>
internal sealed class ResumableFileDownloader
{
    private static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromSeconds(60);
    private readonly HttpClient _http;
    private readonly TimeSpan _idleTimeout;

    internal ResumableFileDownloader(HttpClient http, TimeSpan? idleTimeout = null)
    {
        _http = http;
        _idleTimeout = idleTimeout is { } value && value > TimeSpan.Zero ? value : DefaultIdleTimeout;
    }

    internal async Task<ResumableDownloadResult> DownloadAsync(
        string url,
        string destination,
        string temporaryPath,
        bool allowResume,
        long expectedBytes,
        Action<string>? validateBeforePublish,
        Action<long, long>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        Directory.CreateDirectory(Path.GetDirectoryName(temporaryPath)!);

        // A previous run may have finished downloading but failed to publish (for
        // example because the model was still loaded). Reuse it after validation.
        if (allowResume && expectedBytes > 0 && File.Exists(temporaryPath) &&
            new FileInfo(temporaryPath).Length == expectedBytes)
        {
            var reusable = true;
            if (validateBeforePublish is not null)
            {
                try { validateBeforePublish(temporaryPath); }
                catch (InvalidDataException) { reusable = false; }
            }
            if (reusable)
            {
                File.Move(temporaryPath, destination, overwrite: true);
                progress?.Invoke(expectedBytes, expectedBytes);
                return new ResumableDownloadResult(expectedBytes, expectedBytes, Resumed: true);
            }
            TryDeleteFile(temporaryPath);
        }

        var maxAttempts = allowResume ? 2 : 1;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var resumeOffset = 0L;
            if (attempt == 0 && allowResume && File.Exists(temporaryPath))
            {
                resumeOffset = new FileInfo(temporaryPath).Length;
                if (expectedBytes > 0 && resumeOffset >= expectedBytes)
                {
                    TryDeleteFile(temporaryPath);
                    resumeOffset = 0;
                }
            }

            var usingResume = resumeOffset > 0;
            try
            {
                var (downloaded, total, resumed) = await FetchAndValidateAsync(
                    url, temporaryPath, usingResume, resumeOffset, expectedBytes,
                    validateBeforePublish, progress, cancellationToken).ConfigureAwait(false);
                File.Move(temporaryPath, destination, overwrite: true);
                return new ResumableDownloadResult(downloaded, total > 0 ? total : downloaded, resumed);
            }
            catch (ResumeRejectedException) when (usingResume)
            {
                // The partial file is stale, not the server: remove it and retry once from zero.
                TryDeleteFile(temporaryPath);
            }
        }
        throw new InvalidOperationException("Download retry loop did not produce a result.");
    }

    private async Task<(long Downloaded, long Total, bool Resumed)> FetchAndValidateAsync(
        string url,
        string temporaryPath,
        bool usingResume,
        long resumeOffset,
        long expectedBytes,
        Action<string>? validateBeforePublish,
        Action<long, long>? progress,
        CancellationToken cancellationToken)
    {
        var downloaded = usingResume ? resumeOffset : 0L;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (usingResume) request.Headers.Range = new RangeHeaderValue(resumeOffset, null);

            using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && usingResume)
                throw new ResumeRejectedException("The saved partial download is no longer accepted by the server.");

            var contentRange = response.Content.Headers.ContentRange;
            long total;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                if (!string.Equals(contentRange?.Unit, "bytes", StringComparison.OrdinalIgnoreCase) || contentRange?.From is not { } from)
                    throw Invalid($"The server returned an invalid partial response for '{url}'.", usingResume);
                if (usingResume && from != resumeOffset)
                    throw new ResumeRejectedException($"The server resumed at byte {from} instead of {resumeOffset}.");
                if (!usingResume && from != 0)
                    throw new InvalidDataException($"The server returned a partial response starting at byte {from} for a fresh download.");
                total = contentRange.Length
                    ?? (contentRange.To is { } to ? to + 1 : resumeOffset + (response.Content.Headers.ContentLength ?? 0));
            }
            else
            {
                // A server that ignores Range answers 200 with the complete file.
                if (usingResume)
                {
                    usingResume = false;
                    downloaded = 0;
                }
                response.EnsureSuccessStatusCode();
                total = response.Content.Headers.ContentLength ?? (expectedBytes > 0 ? expectedBytes : 0);
            }

            if (expectedBytes > 0 && total > 0 && total != expectedBytes)
                throw Invalid($"The server reports {total} bytes, but {expectedBytes} bytes were expected.", usingResume);

            using var idleCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            using var source = await OpenResponseStreamAsync(response, cancellationToken).ConfigureAwait(false);
            await using (var target = new FileStream(
                temporaryPath,
                usingResume ? FileMode.Append : FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                1024 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                progress?.Invoke(downloaded, total);
                var buffer = new byte[1024 * 1024];
                while (true)
                {
                    idleCancellation.CancelAfter(_idleTimeout);
                    int read;
                    try
                    {
                        read = await source.ReadAsync(buffer, idleCancellation.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new IOException($"The download of '{url}' timed out after {_idleTimeout.TotalSeconds:0} seconds without data.", exception);
                    }
                    if (read == 0) break;
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    downloaded += read;
                    if (total > 0 && downloaded > total)
                        throw Invalid($"The download exceeded its expected size ({downloaded} of {total} bytes).", usingResume);
                    progress?.Invoke(downloaded, total);
                }
                await target.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            if (downloaded == 0) throw Invalid("The downloaded file was empty.", usingResume);
            if (total > 0 && downloaded < total)
                throw new IOException($"The download ended early ({downloaded} of {total} bytes).");
            if (expectedBytes > 0 && downloaded != expectedBytes)
                throw Invalid($"The downloaded file is {downloaded} bytes, but {expectedBytes} bytes were expected.", usingResume);

            if (validateBeforePublish is not null)
            {
                try { validateBeforePublish(temporaryPath); }
                catch (InvalidDataException exception) when (usingResume)
                {
                    throw new ResumeRejectedException(exception.Message, exception);
                }
            }
            return (downloaded, total > 0 ? total : downloaded, usingResume);
        }
        catch (ResumeRejectedException)
        {
            throw;
        }
        catch when (!usingResume)
        {
            TryDeleteFile(temporaryPath);
            throw;
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var headerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        headerCancellation.CancelAfter(_idleTimeout);
        try
        {
            return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"The download of '{request.RequestUri}' timed out waiting for the server.", exception);
        }
    }

    private async Task<Stream> OpenResponseStreamAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The download timed out while opening the response stream.", exception);
        }
    }

    private static Exception Invalid(string message, bool usingResume) =>
        usingResume ? new ResumeRejectedException(message) : new InvalidDataException(message);

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            AIplayer.Diagnostics.AppLog.Swallow(exception);
        }
    }

    private sealed class ResumeRejectedException : IOException
    {
        internal ResumeRejectedException(string message) : base(message) { }
        internal ResumeRejectedException(string message, Exception inner) : base(message, inner) { }
    }
}