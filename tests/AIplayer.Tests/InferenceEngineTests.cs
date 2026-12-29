using System.Text;
using System.Threading.Channels;
using AIplayer.Asr;
using AIplayer.Llm;
using AIplayer.Settings;
using AIplayer.Subtitle;

namespace AIplayer.Tests;

[Collection("GlobalTelemetry")]
public sealed class InferenceEngineTests
{
    [Fact]
    public void ThreadBudgetLeavesHeadroomForPlaybackAndCpuTranslation()
    {
        // 8 cores, Parakeet on CPU next to a CPU translator: 4 threads, leaving cores free.
        Assert.Equal(4, ThreadBudget.AsrThreads(8, AsrModelKind.Parakeet, asrOnGpu: false, translationActive: true, translationOnGpu: false));
        // With translation on the GPU there is no CPU contention, so Parakeet may use 6.
        Assert.Equal(6, ThreadBudget.AsrThreads(8, AsrModelKind.Parakeet, asrOnGpu: false, translationActive: true, translationOnGpu: true));
        // Qwen3 gets half of an 8-core desktop CPU even next to a CPU translator.
        Assert.Equal(4, ThreadBudget.AsrThreads(8, AsrModelKind.CohereTranscribe2, asrOnGpu: false, translationActive: true, translationOnGpu: false));
        Assert.Equal(4, ThreadBudget.AsrThreads(8, AsrModelKind.CohereTranscribe2, asrOnGpu: false, translationActive: false, translationOnGpu: false));
        Assert.Equal(2, ThreadBudget.AsrThreads(4, AsrModelKind.CohereTranscribe2, asrOnGpu: false, translationActive: true, translationOnGpu: false));
        // GPU ASR only needs host threads for plumbing.
        Assert.Equal(4, ThreadBudget.AsrThreads(12, AsrModelKind.Parakeet, asrOnGpu: true, translationActive: true, translationOnGpu: false));
        Assert.Equal(2, ThreadBudget.TranslationThreads(8, translationOnGpu: true));
        Assert.Equal(4, ThreadBudget.TranslationThreads(8, translationOnGpu: false));
        Assert.Equal(4, ThreadBudget.PreprocessQueueCapacity(translationActive: true, translationOnGpu: false));
        Assert.Equal(12, ThreadBudget.PreprocessQueueCapacity(translationActive: false, translationOnGpu: false));
    }

    [Fact]
    public void InferenceMetricsPaceLiveDecodingAndResumeAhead()
    {
        InferenceMetrics.Reset();
        try
        {
            Assert.Equal(600, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.CohereTranscribe2));
            Assert.Equal(1_200, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.Parakeet));
            Assert.Equal(64_000, InferenceMetrics.LiveWindowSamples(AsrModelKind.Parakeet));
            Assert.Equal(192_000, InferenceMetrics.LiveWindowSamples(AsrModelKind.CohereTranscribe2));

            InferenceMetrics.RecordAsr(1_000);
            InferenceMetrics.RecordAsr(2_000);
            Assert.Equal(1_250, InferenceMetrics.AsrMs);
            Assert.Equal(2_000, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.CohereTranscribe2));
            Assert.Equal(2_000, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.Parakeet));

            InferenceMetrics.RecordMt(800);
            Assert.Equal(800, InferenceMetrics.MtMs);
            Assert.Equal(2_460, InferenceMetrics.EstimatedResumeAheadMs(AsrModelKind.Parakeet, translationActive: true));
            Assert.Equal(1_500, InferenceMetrics.EstimatedResumeAheadMs(AsrModelKind.CohereTranscribe2, translationActive: false));
            Assert.Equal(2_460, InferenceMetrics.EstimatedResumeAheadMs(AsrModelKind.CohereTranscribe2, translationActive: true));
            // Extremely slow inference is capped at 3 s.
            for (var index = 0; index < 40; index++) InferenceMetrics.RecordAsr(10_000);
            Assert.Equal(3_000, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.CohereTranscribe2));
            Assert.Equal(3_000, InferenceMetrics.EstimatedResumeAheadMs(AsrModelKind.Parakeet, translationActive: true));

            // RTF: a fast decode notes its speed, and a real-time-near decode widens the live step.
            InferenceMetrics.Reset();
            InferenceMetrics.RecordAsr(500, 10_000);
            Assert.Equal(0.05, InferenceMetrics.AsrRtf, 3);
            Assert.Equal(800, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.CohereTranscribe2));
            Assert.Equal(1_200, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.Parakeet));

            InferenceMetrics.Reset();
            InferenceMetrics.RecordAsr(900, 1_000);
            Assert.Equal(0.9, InferenceMetrics.AsrRtf, 3);
            Assert.Equal(2_160, InferenceMetrics.LiveDecodeIntervalMs(AsrModelKind.CohereTranscribe2));

            InferenceMetrics.RecordMt(500, 100);
            Assert.Equal(200, InferenceMetrics.MtCharactersPerSecond, 3);
            Assert.Equal(200, InferenceMetrics.MtCharactersPerSecond, 3);
        }
        finally
        {
            InferenceMetrics.Reset();
        }
    }

    [Fact]
    public void AsrModelCatalogCoversCohere2BQwen17BAndParakeet()
    {
        Assert.Equal("cohere-transcribe-2-q4_k.gguf", AsrModels.FileNameFor(AsrModelChoice.CohereTranscribe2B));
        Assert.Equal("Qwen3-ASR-1.7B-Q4_K_M.gguf", AsrModels.FileNameFor(AsrModelChoice.Qwen3Asr17B));
        Assert.Equal("parakeet-tdt-0.6b-v3-Q4_K_M.gguf", AsrModels.FileNameFor(AsrModelChoice.ParakeetTdt06B));
        Assert.Equal(AsrModelChoice.Qwen3Asr17B, AsrModels.FromFileName("Qwen3-ASR-1.7B-Q8_0.gguf"));
        Assert.Equal(AsrModelChoice.CohereTranscribe2B, AsrModels.FromFileName("Qwen3-ASR-0.6B-Q4_K_M.gguf"));
        Assert.Equal(AsrModelChoice.ParakeetTdt06B, AsrModels.FromFileName(@"C:\models\parakeet-tdt-0.6b-v3-Q4_K_M.gguf"));
        Assert.Equal(AsrModelKind.CohereTranscribe2, AsrModels.KindOf(AsrModelChoice.CohereTranscribe2B));
        Assert.Equal(AsrModelKind.Qwen3Asr, AsrModels.KindOf(AsrModelChoice.Qwen3Asr17B));
        Assert.Equal(AsrModelKind.Parakeet, AsrModels.KindOf(AsrModelChoice.ParakeetTdt06B));
        Assert.EndsWith("cohere-transcribe-2-q4_k.gguf?download=true", AsrModels.Cohere2B.DownloadUrl);
        Assert.EndsWith("qwen3-asr-1.7b-q4_k.gguf?download=true", AsrModels.Qwen3Asr17B.DownloadUrl);
        Assert.EndsWith("parakeet-tdt-0.6b-v3-q4_k.gguf?download=true", AsrModels.Parakeet.DownloadUrl);
    }

    [Fact]
    public void GgufModelFormatDetectsCohereQwenAndParakeet()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var parakeet = WriteGguf(directory, "parakeet.gguf", "parakeet");
            var cohere = WriteGguf(directory, "cohere.gguf", "cohere_v2");
            var qwen = WriteGguf(directory, "qwen3.gguf", "qwen3asr");
            var unknown = WriteGguf(directory, "other.gguf", "llama");

            Assert.Equal(AsrModelKind.Parakeet, CrispAsrModelFormat.DetectKind(parakeet));
            Assert.Equal(AsrModelKind.CohereTranscribe2, CrispAsrModelFormat.DetectKind(cohere));
            Assert.Equal(AsrModelKind.Qwen3Asr, CrispAsrModelFormat.DetectKind(qwen));
            Assert.Equal(AsrModelKind.Unknown, CrispAsrModelFormat.DetectKind(unknown));
            Assert.True(CrispAsrModelFormat.IsCohereTranscribeModel(cohere));
            Assert.True(CrispAsrModelFormat.IsModelFor(cohere, AsrModelChoice.CohereTranscribe2B));
            Assert.True(CrispAsrModelFormat.IsModelFor(qwen, AsrModelChoice.Qwen3Asr17B));
            Assert.True(CrispAsrModelFormat.IsModelFor(parakeet, AsrModelChoice.ParakeetTdt06B));
            Assert.False(CrispAsrModelFormat.IsModelFor(parakeet, AsrModelChoice.CohereTranscribe2B));

            Assert.Equal(AsrModelKind.Parakeet, CrispAsrModelFormat.ValidateModel(parakeet, AsrModelChoice.ParakeetTdt06B));
            Assert.Equal(AsrModelKind.CohereTranscribe2, CrispAsrModelFormat.ValidateModel(cohere, AsrModelChoice.CohereTranscribe2B));
            Assert.Equal(AsrModelKind.Qwen3Asr, CrispAsrModelFormat.ValidateModel(qwen, AsrModelChoice.Qwen3Asr17B));
            Assert.Throws<InvalidOperationException>(() => CrispAsrModelFormat.ValidateModel(parakeet, AsrModelChoice.CohereTranscribe2B));
            Assert.Throws<InvalidOperationException>(() => CrispAsrModelFormat.ValidateModel(unknown));
            Assert.True(CrispAsrModelFormat.IsGgufFile(parakeet));
            Assert.False(CrispAsrModelFormat.IsGgufFile(Path.Combine(directory, "missing.gguf")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void VoxNexusLanguageMappingHandlesAliasesAndDetection()
    {
        Assert.Equal("zh-Hans", VoxNexusLanguages.ToVoxTarget("Chinese"));
        Assert.Equal("zh-Hans", VoxNexusLanguages.ToVoxTarget("简体中文 (Chinese)"));
        Assert.Equal("zh-Hant", VoxNexusLanguages.ToVoxTarget("Traditional Chinese"));
        Assert.Equal("zh-Hant", VoxNexusLanguages.ToVoxTarget("Cantonese"));
        Assert.Equal("ko", VoxNexusLanguages.ToVoxTarget("Korean"));
        Assert.Equal("fil", VoxNexusLanguages.ToVoxTarget("Filipino"));
        Assert.Equal("zh-Hans", VoxNexusLanguages.ToVoxSource("<|zh|>"));
        Assert.Equal("zh-Hant", VoxNexusLanguages.ToVoxSource("yue"));
        Assert.Equal("zh-Hans", VoxNexusLanguages.ToVoxSource("cmn_Hans"));
        Assert.Equal("fil", VoxNexusLanguages.ToVoxSource("tl"));

        Assert.Equal("zh-Hans", VoxNexusLanguages.DetectSourceLanguage("请问最近的地铁站在哪里？"));
        Assert.Equal("ja", VoxNexusLanguages.DetectSourceLanguage("こんにちは世界"));
        Assert.Equal("ko", VoxNexusLanguages.DetectSourceLanguage("안녕하세요"));
        Assert.Equal("ru", VoxNexusLanguages.DetectSourceLanguage("Привет, как дела?"));
        Assert.Equal("uk", VoxNexusLanguages.DetectSourceLanguage("Привіт, як справи?"));
        Assert.Equal("fr", VoxNexusLanguages.DetectSourceLanguage("Le chat est dans la maison avec vous"));
        Assert.Equal("de", VoxNexusLanguages.DetectSourceLanguage("Der Hund und die Katze sind nicht da"));
        Assert.Equal("en", VoxNexusLanguages.DetectSourceLanguage("Where is the nearest station?"));
    }

    [Fact]
    public void VoxNexusSplitsLongLinesOnNaturalBoundaries()
    {
        var sentence = string.Join(" ", Enumerable.Repeat("This is a complete subtitle clause.", 6));
        var pieces = VoxNexusTranslationEngine.SplitLine(sentence, 80);
        Assert.True(pieces.Count > 1);
        Assert.All(pieces, piece => Assert.True(piece.Length <= 80));
        Assert.Equal(sentence.Replace(" ", string.Empty), string.Concat(pieces).Replace(" ", string.Empty));

        var chinese = new string('好', 300);
        var cjkPieces = VoxNexusTranslationEngine.SplitLine(chinese, 120);
        Assert.Equal([120, 120, 60], cjkPieces.Select(piece => piece.Length));
    }

    [Fact]
    public void VoxNexusLaunchArgumentsEnableGpuOffloadWhenRequested()
    {
        var cpu = new VoxNexusLaunchOptions("cli.exe", "model.gguf", "zh-Hans", "en", UseGpu: false, Threads: 4).BuildArguments();
        var gpu = new VoxNexusLaunchOptions("cli.exe", "model.gguf", "zh-Hans", "en", UseGpu: true, Threads: 2).BuildArguments();
        Assert.Contains("--threads", cpu);
        Assert.DoesNotContain("--n-gpu-layers", cpu);
        Assert.Equal("-1", gpu[gpu.ToList().IndexOf("--n-gpu-layers") + 1]);
        Assert.Contains("-s", gpu);
        Assert.Contains("zh-Hans", gpu);
    }

    [Fact]
    public async Task VoxNexusEngineReusesWorkerAndRepliesWithProtocolLine()
    {
        var (directory, options) = CreateVoxNexusOptions(VoxNexusAcceleration.Cpu);
        var launches = new List<VoxNexusLaunchOptions>();
        var engine = new VoxNexusTranslationEngine(options, launch =>
        {
            launches.Add(launch);
            return new FakeVoxNexusProcess((line, _) => $"EN:{line}");
        });
        try
        {
            var first = await engine.TranslateAsync("你好", "zh", "English", null, CancellationToken.None);
            var second = await engine.TranslateAsync("世界", "zh", "English", null, CancellationToken.None);

            Assert.Equal("EN:你好", first);
            Assert.Equal("EN:世界", second);
            Assert.Single(launches);
            Assert.Equal("zh-Hans", launches[0].Source);
            Assert.Equal("en", launches[0].Target);
            Assert.False(launches[0].UseGpu);
        }
        finally
        {
            engine.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task VoxNexusEngineSkipsWorkerForSameLanguageAndSplitsLongText()
    {
        var (directory, options) = CreateVoxNexusOptions(VoxNexusAcceleration.Cpu);
        var launches = 0;
        var engine = new VoxNexusTranslationEngine(options, _ =>
        {
            Interlocked.Increment(ref launches);
            return new FakeVoxNexusProcess((line, _) => line);
        });
        try
        {
            var same = await engine.TranslateAsync("你好世界", "zh", "Chinese", null, CancellationToken.None);
            Assert.Equal("你好世界", same);
            Assert.Equal(0, launches);

            var longText = string.Join(" ", Enumerable.Repeat("word", 40));
            var result = await engine.TranslateAsync(longText, "en", "German", null, CancellationToken.None);
            Assert.Equal(longText.Replace("  ", " "), result);
            Assert.Equal(1, launches);
        }
        finally
        {
            engine.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task VoxNexusEngineRespawnsDeadWorkerAndRetriesOnce()
    {
        var (directory, options) = CreateVoxNexusOptions(VoxNexusAcceleration.Cpu);
        var launches = 0;
        var engine = new VoxNexusTranslationEngine(options, _ =>
        {
            var attempt = Interlocked.Increment(ref launches);
            return new FakeVoxNexusProcess((line, process) =>
            {
                if (attempt == 1) { process.Exit(); return null; }
                return "OK:" + line;
            });
        });
        try
        {
            var result = await engine.TranslateAsync("hello", "en", "German", null, CancellationToken.None);
            Assert.Equal("OK:hello", result);
            Assert.Equal(2, launches);
        }
        finally
        {
            engine.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task VoxNexusEngineFallsBackToCpuWhenExplicitGpuWorkerFails()
    {
        var (directory, options) = CreateVoxNexusOptions(VoxNexusAcceleration.Gpu);
        var launches = new List<VoxNexusLaunchOptions>();
        var engine = new VoxNexusTranslationEngine(options, launch =>
        {
            launches.Add(launch);
            return new FakeVoxNexusProcess((line, process) =>
            {
                if (launch.UseGpu) { process.Exit(); return null; }
                return "OK:" + line;
            });
        });
        try
        {
            var result = await engine.TranslateAsync("hello", "en", "German", null, CancellationToken.None);
            Assert.Equal("OK:hello", result);
            Assert.True(launches[0].UseGpu);
            Assert.False(launches[1].UseGpu);
            Assert.Equal("CPU (GPU unavailable)", engine.AccelerationLabel);
        }
        finally
        {
            engine.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task VoxNexusEngineCancellationKillsBlockedWorker()
    {
        var (directory, options) = CreateVoxNexusOptions(VoxNexusAcceleration.Cpu);
        FakeVoxNexusProcess? process = null;
        var engine = new VoxNexusTranslationEngine(options, _ => process = new FakeVoxNexusProcess((_, _) => null));
        try
        {
            using var cancellation = new CancellationTokenSource(150);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                engine.TranslateAsync("hello", "en", "German", null, cancellation.Token));
            Assert.NotNull(process);
            Assert.True(process!.Killed);
        }
        finally
        {
            engine.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task VoxNexusEngineDoesNotEvictActiveWorkersWhenPoolIsFull()
    {
        var (directory, options) = CreateVoxNexusOptions(VoxNexusAcceleration.Cpu);
        var launches = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new VoxNexusTranslationEngine(options, launch =>
        {
            Interlocked.Increment(ref launches);
            return FakeVoxNexusProcess.CreateAsync(async (line, _) =>
            {
                // Keep every worker busy until all four language pairs have
                // been requested; a fourth pair must not evict active workers.
                await release.Task.ConfigureAwait(false);
                return $"{launch.Target}:{line}";
            });
        });
        try
        {
            string[] targets = ["German", "French", "Spanish", "Italian"];
            var tasks = targets
                .Select(target => Task.Run(() => engine.TranslateAsync("hello world", "en", target, null, CancellationToken.None)))
                .ToArray();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (Volatile.Read(ref launches) < 4 && DateTime.UtcNow < deadline) await Task.Delay(20);
            Assert.Equal(4, launches);
            release.SetResult();
            var results = await Task.WhenAll(tasks);

            Assert.Equal(4, launches);
            Assert.All(results, result => Assert.EndsWith(":hello world", result));
            Assert.Equal(4, results.Distinct().Count());
        }
        finally
        {
            engine.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task LlmServiceRoutesVoxNexusTranslationCuesWithoutJsonPrompt()
    {
        var translator = new FakeVoxTranslator(text => "T:" + text);
        var provider = new VoxNexusProvider(translator);
        var service = new LlmService(provider, LlmSettings.DefaultVoxNexusModel);
        var first = new SubtitleCue { StartMicroseconds = 1_000_000, EndMicroseconds = 2_000_000, Text = "Hello" };
        var second = new SubtitleCue { StartMicroseconds = 3_000_000, EndMicroseconds = 4_000_000, Text = "World" };
        var batches = new List<TranslationBatch>();

        var result = await service.TranslateAsync([first, second], "Korean",
            batchCompleted: (batch, _) => { batches.Add(batch); return Task.CompletedTask; });

        Assert.Equal("T:Hello", result[first.Id]);
        Assert.Equal("World", result[second.Id]);
        // Fragments "Hello" and "World" are one complete sentence, so the dedicated
        // translator receives one request instead of two isolated fragments.
        var call = Assert.Single(translator.Calls);
        Assert.Equal("Hello World", call.Text);
        Assert.Equal("Korean", call.Target);
        var batch = Assert.Single(batches);
        Assert.Equal(2, batch.Completed);
        Assert.Equal(2, batch.Total);
        Assert.Equal(2, batch.Items.Count);
        Assert.Equal(1_000_000, first.StartMicroseconds);
        Assert.Equal(4_000_000, second.EndMicroseconds);
    }

    [Fact]
    public async Task LlmServiceRoutesVoxNexusLiveStreamingAndRejectsUnsupportedTasks()
    {
        var translator = new FakeVoxTranslator(text => "live:" + text);
        var provider = new VoxNexusProvider(translator);
        var service = new LlmService(provider, LlmSettings.DefaultVoxNexusModel);
        var streamed = new List<string>();

        var live = await service.TranslateLiveAsync("Hello there", string.Empty, string.Empty, "Japanese",
            new InlineProgress(streamed.Add), CancellationToken.None);
        Assert.Equal("live:Hello there", live);
        Assert.Equal(["live:Hello there"], streamed);

        var text = await service.TranslateTextAsync("OCR text", "Korean", CancellationToken.None);
        Assert.Equal("live:OCR text", text);

        await Assert.ThrowsAsync<NotSupportedException>(() => service.SummarizeAsync(
            [new SubtitleCue { StartMicroseconds = 0, EndMicroseconds = 1_000_000, Text = "Hello" }],
            SummaryKind.Short, "Korean"));
        await Assert.ThrowsAsync<NotSupportedException>(() => service.RecognizeAndTranslateImageAsync(new byte[] { 1, 2, 3 }, "Korean"));
    }

    [Fact]
    public async Task LlmProviderFactoryTreatsVoxNexusAsKeylessLocalProvider()
    {
        var factory = new LlmProviderFactory(new NullCredentials());
        var provider = factory.Create(new LlmSettings
        {
            Provider = "VoxNexus",
            VoxNexusAcceleration = VoxNexusAcceleration.Cpu
        });
        var vox = Assert.IsType<VoxNexusProvider>(provider);
        Assert.Equal("VoxNexus", vox.Id);
        var models = await vox.GetModelsAsync();
        Assert.Equal(LlmSettings.DefaultVoxNexusModel, models[0].Id);
        await Assert.ThrowsAsync<NotSupportedException>(() => vox.GenerateAsync("m", "s", "u", new LlmGenerationOptions()));
    }

    private static (string Directory, VoxNexusRuntimeOptions Options) CreateVoxNexusOptions(VoxNexusAcceleration acceleration)
    {
        var directory = Path.Combine(Path.GetTempPath(), "AIplayer.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, "voxnexus-mt-cli.exe"), [0]);
        var model = Path.Combine(directory, "VoxNexus-MT-0.6B-Q4_0.gguf");
        File.WriteAllBytes(model, Encoding.ASCII.GetBytes("GGUF"));
        return (directory, new VoxNexusRuntimeOptions
        {
            RuntimeDirectory = directory,
            ModelPath = model,
            Acceleration = acceleration,
            Threads = 2
        });
    }

    private static string WriteGguf(string directory, string fileName, string architecture)
    {
        var path = Path.Combine(directory, fileName);
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: false);
        writer.Write(0x46554747u); // GGUF
        writer.Write(3u);          // version
        writer.Write(0UL);         // tensor count
        writer.Write(1UL);         // metadata count
        WriteGgufString(writer, "general.architecture");
        writer.Write(8u);          // string
        WriteGgufString(writer, architecture);
        return path;
    }

    private static void WriteGgufString(BinaryWriter writer, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        writer.Write((ulong)bytes.Length);
        writer.Write(bytes);
    }

    private sealed class InlineProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    private sealed class NullCredentials : AIplayer.Network.ICredentialService
    {
        public void Save(string identifier, string username, string secret) { }
        public (string Username, string Secret)? Read(string identifier) => null;
        public bool Delete(string identifier) => true;
    }

    private sealed class FakeVoxTranslator(Func<string, string> map) : IVoxNexusTranslator
    {
        public string AccelerationLabel => "CPU";
        public List<(string Text, string? Source, string Target)> Calls { get; } = [];

        public Task<string> TranslateAsync(string text, string? sourceLanguage, string targetLanguage, Action<string>? onDelta, CancellationToken cancellationToken)
        {
            Calls.Add((text, sourceLanguage, targetLanguage));
            var result = map(text);
            onDelta?.Invoke(result);
            return Task.FromResult(result);
        }
    }

    private sealed class FakeVoxNexusProcess : IVoxNexusWorkerProcess
    {
        private readonly QueueTextReader _stdout = new();
        private readonly LineSinkStream _sink = new();
        private readonly StreamWriter _stdin;
        private readonly Func<string, FakeVoxNexusProcess, string?> _respond;
        private int _exited;

        public FakeVoxNexusProcess(Func<string, FakeVoxNexusProcess, string?> respond)
        {
            _respond = respond;
            _stdin = new StreamWriter(_sink, new UTF8Encoding(false));
            StandardError = new StringReader(string.Empty);
            _sink.LineReceived += line =>
            {
                var reply = _respond(line, this);
                if (reply is not null) _stdout.Push(reply);
            };
        }

        public static FakeVoxNexusProcess CreateAsync(Func<string, FakeVoxNexusProcess, Task<string?>> respondAsync)
        {
            var process = new FakeVoxNexusProcess((_, _) => null);
            process._sink.LineReceived += line => _ = Task.Run(async () =>
            {
                var reply = await respondAsync(line, process).ConfigureAwait(false);
                if (reply is not null) process._stdout.Push(reply);
            });
            return process;
        }

        public bool Killed { get; private set; }
        public bool HasExited => Volatile.Read(ref _exited) != 0;
        public StreamWriter StandardInput => _stdin;
        public TextReader StandardOutput => _stdout;
        public TextReader StandardError { get; }
        public bool WaitForExit(int milliseconds) => true;

        public void Exit()
        {
            Interlocked.Exchange(ref _exited, 1);
            _stdout.Complete();
        }

        public void Kill()
        {
            Killed = true;
            Exit();
        }

        public void Dispose() { }
    }

    private sealed class LineSinkStream : Stream
    {
        private readonly MemoryStream _pending = new();
        public event Action<string>? LineReceived;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => 0;
        public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) { }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            foreach (var value in buffer)
            {
                if (value == (byte)'\n') Emit();
                else _pending.WriteByte(value);
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer.AsSpan(offset, count));
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        private void Emit()
        {
            var line = Encoding.UTF8.GetString(_pending.ToArray()).TrimEnd('\r');
            _pending.SetLength(0);
            if (line.Length > 0) LineReceived?.Invoke(line);
        }
    }

    private sealed class QueueTextReader : TextReader
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        public void Push(string line) => _lines.Writer.TryWrite(line);
        public void Complete() => _lines.Writer.TryComplete();

        public override string? ReadLine()
        {
            try
            {
                var reader = _lines.Reader;
                return reader.ReadAsync().AsTask().GetAwaiter().GetResult();
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        public override Task<string?> ReadLineAsync() => Task.Run(ReadLine);
    }
}
