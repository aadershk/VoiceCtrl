using System.Diagnostics;
using NAudio.Wave;
using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Tools.AccuracyBench;

/// <summary>
/// The <c>tcpp-*</c> pipelines (4.1 · 34): Handy's engine (<see cref="TranscribeCppEngine"/>) as the
/// speech model, and everything else the app's own: the pause cuts, the silence trim, the piece
/// join, the rules and the Dictionary. Only the engine differs from the sherpa-onnx pipelines, so
/// the rows compare like for like.
/// </summary>
/// <remarks>
/// VOICECTRL_BENCH_THREADS sets the session's threads, unclamped (0 = every logical CPU, Handy's
/// default); VOICECTRL_BENCH_TCPP_GPU = 1 allows Vulkan; VOICECTRL_BENCH_TCPP_VOCAB = 0 keeps the
/// Dictionary out of Whisper's vocabulary (Parakeet takes none in transcribe.cpp).
/// </remarks>
internal sealed class TcppTranscriptionClient : ITranscriptionClient, ILiveTranscription
{
    public static readonly IReadOnlyDictionary<string, string> Models = new Dictionary<string, string>
    {
        ["tcpp-parakeet-v2"] = "parakeet-tdt-0.6b-v2-Q8_0.gguf",
        ["tcpp-parakeet-unified"] = "parakeet-unified-en-0.6b-Q8_0.gguf",
        ["tcpp-parakeet-v3"] = "parakeet-tdt-0.6b-v3-Q8_0.gguf",
        ["tcpp-parakeet-ultra"] = "parakeet-ultra-Q8_0.gguf",
        ["tcpp-whisper-turbo"] = "whisper-large-v3-turbo-Q8_0.gguf",
    };

    private readonly string _modelPath;
    private readonly int _threads;
    private readonly bool _gpu;
    private readonly IReadOnlyList<string> _vocabulary;
    private readonly LocalTranscriptionClient _rules;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private TranscribeCppEngine? _engine;

    public TcppTranscriptionClient(string pipeline, AppConfig config, PersonalizationStore personalization)
    {
        _modelPath = ModelPath(pipeline);
        _threads = int.TryParse(Environment.GetEnvironmentVariable("VOICECTRL_BENCH_THREADS"), out int n) ? n : config.LocalNumThreads;
        _gpu = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_TCPP_GPU") == "1";
        bool whisper = pipeline.Contains("whisper", StringComparison.Ordinal);
        _vocabulary = whisper && Environment.GetEnvironmentVariable("VOICECTRL_BENCH_TCPP_VOCAB") != "0"
            ? personalization.Dictionary.Select(entry => entry.Word).ToList()
            : [];

        // The rules, Dictionary and built-in list run exactly as for sherpa; this client never loads a sherpa model.
        _rules = new LocalTranscriptionClient(config, personalization: personalization, smartCleanup: Runner.CreateSmartCleanup(),
            foregroundProcessName: () => null,
            builtInVocabulary: Environment.GetEnvironmentVariable("VOICECTRL_BENCH_BUILTIN") == "1" ? () => BuiltInVocabulary.Shared : null);
    }

    public static string ModelPath(string pipeline) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceCtrlBench", "models", "tcpp", Models[pipeline]);

    /// <summary>The loaded engine, for the stream bench.</summary>
    public TranscribeCppEngine Engine => _engine ?? throw new InvalidOperationException("Prewarm first.");

    public LocalTranscriptionClient Rules => _rules;

    public async Task PrewarmConnectionAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (_engine is null)
            {
                var clock = Stopwatch.StartNew();
                _engine = await Task.Run(() => new TranscribeCppEngine(_modelPath, _threads, _gpu), cancellationToken);
                Console.WriteLine($"transcribe.cpp {TranscribeCppEngine.Version}: {Path.GetFileName(_modelPath)} on {_engine.Backend}, " +
                    $"{_threads} threads, loaded in {clock.ElapsedMilliseconds} ms{(_vocabulary.Count > 0 ? $", {_vocabulary.Count} vocabulary terms" : "")}");
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<string?> TranscribeAsync(byte[] wavBytes, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CutPiece> pieces = PauseCutter.Split(ReadSamples(wavBytes), CutRules.Current);
        var texts = new List<string>();
        foreach (CutPiece piece in pieces.Where(piece => piece.HasSpeech || pieces.Count == 1))
        {
            texts.Add(await DecodePieceAsync(piece.Samples, cancellationToken));
        }

        return await FinishAsync(texts, cancellationToken);
    }

    private async Task<string?> FinishAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        string raw = PieceJoiner.Join(texts, BuiltInVocabulary.Empty.IsOrdinaryWord);
        return string.IsNullOrWhiteSpace(raw) ? null : await _rules.TranscribeRecordedAsync(raw, cancellationToken);
    }

    private async Task<string> DecodePieceAsync(float[] piece, CancellationToken cancellationToken)
    {
        float[] samples = SpeechConditioner.Condition(piece, SpeechConditioner.AppDefault);
        await PrewarmConnectionAsync(cancellationToken);
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return _engine!.Run(samples, _vocabulary);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>The app's live path with this engine: pieces decoded as they are cut while the clip is fed.</summary>
    public ILiveTranscript BeginLive() => new Live(this);

    private sealed class Live(TcppTranscriptionClient owner) : ILiveTranscript
    {
        private readonly LivePieces _pieces = new(owner.DecodePieceAsync, CutRules.Current);

        public void Feed(float[] samples) => _pieces.Feed(samples);

        public async Task<string?> TranscribeAsync(byte[] wavBytes, CancellationToken cancellationToken) =>
            await _pieces.FinishAsync(cancellationToken) is { } texts
                ? await owner.FinishAsync(texts, cancellationToken)
                : await owner.TranscribeAsync(wavBytes, cancellationToken);

        public void Dispose() => _pieces.Dispose();
    }

    internal static float[] ReadSamples(byte[] wavBytes)
    {
        using var reader = new WaveFileReader(new MemoryStream(wavBytes));
        ISampleProvider provider = reader.ToSampleProvider();
        var samples = new float[reader.SampleCount];
        int read = provider.Read(samples, 0, samples.Length);
        return samples[..read];
    }

    public void Dispose()
    {
        _engine?.Dispose();
        _rules.Dispose();
        _lock.Dispose();
    }
}

/// <summary>
/// Parakeet Unified's own streaming in transcribe.cpp (4.1 · 34, recipe (b)): each long Dictation is
/// fed in 160 ms slices at the pace it was spoken, as Handy does, and timed from the last slice to the
/// finished text. The process's CPU time while feeding shows what streaming costs while a person talks.
/// </summary>
internal static class StreamBench
{
    private const int Rate = 16000;
    private const int Slice = Rate * 160 / 1000;

    public static async Task<int> RunAsync(ScriptSet set, string pipeline, bool withDictionary, int clipsPerDictation, int maxDictations)
    {
        List<LiveBench.LongClip> clips = LiveBench.JoinClips(set, clipsPerDictation, maxDictations);
        PersonalizationStore personalization = withDictionary ? Runner.BuildBenchDictionary(set) : PersonalizationStore.Empty;
        using var client = new TcppTranscriptionClient(pipeline, Runner.BenchConfig(), personalization);
        await client.PrewarmConnectionAsync();

        var waits = new List<double>();
        var busy = new List<double>();
        WordErrors errors = default;
        foreach (LiveBench.LongClip clip in clips)
        {
            Process self = Process.GetCurrentProcess();
            TimeSpan cpuBefore = self.TotalProcessorTime;
            var clock = Stopwatch.StartNew();
            client.Engine.StreamBegin();
            int fed = 0;
            while (fed < clip.Samples.Length)
            {
                int due = Math.Min(clip.Samples.Length, (int)(clock.Elapsed.TotalSeconds * Rate));
                while (fed + Slice <= due || (due == clip.Samples.Length && fed < due))
                {
                    int count = Math.Min(Slice, clip.Samples.Length - fed);
                    client.Engine.StreamFeed(clip.Samples[fed..(fed + count)]);
                    fed += count;
                }

                await Task.Delay(5);
            }

            double talked = clock.Elapsed.TotalSeconds;
            self.Refresh();
            double cpuWhileTalking = (self.TotalProcessorTime - cpuBefore).TotalSeconds;
            string raw = client.Engine.StreamFinalize();
            string text = await client.Rules.TranscribeRecordedAsync(raw, CancellationToken.None);
            double wait = clock.Elapsed.TotalSeconds - talked;

            WordErrors clipErrors = TextScoring.Compare(clip.Reference, text);
            errors += clipErrors;
            waits.Add(wait);
            busy.Add(cpuWhileTalking / talked);
            Console.WriteLine($"  {clip.Name}  {clip.Seconds,5:0.0} s  WER {clipErrors.Rate,6:P1}  wait {wait,4:0.00} s  " +
                $"CPU while talking {cpuWhileTalking / talked,4:0.0} cores ({cpuWhileTalking / talked / Environment.ProcessorCount,4:P0} of {Environment.ProcessorCount})");
        }

        waits.Sort();
        busy.Sort();
        Console.WriteLine();
        Console.WriteLine($"| Streaming {pipeline}{(withDictionary ? "+dict" : "")} | WER {errors.Rate:P1} ({errors.Substitutions}/{errors.Deletions}/{errors.Insertions}) " +
            $"| wait median {waits[waits.Count / 2]:0.00} s (max {waits[^1]:0.00}) | CPU while talking median {busy[busy.Count / 2]:0.0} cores of {Environment.ProcessorCount} |");
        return 0;
    }
}
