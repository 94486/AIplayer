using System.Net;
using AIplayer.Network;

namespace AIplayer.Media;

/// <summary>Downloads authenticated remote media to an owned temporary file for ASR.</summary>
public sealed class RemoteMediaDownloadService
{
    public async Task<string> DownloadAsync(
        string source,
        IReadOnlyDictionary<string, string> headers,
        string? proxy,
        int timeoutSeconds,
        CancellationToken cancellationToken,
        HttpClientHandler? httpHandler = null)
    {
        var proxyUri = Uri.TryCreate(proxy, UriKind.Absolute, out var parsedProxy) ? parsedProxy : null;
        var timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 300));
        using var client = CreateClient(httpHandler, proxyUri);
        string? path = null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            foreach (var header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
            using var headerCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            headerCancellation.CancelAfter(timeout);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, headerCancellation.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var extension = Path.GetExtension(new Uri(source).AbsolutePath);
            if (extension.Length is 0 or > 12 || extension.Any(character => !char.IsLetterOrDigit(character) && character != '.')) extension = ".media";
            path = Path.Combine(Path.GetTempPath(), $"aimw-asr-{Guid.NewGuid():N}{extension}");
            await using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var idleCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var buffer = new byte[128 * 1024];
            while (true)
            {
                // Reset an inactivity deadline for every read so a stalled connection cannot
                // hang subtitle generation forever, while a slow but progressing download survives.
                idleCancellation.CancelAfter(timeout);
                var read = await input.ReadAsync(buffer, idleCancellation.Token).ConfigureAwait(false);
                if (read == 0) break;
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
            return path;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            TryDeletePartial(path);
            throw new IOException($"Downloading remote media timed out after {timeout.TotalSeconds:0} seconds without data.", exception);
        }
        catch
        {
            TryDeletePartial(path);
            throw;
        }
    }

    private static void TryDeletePartial(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (Exception swallowed) when (swallowed is IOException or UnauthorizedAccessException)
        {
            AIplayer.Diagnostics.AppLog.Swallow(swallowed);
        }
    }

    // No proxy and no caller-supplied handler: reuse the process-wide pooled handler.
    // A per-request proxy (or a caller's custom handler, e.g. WebDAV certificate approval)
    // needs its own handler.
    private static HttpClient CreateClient(HttpClientHandler? httpHandler, Uri? proxyUri)
    {
        if (httpHandler is null && proxyUri is null)
            return SharedHttpClient.Create(Timeout.InfiniteTimeSpan);

        var handler = httpHandler ?? new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All };
        if (proxyUri is not null)
        {
            handler.Proxy = new WebProxy(proxyUri);
            handler.UseProxy = true;
        }
        return new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    }
}