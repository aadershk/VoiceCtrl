using System.IO;
using System.IO.Compression;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.EmailRequests;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public sealed class SmartCleanupServiceTests : IDisposable
{
    private static readonly PromptContext Standard = new("standard", null, null, null, false);
    private const string Retraction = "Send it to John, actually, make that Sarah, by Friday.";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"voicectrl-test-smart-{Guid.NewGuid():N}");
    private readonly SettingsStore _settings;
    private readonly List<FakeModel> _created = [];
    private Func<ModelRequest, CancellationToken, Task<string?>> _reply = (_, _) => Task.FromResult<string?>("Send it to Sarah by Friday.");

    /// <summary>What the fake server says each answer took; null sends no timings.</summary>
    private ModelTimings? _timings;

    /// <summary>Whether the fake server has the rules saved on disk; false reads them cold.</summary>
    private bool _rulesSaved = true;

    private const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>The PC's memory as the service reads it: plenty unless a test says otherwise.</summary>
    private PcMemory _memory = new(16 * Gigabyte, 12 * Gigabyte, 20 * Gigabyte);

    /// <summary>Models the pack manager was asked to download.</summary>
    private readonly List<string> _downloads = [];

    public SmartCleanupServiceTests()
    {
        _settings = SettingsStore.InMemory(new UserSettings());
    }

    private sealed class FakeModel(Func<ModelRequest, CancellationToken, Task<string?>> reply) : ISmartCleanupModel
    {
        public bool Disposed { get; private set; }

        public List<ModelRequest> Requests { get; } = [];

        public ModelTimings? Timings { get; init; }

        public bool Saved { get; init; } = true;

        public bool HasSavedRules(KeptRules rules) => Saved;

        public List<bool> SpeechSteps { get; } = [];

        public void SpeechFirst(bool on) => SpeechSteps.Add(on);

        public async Task<string?> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            string? answer = await reply(request, cancellationToken);
            if (Timings is { } timings)
            {
                request.Timed?.Invoke(timings);
            }

            return answer;
        }

        public void Dispose() => Disposed = true;
    }

    private SmartCleanupService NewService(bool installed = true, OfflineModel? pack = null)
    {
        if (installed)
        {
            InstallPack(pack ?? SmartCleanupPacks.Standard);
        }

        var packs = new SmartCleanupPackManager(
            _settings,
            _root,
            (model, _, _) =>
            {
                _downloads.Add(model.Directory);
                return Task.CompletedTask;
            },
            () => Task.CompletedTask,
            () => TimeSpan.Zero);
        return new SmartCleanupService(_settings, packs, 4, (_, _) =>
        {
            var model = new FakeModel((request, token) => _reply(request, token)) { Timings = _timings, Saved = _rulesSaved };
            _created.Add(model);
            return model;
        }, () => _memory);
    }

    private void FreeMemory(double gigabytes) => _memory = _memory with { FreeBytes = (long)(gigabytes * Gigabyte) };

    /// <summary>A measured speed for the Standard pack the tests install.</summary>
    private void Measured(double read, double write) =>
        _settings.Update(s => s with
        {
            Transcription = s.Transcription with { SmartCleanupSpeed = new CleanupSpeed(SmartCleanupPacks.Standard.Directory, read, write) },
        });

    /// <summary>About 70 words with fillers the model would take out: long, and past the gate.</summary>
    private static readonly string LongText = string.Join(' ', Enumerable.Repeat("We should meet on Monday to go over the plan.", 7))
        + " So, you know, let me know what works.";

    /// <summary>The same with a spoken correction in it.</summary>
    private static readonly string LongRetraction = string.Join(' ', Enumerable.Repeat("We should meet on Monday to go over the plan.", 7))
        + " Send it to John, actually, make that Sarah, by Friday.";

    private void InstallPack(OfflineModel model)
    {
        string folder = model.PathUnder(_root);
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, SmartCleanupPacks.ModelFile), [1]);
        using (ZipArchive zip = ZipFile.Open(Path.Combine(folder, SmartCleanupPacks.ServerArchive), ZipArchiveMode.Create))
        {
            zip.CreateEntry("llama-server.exe");
        }
    }

    private Task<SmartCleanupResult> Clean(SmartCleanupService service) =>
        service.Clean(Retraction, Standard, "", [], CancellationToken.None);

    [Fact]
    public void NothingInstalled_IsNotAvailable() => Assert.False(NewService(installed: false).IsAvailable);

    [Fact]
    public void Installed_IsAvailable_UntilTheSwitchIsOff()
    {
        SmartCleanupService service = NewService();
        Assert.True(service.IsAvailable);

        _settings.Update(s => s with { Transcription = s.Transcription with { SmartCleanup = false } });

        Assert.False(service.IsAvailable);
    }

    [Fact]
    public async Task Clean_UsesTheInstalledModel_AndReusesItForTheNextDictation()
    {
        SmartCleanupService service = NewService();

        SmartCleanupResult first = await Clean(service);
        await Clean(service);

        Assert.True(first.Applied);
        Assert.Equal("Send it to Sarah by Friday.", first.Text);
        Assert.Single(_created);
        Assert.Equal(2, _created[0].Requests.Count);
    }

    [Fact]
    public async Task SpeechFirst_OnAPcWithoutTheCores_TellsTheLoadedModelOnceEachWay()
    {
        SmartCleanupService service = NewService();
        Assert.Null(service.SpeechFirst(Environment.ProcessorCount));
        await Clean(service);

        IDisposable? step = service.SpeechFirst(Environment.ProcessorCount);
        step!.Dispose();
        step.Dispose();

        Assert.Equal([true, false], _created.Single().SpeechSteps);
    }

    [Fact]
    public async Task SpeechFirst_OnAPcWithTheCoresForBoth_LeavesTheModelAlone()
    {
        SmartCleanupService service = NewService();
        await Clean(service);

        Assert.Null(service.SpeechFirst(Environment.ProcessorCount - 4));
        Assert.Empty(_created.Single().SpeechSteps);
    }

    [Fact]
    public async Task Clean_WhenNotInstalled_KeepsTheRuleCleanedText()
    {
        SmartCleanupService service = NewService(installed: false);

        SmartCleanupResult result = await Clean(service);

        Assert.False(result.Applied);
        Assert.Equal(Retraction, result.Text);
        Assert.Empty(_created);
    }

    /// <summary>4.1 · 66: loading the model with memory critical could hang the PC, so the Dictation
    /// gets the lighter cleanup and the pill says why once; with room again the model comes back.</summary>
    [Fact]
    public async Task CriticalMemory_LeavesTheModelUnloaded_AndThePillSaysSoOnce()
    {
        SmartCleanupService service = NewService();
        FreeMemory(0.5);

        SmartCleanupResult result = await Clean(service);
        Assert.False(result.Applied);
        Assert.Equal(Retraction, result.Text);
        Assert.Empty(_created);
        Assert.Equal(OverlayNotice.MemoryCritical, service.TakeMemoryNotice());
        Assert.Null(service.TakeMemoryNotice());

        await Clean(service);
        Assert.Null(service.TakeMemoryNotice());

        FreeMemory(10);
        Assert.True((await Clean(service)).Applied);
        Assert.Single(_created);
        Assert.Null(service.TakeMemoryNotice());
    }

    /// <summary>A short text the model wouldn't be asked about says nothing about memory.</summary>
    [Fact]
    public async Task CriticalMemory_SaysNothing_WhenTheModelWouldNotHaveRun()
    {
        SmartCleanupService service = NewService();
        FreeMemory(0.5);

        await service.Clean("Okay.", Standard, "", [], CancellationToken.None);

        Assert.Null(service.TakeMemoryNotice());
    }

    [Fact]
    public async Task NearlyFullMemory_StillCleans_AndWarnsOnce_UntilMemoryHasRoomAgain()
    {
        SmartCleanupService service = NewService();
        await Clean(service);
        FreeMemory(1.8);

        Assert.True((await Clean(service)).Applied);
        Assert.Equal(OverlayNotice.MemoryNearlyFull, service.TakeMemoryNotice());
        await Clean(service);
        Assert.Null(service.TakeMemoryNotice());

        FreeMemory(8);
        await Clean(service);
        FreeMemory(1.8);
        await Clean(service);
        Assert.Equal(OverlayNotice.MemoryNearlyFull, service.TakeMemoryNotice());
    }

    [Fact]
    public async Task ALoadedModel_IsLetGo_WhenMemoryTurnsCritical_AndThenStaysOut()
    {
        SmartCleanupService service = NewService();
        await Clean(service);
        FreeMemory(0.5);

        service.CheckMemory();

        Assert.True(_created[0].Disposed);
        Assert.False((await Clean(service)).Applied);
        Assert.Single(_created);
        Assert.Equal(OverlayNotice.MemoryCritical, service.TakeMemoryNotice());
    }

    [Fact]
    public async Task ABusyModel_IsNotLetGo_EvenWithMemoryCritical()
    {
        TaskCompletionSource<string?> answer = new();
        _reply = (_, _) => answer.Task;
        SmartCleanupService service = NewService();
        Task<SmartCleanupResult> cleaning = Clean(service);
        FreeMemory(0.5);

        service.CheckMemory();
        Assert.False(_created[0].Disposed);

        answer.SetResult("Send it to Sarah by Friday.");
        Assert.True((await cleaning).Applied);
        service.CheckMemory();
        Assert.True(_created[0].Disposed);
    }

    /// <summary>4.1 · 10: 4.0 turned Smart cleanup off after three slow or failed calls in a row,
    /// until a restart. It now stays on; the limits adapt instead.</summary>
    [Fact]
    public async Task FailedDictations_NeverTurnSmartCleanupOff()
    {
        _reply = (_, _) => throw new InvalidOperationException("server died");
        SmartCleanupService service = NewService();

        for (int i = 0; i < 5; i++)
        {
            await Clean(service);
        }

        Assert.True(service.IsAvailable);
    }

    [Fact]
    public async Task ALongTextThisPcCantCleanInTime_GetsTheLighterCleanup_WithoutAskingTheModel()
    {
        Measured(read: 30, write: 3);
        SmartCleanupService service = NewService();
        var trace = new EngineTrace();

        SmartCleanupResult result = await service.Clean(LongText, Standard, "", [], CancellationToken.None, trace);

        Assert.False(result.Applied);
        Assert.Equal(LongText, result.Text);
        Assert.Equal(SmartCleanupEngine.LighterReason, result.Reason);
        Assert.Equal("lighter cleanup", trace.SmartCleanup);
        Assert.All(_created, model => Assert.Empty(model.Requests));
    }

    [Fact]
    public async Task ALongText_ThisPcCantCleanInTime_IsNotMendedEither()
    {
        Measured(read: 30, write: 3);
        SmartCleanupService service = NewService();

        string mended = await service.Mend(LongText + " We flew to Eindovind.", Standard, [], MendVocabulary, CancellationToken.None);

        Assert.EndsWith("Eindovind.", mended);
        Assert.All(_created, model => Assert.Empty(model.Requests));
    }

    /// <summary>Owner, 4.1 · 10: spoken corrections always get full cleanup. Left to the rules,
    /// "send it to John, actually, make that Sarah" would paste the wrong name.</summary>
    [Fact]
    public async Task ALongTextWithASpokenCorrection_IsStillCleaned_OnASlowPc()
    {
        Measured(read: 30, write: 3);
        _reply = (_, _) => Task.FromResult<string?>(LongRetraction.Replace("John, actually, make that Sarah,", "Sarah"));
        SmartCleanupService service = NewService();

        SmartCleanupResult result = await service.Clean(LongRetraction, Standard, "", [], CancellationToken.None);

        Assert.NotEqual(SmartCleanupEngine.LighterReason, result.Reason);
        Assert.Single(_created.Single().Requests);
    }

    [Fact]
    public async Task AShortCorrection_IsCleaned_EvenOnASlowPc()
    {
        Measured(read: 30, write: 3);
        SmartCleanupService service = NewService();

        SmartCleanupResult result = await Clean(service);

        Assert.True(result.Applied);
    }

    [Fact]
    public async Task TheFirstLighterCleanup_IsExplainedOnce()
    {
        Measured(read: 30, write: 3);
        SmartCleanupService service = NewService();

        await service.Clean(LongText, Standard, "", [], CancellationToken.None);
        Assert.True(service.TakeLighterCleanupNotice());
        Assert.False(service.TakeLighterCleanupNotice());

        await service.Clean(LongText, Standard, "", [], CancellationToken.None);
        Assert.False(service.TakeLighterCleanupNotice());
        Assert.True(_settings.Current.Transcription.LighterCleanupExplained);
    }

    [Fact]
    public async Task RealAnswers_KeepTheMeasuredSpeedCurrent()
    {
        Measured(read: 55, write: 7.5);
        _timings = new ModelTimings(1200, 40, 1000, 30, 15_000); // 2 tokens a second
        SmartCleanupService service = NewService();

        await Clean(service);

        Assert.InRange(_settings.Current.Transcription.SmartCleanupSpeed!.WriteTokensPerSecond, 5.5, 6.0);
    }

    [Fact]
    public async Task ATimeout_MakesTheMeasuredSpeedSlower()
    {
        Measured(read: 55, write: 40);
        _reply = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        };
        SmartCleanupService service = NewService();

        SmartCleanupResult result = await Clean(service);

        Assert.Equal("timed out", result.Reason);
        Assert.Equal(30, _settings.Current.Transcription.SmartCleanupSpeed!.WriteTokensPerSecond, 3);
    }

    [Fact]
    public async Task TheSpeedCheck_MeasuresTheInstalledModel_SavesIt_AndLetsTheModelGo()
    {
        _timings = new ModelTimings(0, 120, 2000, 90, 12_000);
        SmartCleanupService service = NewService();

        await service.CheckSpeedIfNeededAsync();

        CleanupSpeed speed = _settings.Current.Transcription.SmartCleanupSpeed!;
        Assert.Equal(SmartCleanupPacks.Standard.Directory, speed.Model);
        Assert.Equal(60, speed.ReadTokensPerSecond, 3);
        Assert.Equal(7.5, speed.WriteTokensPerSecond, 3);
        Assert.True(_created.Single().Disposed);
    }

    [Fact]
    public async Task TheSpeedCheck_RunsOncePerModel()
    {
        Measured(read: 55, write: 7.5);
        SmartCleanupService service = NewService();

        await service.CheckSpeedIfNeededAsync();

        Assert.Empty(_created);
    }

    /// <summary>4.1 · 79: a slow speed check no longer moves anything; Better is replaced at start.</summary>
    [Fact]
    public async Task TheSpeedCheck_OnARetiredModel_OnlyRecordsItsSpeed()
    {
        _timings = new ModelTimings(0, 120, 4000, 90, 22_500); // 4 tokens a second
        SmartCleanupService service = NewService(pack: SmartCleanupPacks.Better);

        await service.CheckSpeedIfNeededAsync();

        Assert.Equal(SmartCleanupPacks.Better.Directory, _settings.Current.Transcription.SmartCleanupSpeed?.Model);
        Assert.Empty(_downloads);
    }

    [Fact]
    public async Task ADictationStarting_InterruptsTheSpeedCheck_WhichRunsAgainLater()
    {
        TaskCompletionSource checkStarted = new();
        _reply = async (request, token) =>
        {
            if (request.MaxTokens == SmartCleanupService.CheckMaxTokens)
            {
                checkStarted.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }

            return "x";
        };
        SmartCleanupService service = NewService();

        Task check = service.CheckSpeedIfNeededAsync();
        await checkStarted.Task;
        await service.PrimeAsync(Standard, "", [], CancellationToken.None);
        await check;

        Assert.Null(_settings.Current.Transcription.SmartCleanupSpeed);
        Assert.False(_created.Single().Disposed);
    }

    /// <summary>4.1 · 80: an interrupted check runs at the idle unload on the model still loaded, then
    /// lets it go. It used to unload, start a fresh server and hold the memory anyway (4.1 · 75).</summary>
    [Fact]
    public async Task AnInterruptedSpeedCheck_RunsAtTheIdleUnload_OnTheLoadedModel_ThenLetsItGo()
    {
        _timings = new ModelTimings(0, 120, 2000, 90, 12_000);
        SmartCleanupService service = NewService();
        await service.PrimeAsync(Standard, "", [], CancellationToken.None);

        service.LetGoWhenIdle();
        await WaitUntil(() => _settings.Current.Transcription.SmartCleanupSpeed is not null && _created.Single().Disposed);

        Assert.Single(_created);
    }

    [Fact]
    public async Task WithItsSpeedKnown_TheIdleUnload_JustLetsTheModelGo()
    {
        Measured(read: 55, write: 7.5);
        SmartCleanupService service = NewService();
        await service.PrimeAsync(Standard, "", [], CancellationToken.None);

        service.LetGoWhenIdle();

        Assert.True(_created.Single().Disposed);
    }

    private static async Task WaitUntil(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
    }

    /// <summary>Ticket 55: a Dictation into a new kind of app ends while the model is still reading
    /// that app's notes. Sent alongside, the cleanup would land in the server's other slot and read
    /// the whole prompt cold; it waits for the reading instead, and the wait is not the model being slow.</summary>
    [Fact]
    public async Task ACleanupDuringThePrime_WaitsForIt_AndTheWaitDoesNotCountAsSlow()
    {
        TaskCompletionSource primeRead = new();
        List<string> order = [];
        _reply = async (request, _) =>
        {
            if (request.MaxTokens == 1)
            {
                order.Add("prime");
                await primeRead.Task;
                return "x";
            }

            order.Add("clean");
            return "Send it to Sarah by Friday.";
        };
        SmartCleanupService service = NewService();

        Task priming = service.PrimeAsync(Standard, "", [], CancellationToken.None);
        Task<SmartCleanupResult> cleaning = Clean(service);
        await Task.Delay(TimeSpan.FromSeconds(6)); // longer than the Standard tier's whole wait for this text
        Assert.DoesNotContain("clean", order);

        primeRead.SetResult();
        await priming;
        SmartCleanupResult result = await cleaning;

        Assert.True(result.Applied);
        Assert.Equal("clean", order[^1]);
    }

    /// <summary>4.1 · 41: rules never saved take 30–40 s to read on a laptop. A Dictation ending during
    /// that read can't use it, so it gets the rule-cleaned text at once, without a model call, and the
    /// measured speed stays as it was.</summary>
    [Fact]
    public async Task ACleanupDuringAColdPrime_GoesAheadAtOnce_AndDoesNotCountAsSlow()
    {
        Measured(read: 55, write: 40);
        _rulesSaved = false;
        TaskCompletionSource primeRead = new();
        _reply = async (request, _) =>
        {
            if (request.MaxTokens == 1)
            {
                await primeRead.Task;
                return "x";
            }

            return "Send it to Sarah by Friday.";
        };
        SmartCleanupService service = NewService();

        Task priming = service.PrimeAsync(Standard, "", [], CancellationToken.None);
        SmartCleanupResult result = await Clean(service).WaitAsync(TimeSpan.FromSeconds(5));
        primeRead.SetResult();
        await priming;

        Assert.False(result.Applied);
        Assert.Equal(SmartCleanupService.StillReadingReason, result.Reason);
        Assert.All(_created.Single().Requests, request => Assert.True(request.Keep)); // primes only
        Assert.Equal(40, _settings.Current.Transcription.SmartCleanupSpeed!.WriteTokensPerSecond, 3);
    }

    [Fact]
    public async Task Unload_EndsTheModel_AndTheNextDictationStartsANewOne()
    {
        SmartCleanupService service = NewService();
        await Clean(service);

        service.Unload();
        await Clean(service);

        Assert.True(_created[0].Disposed);
        Assert.Equal(2, _created.Count);
    }

    [Fact]
    public async Task Prime_SendsTheRulesWithRoomForOneToken()
    {
        SmartCleanupService service = NewService();

        await service.PrimeAsync(Standard, "", [], CancellationToken.None);

        // The cleanup rules first, then the word-mending rules, each read once and kept by the server.
        Assert.Equal(2, _created[0].Requests.Count);
        ModelRequest request = _created[0].Requests[0];
        Assert.Equal(1, request.MaxTokens);
        Assert.Equal(SmartCleanupPrompt.System(Standard.CleanupLevel, ""), request.System);
    }

    [Fact]
    public async Task Prime_KeepsEachRuleSetInASlotOfItsOwn_SoTheyCanBeSavedToDisk()
    {
        SmartCleanupService service = NewService();

        await service.PrimeAsync(Standard, "", [], CancellationToken.None);

        // Slot 0 holds the cleanup rules and slot 1 the mending rules; only a prime is kept, since a
        // Dictation's own words must never be written to disk.
        Assert.Equal([KeptRules.Cleanup, KeptRules.Mend], _created[0].Requests.Select(r => r.Rules));
        Assert.All(_created[0].Requests, r => Assert.True(r.Keep));
    }

    [Fact]
    public async Task Clean_NeverAsksToKeepItsSlot()
    {
        SmartCleanupService service = NewService();

        await Clean(service);

        Assert.All(_created[0].Requests, r => Assert.False(r.Keep));
    }

    [Fact]
    public async Task RewriteAndEmailRules_TakeTurnsInTheMendingSlot_AndOnlyTheirPrimesAreKept()
    {
        SmartCleanupService service = NewService();

        await service.PrimeRewrite(CancellationToken.None);
        await service.Rewrite("make it shorter", "A long text.", [new DictionaryEntry("Bluepeak", [])], CancellationToken.None);
        await service.PrimeEmail(CancellationToken.None);
        await service.WriteEmailBody(new EmailRequest("Write an email to Sam.", "Sam"), [new DictionaryEntry("Priya", [])], CancellationToken.None);

        // 4.1 · 40: the cleanup rules in slot 0 are never pushed out, and the words of a rewrite or an
        // email never reach the disk.
        Assert.Equal(
            [KeptRules.Rewrite, KeptRules.Rewrite, KeptRules.Email, KeptRules.Email],
            _created[0].Requests.Select(r => r.Rules));
        Assert.Equal([true, false, true, false], _created[0].Requests.Select(r => r.Keep));
        Assert.All(_created[0].Requests, r => Assert.Equal(1, r.Rules!.Slot));

        // The spellings ride with the request, so the rules read once stay the same.
        Assert.Equal(_created[0].Requests[0].System, _created[0].Requests[1].System);
        Assert.Contains("Bluepeak", _created[0].Requests[1].User);
        Assert.Equal(_created[0].Requests[2].System, _created[0].Requests[3].System);
        Assert.Contains("Priya", _created[0].Requests[3].User);
    }

    [Fact]
    public async Task TheSpeedCheck_AlsoReadsTheRewriteAndEmailRulesAhead_AndKeepsThem()
    {
        _timings = new ModelTimings(0, 120, 2000, 90, 12_000);
        SmartCleanupService service = NewService();

        await service.CheckSpeedIfNeededAsync();

        // 4.1 · 40: so the first rewrite and email after Setup don't read their rules cold.
        Assert.Equal(
            [null, KeptRules.Rewrite, KeptRules.Email],
            _created.Single().Requests.Select(r => r.Rules));
        Assert.Equal([false, true, true], _created.Single().Requests.Select(r => r.Keep));
        Assert.True(_created.Single().Disposed);
    }

    [Fact]
    public async Task Prime_ForWordForWord_SkipsTheMendingRules()
    {
        SmartCleanupService service = NewService();

        await service.PrimeAsync(new PromptContext(CleanupLevels.Verbatim, null, null, null, false), "", [], CancellationToken.None);

        Assert.Single(_created[0].Requests);
    }

    [Fact]
    public async Task Prime_WhenOff_DoesNotStartTheModel()
    {
        SmartCleanupService service = NewService();
        _settings.Update(s => s with { Transcription = s.Transcription with { SmartCleanup = false } });

        await service.PrimeAsync(Standard, "", [], CancellationToken.None);

        Assert.Empty(_created);
    }

    private static readonly BuiltInVocabulary MendVocabulary = new(
        ["Eindhoven"], ["we", "flew", "to", "and", "then", "took", "the", "train", "for", "a", "weekend"]);

    [Fact]
    public async Task Mend_FillsTheTrace_WithThePairsAndTheModelTime()
    {
        _reply = (_, _) => Task.FromResult<string?>("eindovind -> eindhoven\nweekend -> fortnight");
        SmartCleanupService service = NewService();
        var trace = new EngineTrace();

        string mended = await service.Mend("We flew to Eindovind and then took the train.", Standard, [], MendVocabulary, CancellationToken.None, trace);

        Assert.Equal("We flew to Eindhoven and then took the train.", mended);
        Assert.Equal("ran", trace.Mend);
        Assert.Equal(2, trace.MendProposed);
        Assert.Equal(1, trace.MendRefused);
        Assert.Equal([new WordPair("eindovind", "Eindhoven")], trace.MendApplied);
    }

    [Fact]
    public async Task Mend_WithNothingToCheck_LeavesTheTraceSkipped()
    {
        SmartCleanupService service = NewService();
        var trace = new EngineTrace();

        await service.Mend("We flew to the train for a weekend.", Standard, [], MendVocabulary, CancellationToken.None, trace);

        Assert.Equal("skipped", trace.Mend);
        Assert.Empty(_created.SelectMany(model => model.Requests));
    }

    [Fact]
    public async Task Mend_WhenTheModelIsTooSlow_RecordsATimeout()
    {
        _reply = async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return null;
        };
        SmartCleanupService service = NewService();
        var trace = new EngineTrace();

        await service.Mend("We flew to Eindovind and then took the train.", Standard, [], MendVocabulary, CancellationToken.None, trace);

        Assert.Equal("timed out", trace.Mend);
    }

    [Fact]
    public async Task Clean_FillsTheTrace_WithItsOutcome()
    {
        SmartCleanupService service = NewService();
        var trace = new EngineTrace();

        await service.Clean(Retraction, Standard, "", [], CancellationToken.None, trace);

        Assert.Equal("applied", trace.SmartCleanup);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
