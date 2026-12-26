using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Tools.AccuracyBench;

/// <summary>
/// One-minute Online Dictations (4.1 · 42). The dev clips joined four at a time, as in <see cref="LiveBench"/>,
/// are sent to Gemini with the app's own prompt for a few app kinds. Every reply is kept whole (its
/// parts, thinking tokens and finish reason), and the text the app would paste is scored against the
/// scripts: right, reasoning pasted, or words dropped.
/// </summary>
public static class OnlineLongBench
{
    private static readonly JsonSerializerOptions Lines = new() { WriteIndented = false };

    /// <param name="apps">Processes standing for the app kinds: notepad = Other, slack = Work chat, outlook = Email, windowsterminal = AI prompt.</param>
    /// <summary>What the request tries (4.1 · 42's levers): "system" sends the rules as a system
    /// instruction, "json" asks for {text, original} as JSON, "no-original" drops rule 9.</summary>
    public static HashSet<string> Variants { get; set; } = [];

    public static async Task<int> RunAsync(ScriptSet set, string model, string? thinking, string[] apps, int clips, int repeats, string tag, int join = 4)
    {
        string key = Runner.ReadGeminiKey();
        List<LiveBench.LongClip> longClips = LiveBench.JoinClips(set, join, clips);
        string outPath = Path.Combine(set.RunsDirectory, $"online-long-{tag}.jsonl");
        Console.WriteLine($"{model} thinking={thinking ?? "(none sent)"}: {longClips.Count} long Dictations x {apps.Length} apps x {repeats} -> {outPath}");

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        int right = 0, rightAll = 0, total = 0;
        foreach (LiveBench.LongClip clip in longClips)
        {
            foreach (string app in apps)
            {
                for (int r = 0; r < repeats; r++)
                {
                    JsonObject row = await AskAsync(http, key, model, thinking, clip, app);
                    row["tag"] = tag;
                    File.AppendAllText(outPath, row.ToJsonString(Lines) + "\n");
                    total++;
                    right += (string?)row["verdict"] == "right" ? 1 : 0;
                    rightAll += (string?)row["verdictall"] == "right" ? 1 : 0;
                    Console.WriteLine($"  {clip.Name} {app,-16} first {row["verdict"],-9} all {row["verdictall"],-9} {row["status"]} {row["seconds"]} s  " +
                                      $"words {row["wordsall"]}/{row["refWords"]}  WER {row["werall"]}  parts {row["parts"]?.ToJsonString()}  thoughts {row["thoughtTokens"]}  finish {row["finish"]}");
                }
            }
        }

        Console.WriteLine($"{right}/{total} right as pasted today (first part), {rightAll}/{total} with every part joined.");
        return 0;
    }

    /// <summary>The app's own client on the long clips, as a Dictation into each app: prompt, backup race and
    /// all. <paramref name="models"/> empty is the app's pair; one model measures it alone. Its log
    /// lines go to <paramref name="log"/>, not the app's log.</summary>
    public static async Task<int> RunClientAsync(ScriptSet set, string[] models, string[] apps, int clips, int join, double pace, string tag, string log)
    {
        VoiceCtrl.Core.Logging.SimpleFileLogger.LogFilePath = log;
        string key = Runner.ReadGeminiKey();
        List<LiveBench.LongClip> longClips = LiveBench.JoinClips(set, join, clips);
        string outPath = Path.Combine(set.RunsDirectory, $"online-client-{tag}.jsonl");
        Console.WriteLine($"{(models.Length == 0 ? "app's models" : string.Join(" then ", models))}: {longClips.Count} Dictations of {join} clips x {apps.Length} apps -> {outPath}");

        int right = 0, total = 0;
        foreach (LiveBench.LongClip clip in longClips)
        {
            foreach (string app in apps)
            {
                var pacing = Task.Delay(TimeSpan.FromSeconds(pace));
                using var client = new GeminiTranscriptionClient(
                    Runner.BenchConfig(key), foregroundProcessNameProvider: () => app, apiKey: () => key,
                    cleanupLevel: () => CleanupLevels.Standard, styles: () => new StyleSettings())
                {
                    Models = models.Length == 0 ? GeminiTranscriptionClient.ModelsFor(VoiceCtrl.Core.Online.OnlinePresets.GeminiModel) : models,
                };

                var row = new JsonObject { ["clip"] = clip.Name, ["app"] = app, ["seconds"] = Math.Round(clip.Seconds, 1), ["tag"] = tag };
                var clock = Stopwatch.StartNew();
                try
                {
                    string pasted = await client.TranscribeAsync(clip.Wav) ?? string.Empty;
                    WordErrors errors = TextScoring.Compare(clip.Reference, pasted);
                    int words = TextScoring.Words(pasted, false).Length, refWords = TextScoring.Words(clip.Reference, false).Length;
                    row["pasted"] = pasted;
                    row["words"] = words;
                    row["refWords"] = refWords;
                    row["wer"] = Math.Round(errors.Rate * 100, 1);
                    row["verdict"] = words > refWords * 1.3 ? "reasoning" : words < refWords * 0.8 ? "dropped" : errors.Rate > 0.25 ? "garbled" : "right";
                }
                catch (Exception ex)
                {
                    row["verdict"] = "failed";
                    row["error"] = ex.GetType().Name + ": " + ex.Message[..Math.Min(200, ex.Message.Length)];
                }

                row["wait"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
                File.AppendAllText(outPath, row.ToJsonString(Lines) + "\n");
                total++;
                right += (string?)row["verdict"] == "right" ? 1 : 0;
                Console.WriteLine($"  {clip.Name} {app,-16} {row["verdict"],-9} {row["wait"]} s  words {row["words"]}/{row["refWords"]}  WER {row["wer"]}  {row["error"]}");
                await pacing;
            }
        }

        Console.WriteLine($"{right}/{total} right.");
        return 0;
    }

    private static async Task<JsonObject> AskAsync(HttpClient http, string key, string model, string? thinking, LiveBench.LongClip clip, string app)
    {
        PromptContext context = GeminiPrompt.ContextFor(
            null, app, new PromptDefaults(CleanupLevels.Standard, ToneAwareness: true, [], [], Styles: new StyleSettings()));
        string prompt = GeminiPrompt.Build(context, string.Empty, []);
        int rule8 = prompt.IndexOf("8. Output ONLY", StringComparison.Ordinal);
        int afterRule9 = prompt.IndexOf("add nothing after the final text.", StringComparison.Ordinal) + "add nothing after the final text.".Length;
        bool originalFirst = Variants.Contains("orig-first");
        if (originalFirst)
        {
            prompt = prompt[..rule8] +
                     "8. Answer with JSON only, as {\"original\": ..., \"text\": ...}. \"original\" is everything that was said, word for\n" +
                     "   word, unchanged. \"text\" is the whole final text." + prompt[afterRule9..];
        }
        else if (Variants.Contains("json") && Variants.Contains("no-original"))
        {
            prompt = prompt[..rule8] + "8. Answer with JSON only, as {\"text\": ...}: the whole final text." + prompt[afterRule9..];
        }
        else if (Variants.Contains("json"))
        {
            prompt = prompt[..rule8] +
                     "8. Answer with JSON only, as {\"text\": ..., \"original\": ...}. \"text\" is the whole final text. \"original\" is, unchanged,\n" +
                     "   what was said if the final text differs from it by more than punctuation and capital letters\n" +
                     "   (a filler removed, a correction applied, a list laid out); otherwise an empty string." + prompt[afterRule9..];
        }
        else if (Variants.Contains("no-original"))
        {
            prompt = prompt[..rule8] + "8. Output ONLY the final text. No preamble, no quotes, no markdown fences, no \"Here is...\"." + prompt[afterRule9..];
        }

        var generation = new JsonObject();
        if (thinking is not null)
        {
            generation["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = thinking };
        }

        if (Variants.Contains("json") || originalFirst)
        {
            generation["responseMimeType"] = "application/json";
            generation["responseSchema"] = new JsonObject
            {
                ["type"] = "OBJECT",
                ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "STRING" }, ["original"] = new JsonObject { ["type"] = "STRING" } },
                ["required"] = new JsonArray("text", "original"),
                ["propertyOrdering"] = originalFirst ? new JsonArray("original", "text") : new JsonArray("text", "original"),
            };
            if (Variants.Contains("no-original") && !originalFirst)
            {
                generation["responseSchema"] = new JsonObject
                {
                    ["type"] = "OBJECT",
                    ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "STRING" } },
                    ["required"] = new JsonArray("text"),
                };
            }
        }

        var audio = new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = "audio/wav", ["data"] = Convert.ToBase64String(clip.Wav) } };
        bool system = Variants.Contains("system");
        var body = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = system ? new JsonArray(audio) : new JsonArray(new JsonObject { ["text"] = prompt }, audio),
            }),
            ["generationConfig"] = generation,
        };
        if (system)
        {
            body["system_instruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = prompt }) };
        }

        var row = new JsonObject
        {
            ["clip"] = clip.Name, ["app"] = app, ["kind"] = context.Kind.ToString(), ["model"] = model, ["thinking"] = thinking,
            ["variants"] = string.Join(",", Variants.Order()),
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{GeminiTranscriptionClient.BaseUrl}/{model}:generateContent")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("x-goog-api-key", key);

        var clock = Stopwatch.StartNew();
        string answer;
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request);
            answer = await response.Content.ReadAsStringAsync();
            row["status"] = (int)response.StatusCode;
        }
        catch (Exception ex)
        {
            row["status"] = ex.GetType().Name;
            row["verdict"] = "failed";
            return row;
        }

        row["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1);
        JsonNode? parsed = JsonNode.Parse(answer);
        JsonArray? parts = parsed?["candidates"]?[0]?["content"]?["parts"]?.AsArray();
        if (parts is null)
        {
            row["verdict"] = "failed";
            row["error"] = parsed?["error"]?["message"]?.ToString() ?? answer[..Math.Min(300, answer.Length)];
            return row;
        }

        // Each part's shape: its length, and whether it is flagged a thought or carries a signature.
        row["parts"] = new JsonArray(parts.Select(p => (JsonNode)JsonValue.Create(
            $"{p?["text"]?.ToString().Length ?? 0}{(p?["thought"]?.GetValue<bool>() == true ? "T" : "")}{(p?["thoughtSignature"] is null ? "" : "s")}")!).ToArray());
        row["finish"] = parsed?["candidates"]?[0]?["finishReason"]?.ToString();
        row["thoughtTokens"] = parsed?["usageMetadata"]?["thoughtsTokenCount"]?.GetValue<int>() ?? 0;
        row["answerTokens"] = parsed?["usageMetadata"]?["candidatesTokenCount"]?.GetValue<int>() ?? 0;
        row["texts"] = new JsonArray(parts.Select(p => (JsonNode?)JsonValue.Create(p?["text"]?.ToString())).ToArray());

        // What the app pastes today (the first text part), and with every text part joined.
        List<string> texts = parts.Select(p => p?["text"]?.ToString()).OfType<string>().ToList();
        Score(row, "", context, clip, texts.FirstOrDefault() ?? string.Empty);
        Score(row, "all", context, clip, string.Concat(texts));
        return row;
    }

    private static void Score(JsonObject row, string suffix, PromptContext context, LiveBench.LongClip clip, string answer)
    {
        string text;
        string? original;
        if (Variants.Contains("json") || Variants.Contains("orig-first"))
        {
            try
            {
                JsonNode? json = JsonNode.Parse(answer);
                (text, original) = (json?["text"]?.ToString() ?? string.Empty, json?["original"]?.ToString());
            }
            catch (JsonException)
            {
                (text, original) = (answer, null);
            }
        }
        else
        {
            (text, original) = GeminiOutput.Split(answer.Trim());
        }

        string pasted = PasteLayout.Finish(text, context, word => BuiltInVocabulary.Shared.IsOrdinaryWord(word));
        int words = TextScoring.Words(pasted, false).Length;
        int refWords = TextScoring.Words(clip.Reference, false).Length;
        WordErrors errors = TextScoring.Compare(clip.Reference, pasted);
        row["pasted" + suffix] = pasted;
        row["original" + suffix] = original;
        row["words" + suffix] = words;
        row["refWords"] = refWords;
        row["wer" + suffix] = Math.Round(errors.Rate * 100, 1);
        row["verdict" + suffix] = words > refWords * 1.3 ? "reasoning" : words < refWords * 0.8 ? "dropped" : errors.Rate > 0.25 ? "garbled" : "right";
    }
}
