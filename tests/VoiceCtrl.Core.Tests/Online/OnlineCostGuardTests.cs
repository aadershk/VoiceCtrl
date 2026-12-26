using System.Net;
using System.Text.Json.Nodes;
using VoiceCtrl.Core.Online;
using VoiceCtrl.Core.Status;
using Xunit;

namespace VoiceCtrl.Core.Tests.Online;

/// <summary>4.1 · 83: out of credit or requests uses Offline and says why; a pricier provider waits for a yes.</summary>
public sealed class OnlineCostGuardTests
{
    private const string GeminiKey = "AIzaSyD4f9Kq2LmN8pQrStUvWxYz0123456789ab";
    private const string NvidiaKey = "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";
    private const string OpenAiKey = "sk-test-0000000000000000000000";

    private readonly Dictionary<OnlineProvider, string> _keys = [];
    private DateTimeOffset _now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private bool? _pricierFallback;
    private readonly ApiKeyHealth _health;

    public OnlineCostGuardTests() => _health = new ApiKeyHealth(() => OnlineProvider.Gemini, () => _now);

    private OnlineAccess Access() =>
        new(() => OnlineProvider.Gemini, p => _keys.GetValueOrDefault(p, ""), health: _health, pricierFallback: () => _pricierFallback);

    private static Task<string> Fail(HttpStatusCode status, string message) =>
        Task.FromException<string>(new OnlineServiceException(status, message));

    [Theory]
    [InlineData(HttpStatusCode.PaymentRequired, "Your prepaid credits are depleted.")]
    [InlineData(HttpStatusCode.TooManyRequests, "You exceeded your current quota: insufficient_quota")]
    public void OutOfCredit_IsTellableFromAnOrdinaryBusySignal(HttpStatusCode status, string message)
    {
        Assert.True(OnlineFailures.IsOutOfCredit(new OnlineServiceException(status, message)));
        Assert.False(OnlineFailures.IsOutOfCredit(new OnlineServiceException(HttpStatusCode.TooManyRequests, "Resource exhausted, try later")));
    }

    [Fact]
    public async Task OutOfCredit_RestsTheProviderForAnHour_AndSaysCredit()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;

        await Assert.ThrowsAsync<OnlineServiceException>(() =>
            Access().RunAsync("test", _ => Fail(HttpStatusCode.PaymentRequired, "credits depleted"), CancellationToken.None));

        Assert.Equal(new UsedUp(UsedUpReason.Credit, _now + ApiKeyHealth.CreditRetry), _health.UsedUp);
        Assert.True(_health.IsUnavailableFor(OnlineProvider.Gemini));

        _now += ApiKeyHealth.CreditRetry + TimeSpan.FromSeconds(1);
        Assert.Null(_health.UsedUp);
    }

    [Fact]
    public async Task DailyLimit_RestsTheProviderUntilPacificMidnight()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;

        await Assert.ThrowsAsync<OnlineServiceException>(() =>
            Access().RunAsync("test", _ => Fail(HttpStatusCode.TooManyRequests, "Quota exceeded: requests per day"), CancellationToken.None));

        Assert.Equal(UsedUpReason.DailyLimit, _health.UsedUp?.Reason);
        Assert.Equal(ModelAttempts.NextPacificMidnight(_now), _health.UsedUp?.Until);
    }

    [Fact]
    public async Task UsedUp_ClearsOnceTheProviderAnswersAgain()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;
        _health.ReportUsedUp(OnlineProvider.Gemini, UsedUpReason.Credit, _now + TimeSpan.FromHours(1));

        await Access().RunAsync("test", _ => Task.FromResult("ok"), CancellationToken.None);

        Assert.Null(_health.UsedUp);
    }

    [Fact]
    public void UsedUpProvider_GoesLastInTheChain()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;
        _keys[OnlineProvider.Nvidia] = NvidiaKey;
        _health.ReportUsedUp(OnlineProvider.Gemini, UsedUpReason.Credit, _now + TimeSpan.FromHours(1));

        Assert.Equal([OnlineProvider.Nvidia, OnlineProvider.Gemini], Access().Chain());
    }

    [Fact]
    public async Task Outage_WithAPricierKeySaved_DoesNotUseIt_AndAsksOnce()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;
        _keys[OnlineProvider.OpenAi] = OpenAiKey;
        OnlineAccess access = Access();
        List<OnlineProvider> asked = [];

        await Assert.ThrowsAsync<OnlineServiceException>(() => access.RunAsync("test", provider =>
        {
            asked.Add(provider);
            return Fail(HttpStatusCode.ServiceUnavailable, "overloaded");
        }, CancellationToken.None));

        Assert.Equal([OnlineProvider.Gemini], asked);
        Assert.Equal(OnlineProvider.OpenAi, access.TakePricierAsk());
        Assert.Null(access.TakePricierAsk());
    }

    [Fact]
    public async Task PricierAsk_LapsesAfterTwoMinutes()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;
        _keys[OnlineProvider.OpenAi] = OpenAiKey;
        OnlineAccess access = Access();
        await Assert.ThrowsAsync<OnlineServiceException>(() =>
            access.RunAsync("test", _ => Fail(HttpStatusCode.ServiceUnavailable, "overloaded"), CancellationToken.None));

        _now += TimeSpan.FromMinutes(3);

        Assert.Null(access.TakePricierAsk());
    }

    [Fact]
    public async Task Yes_LetsTheFallbackUseThePricierProvider_AndNeverAsksAgain()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;
        _keys[OnlineProvider.OpenAi] = OpenAiKey;
        _pricierFallback = true;
        OnlineAccess access = Access();

        string answer = await access.RunAsync("test", provider => provider == OnlineProvider.Gemini
            ? Fail(HttpStatusCode.ServiceUnavailable, "overloaded")
            : Task.FromResult("from OpenAI"), CancellationToken.None);

        Assert.Equal("from OpenAI", answer);
        Assert.Null(access.TakePricierAsk());
    }

    [Fact]
    public async Task No_KeepsThePricierProviderOut_WithoutAsking()
    {
        _keys[OnlineProvider.Gemini] = GeminiKey;
        _keys[OnlineProvider.OpenAi] = OpenAiKey;
        _pricierFallback = false;
        OnlineAccess access = Access();

        await Assert.ThrowsAsync<OnlineServiceException>(() =>
            access.RunAsync("test", _ => Fail(HttpStatusCode.ServiceUnavailable, "overloaded"), CancellationToken.None));

        Assert.Equal([OnlineProvider.Gemini], access.Chain());
        Assert.Null(access.TakePricierAsk());
    }

    [Fact]
    public void ThePricierProvider_IsStillUsed_WhenItIsTheOnlyKey()
    {
        _keys[OnlineProvider.OpenAi] = OpenAiKey;

        Assert.Equal([OnlineProvider.OpenAi], Access().Chain());
    }

    [Fact]
    public void Gemini_DefaultsToFlashLite_WithFlashAsTheBackup()
    {
        OnlineEndpoint endpoint = OnlinePresets.For(OnlineProvider.Gemini, new OtherProviderSettings());

        Assert.Equal("gemini-3.5-flash-lite", endpoint.AudioModel);
        Assert.Equal("gemini-3.6-flash", OnlinePresets.BackupFor(OnlinePresets.GeminiFlashLite));
        Assert.Equal("gemini-3.5-flash-lite", OnlinePresets.BackupFor(OnlinePresets.GeminiFlash));
    }

    [Fact]
    public void PickedModel_IsWhatTheEndpointUses()
    {
        var access = new OnlineAccess(() => OnlineProvider.Gemini, _ => GeminiKey,
            model: p => p == OnlineProvider.Gemini ? "gemini-3.6-flash" : null);

        Assert.Equal("gemini-3.6-flash", access.EndpointFor(OnlineProvider.Gemini).AudioModel);
    }

    [Fact]
    public void ModelRow_NotesTheRecommendedOne_AndAddsACustomPick()
    {
        ModelRow row = OnlineModels.RowFor(OnlineProvider.Gemini, "gemini-custom-x")!;

        Assert.Equal(["gemini-3.5-flash-lite", "gemini-3.6-flash", "gemini-custom-x"], row.Options.Select(o => o.Id));
        Assert.StartsWith("Recommended", row.Options[0].Note);
        Assert.False(row.Options[2].Tested);
        Assert.Null(OnlineModels.RowFor(OnlineProvider.Other, "anything"));
    }

    [Fact]
    public void NewerGemini_KeepsDictationModelsAtLeastAsNewAsTheTestedOnes()
    {
        JsonNode list = JsonNode.Parse("""
            {"models":[
              {"name":"models/gemini-3.7-flash-preview","displayName":"Gemini 3.7 Flash Preview","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-3.6-flash","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-2.5-pro","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-3.7-flash-tts","supportedGenerationMethods":["generateContent"]},
              {"name":"models/gemini-3.7-pro","supportedGenerationMethods":["countTokens"]}
            ]}
            """)!;

        IReadOnlyList<ModelOption> newer = OnlineModels.NewerGemini(list, new HashSet<string> { "gemini-3.5-flash-lite", "gemini-3.6-flash" });

        Assert.Equal(["gemini-3.7-flash-preview"], newer.Select(o => o.Id));
        Assert.Equal("Gemini 3.7 Flash Preview", newer[0].Name);
    }

    [Fact]
    public void NewerCompatible_KeepsAudioModels_WithoutDatedSnapshots()
    {
        JsonNode list = JsonNode.Parse("""
            {"data":[
              {"id":"gpt-audio-2","created":300},
              {"id":"gpt-audio-2-2026-11-01","created":290},
              {"id":"gpt-audio-1.5","created":200},
              {"id":"gpt-5","created":400}
            ]}
            """)!;

        IReadOnlyList<ModelOption> newer = OnlineModels.NewerCompatible(OnlineProvider.OpenAi, list, new HashSet<string> { "gpt-audio-1.5" });

        Assert.Equal(["gpt-audio-2"], newer.Select(o => o.Id));
    }

    [Theory]
    [InlineData("gemini-3.6-flash", true)]
    [InlineData("nvidia/nemotron-3-nano-omni", true)]
    [InlineData("bad model", false)]
    [InlineData("../../x?y=1", false)]
    [InlineData("", false)]
    public void IsModelId_TakesOnlyAModelName(string id, bool ok) => Assert.Equal(ok, OnlineModels.IsModelId(id));
}
