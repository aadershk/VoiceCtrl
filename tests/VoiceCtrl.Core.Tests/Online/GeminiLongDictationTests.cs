using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NAudio.Wave;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Online;
using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Online;

/// <summary>4.1 · 42: a long Online Dictation is asked for its whole text alone, every part of an answer
/// is kept, and a slow primary model races its backup instead of being dropped for it.</summary>
public sealed class GeminiLongDictationTests
{
    private const string Key = "AIza0000000000000000000000000000000000";

    [Fact]
    public async Task ALongDictation_IsAskedForItsWholeTextAsJson_AndReasoningAheadOfItIsLeftOut()
    {
        // As 3.6 Flash answered a minute: its reasoning as an unmarked first part, then the answer.
        var server = new FakeServer(_ => Reply("The user wants a transcript. Rule 9 is not triggered.", "{\"text\": \"The train was late. So I missed the start.\"}"));
        var ledger = new SmartCleanupLedger();
        using var client = new GeminiTranscriptionClient(
            ConfigLoader.Load(new UserSettings(), Key), foregroundProcessNameProvider: () => null, ledger: ledger, handler: server);

        string? text = await client.TranscribeAsync(Wav(TimeSpan.FromSeconds(30)));

        Assert.Equal("The train was late. So I missed the start.", text);
        Assert.Null(ledger.Take());
        JsonObject body = Assert.Single(server.Bodies);
        Assert.Equal("application/json", body["generationConfig"]!["responseMimeType"]!.GetValue<string>());
        Assert.DoesNotContain(GeminiOutput.OriginalMarker, body["system_instruction"]!["parts"]![0]!["text"]!.GetValue<string>());
        Assert.Single(body["contents"]![0]!["parts"]!.AsArray());
    }

    [Fact]
    public async Task ALongDictationAnsweredWithNoText_GoesToTheBackup()
    {
        var server = new FakeServer(body => body["model"]!.GetValue<string>() == OnlinePresets.GeminiModel
            ? Reply("Section 1: the speaker talks about a train.")
            : Reply("{\"text\": \"The train was late.\"}"));
        using var client = new GeminiTranscriptionClient(
            ConfigLoader.Load(new UserSettings(), Key), foregroundProcessNameProvider: () => null, handler: server);

        Assert.Equal("The train was late.", await client.TranscribeAsync(Wav(TimeSpan.FromSeconds(30))));
        Assert.Equal(2, server.Bodies.Count);
    }

    [Fact]
    public async Task AShortDictation_KeepsItsOriginal()
    {
        var server = new FakeServer(_ => Reply("Send it to Sarah.\n[ORIGINAL_TRANSCRIPT]\nSend it to John, actually, Sarah."));
        var ledger = new SmartCleanupLedger();
        using var client = new GeminiTranscriptionClient(
            ConfigLoader.Load(new UserSettings(), Key), foregroundProcessNameProvider: () => null, ledger: ledger, handler: server);

        Assert.Equal("Send it to Sarah.", await client.TranscribeAsync(Wav(TimeSpan.FromSeconds(15))));
        Assert.Equal("Send it to John, actually, Sarah.", ledger.Take());
        Assert.Null(Assert.Single(server.Bodies)["system_instruction"]);
    }

    [Theory]
    [InlineData("{\"text\": \"Hi Sam.\"}", "Hi Sam.")]
    [InlineData("Let's refine the output.\n{\n  \"text\": \"She said \\\"go\\\".\"\n}", "She said \"go\".")]
    [InlineData("I stopped by the shop.", null)]
    [InlineData("{\"text\": \"cut off", null)]
    public void TheWholeText_IsReadFromTheLastTextObject(string answer, string? text)
    {
        Assert.Equal(text, GeminiOutput.WholeText(answer));
    }

    [Fact]
    public void AnAnswerSplitIntoParts_IsKeptWhole_WithoutItsThoughts()
    {
        // As 3.5 Flash-Lite answered a minute: one answer cut mid-sentence into two parts.
        var response = JsonSerializer.Deserialize<GenerateContentResponse>("""
            {"candidates":[{"content":{"parts":[
              {"text":"Thinking it over.","thought":true},
              {"text":"I stopped by the shop on the way"},
              {"text":" home and picked up some bread.","thoughtSignature":"abc"}]}}]}
            """)!;

        Assert.Equal("I stopped by the shop on the way home and picked up some bread.", response.AnswerText());
    }

    [Fact]
    public async Task ASlowPrimary_StillCounts_WhenItAnswersBeforeTheBackup()
    {
        List<string> tried = [];
        string answer = await ModelAttempts.RunAsync(["slow", "slower"], TimeSpan.FromMilliseconds(50), async (model, token) =>
        {
            tried.Add(model);
            await Task.Delay(model == "slow" ? 200 : 5_000, token);
            return model;
        }, "test", CancellationToken.None);

        Assert.Equal("slow", answer);
        Assert.Equal(["slow", "slower"], tried);
    }

    [Fact]
    public async Task ABusyBackup_LeavesTheSlowPrimaryToFinish()
    {
        string answer = await ModelAttempts.RunAsync(["slow", "busy"], TimeSpan.FromMilliseconds(50), async (model, token) =>
        {
            if (model == "busy")
            {
                throw new OnlineServiceException(HttpStatusCode.ServiceUnavailable, "high demand", OnlineProvider.Gemini);
            }

            await Task.Delay(200, token);
            return model;
        }, "test", CancellationToken.None);

        Assert.Equal("slow", answer);
    }

    [Fact]
    public async Task WhenEveryModelIsBusy_TheLastFailureIsThrown()
    {
        var failure = await Assert.ThrowsAsync<OnlineServiceException>(() => ModelAttempts.RunAsync<string>(["a", "b"], TimeSpan.FromSeconds(5),
            (model, _) => throw new OnlineServiceException(HttpStatusCode.TooManyRequests, model, OnlineProvider.Gemini),
            "test", CancellationToken.None));

        Assert.Equal("b", failure.Message);
    }

    [Fact]
    public async Task ARefusedKey_IsNotTriedOnTheBackup()
    {
        List<string> tried = [];
        await Assert.ThrowsAsync<OnlineServiceException>(() => ModelAttempts.RunAsync<string>(["a", "b"], TimeSpan.FromSeconds(5), (model, _) =>
        {
            tried.Add(model);
            throw new OnlineServiceException(HttpStatusCode.Forbidden, "key refused", OnlineProvider.Gemini);
        }, "test", CancellationToken.None));

        Assert.Equal(["a"], tried);
    }

    // 4.1 · 69: the model names are this test's own, since the rest is kept for the whole run.
    [Fact]
    public async Task AModelOutOfItsDailyRequests_IsSkippedUntilTheReset()
    {
        List<string> tried = [];
        Task<string> Run() => ModelAttempts.RunAsync(["capped-primary", "capped-backup"], TimeSpan.FromSeconds(5), (model, _) =>
        {
            tried.Add(model);
            return model == "capped-primary"
                ? throw new OnlineServiceException(HttpStatusCode.TooManyRequests, "Generate content requests per day limit exceeded", OnlineProvider.Gemini)
                : Task.FromResult(model);
        }, "test", CancellationToken.None);

        Assert.Equal("capped-backup", await Run());
        Assert.Equal("capped-backup", await Run());
        Assert.Equal(["capped-primary", "capped-backup", "capped-backup"], tried);
    }

    [Fact]
    public async Task ABusyMinute_IsNotADailyCap()
    {
        List<string> tried = [];
        for (int i = 0; i < 2; i++)
        {
            await ModelAttempts.RunAsync(["busy-primary", "busy-backup"], TimeSpan.FromSeconds(5), (model, _) =>
            {
                tried.Add(model);
                return model == "busy-primary"
                    ? throw new OnlineServiceException(HttpStatusCode.TooManyRequests, "Resource has been exhausted (requests per minute)", OnlineProvider.Gemini)
                    : Task.FromResult(model);
            }, "test", CancellationToken.None);
        }

        Assert.Equal(["busy-primary", "busy-backup", "busy-primary", "busy-backup"], tried);
    }

    [Fact]
    public void TheDailyRest_EndsAtMidnightPacific()
    {
        // 2026-12-11 12:00 UTC is 04:00 PST; the reset is 2026-12-12 00:00 PST, 08:00 UTC.
        Assert.Equal(
            new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero),
            ModelAttempts.NextPacificMidnight(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero)).ToUniversalTime());
    }

    [Fact]
    public void TheBackupIsAskedAfterSeconds_NotAfterHalfAMinute()
    {
        Assert.Equal(4.5, ModelAttempts.AudioDeadline(5 * 32_000).TotalSeconds, 1);
        Assert.Equal(10, ModelAttempts.AudioDeadline(60 * 32_000).TotalSeconds, 1);
    }

    // ---- 4.1 · 69: Flash-Lite writes symbols' names as words, and the rules write the characters.

    [Fact]
    public async Task FlashLite_IsAskedForSymbolsAsWords_AndTheRulesWriteThem()
    {
        var server = new FakeServer(_ => Reply("slash research then look up the paging docs"));
        using GeminiTranscriptionClient client = Lite(server, "windowsterminal");

        Assert.Equal("/research then look up the paging docs", await client.TranscribeAsync(Wav(TimeSpan.FromSeconds(3))));
        string prompt = Assert.Single(server.Bodies)["contents"]![0]!["parts"]![0]!["text"]!.GetValue<string>();
        Assert.Contains(SpokenSymbols.WordsRule, prompt);
        Assert.DoesNotContain(SpokenSymbols.PromptRule, prompt);
    }

    [Fact]
    public async Task FlashLiteCode_ThatDiffersFromTheRules_GivesWayToTheWordsAsSaid()
    {
        var server = new FakeServer(_ => Reply("print(\"Hello, World!\")\n[ORIGINAL_TRANSCRIPT]\nprint open quote hello world close quote"));
        using GeminiTranscriptionClient client = Lite(server, "cursor");

        Assert.Equal("Print \"hello world\".", await client.TranscribeAsync(Wav(TimeSpan.FromSeconds(3))));
    }

    [Fact]
    public async Task FlashLite_ShortAiPrompt_IsOneBlock_ItsListKept()
    {
        var server = new FakeServer(_ => Reply(
            "Hey Sam, quick update on the launch.\n\nThe build is done and testing starts Monday.\nBefore Friday can you do two things:\n" +
            "1. Update the pricing page\n2. Send the report to the client\n\nThanks,\nAlex"));
        using GeminiTranscriptionClient client = Lite(server, "cursor");

        Assert.Equal(
            "Hey Sam, quick update on the launch. The build is done and testing starts Monday.\nBefore Friday can you do two things:\n" +
            "1. Update the pricing page\n2. Send the report to the client\nThanks, Alex",
            await client.TranscribeAsync(Wav(TimeSpan.FromSeconds(10))));
    }

    [Fact]
    public async Task Flash_KeepsItsOwnSymbolRuleAndLayout()
    {
        var server = new FakeServer(_ => Reply("Quick update.\n\nThe build is done."));
        using var client = new GeminiTranscriptionClient(
            ConfigLoader.Load(new UserSettings(), Key), foregroundProcessNameProvider: () => "cursor", handler: server)
        {
            Models = [OnlinePresets.GeminiFlash],
        };

        Assert.Equal("Quick update.\n\nThe build is done.", await client.TranscribeAsync(Wav(TimeSpan.FromSeconds(3))));
        Assert.Contains(SpokenSymbols.PromptRule, Assert.Single(server.Bodies)["contents"]![0]!["parts"]![0]!["text"]!.GetValue<string>());
    }

    private static GeminiTranscriptionClient Lite(FakeServer server, string app) =>
        new(ConfigLoader.Load(new UserSettings(), Key), foregroundProcessNameProvider: () => app, handler: server)
        {
            Models = [OnlinePresets.GeminiFlashLite],
        };

    /// <summary>A generateContent reply whose answer comes in <paramref name="parts"/>.</summary>
    private static HttpResponseMessage Reply(params string[] parts) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(new JsonObject
        {
            ["candidates"] = new JsonArray
            {
                new JsonObject { ["content"] = new JsonObject { ["parts"] = new JsonArray(parts.Select(p => (JsonNode)new JsonObject { ["text"] = p }).ToArray()) } },
            },
        }.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    /// <summary>A 16 kHz 16-bit mono WAV of a steady tone.</summary>
    private static byte[] Wav(TimeSpan length)
    {
        using var stream = new MemoryStream();
        using (var writer = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(stream), new WaveFormat(16000, 16, 1)))
        {
            int samples = (int)(length.TotalSeconds * 16000);
            for (int i = 0; i < samples; i++)
            {
                writer.WriteSample((float)(0.25 * Math.Sin(2 * Math.PI * 440 * i / 16000.0)));
            }
        }

        return stream.ToArray();
    }

    /// <summary>Answers Gemini's requests; each body it is shown also holds the model, which Gemini puts in the address.</summary>
    private sealed class FakeServer(Func<JsonObject, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<JsonObject> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            JsonObject body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
            body["model"] = request.RequestUri!.AbsolutePath.Split('/')[^1].Split(':')[0];
            lock (Bodies)
            {
                Bodies.Add(body);
            }

            return respond(body);
        }
    }
}
