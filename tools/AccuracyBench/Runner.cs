using System.Diagnostics;
using System.Text.Json;
using NAudio.Wave;
using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Tools.AccuracyBench;

public sealed record ClipResult(string Id, string? Hypothesis, double LatencyMs, double AudioSeconds, string? Error);

public sealed record RunResult(string Pipeline, bool WithDictionary, DateTime StartedUtc, IReadOnlyList<ClipResult> Clips)
{
    public string Name => Pipeline + (WithDictionary ? "+dict" : string.Empty);
}

/// <summary>
/// Replays the recorded clips through one of the app's real transcription clients, the same classes
/// the app builds, so a number here is a number the app would produce. Pipelines: parakeet-v2
/// (English), parakeet-v3 (European), whisper-turbo (all languages), qwen3-asr (All languages candidate), gemini (Online).
/// </summary>
public static class Runner
{
    public static readonly string[] Pipelines =
    [
        "parakeet-v2", "parakeet-v3", "whisper-turbo", "qwen3-asr", "gemini",

        // 4.1 · 34: Parakeet Unified and Ultra on sherpa-onnx, and every model on Handy's engine.
        "parakeet-unified", "parakeet-unified-greedy", "parakeet-ultra", .. TcppTranscriptionClient.Models.Keys,
    ];

    /// <summary>VOICECTRL_BENCH_CONDITIONING = none | trim | gain | trim+gain (default: what the app ships).</summary>
    private static SpeechConditioning Conditioning => Environment.GetEnvironmentVariable("VOICECTRL_BENCH_CONDITIONING") switch
    {
        "none" => SpeechConditioning.None,
        "trim" => SpeechConditioning.TrimSilence,
        "gain" => SpeechConditioning.NormalizeGain,
        "trim+gain" => SpeechConditioning.TrimSilence | SpeechConditioning.NormalizeGain,
        _ => SpeechConditioner.AppDefault,
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task<int> RunAsync(ScriptSet set, string pipeline, bool withDictionary)
    {
        if (!Pipelines.Contains(pipeline))
        {
            Console.Error.WriteLine("Unknown pipeline. Choose one of: " + string.Join(", ", Pipelines));
            return 2;
        }

        List<TestScript> scripts = set.Scripts.Where(s => File.Exists(set.AudioPath(s))).ToList();
        if (scripts.Count == 0)
        {
            Console.Error.WriteLine("No recorded clips under " + set.AudioDirectory + ". Run `record` first.");
            return 2;
        }

        PersonalizationStore personalization = withDictionary ? BuildBenchDictionary(set) : PersonalizationStore.Empty;
        string geminiKey = pipeline == "gemini" ? ReadGeminiKey() : string.Empty;
        if (pipeline == "gemini" && !AppConfig.IsUsableApiKey(geminiKey))
        {
            Console.Error.WriteLine("No Gemini key: set GEMINI_API_KEY or save one in VoiceCtrl's Settings.");
            return 2;
        }

        ApplyBenchCuts();
        AppConfig config = BenchConfig(geminiKey);
        using ITranscriptionClient client = CreateClient(pipeline, config, personalization);

        Console.WriteLine($"{pipeline}{(withDictionary ? "+dict" : string.Empty)}: loading...");
        await client.PrewarmConnectionAsync();

        // One throwaway decode so the first scored clip is not charged for lazy native start-up.
        await TryTranscribeAsync(client, File.ReadAllBytes(set.AudioPath(scripts[0])));

        var clips = new List<ClipResult>();
        foreach (TestScript script in scripts)
        {
            byte[] wav = File.ReadAllBytes(set.AudioPath(script));
            double seconds = AudioSeconds(wav);

            var timer = Stopwatch.StartNew();
            (string? text, string? error) = await TryTranscribeAsync(client, wav);
            timer.Stop();

            clips.Add(new ClipResult(script.Id, text, timer.Elapsed.TotalMilliseconds, seconds, error));
            Console.WriteLine($"  {script.Id}  {timer.Elapsed.TotalSeconds,5:0.0} s for {seconds,4:0.0} s of audio{(error is null ? string.Empty : "  ERROR " + error)}");

            if (pipeline == "gemini")
            {
                await Task.Delay(1000);
            }
        }

        var result = new RunResult(pipeline, withDictionary, DateTime.UtcNow, clips);
        Directory.CreateDirectory(set.RunsDirectory);
        string label = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_LABEL") is { Length: > 0 } l ? "-" + l : string.Empty;
        string file = Path.Combine(set.RunsDirectory, result.Name + label + ".json");
        File.WriteAllText(file, JsonSerializer.Serialize(result, Json));
        Console.WriteLine("Wrote " + file);
        return 0;
    }

    /// <summary>
    /// Every .wav in <paramref name="folder"/> through the pipeline, in name order, and the texts as a
    /// JSON map of file name to text in <paramref name="outFile"/>. For clips that are not the test set:
    /// the owner's Dictations cut where the app cut them (4.1 · 61), scored by whoever made them.
    /// </summary>
    public static async Task<int> RunFilesAsync(string pipeline, string folder, string outFile)
    {
        string[] files = Directory.GetFiles(folder, "*.wav").Order(StringComparer.Ordinal).ToArray();
        string geminiKey = pipeline == "gemini" ? ReadGeminiKey() : string.Empty;
        if (!Pipelines.Contains(pipeline) || files.Length == 0 || (pipeline == "gemini" && !AppConfig.IsUsableApiKey(geminiKey)))
        {
            Console.Error.WriteLine($"Need a pipeline (gemini needs a key) and .wav files in {folder}.");
            return 2;
        }

        ApplyBenchCuts();
        using ITranscriptionClient client = CreateClient(pipeline, BenchConfig(geminiKey), PersonalizationStore.Empty);
        await client.PrewarmConnectionAsync();
        if (pipeline != "gemini")
        {
            await TryTranscribeAsync(client, File.ReadAllBytes(files[0]));
        }

        var texts = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            byte[] audio = File.ReadAllBytes(file);
            long started = Stopwatch.GetTimestamp();
            (string? text, string? error) = await TryTranscribeAsync(client, audio);
            texts[Path.GetFileName(file)] = text ?? "ERROR " + error;
            Console.WriteLine($"  {Path.GetFileName(file)}  {Stopwatch.GetElapsedTime(started).TotalMilliseconds,6:F0} ms  {texts[Path.GetFileName(file)]}");
            if (pipeline == "gemini")
            {
                await Task.Delay(1000);
            }
        }

        File.WriteAllText(outFile, JsonSerializer.Serialize(texts, Json));
        Console.WriteLine("Wrote " + outFile);
        return 0;
    }

    /// <summary>
    /// Re-applies the current Dictionary corrector to the saved raw transcripts of a no-dictionary
    /// run, with no audio and no model: the quick loop for tuning the corrector. Prints the scored
    /// row beside the saved +dict run; it saves nothing, so the baseline stays the baseline.
    /// </summary>
    public static int Replay(ScriptSet set, string pipeline)
    {
        RunResult? raw = LoadRuns(set).FirstOrDefault(r => r.Pipeline == pipeline && !r.WithDictionary);
        if (raw is null)
        {
            Console.Error.WriteLine($"No saved {pipeline} run to replay. Run `run {pipeline}` first.");
            return 2;
        }

        // VOICECTRL_BENCH_DICT=none replays with no personal Dictionary (the out-of-the-box case);
        // VOICECTRL_BENCH_BUILTIN=1 adds the built-in vocabulary (ticket 36b) after it.
        bool noDictionary = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_DICT") == "none";
        bool builtIn = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_BUILTIN") == "1";
        PersonalizationStore personalization = BuildBenchDictionary(set);
        IReadOnlyList<DictionaryEntry> dictionary = noDictionary ? [] : personalization.Dictionary;
        IReadOnlyCollection<string> personalWords = dictionary.Select(entry => entry.Word).ToList();
        if (double.TryParse(Environment.GetEnvironmentVariable("VOICECTRL_BENCH_POP"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double share))
        {
            BuiltInVocabulary.RewriteShare = share;
        }

        var loadClock = Stopwatch.StartNew();
        BuiltInVocabulary vocabulary = builtIn ? BuiltInVocabulary.Shared : BuiltInVocabulary.Empty;
        if (builtIn)
        {
            Console.WriteLine($"[builtin] {vocabulary.TermCount} terms, loaded and indexed in {loadClock.ElapsedMilliseconds} ms, {GC.GetTotalMemory(true) / 1_000_000} MB managed heap");
        }


        // VOICECTRL_BENCH_ORDINARY=0 replays without the ordinary-English guard (4.0's corrector).
        Func<string, bool>? isOrdinaryWord = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_ORDINARY") == "0"
            ? null
            : BuiltInVocabulary.Shared.IsOrdinaryWord;

        var corrected = new List<ClipResult>();
        foreach (ClipResult clip in raw.Clips)
        {
            if (clip.Hypothesis is null)
            {
                corrected.Add(clip);
                continue;
            }

            string personal = DictionaryCorrector.Apply(clip.Hypothesis, dictionary, isOrdinaryWord);
            string final = vocabulary.Apply(personal, personalWords);
            if (builtIn && final != personal)
            {
                Console.WriteLine($"[builtin] {clip.Id}: {personal}{Environment.NewLine}          -> {final}");
            }

            corrected.Add(clip with { Hypothesis = final });
        }

        var replayed = new RunResult(pipeline + "-replay" + (builtIn ? "+builtin" : "") + (noDictionary ? "-nodict" : ""), !noDictionary, DateTime.UtcNow, corrected);
        var saved = LoadRuns(set).Where(r => r.Pipeline == pipeline).ToList();
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "VoiceCtrlBench", "replay-" + pipeline + ".json"), JsonSerializer.Serialize(replayed, Json));
        Console.WriteLine(Scorer.Report(set, [.. saved, replayed]));
        return 0;
    }

    /// <summary>The saved runs; with a <paramref name="filter"/>, only those whose file name holds it,
    /// each named by its file so labelled runs of one pipeline can be told apart.</summary>
    public static IReadOnlyList<RunResult> LoadRuns(ScriptSet set, string? filter = null) =>
        Directory.Exists(set.RunsDirectory)
            ? Directory.GetFiles(set.RunsDirectory, "*.json").Order(StringComparer.Ordinal)
                .Where(f => filter is null || Path.GetFileName(f).Contains(filter, StringComparison.Ordinal))
                .Select(f => (File: f, Run: JsonSerializer.Deserialize<RunResult>(File.ReadAllText(f))!))
                .Select(r => filter is null ? r.Run : r.Run with { Pipeline = Path.GetFileNameWithoutExtension(r.File).Replace("+dict", "") })
                .ToList()
            : [];

    /// <summary>VOICECTRL_BENCH_CUTS = off decodes every clip whole, as 4.0 and 4.1 before ticket 16
    /// did (Whisper still in 28 s parts); anything else cuts at pauses as the app does.</summary>
    internal static void ApplyBenchCuts()
    {
        string? cuts = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_CUTS");
        if (cuts == "off")
        {
            CutRules.Current = WholeClips;
        }
        else if (cuts?.Split(',') is { Length: 5 } seconds)
        {
            // min piece, long pause, short pause after, short pause, max piece, in seconds
            TimeSpan[] s = seconds.Select(v => TimeSpan.FromSeconds(double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))).ToArray();
            CutRules.Current = new CutRules(s[0], s[1], s[2], s[3], s[4]);
        }
    }

    /// <summary>Rules that never cut a Dictation: its whole length is one piece.</summary>
    internal static readonly CutRules WholeClips = new(
        TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.FromHours(1), TimeSpan.FromHours(2));

    /// <summary>The app's settings; VOICECTRL_BENCH_THREADS sets the speech model's threads (a
    /// 4-core laptop run pins the process to 4 cores and sets 4).</summary>
    internal static AppConfig BenchConfig(string geminiKey = "")
    {
        int? threads = int.TryParse(Environment.GetEnvironmentVariable("VOICECTRL_BENCH_THREADS"), out int n) ? n : null;
        AppConfig config = ConfigLoader.Load(new UserSettings { Advanced = new AdvancedSection { LocalNumThreads = threads } }, geminiKey);

        // The app caps sherpa at 8 threads; 4.1 · 34 measures past the cap (16 on the owner's PC) to
        // tell the engine's speed from its thread count. Set behind the init-only property, bench only.
        if (threads > config.LocalNumThreads)
        {
            typeof(AppConfig).GetProperty(nameof(AppConfig.LocalNumThreads))!.SetValue(config, threads.Value);
        }

        return config;
    }

    /// <summary>VOICECTRL_BENCH_APP names the app dictated into ("winword" for a document's layout,
    /// "outlook" for an email's); none by default, so the bench measures speech, not per-app formatting.</summary>
    private static string? BenchApp => Environment.GetEnvironmentVariable("VOICECTRL_BENCH_APP") is { Length: > 0 } app ? app : null;

    internal static ITranscriptionClient CreateClient(string pipeline, AppConfig config, PersonalizationStore personalization)
    {
        if (pipeline == "gemini")
        {
            // No foreground app: the harness measures speech, not the per-app formatting hints.
            return new GeminiTranscriptionClient(config, foregroundProcessNameProvider: () => null, personalization: personalization);
        }

        if (TcppTranscriptionClient.Models.ContainsKey(pipeline))
        {
            return new TcppTranscriptionClient(pipeline, config, personalization);
        }

        OfflineModel model = pipeline switch
        {
            "parakeet-v3" => OfflineModels.LegacyEuropean,
            "whisper-turbo" => OfflineModels.AllLanguages,
            "qwen3-asr" => OfflineModels.Qwen3Asr,
            "parakeet-unified" => OfflineModels.English,

            // 4.1 ships Unified greedy (no hotwords; the Dictionary through the corrector only), so the two
            // names now run the same thing; "-greedy" stays for comparing with 4.1 · 34's runs.
            "parakeet-unified-greedy" => OfflineModels.English,
            "parakeet-ultra" => OfflineModels.European,
            _ => OfflineModels.LegacyEnglish,
        };

        // The owner's installed English model is reused as is. Anything else downloads into a
        // separate folder, so running the harness never changes which packs the app thinks are installed.
        string installed = model.PathUnder(UserDataPaths.Models);
        string modelsRoot = Directory.Exists(installed)
            ? UserDataPaths.Models
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VoiceCtrlBench", "models");

        return new LocalTranscriptionClient(
            config, personalization: personalization, modelSource: () => model, modelsRoot: modelsRoot, conditioning: Conditioning,
            smartCleanup: CreateSmartCleanup(), foregroundProcessName: () => BenchApp,
            builtInVocabulary: Environment.GetEnvironmentVariable("VOICECTRL_BENCH_BUILTIN") == "1" ? () => BuiltInVocabulary.Shared : null);
    }

    /// <summary>
    /// Smart cleanup for the offline pipelines, when VOICECTRL_BENCH_SMART_MODELS names a models folder
    /// holding the pack (llm-gemma4-e2b, as the app lays it out; 4.1 · 79 retired the others). The clips then go through the same ASR, rules, Dictionary and
    /// language model the app runs, so latency and text are the app's.
    /// </summary>
    internal static SmartCleanupService? CreateSmartCleanup()
    {
        string? root = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_SMART_MODELS");
        if (string.IsNullOrWhiteSpace(root))
        {
            return null;
        }

        // VOICECTRL_BENCH_MEND = off compares the pipeline without the mis-heard-word check (ticket 43).
        SmartCleanupService.MendWords = Environment.GetEnvironmentVariable("VOICECTRL_BENCH_MEND") != "off";

        SettingsStore settings = SettingsStore.InMemory(new UserSettings());
        var packs = new SmartCleanupPackManager(settings, root, (_, _, _) => Task.CompletedTask, () => Task.CompletedTask, () => TimeSpan.Zero);
        LastSmartCleanup = new SmartCleanupService(settings, packs, BenchConfig().LocalNumThreads);
        return LastSmartCleanup;
    }

    /// <summary>The Smart cleanup the last client was given, so a bench can run its speed check first
    /// and get the limits a 4.1 install has after Setup.</summary>
    internal static SmartCleanupService? LastSmartCleanup { get; private set; }

    private static async Task<(string? Text, string? Error)> TryTranscribeAsync(ITranscriptionClient client, byte[] wav)
    {
        try
        {
            return (await client.TranscribeAsync(wav), null);
        }
        catch (Exception ex)
        {
            return (null, ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>The Dictionary an owner who cared about every name and term in the scripts would have
    /// written, so the dictionary runs show what the app can do at best, not what a bare install does.</summary>
    internal static PersonalizationStore BuildBenchDictionary(ScriptSet set)
    {
        string folder = Path.Combine(Path.GetTempPath(), "VoiceCtrlBench");
        Directory.CreateDirectory(folder);
        string dictionary = Path.Combine(folder, "dictionary.txt");
        File.WriteAllText(dictionary, CustomDictionary.Format(string.Empty, set.AllTerms().Select(t => new DictionaryEntry(t, [])).ToList()));
        return new PersonalizationStore(dictionary, Path.Combine(folder, "snippets.txt"), Path.Combine(folder, "profiles.json"));
    }

    internal static string ReadGeminiKey()
    {
        string? fromEnvironment = Environment.GetEnvironmentVariable("GEMINI_API_KEY");
        return !string.IsNullOrWhiteSpace(fromEnvironment) ? fromEnvironment : SecretsStore.Load(UserDataPaths.Secrets).GeminiApiKey;
    }

    private static double AudioSeconds(byte[] wav)
    {
        using var reader = new WaveFileReader(new MemoryStream(wav));
        return reader.TotalTime.TotalSeconds;
    }
}
