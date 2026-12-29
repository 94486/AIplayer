using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AIplayer.Asr;
using AIplayer.Diagnostics;
using AIplayer.Llm;
using AIplayer.Playback;
using AIplayer.Settings;
using AIplayer.Subtitle;
using AIplayer.Subtitle.Editing;

namespace AIplayer.Tests;

[Collection("GlobalTelemetry")]
public sealed class AiWorkflowControllerTests
{
    [Fact]
    public void FeatureTogglesUpdateSettingsAndHostState()
    {
        var host = CreateHost();
        var playback = new FakePlayback();
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

        controller.RequestSubtitleGeneration(true);
        Assert.True(controller.GenerateEnabled);
        Assert.True(host.Settings.Asr.GenerateSubtitles);
        Assert.Equal((true, false, false, false), host.LastFeatureState);
        Assert.Equal("AutomaticSubtitlesOpenMedia", host.LastStatus);

        controller.RequestSubtitleGeneration(false);
        Assert.False(controller.GenerateEnabled);
        Assert.False(host.Settings.Asr.GenerateSubtitles);
        Assert.Equal((false, false, false, false), host.LastFeatureState);

        controller.RequestTranslation(true);
        Assert.True(controller.TranslateEnabled);
        Assert.True(host.Settings.Llm.TranslateSubtitles);
        Assert.Equal((false, true, false, false), host.LastFeatureState);
        Assert.Equal(SubtitleDisplayMode.Translation, host.DisplayModes[^1]);
        Assert.Equal("AutomaticSubtitlesOpenMedia", host.LastStatus);
    }

    [Fact]
    public void GenerationWithoutRuntimeReportsInstallMessage()
    {
        using var media = new TempMedia();
        var host = CreateHost();
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(10), State = PlaybackState.Playing };
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

        controller.RequestSubtitleGeneration(true);

        Assert.Equal("AsrInstallRequiredMessage", host.LastStatus);
        Assert.DoesNotContain(true, host.OperationRunningStates);
        Assert.True(controller.GenerateEnabled);
    }

    [Fact]
    public async Task TranslationWithoutSubtitlesReportsLoadSubtitlesFirst()
    {
        using var media = new TempMedia();
        var host = CreateHost();
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(10), State = PlaybackState.Playing };
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

        controller.RequestTranslation(true);

        await WaitUntilAsync(() => host.LastStatus == "LoadSubtitlesFirst");
        await WaitUntilAsync(() => host.LastOperationRunning == false && host.OperationRunningStates.Contains(true));
        Assert.Equal(SubtitleDisplayMode.Translation, host.DisplayModes[^1]);
        Assert.True(controller.TranslateEnabled);
    }

    [Fact]
    public void SeekInsideCoveredCueDoesNotScheduleRestart()
    {
        using var media = new TempMedia();
        var host = CreateHost();
        host.Document.EnsureTrack("srt").Cues.Add(new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 10_000_000, Text = "covered" });
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(10) };
        var controller = new AiWorkflowController(host, playback, generateEnabled: true, translateEnabled: false);

        controller.ScheduleRestartAfterSeek(TimeSpan.FromSeconds(5));

        Assert.False(controller.IsSeekRestartPending);
        Assert.DoesNotContain(true, host.OperationRunningStates);
    }

    [Fact]
    public async Task SeekIntoUncoveredRangeRestartsPipelineAndClearsRunningState()
    {
        using var media = new TempMedia();
        var host = CreateHost();
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(10) };
        var controller = new AiWorkflowController(host, playback, generateEnabled: true, translateEnabled: false);

        controller.ScheduleRestartAfterSeek(TimeSpan.FromSeconds(5));

        Assert.True(controller.IsSeekRestartPending);
        Assert.True(host.LastOperationRunning);
        await WaitUntilAsync(() => !controller.IsSeekRestartPending && host.LastStatus == "AsrInstallRequiredMessage");
        Assert.Equal(false, host.LastOperationRunning);
    }

    [Fact]
    public async Task RetranslationReportsBusyWhileSeekRestartIsPending()
    {
        using var media = new TempMedia();
        var host = CreateHost();
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(10) };
        var controller = new AiWorkflowController(host, playback, generateEnabled: true, translateEnabled: false);
        var cue = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Edited", WasSourceEdited = true };

        controller.ScheduleRestartAfterSeek(TimeSpan.FromSeconds(5));
        Assert.True(controller.IsSeekRestartPending);

        await controller.RetranslateCuesAsync([cue]);

        Assert.Equal("StatusAiBusy", host.LastStatus);
        controller.CancelPendingSeekRestart();
        Assert.False(controller.IsSeekRestartPending);
        await WaitUntilAsync(() => host.LastOperationRunning == false);
    }

    [Fact]
    public async Task SummarizeGuardsRequireSubtitlesModelAndGeneralProvider()
    {
        var host = CreateHost();
        var playback = new FakePlayback();
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

        await controller.SummarizeAsync();
        Assert.Equal("SummaryTitle|LoadSubtitlesFirst", host.Messages[^1]);

        host.Document.EnsureTrack("srt").Cues.Add(new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Hello" });
        host.Settings.Llm.Model = "";
        await controller.SummarizeAsync();
        Assert.Equal("LlmModelMissingTitle|LlmModelMissingMessage", host.Messages[^1]);

        host.Settings.Llm.Model = "general-model";
        await controller.SummarizeAsync();
        Assert.Equal("SummaryUnsupportedProviderTitle|SummaryRequiresGeneralLlmMessage", host.Messages[^1]);

        host.Settings.Llm.Provider = "Ollama";
        host.SummaryKindChoice = null;
        var messagesBefore = host.Messages.Length;
        await controller.SummarizeAsync();
        Assert.Equal(messagesBefore, host.Messages.Length);
        Assert.DoesNotContain(true, host.OperationRunningStates);
    }

    [Fact]
    public void AutoRetranslationQueuesOnlyEditedCuesAndReportsMissingModel()
    {
        var host = CreateHost();
        host.Settings.Llm.Model = "";
        var playback = new FakePlayback();
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);
        var track = host.Document.EnsureTrack("srt");
        var unedited = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Plain" };
        var edited = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "Edited", WasSourceEdited = true };
        track.Cues.Add(unedited);
        track.Cues.Add(edited);

        controller.RequestAutoRetranslation([unedited]);
        Assert.Empty(host.Statuses);

        controller.RequestAutoRetranslation([edited]);
        Assert.Equal("LlmModelMissingMessage", host.LastStatus);
    }

    [Fact]
    public async Task RequestTranslationTranslatesMissingCueThroughLocalProvider()
    {
        using var media = new TempMedia();
        await using var server = new MockChatServer((_, prompt) => Task.FromResult(BuildTranslationReply(prompt, "译文:")));
        var host = CreateHost();
        host.Settings.Llm.Provider = "Ollama";
        host.Settings.Llm.Model = "mock-model";
        host.Settings.Llm.TranslationLanguage = "Chinese";
        host.Settings.Llm.BaseUrl = server.BaseUri.ToString();
        var cue = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Hello" };
        host.Document.EnsureTrack("srt").Cues.Add(cue);
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(1), State = PlaybackState.Playing };
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

        controller.RequestTranslation(true);

        await WaitUntilAsync(() => cue.TranslatedText == "译文:Hello", 15_000);
        await WaitUntilAsync(() => host.LastOperationRunning == false && host.OperationRunningStates.Contains(true));
        Assert.True(controller.TranslateEnabled);
        Assert.True(host.Settings.Llm.TranslateSubtitles);
        Assert.Equal(SubtitleDisplayMode.Translation, host.DisplayModes[^1]);
        Assert.Contains("Translate subtitle batch", host.ExecutedCommandDescriptions);
        Assert.Equal(1, server.RequestCount);
        await DrainTelemetryAsync();
    }

    [Fact]
    public async Task RequestTranslationTranslatesLoadedSubtitleFileWithoutReplacingIt()
    {
        using var media = new TempMedia();
        await using var server = new MockChatServer((_, prompt) => Task.FromResult(BuildTranslationReply(prompt, "译文:")));
        var host = CreateHost();
        host.Settings.Llm.Provider = "Ollama";
        host.Settings.Llm.Model = "mock-model";
        host.Settings.Llm.TranslationLanguage = "Chinese";
        host.Settings.Llm.BaseUrl = server.BaseUri.ToString();
        host.Document.IsLoadedFromFile = true;
        var document = host.Document;
        var track = document.EnsureTrack("srt");
        var cueA = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Hello" };
        var cueB = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "World" };
        track.Cues.Add(cueA);
        track.Cues.Add(cueB);
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(2), State = PlaybackState.Paused };
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

        controller.RequestTranslation(true);

        await WaitUntilAsync(() => cueA.TranslatedText == "译文:Hello" && cueB.TranslatedText == "译文:World", 15_000);
        await WaitUntilAsync(() => host.LastOperationRunning == false, 10_000);
        Assert.Same(document, host.Document);
        Assert.Equal(2, document.ActiveTrack!.Cues.Count);
        Assert.Equal(SubtitleDisplayMode.Translation, host.DisplayModes[^1]);
        Assert.Equal(1, server.RequestCount);
        await DrainTelemetryAsync();
    }

    [Fact]
    public async Task ChangingTranslationLanguageRetranslatesAllExistingCues()
    {
        using var media = new TempMedia();
        await using var server = new MockChatServer((_, prompt) =>
        {
            var prefix = prompt.Contains("Japanese", StringComparison.Ordinal) ? "日本語:" : "中文:";
            return Task.FromResult(BuildTranslationReply(prompt, prefix));
        });
        var host = CreateHost();
        host.Settings.Llm.Provider = "Ollama";
        host.Settings.Llm.Model = "mock-model";
        host.Settings.Llm.TranslationLanguage = "Chinese";
        host.Settings.Llm.BaseUrl = server.BaseUri.ToString();
        var track = host.Document.EnsureTrack("srt");
        var cueA = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Hello" };
        var cueB = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "World" };
        track.Cues.Add(cueA);
        track.Cues.Add(cueB);
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(2), State = PlaybackState.Paused };
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);
        controller.RequestTranslation(true);
        await WaitUntilAsync(() => cueA.TranslatedText == "中文:Hello" && cueB.TranslatedText == "中文:World", 15_000);
        await WaitUntilAsync(() => host.LastOperationRunning == false, 10_000);

        host.Settings.Llm.TranslationLanguage = "Japanese";
        controller.OnTranslationLanguageChanged();

        await WaitUntilAsync(() => cueA.TranslatedText == "日本語:Hello" && cueB.TranslatedText == "日本語:World", 15_000);
        await WaitUntilAsync(() => host.LastOperationRunning == false, 10_000);
        Assert.Equal(2, server.RequestCount);
        Assert.All(track.Cues, cue => Assert.StartsWith("日本語:", cue.TranslatedText));
        await DrainTelemetryAsync();
    }

    [Fact]
    public async Task TranslateAllCuesTranslatesLoadedSubtitlesWhenToggleIsOff()
    {
        using var media = new TempMedia();
        await using var server = new MockChatServer((_, prompt) => Task.FromResult(BuildTranslationReply(prompt, "译:")));
        var host = CreateHost();
        host.Settings.Llm.Provider = "Ollama";
        host.Settings.Llm.Model = "mock-model";
        host.Settings.Llm.TranslationLanguage = "Chinese";
        host.Settings.Llm.BaseUrl = server.BaseUri.ToString();
        host.Document.IsLoadedFromFile = true;
        var track = host.Document.EnsureTrack("srt");
        var cueA = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Alpha" };
        var cueB = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "Beta" };
        track.Cues.Add(cueA);
        track.Cues.Add(cueB);
        var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(2), State = PlaybackState.Paused };
        var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

        await controller.TranslateAllCuesAsync();

        await WaitUntilAsync(() => host.LastOperationRunning == false, 10_000);
        Assert.Equal("译:Alpha", cueA.TranslatedText);
        Assert.Equal("译:Beta", cueB.TranslatedText);
        Assert.False(controller.TranslateEnabled);
        Assert.Equal(SubtitleDisplayMode.Translation, host.DisplayModes[^1]);
        Assert.Equal(1, server.RequestCount);
        await DrainTelemetryAsync();
    }

    [Fact]
    public async Task RetranslationSkipsStaleSourceWritesAndDrainsQueuedCuesOnce()
    {
        using var media = new TempMedia();
        var releaseFirstRequest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = new MockChatServer(async (index, prompt) =>
        {
            if (index == 1) await releaseFirstRequest.Task.ConfigureAwait(false);
            return BuildTranslationReply(prompt, "译:");
        });
        try
        {
            var host = CreateHost();
            host.Settings.Llm.Provider = "Ollama";
            host.Settings.Llm.Model = "mock-model";
            host.Settings.Llm.TranslationLanguage = "Chinese";
            host.Settings.Llm.BaseUrl = server.BaseUri.ToString();
            var track = host.Document.EnsureTrack("srt");
            var cueA = new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Alpha", WasSourceEdited = true };
            var cueB = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "Beta", WasSourceEdited = true };
            var cueC = new SubtitleCue { StartMicroseconds = 2_000_000, EndMicroseconds = 3_000_000, Text = "Gamma" };
            track.Cues.Add(cueA);
            track.Cues.Add(cueB);
            track.Cues.Add(cueC);
            var playback = new FakePlayback { CurrentSource = media.FilePath, Duration = TimeSpan.FromSeconds(3), State = PlaybackState.Playing };
            var controller = new AiWorkflowController(host, playback, generateEnabled: false, translateEnabled: false);

            var firstRun = controller.RetranslateCuesAsync([cueA]);
            await WaitUntilAsync(() => server.RequestCount >= 1, 10_000);

            // The user edits the source while the retranslation request is still in flight.
            cueA.Text = "Alpha edited during flight";
            // Cues queued while another operation runs are deduplicated by cue id.
            controller.RequestAutoRetranslation([cueB, cueB]);
            controller.RequestAutoRetranslation([cueB]);

            releaseFirstRequest.TrySetResult();
            await firstRun.WaitAsync(TimeSpan.FromSeconds(10));
            await WaitUntilAsync(() => cueB.TranslatedText == "译:Beta", 15_000);
            await WaitUntilAsync(() => host.LastOperationRunning == false);
            await Task.Delay(150);

            Assert.Null(cueA.TranslatedText);
            Assert.Equal("译:Beta", cueB.TranslatedText);
            Assert.Null(cueC.TranslatedText);
            Assert.Equal(2, server.RequestCount);
            await DrainTelemetryAsync();
        }
        finally
        {
            releaseFirstRequest.TrySetResult();
        }
    }

    private static FakeWorkflowHost CreateHost()
    {
        var host = new FakeWorkflowHost();
        host.Settings.Asr.CrispAsrRuntimeDirectory =
            Path.Combine(Path.GetTempPath(), "AIplayerTests", Guid.NewGuid().ToString("N"), "crispasr");
        return host;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMilliseconds = 5_000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
                throw new TimeoutException("The expected workflow state was not reached in time.");
            await Task.Delay(20);
        }
    }

    // Flushes queued telemetry events so they cannot leak into other tests' isolated telemetry logs.
    private static Task DrainTelemetryAsync() => PerformanceTelemetry.GetSummaryAsync();

    private static string BuildTranslationReply(string prompt, string prefix)
    {
        using var payload = ParseTranslationPayload(prompt);
        var items = payload.RootElement.GetProperty("targetItems").EnumerateArray()
            .Select(item => new
            {
                id = item.GetProperty("id").GetGuid(),
                text = prefix + (item.TryGetProperty("text", out var text) ? text.GetString() : string.Empty)
            })
            .ToArray();
        return JsonSerializer.Serialize(new { items });
    }

    private static JsonDocument ParseTranslationPayload(string prompt)
    {
        prompt = prompt.Replace("\r\n", "\n");
        const string marker = "Payload:\n";
        var start = prompt.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "The translation prompt did not contain a payload.");
        var payload = prompt[(start + marker.Length)..].Trim();
        return JsonDocument.Parse(payload);
    }

    private sealed class TempMedia : IDisposable
    {
        public TempMedia()
        {
            Root = Path.Combine(Path.GetTempPath(), "AIplayerTests", "workflow-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            FilePath = Path.Combine(Root, "clip.mp4");
            File.WriteAllBytes(FilePath, [0]);
        }

        public string Root { get; }
        public string FilePath { get; }

        public void Dispose()
        {
            try { if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true); }
            catch (IOException) { }
        }
    }

    private sealed class FakePlayback : IAiPlayback
    {
        public PlaybackState State { get; set; } = PlaybackState.Uninitialized;
        public TimeSpan Duration { get; set; }
        public string? CurrentSource { get; set; }
        public MediaTrack? SelectedAudioTrack { get; set; }
        public MediaTrack? GetSelectedAudioTrack() => SelectedAudioTrack;
    }

    private sealed class FakeWorkflowHost : IAiWorkflowHost
    {
        private readonly object _sync = new();
        private readonly List<string> _statuses = [];
        private readonly List<(bool Generate, bool Translate, bool Generating, bool Translating)> _featureStates = [];
        private readonly List<bool> _operationRunning = [];
        private readonly List<bool> _completeExportStates = [];
        private readonly List<SubtitleDisplayMode> _displayModes = [];
        private readonly List<string> _messages = [];
        private readonly List<string> _executedCommands = [];
        private int _subtitlePanelShows;
        private int _timelineDraws;
        private int _overlaySyncs;
        private int _uiRefreshes;
        private int _generatedOverlayEnables;

        public AppSettings Settings { get; } = new();
        public Task StartupPreparation => Task.CompletedTask;
        public SubtitleDocument Document { get; set; } = new();
        public bool IsSubtitleDiscoveryPending { get; set; }
        public SubtitleDisplayMode? CurrentSubtitleDisplayMode { get { lock (_sync) return _displayModes.Count == 0 ? null : _displayModes[^1]; } }
        public IReadOnlyDictionary<string, string>? CurrentHttpHeaders => null;
        public HttpClientHandler? CreateRemoteMediaHttpHandler() => null;
        public long CurrentPlaybackPositionMicroseconds { get; set; }
        public double ViewWidth => 1280;
        public double ViewHeight => 720;
        public bool IsOnUiThread => true;
        public SummaryKind? SummaryKindChoice { get; set; }
        public int SubtitlePanelShows => Volatile.Read(ref _subtitlePanelShows);
        public int TimelineDraws => Volatile.Read(ref _timelineDraws);
        public int OverlaySyncs => Volatile.Read(ref _overlaySyncs);
        public int UiRefreshes => Volatile.Read(ref _uiRefreshes);
        public int GeneratedOverlayEnables => Volatile.Read(ref _generatedOverlayEnables);

        public string LastStatus { get { lock (_sync) return _statuses.Count == 0 ? string.Empty : _statuses[^1]; } }
        public string[] Statuses { get { lock (_sync) return _statuses.ToArray(); } }
        public (bool Generate, bool Translate, bool Generating, bool Translating) LastFeatureState { get { lock (_sync) return _featureStates[^1]; } }
        public bool? LastOperationRunning { get { lock (_sync) return _operationRunning.Count == 0 ? null : _operationRunning[^1]; } }
        public bool[] OperationRunningStates { get { lock (_sync) return _operationRunning.ToArray(); } }
        public bool[] CompleteExportStates { get { lock (_sync) return _completeExportStates.ToArray(); } }
        public SubtitleDisplayMode[] DisplayModes { get { lock (_sync) return _displayModes.ToArray(); } }
        public string[] Messages { get { lock (_sync) return _messages.ToArray(); } }
        public string[] ExecutedCommandDescriptions { get { lock (_sync) return _executedCommands.ToArray(); } }

        public void PostToUi(Action action, AiUiPriority priority = AiUiPriority.Normal) => action();
        public string Localize(string key) => key;
        public void BindDocument(SubtitleDocument document) => Document = document;
        public void SetSubtitleDisplayMode(SubtitleDisplayMode displayMode, bool refreshOverlay) { lock (_sync) _displayModes.Add(displayMode); }
        public void ShowSubtitlePanel() => Interlocked.Increment(ref _subtitlePanelShows);
        public void DrawTimeline() => Interlocked.Increment(ref _timelineDraws);
        public void ScheduleSubtitleOverlaySync(bool force = false) => Interlocked.Increment(ref _overlaySyncs);
        public void ScheduleGeneratedSubtitleUiRefresh() => Interlocked.Increment(ref _uiRefreshes);
        public void EnableGeneratedSubtitleOverlay() => Interlocked.Increment(ref _generatedOverlayEnables);
        public void ExecuteSubtitleCommand(IUndoableSubtitleCommand command)
        {
            lock (_sync) _executedCommands.Add(command.Description);
            command.Execute();
        }

        public void SetStatus(string message) { lock (_sync) _statuses.Add(message); }
        public void SetCompleteSubtitleExportState(bool ready) { lock (_sync) _completeExportStates.Add(ready); }
        public void SetAiOperationRunning(bool running) { lock (_sync) _operationRunning.Add(running); }
        public void SetAiFeatureState(bool generateEnabled, bool translateEnabled, bool generationRunning, bool translationRunning)
        {
            lock (_sync) _featureStates.Add((generateEnabled, translateEnabled, generationRunning, translationRunning));
        }

        public Task<SummaryKind?> PickSummaryKindAsync(string title, string header, string primaryText) => Task.FromResult(SummaryKindChoice);
        public Task ShowSummaryDialogAsync(string title, string summary) => Task.CompletedTask;
        public Task ShowMessageAsync(string title, string message)
        {
            lock (_sync) _messages.Add(title + "|" + message);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// Minimal loopback OpenAI-compatible chat endpoint used to drive the real
    /// LlmService translation path without any external service.
    /// </summary>
    private sealed class MockChatServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<int, string, Task<string>> _reply;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly Task _acceptLoop;
        private int _requests;

        public MockChatServer(Func<int, string, Task<string>> reply)
        {
            _reply = reply;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }
        public int RequestCount => Volatile.Read(ref _requests);
        public Uri BaseUri => new($"http://127.0.0.1:{Port}/v1/");

        private async Task AcceptLoopAsync()
        {
            while (!_cancellation.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cancellation.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { break; }
                _ = Task.Run(() => HandleAsync(client));
            }
        }

        private async Task HandleAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var requestLine = await ReadLineAsync(stream).ConfigureAwait(false);
                    if (requestLine is null) return;
                    var contentLength = 0;
                    var chunked = false;
                    while (true)
                    {
                        var line = await ReadLineAsync(stream).ConfigureAwait(false);
                        if (string.IsNullOrEmpty(line)) break;
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            contentLength = int.Parse(line["Content-Length:".Length..].Trim(), CultureInfo.InvariantCulture);
                        else if (line.StartsWith("Transfer-Encoding:", StringComparison.OrdinalIgnoreCase) &&
                                 line.Contains("chunked", StringComparison.OrdinalIgnoreCase))
                            chunked = true;
                    }
                    var body = chunked ? await ReadChunkedBodyAsync(stream).ConfigureAwait(false) : await ReadFixedBodyAsync(stream, contentLength).ConfigureAwait(false);
                    var prompt = ExtractUserPrompt(Encoding.UTF8.GetString(body));
                    var index = Interlocked.Increment(ref _requests);
                    var content = await _reply(index, prompt).ConfigureAwait(false);
                    var payload = JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content } } } });
                    var payloadBytes = Encoding.UTF8.GetBytes(payload);
                    var responseHeader =
                        $"HTTP/1.1 200 OK\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {payloadBytes.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(responseHeader)).ConfigureAwait(false);
                    await stream.WriteAsync(payloadBytes).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
                {
                    // The test may tear the server down while a request is in flight.
                }
            }
        }

        private static async Task<string?> ReadLineAsync(NetworkStream stream)
        {
            var bytes = new List<byte>();
            var single = new byte[1];
            while (true)
            {
                var read = await stream.ReadAsync(single).ConfigureAwait(false);
                if (read == 0) return bytes.Count == 0 ? null : Encoding.ASCII.GetString(bytes.ToArray());
                if (single[0] == '\n')
                {
                    if (bytes.Count > 0 && bytes[^1] == '\r') bytes.RemoveAt(bytes.Count - 1);
                    return Encoding.ASCII.GetString(bytes.ToArray());
                }
                bytes.Add(single[0]);
                if (bytes.Count > 64 * 1024) throw new InvalidDataException("HTTP line too long.");
            }
        }

        private static async Task<byte[]> ReadFixedBodyAsync(NetworkStream stream, int length)
        {
            var body = new byte[length];
            var offset = 0;
            while (offset < length)
            {
                var read = await stream.ReadAsync(body.AsMemory(offset)).ConfigureAwait(false);
                if (read == 0) break;
                offset += read;
            }
            return offset == length ? body : body[..offset];
        }

        private static async Task<byte[]> ReadChunkedBodyAsync(NetworkStream stream)
        {
            var body = new MemoryStream();
            while (true)
            {
                var sizeLine = await ReadLineAsync(stream).ConfigureAwait(false)
                    ?? throw new IOException("Unexpected end of chunked request body.");
                var size = int.Parse(sizeLine.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                if (size == 0)
                {
                    while (!string.IsNullOrEmpty(await ReadLineAsync(stream).ConfigureAwait(false))) { }
                    break;
                }
                var chunk = await ReadFixedBodyAsync(stream, size).ConfigureAwait(false);
                body.Write(chunk, 0, chunk.Length);
                await ReadLineAsync(stream).ConfigureAwait(false);
            }
            return body.ToArray();
        }

        private static string ExtractUserPrompt(string requestBody)
        {
            using var document = JsonDocument.Parse(requestBody);
            var prompt = string.Empty;
            foreach (var message in document.RootElement.GetProperty("messages").EnumerateArray())
            {
                if (message.TryGetProperty("role", out var role) && role.GetString() == "user")
                    prompt = message.TryGetProperty("content", out var content) ? content.GetString() ?? string.Empty : string.Empty;
            }
            return prompt;
        }

        public async ValueTask DisposeAsync()
        {
            _cancellation.Cancel();
            _listener.Stop();
            try { await _acceptLoop.ConfigureAwait(false); }
            catch (Exception swallowed) { AppLog.Swallow(swallowed); }
            _cancellation.Dispose();
        }
    }
}
