using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using AIplayer.Asr;

namespace AIplayer.Tests;

public sealed class ResumableDownloadTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "AIplayer.DownloadTests", Guid.NewGuid().ToString("N"));

    public ResumableDownloadTests() => Directory.CreateDirectory(_directory);

    [Fact]
    public async Task ResumesPartialFileAndValidatesMergedContent()
    {
        var destination = Path.Combine(_directory, "model.gguf");
        var temporary = destination + ".download";
        await File.WriteAllTextAsync(temporary, "hello");
        var handler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StringContent("world", Encoding.UTF8) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(5, 9, 10);
            return response;
        });
        using var http = new HttpClient(handler);
        var downloader = new ResumableFileDownloader(http);

        var result = await downloader.DownloadAsync(
            "https://example.test/model.gguf", destination, temporary, allowResume: true, expectedBytes: 10,
            path => { if (File.ReadAllText(path) != "helloworld") throw new InvalidDataException("bad content"); },
            progress: null, CancellationToken.None);

        Assert.True(result.Resumed);
        Assert.Equal((10L, 10L), (result.Bytes, result.TotalBytes));
        Assert.Equal("helloworld", await File.ReadAllTextAsync(destination));
        Assert.False(File.Exists(temporary));
        Assert.Equal(["bytes=5-"], handler.Ranges);
    }

    [Fact]
    public async Task RetriesFromZeroWhenResumedPartialFailsValidation()
    {
        var destination = Path.Combine(_directory, "model.gguf");
        var temporary = destination + ".download";
        await File.WriteAllTextAsync(temporary, "bad");
        var handler = new StubHandler(request =>
        {
            if (request.Headers.Range is not null)
            {
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StringContent("d", Encoding.UTF8) };
                partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 3, 4);
                return partial;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("good", Encoding.UTF8) };
        });
        using var http = new HttpClient(handler);
        var downloader = new ResumableFileDownloader(http);

        var result = await downloader.DownloadAsync(
            "https://example.test/model.gguf", destination, temporary, allowResume: true, expectedBytes: 4,
            path => { if (File.ReadAllText(path) != "good") throw new InvalidDataException("bad content"); },
            progress: null, CancellationToken.None);

        Assert.False(result.Resumed);
        Assert.Equal("good", await File.ReadAllTextAsync(destination));
        Assert.Equal(["bytes=3-", null], handler.Ranges);
    }

    [Fact]
    public async Task RetriesFromZeroWhenServerReturnsMismatchedRangeStart()
    {
        var destination = Path.Combine(_directory, "model.gguf");
        var temporary = destination + ".download";
        await File.WriteAllTextAsync(temporary, "abc");
        var handler = new StubHandler(request =>
        {
            if (request.Headers.Range is not null)
            {
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new StringContent("def", Encoding.UTF8) };
                partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(2, 5, 6);
                return partial;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("abcdef", Encoding.UTF8) };
        });
        using var http = new HttpClient(handler);
        var downloader = new ResumableFileDownloader(http);

        var result = await downloader.DownloadAsync(
            "https://example.test/model.gguf", destination, temporary, allowResume: true, expectedBytes: 6,
            validateBeforePublish: null, progress: null, CancellationToken.None);

        Assert.Equal("abcdef", await File.ReadAllTextAsync(destination));
        Assert.Equal(["bytes=3-", null], handler.Ranges);
        Assert.False(result.Resumed);
    }

    [Fact]
    public async Task RestartsFromZeroWhenServerIgnoresRangeHeader()
    {
        var destination = Path.Combine(_directory, "model.gguf");
        var temporary = destination + ".download";
        await File.WriteAllTextAsync(temporary, "abc");
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("abcdef", Encoding.UTF8) });
        using var http = new HttpClient(handler);
        var downloader = new ResumableFileDownloader(http);

        var result = await downloader.DownloadAsync(
            "https://example.test/model.gguf", destination, temporary, allowResume: true, expectedBytes: 6,
            validateBeforePublish: null, progress: null, CancellationToken.None);

        Assert.False(result.Resumed);
        Assert.Equal("abcdef", await File.ReadAllTextAsync(destination));
        Assert.Equal(["bytes=3-"], handler.Ranges);
    }

    [Fact]
    public async Task FreshValidationFailureDeletesStagedFileAndDoesNotRetry()
    {
        var destination = Path.Combine(_directory, "model.gguf");
        var temporary = destination + ".download";
        var calls = 0;
        var handler = new StubHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("bad", Encoding.UTF8) };
        });
        using var http = new HttpClient(handler);
        var downloader = new ResumableFileDownloader(http);

        await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadAsync(
            "https://example.test/model.gguf", destination, temporary, allowResume: true, expectedBytes: 3,
            path => throw new InvalidDataException("hash mismatch"), progress: null, CancellationToken.None));

        Assert.Equal(1, calls);
        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    public async Task ReusesCompletedStagedFileWithoutContactingServer()
    {
        var destination = Path.Combine(_directory, "model.gguf");
        var temporary = destination + ".download";
        await File.WriteAllTextAsync(temporary, "complete");
        var handler = new StubHandler(_ => throw new InvalidOperationException("Server must not be contacted."));
        using var http = new HttpClient(handler);
        var downloader = new ResumableFileDownloader(http);

        var result = await downloader.DownloadAsync(
            "https://example.test/model.gguf", destination, temporary, allowResume: true, expectedBytes: 8,
            path => { if (File.ReadAllText(path) != "complete") throw new InvalidDataException("bad"); },
            progress: null, CancellationToken.None);

        Assert.True(result.Resumed);
        Assert.Equal("complete", await File.ReadAllTextAsync(destination));
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    public async Task RejectsServerLengthThatDisagreesWithPinnedSize()
    {
        var destination = Path.Combine(_directory, "model.gguf");
        var temporary = destination + ".download";
        var handler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes("four")) };
            response.Content.Headers.ContentLength = 4;
            return response;
        });
        using var http = new HttpClient(handler);
        var downloader = new ResumableFileDownloader(http);

        await Assert.ThrowsAsync<InvalidDataException>(() => downloader.DownloadAsync(
            "https://example.test/model.gguf", destination, temporary, allowResume: true, expectedBytes: 5,
            validateBeforePublish: null, progress: null, CancellationToken.None));

        Assert.False(File.Exists(destination));
        Assert.False(File.Exists(temporary));
    }

    [Fact]
    public void RuntimeVerificationChecksPinnedSizeAndDigest()
    {
        var root = Path.Combine(_directory, "crispasr");
        Directory.CreateDirectory(root);
        var file = Path.Combine(root, "crispasr.dll");
        File.WriteAllText(file, "ok");
        var digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
        var manifest = new Dictionary<string, DependencyFile>(StringComparer.OrdinalIgnoreCase)
        {
            ["asr-worker/crispasr/crispasr.dll"] = new("crispasr", "asr-worker/crispasr/crispasr.dll", 2, digest)
        };

        AsrInstallationService.VerifyRuntimeFiles("crispasr", root, manifest);

        File.WriteAllText(file, "no");
        Assert.Throws<InvalidDataException>(() => AsrInstallationService.VerifyRuntimeFiles("crispasr", root, manifest));
        File.Delete(file);
        Assert.Throws<InvalidDataException>(() => AsrInstallationService.VerifyRuntimeFiles("crispasr", root, manifest));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string?> Ranges { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Ranges.Add(request.Headers.Range?.ToString());
            return Task.FromResult(respond(request));
        }
    }
}