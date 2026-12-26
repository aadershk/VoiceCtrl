using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NAudio.Wave;
using SherpaOnnx;
using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Tools.SmartCleanupBench;

/// <summary>
/// The spoken-symbols baseline (ticket 30, VED-114): what 4.0 pastes when a user says a symbol
/// ("slash research", "config dot json", "dash dash force") or the same word as a word ("I took the
/// slash route"). Bench only: it runs the app's own classes and changes nothing in them.
///
/// Offline, for each speech model (Parakeet English, Whisper turbo for All languages) it records the
/// raw text the model hears, then runs that text through the app's rules alone and through the
/// rules plus Smart cleanup, each with Spoken punctuation off and on. Where Smart cleanup
/// reached the model it keeps the model's own answer, why the guard refused it, and what the guard
/// would say at Aggressive. Online, Gemini hears each recording in the case's app.
///
///   SmartCleanupBench --symbols cases.json --audio &lt;wav folder&gt; --speech &lt;models root&gt; [--out report.md]
///   SmartCleanupBench --symbols cases.json --audio &lt;wav folder&gt; --online true [--provider ...] [--out report.md]
///   SmartCleanupBench --symbols cases.json --rescore earlier.rows.json --out report.md   (keys changed, nothing re-run)
///
/// --speech is a models root holding parakeet-tdt-0.6b-v2 and llm-qwen3-4b; whisper-turbo is
/// downloaded into it when missing.
/// </summary>
internal static partial class SymbolsBench
{
    public static async Task<int> RunAsync(IReadOnlyDictionary<string, string> options)
    {
        List<SymbolCase> cases = JsonSerializer.Deserialize<List<SymbolCase>>(
            File.ReadAllText(options["symbols"]), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        List<SymbolRow> rows;
        string title;
        if (options.TryGetValue("rescore", out string? earlier))
        {
            // Scores the pastes of an earlier run again, after the cases' keys changed; nothing is re-run.
            title = File.ReadLines(earlier.Replace(".rows.json", ".md")).First().Replace("# Spoken-symbols bench: ", "");
            Dictionary<string, SymbolCase> byId = cases.ToDictionary(c => c.Id);
            rows = JsonSerializer.Deserialize<List<SymbolRow>>(File.ReadAllText(earlier))!
                .Select(r => Score(byId[r.Id], r.Config, r.Output) with
                {
                    Cleanup = r.Cleanup, GuardReasons = r.GuardReasons, ModelAnswer = r.ModelAnswer,
                    ModelPass = r.ModelAnswer is null ? null : Pass(byId[r.Id], r.ModelAnswer),
                    GuardStandard = r.GuardStandard, GuardAggressive = r.GuardAggressive,
                })
                .ToList();
        }
        else if (options.ContainsKey("online"))
        {
            OnlineBench online = OnlineBench.From(options);
            title = online.Describe;
            rows = await RunOnlineAsync(cases, options["audio"], online);
        }
        else
        {
            title = "Offline (Parakeet and Whisper turbo; rules; Smart cleanup at Clean)";
            rows = await RunOfflineAsync(cases, options["audio"], options.GetValueOrDefault("speech") ?? throw new ArgumentException("--speech is needed Offline"));
        }

        string report = Report(rows, cases, title);
        Console.WriteLine(report);
        if (options.TryGetValue("out", out string? outPath))
        {
            File.WriteAllText(outPath, report);
            File.WriteAllText(Path.ChangeExtension(outPath, ".rows.json"), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        }

        return 0;
    }

    // ---- Offline

    private static async Task<List<SymbolRow>> RunOfflineAsync(List<SymbolCase> cases, string audio, string modelsRoot)
    {
        List<SymbolRow> rows = [];
        SettingsStore settings = SettingsStore.InMemory(new UserSettings());
        var packs = new SmartCleanupPackManager(settings, modelsRoot, (_, _, _) => Task.CompletedTask, () => Task.CompletedTask, () => TimeSpan.Zero);

        // Every answer the model gives, so the cleanup's own answer is kept even when the guard refuses it.
        // A prime writes a single token and is left out.
        List<string> replies = [];
        using var smartCleanup = new SmartCleanupService(settings, packs, 8, (server, model) =>
            new RecordingModel(new LlamaServerModel(server, model, 8), replies));
        if (!smartCleanup.IsAvailable)
        {
            throw new InvalidOperationException($"No Smart cleanup pack under {modelsRoot}.");
        }

        foreach ((string speech, OfflineModel model) in new[] { ("parakeet", OfflineModels.English), ("whisper", OfflineModels.AllLanguages) })
        {
            Dictionary<string, string> heard = await HearAsync(cases, audio, modelsRoot, model);
            rows.AddRange(cases.Select(c => Score(c, $"{speech} heard", heard[c.Id])));

            foreach (bool spokenSymbols in new[] { false, true })
            {
                string punctuation = spokenSymbols ? "symbols on" : "symbols off";
                AppConfig config = ConfigLoader.Load(new UserSettings(), string.Empty);
                SymbolCase current = cases[0];
                string recordPath = Path.Combine(Path.GetTempPath(), $"symbols-engine-{Environment.ProcessId}.json");
                var engine = new EngineRecorder(recordPath, () => true);

                using var rulesOnly = Client(config, null, () => current.App, engine, spokenSymbols);
                using var withCleanup = Client(config, smartCleanup, () => current.App, engine, spokenSymbols);

                foreach (SymbolCase c in cases)
                {
                    current = c;
                    string raw = heard[c.Id];
                    Stopwatch clock = Stopwatch.StartNew();
                    string ruled = await rulesOnly.TranscribeRecordedAsync(raw, CancellationToken.None);
                    rows.Add(Score(c, $"{speech}, rules, {punctuation}", ruled) with { Ms = clock.ElapsedMilliseconds });

                    // The hotkey press primes the model for the app in front; here it is given all the time it needs.
                    await smartCleanup.PrimeAsync(Context(c.App, spokenSymbols), config.StyleNotes, [], CancellationToken.None);
                    lock (replies)
                    {
                        replies.Clear();
                    }

                    clock.Restart();
                    string pasted = await withCleanup.TranscribeRecordedAsync(raw, CancellationToken.None);
                    long ms = clock.ElapsedMilliseconds;
                    EngineEntry entry = engine.Entries[^1];
                    SymbolRow row = Score(c, $"{speech}, Smart cleanup, {punctuation}", pasted) with
                    {
                        Ms = ms,
                        Cleanup = entry.SmartCleanup,
                        GuardReasons = entry.GuardRejections.Count > 0 ? string.Join(", ", entry.GuardRejections) : null,
                    };

                    // Mend may have asked the model first; the cleanup's answer is the last one.
                    string? answer = entry.SmartCleanup is "applied" or "guard rejected" ? LastReply(replies) : null;
                    if (answer is not null)
                    {
                        string ruleText = OfflineTextPostProcessor.Clean(raw);
                        row = row with
                        {
                            ModelAnswer = answer,
                            ModelPass = Pass(c, answer),
                            GuardStandard = Verdict(SmartCleanupGuard.Check(ruleText, answer, CleanupLevels.Standard, NoWords)),
                            GuardAggressive = Verdict(SmartCleanupGuard.Check(ruleText, answer, CleanupLevels.Aggressive, NoWords)),
                        };
                    }

                    rows.Add(row);
                    Console.WriteLine($"{speech} {punctuation} {c.Id}: {entry.SmartCleanup}");
                }

                File.Delete(recordPath);
            }
        }

        return rows;
    }

    private static LocalTranscriptionClient Client(
        AppConfig config, SmartCleanupService? smartCleanup, Func<string> app, EngineRecorder engine, bool spokenSymbols) =>
        new(config,
            spokenSymbols: () => spokenSymbols,
            smartCleanup: smartCleanup,
            cleanupLevel: () => CleanupLevels.Standard,
            foregroundProcessName: app,
            foregroundWindowTitle: () => null,
            builtInVocabulary: () => BuiltInVocabulary.Shared,
            engineRecorder: engine);

    /// <summary>The speech model's own text for each recording, before any rule: the recogniser the
    /// app builds (downloading the model when missing), fed the samples the app would feed it.</summary>
    private static async Task<Dictionary<string, string>> HearAsync(List<SymbolCase> cases, string audio, string modelsRoot, OfflineModel model)
    {
        OfflineRecognizer? recognizer = null;
        AppConfig config = ConfigLoader.Load(new UserSettings(), string.Empty);
        using var client = new LocalTranscriptionClient(
            config, modelSource: () => model, modelsRoot: modelsRoot,
            recognizerFactory: recognizerConfig => recognizer ??= new OfflineRecognizer(recognizerConfig));
        Stopwatch load = Stopwatch.StartNew();
        await client.PrewarmConnectionAsync();
        Console.WriteLine($"{model.Directory} loaded in {load.Elapsed.TotalSeconds:0.0} s.");
        if (recognizer is null)
        {
            throw new InvalidOperationException($"{model.Directory} did not load; see the VoiceCtrl log.");
        }

        Dictionary<string, string> heard = [];
        foreach (SymbolCase c in cases)
        {
            float[] samples = SpeechConditioner.Condition(ReadSamples(Path.Combine(audio, c.Id + ".wav")), SpeechConditioner.AppDefault);
            using OfflineStream stream = recognizer.CreateStream();
            stream.AcceptWaveform(16000, samples);
            recognizer.Decode(stream);
            heard[c.Id] = stream.Result.Text.Trim();
        }

        return heard;
    }

    private static float[] ReadSamples(string path)
    {
        using var reader = new WaveFileReader(path);
        ISampleProvider provider = reader.ToSampleProvider();
        List<float> samples = [];
        float[] buffer = new float[16000];
        int read;
        while ((read = provider.Read(buffer, 0, buffer.Length)) > 0)
        {
            samples.AddRange(buffer.Take(read));
        }

        return samples.ToArray();
    }

    private static PromptContext Context(string app, bool spokenSymbols) =>
        GeminiPrompt.ContextFor(null, app, new PromptDefaults(CleanupLevels.Standard, ToneAwareness: true, [], [], SpokenSymbols: spokenSymbols), null);

    private static string? LastReply(List<string> replies)
    {
        lock (replies)
        {
            return replies.Count == 0
                ? null
                : Regex.Replace(Regex.Replace(replies[^1], @"<think>.*?</think>", "", RegexOptions.Singleline), @"</?transcript>", "").Trim();
        }
    }

    private static readonly IReadOnlyList<DictionaryEntry> NoWords = [];

    private static string Verdict(GuardResult result) => result.Accepted ? "accepted" : $"rejected ({result.Reason})";

    /// <summary>Passes every request through, keeping each answer longer than a prime's one token.</summary>
    private sealed class RecordingModel(LlamaServerModel inner, List<string> replies) : ISmartCleanupModel
    {
        public async Task<string?> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            string? reply = await inner.CompleteAsync(request, cancellationToken);
            if (reply is not null && request.MaxTokens > 1)
            {
                lock (replies)
                {
                    replies.Add(reply);
                }
            }

            return reply;
        }

        public void Dispose() => inner.Dispose();
    }

    // ---- Online

    private static async Task<List<SymbolRow>> RunOnlineAsync(List<SymbolCase> cases, string audio, OnlineBench online)
    {
        SymbolCase current = cases[0];
        using ITranscriptionClient client = online.Transcriber(() => current.App, () => null, () => new StyleSettings());
        bool gemini = online.Endpoint.Provider == VoiceCtrl.Core.Online.OnlineProvider.Gemini;

        List<SymbolRow> rows = [];
        foreach (SymbolCase c in cases)
        {
            current = c;
            byte[] wav = File.ReadAllBytes(Path.Combine(audio, c.Id + ".wav"));
            string output = string.Empty;

            // A free key allows about ten requests a minute, and the model is sometimes busy.
            for (int attempt = 1; attempt <= 4; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt == 1 ? (gemini ? 7 : 1) : (gemini ? 30 : 5)));
                try
                {
                    output = await client.TranscribeAsync(wav) ?? string.Empty;
                    break;
                }
                catch (Exception ex)
                {
                    output = $"[error: {ex.GetType().Name}: {ex.Message}]";
                    Console.WriteLine($"{c.Id}: attempt {attempt} refused ({ex.Message.Split('.')[0]})");
                }
            }

            rows.Add(Score(c, "online", output));
            Console.WriteLine($"{c.Id}: {output}");
        }

        return rows;
    }

    // ---- Scoring

    /// <summary>Pass: every key in the paste (a key may list choices, "three|3") and no forbidden piece, case ignored. A slash command is
    /// clean when it starts with "/" and a lower-case letter and does not end in a full stop.</summary>
    private static SymbolRow Score(SymbolCase c, string config, string? output)
    {
        string text = (output ?? string.Empty).Trim();
        bool? commandClean = c.Command ? CleanCommand().IsMatch(text) && !text.EndsWith('.') : null;
        return new SymbolRow(config, c.Id, c.Meant, c.Naming, c.Kind, Words(c.Text) < 5, text, Pass(c, text), commandClean) { Extra = c.Extra };
    }

    private static bool Pass(SymbolCase c, string text) =>
        c.Keys.All(key => key.Split('|').Any(choice => text.Contains(choice, StringComparison.OrdinalIgnoreCase))) &&
        !c.Forbid.Any(piece => text.Contains(piece, StringComparison.OrdinalIgnoreCase));

    private static int Words(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    [GeneratedRegex(@"^/[a-z]")]
    private static partial Regex CleanCommand();

    // ---- Report

    private static string Report(List<SymbolRow> rows, List<SymbolCase> cases, string title)
    {
        int symbols = cases.Count(c => c.Meant == "symbol" && !c.Extra);
        int words = cases.Count(c => !c.Extra) - symbols;
        StringBuilder sb = new();
        sb.AppendLine($"# Spoken-symbols bench: {title}");
        sb.AppendLine();
        sb.AppendLine($"{symbols + words} cases: {symbols} meant as symbols, {words} meant as words. A case passes when the paste holds " +
                      "its key pieces and none of its forbidden ones (case ignored). \"Commands clean\": a slash command starts " +
                      "with \"/\" and a lower-case letter and has no closing full stop. Short = fewer than 5 spoken words " +
                      "(Smart cleanup's gate skips these).");
        sb.AppendLine();
        sb.AppendLine("| run | symbols pass | short symbols | long-name symbols | words kept | commands clean |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (IGrouping<string, SymbolRow> g in rows.Where(r => !r.Extra).GroupBy(r => r.Config))
        {
            List<SymbolRow> s = g.Where(r => r.Meant == "symbol").ToList();
            List<SymbolRow> w = g.Where(r => r.Meant == "word").ToList();
            List<SymbolRow> commands = g.Where(r => r.CommandClean is not null).ToList();
            sb.AppendLine($"| {g.Key} | {s.Count(r => r.Pass)} of {s.Count} | {s.Count(r => r.Short && r.Pass)} of {s.Count(r => r.Short)} | " +
                          $"{s.Count(r => r.Naming == "long" && r.Pass)} of {s.Count(r => r.Naming == "long")} | {w.Count(r => r.Pass)} of {w.Count} | " +
                          $"{commands.Count(r => r.CommandClean == true)} of {commands.Count} |");
        }

        if (rows.Any(r => r.Extra))
        {
            List<SymbolCase> extras = cases.Where(c => c.Extra).ToList();
            sb.AppendLine();
            sb.AppendLine("## Ticket 31's extra cases");
            sb.AppendLine();
            sb.AppendLine("| run | " + string.Join(" | ", extras.Select(c => c.Id)) + " |");
            sb.AppendLine("|---|" + string.Concat(extras.Select(_ => "---|")));
            foreach (IGrouping<string, SymbolRow> g in rows.Where(r => r.Extra).GroupBy(r => r.Config))
            {
                sb.AppendLine($"| {g.Key} | " + string.Join(" | ", g.Select(r => r.Pass && r.CommandClean != false ? "pass" : "FAIL")) + " |");
            }
        }

        List<SymbolRow> timed = rows.Where(r => r.Ms is not null && r.Short && r.Meant == "symbol").ToList();
        if (timed.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## Wait on short symbol Dictations");
            sb.AppendLine();
            sb.AppendLine("From the recognised text to the paste (speech recognition excluded), mean and slowest, per run.");
            sb.AppendLine();
            sb.AppendLine("| run | mean ms | max ms |");
            sb.AppendLine("|---|---|---|");
            foreach (IGrouping<string, SymbolRow> g in timed.GroupBy(r => r.Config))
            {
                sb.AppendLine($"| {g.Key} | {g.Average(r => r.Ms!.Value):0} | {g.Max(r => r.Ms!.Value)} |");
            }
        }

        List<SymbolRow> ran = rows.Where(r => r.ModelAnswer is not null).ToList();
        if (ran.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("## What Smart cleanup's model wrote, and what the guard said");
            sb.AppendLine();
            sb.AppendLine("Guard at Standard is the app's real verdict (the default level). Aggressive is the same answer checked " +
                          "again at Aggressive against the rules' text (not re-asked of the model).");
            sb.AppendLine();
            sb.AppendLine("| run | case | model answer | answer passes | guard Standard | guard Aggressive |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach (SymbolRow r in ran)
            {
                sb.AppendLine($"| {r.Config} | {r.Id} | `{Cell(r.ModelAnswer!)}` | {(r.ModelPass == true ? "yes" : "no")} | {r.GuardStandard} | {r.GuardAggressive} |");
            }

            sb.AppendLine();
            sb.AppendLine("Smart cleanup outcomes: " + string.Join(", ", rows.Where(r => r.Cleanup is not null)
                .GroupBy(r => r.Cleanup).Select(g => $"{g.Key} {g.Count()}")) + ".");
        }

        sb.AppendLine();
        sb.AppendLine("## Every paste, by case");
        foreach (SymbolCase c in cases)
        {
            sb.AppendLine();
            sb.AppendLine($"### {c.Id} ({c.Meant}, {c.Naming}, {c.Kind}, {c.App})");
            sb.AppendLine();
            sb.AppendLine($"Said: \"{c.Text}\". Want: `{Cell(c.Expected)}`.");
            sb.AppendLine();
            sb.AppendLine("| run | paste | pass |");
            sb.AppendLine("|---|---|---|");
            foreach (SymbolRow r in rows.Where(r => r.Id == c.Id))
            {
                string extra = r.CommandClean == false ? " (command not clean)" : "";
                sb.AppendLine($"| {r.Config} | `{Cell(r.Output)}` | {(r.Pass ? "pass" : "FAIL")}{extra}{(r.GuardReasons is null ? "" : $"; guard: {r.GuardReasons}")} |");
            }
        }

        return sb.ToString();
    }

    private static string Cell(string text) => text.Replace("\r", "").Replace("\n", " ⏎ ").Replace("|", "\\|").Replace("`", "'");
}

internal sealed class SymbolCase
{
    public string Id { get; set; } = "";
    public string Meant { get; set; } = "";
    public string Naming { get; set; } = "";
    public string Kind { get; set; } = "";
    public string App { get; set; } = "";
    public string Text { get; set; } = "";
    public string Expected { get; set; } = "";
    public List<string> Keys { get; set; } = [];
    public List<string> Forbid { get; set; } = [];
    public bool Command { get; set; }

    /// <summary>One of ticket 31's added cases, scored apart from 30's 43.</summary>
    public bool Extra { get; set; }
}

internal sealed record SymbolRow(
    string Config, string Id, string Meant, string Naming, string Kind, bool Short, string Output, bool Pass, bool? CommandClean)
{
    /// <summary>Smart cleanup runs: how it ended ("applied", "gated off", "guard rejected"...).</summary>
    public string? Cleanup { get; init; }

    public string? GuardReasons { get; init; }

    /// <summary>The model's own answer when the cleanup reached it, before the guard.</summary>
    public string? ModelAnswer { get; init; }

    public bool? ModelPass { get; init; }

    public string? GuardStandard { get; init; }

    public string? GuardAggressive { get; init; }

    public bool Extra { get; init; }

    /// <summary>Recognised text to paste, Offline only.</summary>
    public long? Ms { get; init; }
}
