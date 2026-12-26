using System.IO;
using System.Text.Json;
using VoiceCtrl.Core.Online;
using VoiceCtrl.Core.Bridge;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Setup;
using VoiceCtrl.Core.Status;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Tests.Transcription;

public sealed class TranscriptionSettingsServiceTests : IDisposable
{
    private const string GoodKey = "AIzaSyD-1234567890abcdefghijklmnop3f9a";

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"voicectrl-test-tsettings-{Guid.NewGuid():N}");
    private readonly SettingsStore _settings = SettingsStore.InMemory(new UserSettings());
    private readonly SecretsStore _secrets = SecretsStore.InMemory();
    private readonly ApiKeyHealth _health = new();
    private readonly List<string> _validated = [];
    private KeyValidation _answer = KeyValidation.Valid;
    private readonly TranscriptionSettingsService _service;
    private readonly List<string> _smartDownloads = [];
    private readonly List<string> _packDownloads = [];
    private int _changes;

    public TranscriptionSettingsServiceTests()
    {
        _service = NewService();
        _service.Changed += () => _changes++;
    }

    private TranscriptionSettingsService NewService(int physicalCores = 8)
    {
        var packs = new OfflinePackManager(_settings, _root, (model, _, _) =>
        {
            _packDownloads.Add(model.Directory);
            return Task.CompletedTask;
        }, () => Task.CompletedTask, () => TimeSpan.Zero);
        var smartPacks = new SmartCleanupPackManager(_settings, _root, (model, _, _) =>
        {
            _smartDownloads.Add(model.Directory);
            return Task.CompletedTask;
        }, () => Task.CompletedTask, () => TimeSpan.Zero);
        return new TranscriptionSettingsService(_settings, _secrets, _health, packs, smartPacks, (_, key, _) =>
        {
            _validated.Add(key);
            return Task.FromResult(new KeyCheckOutcome(_answer));
        }, physicalCores: physicalCores);
    }

    /// <summary>A Smart cleanup model's files, as a finished download leaves them.</summary>
    private void Install(OfflineModel model)
    {
        string folder = model.PathUnder(_root);
        Directory.CreateDirectory(folder);
        foreach (OfflineModelFile file in model.Files)
        {
            File.WriteAllBytes(Path.Combine(folder, file.Local), [1]);
        }
    }

    [Fact]
    public void ByDefault_ItIsAutoStandardWithNoKeyAndEnglishOnly()
    {
        TranscriptionSettingsView view = _service.View();

        Assert.Equal(TranscriptionModePreference.Auto, view.Mode);
        Assert.Equal("standard", view.DefaultCleanup);
        Assert.Equal(ApiKeyState.None, view.KeyState);
        Assert.Null(view.KeyMask);
        Assert.Equal(OfflinePack.None, view.InstalledPack);
        Assert.Null(view.DownloadingPack);
        Assert.Equal([OfflinePack.European, OfflinePack.AllLanguages], view.Packs.Select(p => p.Pack));
    }

    [Fact]
    public void ByDefault_SmartCleanupIsOnWithNothingDownloaded()
    {
        TranscriptionSettingsView view = _service.View();

        Assert.True(view.SmartCleanup);
        Assert.False(view.SmartCleanupInstalled);
        Assert.False(view.SmartCleanupDownloading);
        Assert.Equal(SmartCleanupPacks.Standard.ApproxBytes, view.SmartCleanupBytes);
    }

    [Fact]
    public async Task SwitchingSmartCleanupOff_IsSavedAndStartsNoDownload()
    {
        await _service.SetSmartCleanup(false);

        Assert.False(_settings.Current.Transcription.SmartCleanup);
        Assert.Empty(_smartDownloads);
    }

    [Fact]
    public async Task SwitchingSmartCleanupOn_WithNoModelOnDisk_DownloadsStandard()
    {
        await _service.SetSmartCleanup(false);

        await _service.SetSmartCleanup(true);

        Assert.True(_settings.Current.Transcription.SmartCleanup);
        Assert.Equal(["llm-gemma4-e2b"], _smartDownloads);
    }

    [Fact]
    public async Task TryAgain_DownloadsStandard()
    {
        await _service.RetrySmartCleanupDownload();

        Assert.Equal(["llm-gemma4-e2b"], _smartDownloads);
    }

    /// <summary>4.1 · 79: Settings offers no model choice; a retired model shows as the one that runs.</summary>
    [Fact]
    public void ARetiredModel_CountsAsInstalled_WithNothingOffered()
    {
        Install(SmartCleanupPacks.LegacyStandard);

        TranscriptionSettingsView view = _service.View();

        Assert.True(view.SmartCleanupInstalled);
        Assert.True(view.SmartCleanupRetired);
    }

    [Fact]
    public void A4_0EnglishModel_IsOfferedTheNewOne_WithItsDownloadSize()
    {
        Install(OfflineModels.LegacyEnglish);

        Assert.Equal(new SpeechModelOffer(OfflinePack.None, OfflineModels.English.ApproxBytes), _service.View().SpeechModelOffer);
    }

    [Fact]
    public void A4_1Install_IsOfferedNoSpeechModel()
    {
        Assert.Null(_service.View().SpeechModelOffer);

        Install(OfflineModels.English);
        Assert.Null(_service.View().SpeechModelOffer);
    }

    [Fact]
    public void A4_0EuropeanPack_IsOfferedUltra()
    {
        _settings.Update(s => s with { Transcription = s.Transcription with { OfflinePack = OfflinePack.European } });
        Install(OfflineModels.LegacyEuropean);

        Assert.Equal(new SpeechModelOffer(OfflinePack.European, OfflineModels.European.ApproxBytes), _service.View().SpeechModelOffer);
    }

    [Fact]
    public void NotNow_HidesTheSpeechModelOffer_UntilTheNextStart()
    {
        Install(OfflineModels.LegacyEnglish);
        int before = _changes;

        _service.DismissSpeechModelOffer();

        Assert.Null(_service.View().SpeechModelOffer);
        Assert.True(_changes > before, "the page hears that the offer went");
        Assert.NotNull(NewService().View().SpeechModelOffer);
        Assert.Empty(_packDownloads);
    }

    [Fact]
    public async Task AcceptingTheSpeechModelOffer_DownloadsTheNewModel()
    {
        Install(OfflineModels.LegacyEnglish);

        await _service.AcceptSpeechModelOffer();

        Assert.Equal([OfflineModels.English.Directory], _packDownloads);
    }

    [Fact]
    public void TheRowSays_WhenLongDictationsGetTheLighterCleanupOnThisPc()
    {
        Install(SmartCleanupPacks.Better);
        Assert.False(_service.View().SmartCleanupLighterLong);

        _settings.Update(s => s with
        {
            Transcription = s.Transcription with { SmartCleanupSpeed = new CleanupSpeed(SmartCleanupPacks.Better.Directory, 55, 7.5) },
        });

        Assert.True(_service.View().SmartCleanupLighterLong);
    }

    [Fact]
    public void TheMeasuredPackFacts_AreWhatTheRowStates()
    {
        IReadOnlyList<OfflinePackInfo> packs = _service.View().Packs;

        OfflinePackInfo european = packs.Single(p => p.Pack == OfflinePack.European);
        OfflinePackInfo all = packs.Single(p => p.Pack == OfflinePack.AllLanguages);
        Assert.Equal(25, european.Languages);
        Assert.False(european.Slower);
        Assert.InRange(european.Bytes, 660_000_000, 680_000_000);
        Assert.True(all.Slower);
        Assert.InRange(all.Bytes, 1_030_000_000, 1_040_000_000);
    }

    [Fact]
    public void SetMode_IsSavedAndAnnounced()
    {
        _service.SetMode(TranscriptionModePreference.Offline);

        Assert.Equal(TranscriptionModePreference.Offline, _settings.Current.Transcription.Mode);
        Assert.Equal(TranscriptionModePreference.Offline, _service.View().Mode);
        Assert.True(_changes > 0);
    }

    [Fact]
    public void SetMode_RefusesAnUnknownMode()
    {
        Assert.Throws<ArgumentException>(() => _service.SetMode((TranscriptionModePreference)42));
    }

    [Theory]
    [InlineData("verbatim")]
    [InlineData("light")]
    [InlineData("standard")]
    [InlineData("aggressive")]
    public void SetDefaultCleanup_SavesEachStoredLevel(string level)
    {
        _service.SetDefaultCleanup(level);

        Assert.Equal(level, _settings.Current.Transcription.DefaultCleanup);
    }

    [Fact]
    public void SetDefaultCleanup_RefusesANameNoLevelHas_AndKeepsTheOldOne()
    {
        _service.SetDefaultCleanup("light");

        // Thrown at once, not in the task: the bridge turns it into bad_args before anything runs.
        Assert.IsType<ArgumentException>(Record.Exception(() => { _service.SetDefaultCleanup("Thorough"); }));
        Assert.Equal("light", _settings.Current.Transcription.DefaultCleanup);
    }

    [Theory]
    [InlineData(TranscriptionModePreference.Auto)]
    [InlineData(TranscriptionModePreference.Offline)]
    public async Task AsSaid_TurnsSmartCleanupOff_WhereThisPcCleansUp(TranscriptionModePreference mode)
    {
        _service.SetMode(mode);
        Install(SmartCleanupPacks.Better);

        await _service.SetDefaultCleanup("verbatim");

        Assert.False(_settings.Current.Transcription.SmartCleanup);
        Assert.Empty(_smartDownloads);
    }

    [Fact]
    public async Task ALevelThatTidies_TurnsSmartCleanupBackOn_WhenTheModelIsOnDisk()
    {
        Install(SmartCleanupPacks.Better);
        await _service.SetDefaultCleanup("verbatim");

        await _service.SetDefaultCleanup("aggressive");

        Assert.True(_settings.Current.Transcription.SmartCleanup);
        Assert.Empty(_smartDownloads);
    }

    [Fact]
    public async Task ALevelThatTidies_WithNoModel_ChangesOnlyTheLevel_UntilTheDownloadIsAgreed()
    {
        await _service.SetDefaultCleanup("verbatim");

        await _service.SetDefaultCleanup("light");

        Assert.Equal("light", _settings.Current.Transcription.DefaultCleanup);
        Assert.False(_settings.Current.Transcription.SmartCleanup);
        Assert.Empty(_smartDownloads);

        await _service.SetDefaultCleanup("light", download: true);

        Assert.True(_settings.Current.Transcription.SmartCleanup);
        Assert.Equal(["llm-gemma4-e2b"], _smartDownloads);
    }

    [Fact]
    public async Task InOnlineMode_TheLevelNeverTouchesSmartCleanup()
    {
        _service.SetMode(TranscriptionModePreference.Online);
        Install(SmartCleanupPacks.Better);

        await _service.SetDefaultCleanup("verbatim");
        Assert.True(_settings.Current.Transcription.SmartCleanup);

        await _service.SetSmartCleanup(false);
        await _service.SetDefaultCleanup("standard", download: true);

        Assert.False(_settings.Current.Transcription.SmartCleanup);
        Assert.Empty(_smartDownloads);
    }

    [Theory]
    [InlineData(8, 3)]
    [InlineData(4, 4)]
    public void TheView_SaysHowLongATidiedDictationTakesOnThisPc(int cores, int seconds) =>
        Assert.Equal(seconds, NewService(physicalCores: cores).View().CleanedSeconds);

    [Fact]
    public async Task AKeyGeminiAccepts_IsSaved_AndTheRowSaysItWorks()
    {
        SetupKeyCheck check = await _service.SaveKeyAsync($"  {GoodKey}  ");

        Assert.Equal(SetupKeyCheck.Works, check);
        Assert.Equal(GoodKey, _secrets.GeminiApiKey);
        Assert.Equal([GoodKey], _validated);
        TranscriptionSettingsView view = _service.View();
        Assert.Equal(ApiKeyState.Works, view.KeyState);
        Assert.Equal("AIza ···· 3f9a", view.KeyMask);
    }

    [Fact]
    public async Task AKeyGeminiRefuses_IsNotSaved_AndTheWorkingKeyStays()
    {
        await _service.SaveKeyAsync(GoodKey);
        _answer = KeyValidation.InvalidKey;

        SetupKeyCheck check = await _service.SaveKeyAsync("AIzaTypoTypoTypoTypoTypoTypoTypoTypo");

        Assert.Equal(SetupKeyCheck.DidNotWork, check);
        Assert.Equal(GoodKey, _secrets.GeminiApiKey);
        Assert.Equal(ApiKeyState.Works, _service.View().KeyState);
    }

    [Fact]
    public async Task WhenTheCheckCannotRun_TheKeyIsSavedAnyway_ButNotClaimedToWork()
    {
        _answer = KeyValidation.NetworkError;

        SetupKeyCheck check = await _service.SaveKeyAsync(GoodKey);

        Assert.Equal(SetupKeyCheck.NotChecked, check);
        Assert.Equal(GoodKey, _secrets.GeminiApiKey);
        Assert.Equal(ApiKeyState.Saved, _service.View().KeyState);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnEmptyKey_IsRefusedWithoutAskingGemini(string key)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SaveKeyAsync(key));

        Assert.Empty(_validated);
    }

    [Fact]
    public async Task AnOverlongKey_IsRefusedWithoutAskingGemini()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.SaveKeyAsync(new string('a', 201)));

        Assert.Empty(_validated);
    }

    [Fact]
    public async Task RemovingTheKey_ClearsIt()
    {
        await _service.SaveKeyAsync(GoodKey);

        _service.RemoveKey();

        Assert.Equal("", _secrets.GeminiApiKey);
        Assert.Equal(ApiKeyState.None, _service.View().KeyState);
        Assert.Null(_service.View().KeyMask);
    }

    [Fact]
    public async Task WhenGeminiRefusesTheSavedKeyLater_TheRowSaysSo_UntilANewKeyIsSaved()
    {
        await _service.SaveKeyAsync(GoodKey);

        _health.ReportRejected();
        Assert.Equal(ApiKeyState.Rejected, _service.View().KeyState);

        await _service.SaveKeyAsync(GoodKey.Replace("3f9a", "7c1e"));
        Assert.Equal(ApiKeyState.Works, _service.View().KeyState);
    }

    [Fact]
    public async Task ASavedKeyFromAnEarlierRun_IsCheckedOnce_AndThenSaysItWorks()
    {
        _secrets.SetGeminiApiKey(GoodKey);
        Assert.Equal(ApiKeyState.Saved, _service.View().KeyState);

        await _service.VerifySavedKeyAsync();
        await _service.VerifySavedKeyAsync();

        Assert.Equal(ApiKeyState.Works, _service.View().KeyState);
        Assert.Single(_validated);
    }

    [Fact]
    public async Task ASavedKeyGeminiRefuses_IsReportedAsRejected_ForTheStatusCardToo()
    {
        _secrets.SetGeminiApiKey(GoodKey);
        _answer = KeyValidation.InvalidKey;

        await _service.VerifySavedKeyAsync();

        Assert.Equal(ApiKeyState.Rejected, _service.View().KeyState);
        Assert.True(_health.IsRejected);
    }

    [Fact]
    public async Task ACheckThatCouldNotRun_IsTriedAgainNextTime_AndLeavesTheKeySaved()
    {
        _secrets.SetGeminiApiKey(GoodKey);
        _answer = KeyValidation.Timeout;

        await _service.VerifySavedKeyAsync();
        await _service.VerifySavedKeyAsync();

        Assert.Equal(ApiKeyState.Saved, _service.View().KeyState);
        Assert.Equal(2, _validated.Count);
    }

    [Fact]
    public async Task WithNoKey_NothingIsChecked()
    {
        await _service.VerifySavedKeyAsync();

        Assert.Empty(_validated);
    }

    [Theory]
    [InlineData(GoodKey, "AIza ···· 3f9a")]
    [InlineData("short-key", "····")]
    public void TheMask_ShowsFourCharactersEachEnd_AndNothingOfAShortKey(string key, string expected)
    {
        Assert.Equal(expected, TranscriptionSettingsService.Mask(key));
    }

    [Fact]
    public async Task TheViewSentToThePage_NeverContainsTheKey()
    {
        await _service.SaveKeyAsync(GoodKey);

        string json = JsonSerializer.Serialize(_service.View(), BridgeJsonContext.Default.TranscriptionSettingsView);

        Assert.DoesNotContain(GoodKey, json);
        Assert.DoesNotContain("1234567890", json);
    }

    [Fact]
    public async Task TheViewTravelsAsCamelCase()
    {
        await _service.SaveKeyAsync(GoodKey);

        string json = JsonSerializer.Serialize(_service.View(), BridgeJsonContext.Default.TranscriptionSettingsView);

        Assert.Contains("\"mode\":\"auto\"", json);
        Assert.Contains("\"keyState\":\"works\"", json);
        Assert.Contains("\"installedPack\":\"none\"", json);
        Assert.Contains("\"pack\":\"allLanguages\"", json);
    }

    public void Dispose()
    {
        _service.Dispose();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
