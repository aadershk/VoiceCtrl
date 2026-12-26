using System.IO;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Setup;
using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public sealed class SmartCleanupPackManagerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"voicectrl-test-llm-{Guid.NewGuid():N}");
    private readonly List<string> _events = [];
    private readonly SettingsStore _settings = SettingsStore.InMemory(new UserSettings());

    private SmartCleanupPackManager NewManager(Func<OfflineModel, IProgress<long>, CancellationToken, Task>? download = null)
    {
        var manager = new SmartCleanupPackManager(_settings, _root, download ?? DownloadAsync, ReleaseAsync, () => TimeSpan.Zero);
        manager.InstalledChanged += () => _events.Add("installed");
        return manager;
    }

    private Task DownloadAsync(OfflineModel model, IProgress<long> progress, CancellationToken token)
    {
        _events.Add($"download {model.Directory}");
        string directory = model.PathUnder(_root);
        Directory.CreateDirectory(directory);
        foreach (OfflineModelFile file in model.Files)
        {
            File.WriteAllBytes(Path.Combine(directory, file.Local), [1]);
        }

        progress.Report(model.ApproxBytes);
        return Task.CompletedTask;
    }

    private Task ReleaseAsync()
    {
        _events.Add("release");
        return Task.CompletedTask;
    }

    private Task Put(OfflineModel model) => DownloadAsync(model, new Progress<long>(), CancellationToken.None);

    private void PutHalf(OfflineModel model)
    {
        Directory.CreateDirectory(model.PathUnder(_root));
        File.WriteAllBytes(Path.Combine(model.PathUnder(_root), "model.gguf.download"), [1]);
    }

    private bool OnDisk(OfflineModel model) => Directory.Exists(model.PathUnder(_root));

    [Fact]
    public void WithNothingOnDisk_NoModelRuns()
    {
        SmartCleanupPackManager manager = NewManager();

        Assert.Equal(new SmartCleanupPackState(false, false, null), manager.State);
        Assert.Null(manager.CurrentFolder());
    }

    [Fact]
    public async Task Install_DownloadsStandardAndMakesItTheOneThatRuns()
    {
        SmartCleanupPackManager manager = NewManager();

        await manager.Install();

        Assert.Equal(new SmartCleanupPackState(true, false, null), manager.State);
        Assert.Equal(SmartCleanupPacks.Standard.PathUnder(_root), manager.CurrentFolder());
        Assert.Equal(["download llm-gemma4-e2b", "installed"], _events);
    }

    /// <summary>4.1 · 79: Better only. It keeps cleaning while Standard downloads, then goes.</summary>
    [Fact]
    public async Task BetterOnly_KeepsCleaningWhileStandardDownloads_ThenIsDeleted()
    {
        await Put(SmartCleanupPacks.Better);
        TaskCompletionSource hold = new();
        SmartCleanupPackManager manager = NewManager(async (model, progress, token) =>
        {
            await hold.Task;
            await DownloadAsync(model, progress, token);
        });

        _events.Clear();
        Assert.True(manager.RetireOldModels());
        Task install = manager.Install();

        Assert.Equal(new SmartCleanupPackState(true, true, manager.State.Download, Retired: true), manager.State);
        Assert.Equal(SmartCleanupPacks.Better.PathUnder(_root), manager.CurrentFolder());

        hold.SetResult();
        await install;

        Assert.False(OnDisk(SmartCleanupPacks.Better));
        Assert.Equal(new SmartCleanupPackState(true, false, null), manager.State);
        Assert.Equal(["download llm-gemma4-e2b", "release", "installed"], _events);
    }

    /// <summary>4.1 · 79: both on disk. Standard stays, Better's files go at the next start.</summary>
    [Fact]
    public async Task BetterAndStandard_BetterIsDeletedAtStart_NothingDownloads()
    {
        await Put(SmartCleanupPacks.Standard);
        await Put(SmartCleanupPacks.Better);
        await Put(SmartCleanupPacks.LegacyStandard);
        SmartCleanupPackManager manager = NewManager();
        _events.Clear();

        Assert.False(manager.RetireOldModels());

        Assert.False(OnDisk(SmartCleanupPacks.Better));
        Assert.False(OnDisk(SmartCleanupPacks.LegacyStandard));
        Assert.Equal(SmartCleanupPacks.Standard.PathUnder(_root), manager.CurrentFolder());
        Assert.Empty(_events);
    }

    /// <summary>4.1 · 79: Better was still downloading when the update came. Its half goes; there is
    /// nothing to keep cleaning with, so Standard downloads only if the switch says so.</summary>
    [Fact]
    public void BetterHalfDownloaded_IsDeleted_AndNothingIsKept()
    {
        PutHalf(SmartCleanupPacks.Better);
        SmartCleanupPackManager manager = NewManager();

        Assert.False(manager.RetireOldModels());

        Assert.False(OnDisk(SmartCleanupPacks.Better));
        Assert.Equal(new SmartCleanupPackState(false, false, null), manager.State);
    }

    /// <summary>4.1 · 79: VoiceCtrl closed while Standard downloaded. Better still cleans at the
    /// next start, and Standard's download goes on from there.</summary>
    [Fact]
    public async Task ClosedWhileStandardDownloaded_BetterStillCleans_AndTheDownloadFinishesLater()
    {
        await Put(SmartCleanupPacks.Better);
        PutHalf(SmartCleanupPacks.Standard);
        SmartCleanupPackManager manager = NewManager();

        Assert.True(manager.RetireOldModels());
        Assert.Equal(SmartCleanupPacks.Better.PathUnder(_root), manager.CurrentFolder());

        await manager.Install();

        Assert.False(OnDisk(SmartCleanupPacks.Better));
        Assert.Equal(SmartCleanupPacks.Standard.PathUnder(_root), manager.CurrentFolder());
    }

    /// <summary>4.1 · 79: a delete that fails (a file still open) is tried again at the next start.</summary>
    [Fact]
    public async Task ADeleteThatFails_IsTriedAgainAtTheNextStart()
    {
        await Put(SmartCleanupPacks.Standard);
        await Put(SmartCleanupPacks.Better);
        string model = Path.Combine(SmartCleanupPacks.Better.PathUnder(_root), SmartCleanupPacks.ModelFile);

        using (File.Open(model, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            NewManager().RetireOldModels();
            Assert.True(File.Exists(model));
        }

        NewManager().RetireOldModels();
        Assert.False(OnDisk(SmartCleanupPacks.Better));
    }

    /// <summary>The owner (4.1 · 79): 4.0's small Standard moves to Standard as Better does.</summary>
    [Fact]
    public async Task FourOhStandard_IsMovedLikeBetter()
    {
        await Put(SmartCleanupPacks.LegacyStandard);
        SmartCleanupPackManager manager = NewManager();

        Assert.True(manager.RetireOldModels());
        Assert.True(manager.State.Retired);
        await manager.Install();

        Assert.False(OnDisk(SmartCleanupPacks.LegacyStandard));
        Assert.False(manager.State.Retired);
    }

    /// <summary>A PC with both retired models runs Better meanwhile, and 4.0's Standard goes at once.</summary>
    [Fact]
    public async Task BothRetiredModels_BetterRunsMeanwhile()
    {
        await Put(SmartCleanupPacks.Better);
        await Put(SmartCleanupPacks.LegacyStandard);

        Assert.True(NewManager().RetireOldModels());

        Assert.True(OnDisk(SmartCleanupPacks.Better));
        Assert.False(OnDisk(SmartCleanupPacks.LegacyStandard));
    }

    [Fact]
    public async Task Cancel_DiscardsTheHalfDownloadedModel_AndTheRetiredOneKeepsCleaning()
    {
        await Put(SmartCleanupPacks.Better);
        TaskCompletionSource hold = new();
        SmartCleanupPackManager manager = NewManager(async (model, progress, token) =>
        {
            PutHalf(model);
            await hold.Task.WaitAsync(token);
        });

        Task install = manager.Install();
        manager.Cancel();
        hold.TrySetCanceled();
        await install;

        Assert.False(manager.State.Downloading);
        Assert.False(OnDisk(SmartCleanupPacks.Standard));
        Assert.Equal(SmartCleanupPacks.Better.PathUnder(_root), manager.CurrentFolder());
    }

    [Fact]
    public async Task Remove_DeletesEveryModel_AndTurnsSmartCleanupOff()
    {
        await Put(SmartCleanupPacks.LegacyStandard);
        SmartCleanupPackManager manager = NewManager();
        await manager.Install();
        _events.Clear();

        await manager.Remove();

        Assert.False(manager.State.Installed);
        Assert.False(_settings.Current.Transcription.SmartCleanup);
        Assert.False(OnDisk(SmartCleanupPacks.Standard));
        Assert.Equal(["release", "installed"], _events);
    }

    /// <summary>4.1 · 88: an earlier 4.1 install has Standard without the drafter. It keeps cleaning,
    /// fetches only the drafter, and the model reloads with it.</summary>
    [Fact]
    public async Task StandardWithoutTheDrafter_KeepsCleaning_ThenFetchesOnlyTheDrafter()
    {
        await Put(SmartCleanupPacks.Standard);
        string drafter = Path.Combine(SmartCleanupPacks.Standard.PathUnder(_root), SmartCleanupPacks.DrafterFile);
        File.Delete(drafter);
        SmartCleanupPackManager manager = NewManager();
        _events.Clear();

        Assert.Equal(SmartCleanupPacks.Standard.PathUnder(_root), manager.CurrentFolder());
        Assert.False(manager.RetireOldModels());
        Assert.True(manager.MissesDrafter);

        await manager.Install();

        Assert.True(File.Exists(drafter));
        Assert.False(manager.MissesDrafter);
        Assert.Equal(["download llm-gemma4-e2b", "installed"], _events);
    }

    [Fact]
    public void TheCatalog_PinsEveryFileToAnExactHash()
    {
        foreach (OfflineModel model in SmartCleanupPacks.Retired.Prepend(SmartCleanupPacks.Standard))
        {
            Assert.All(model.Files, file =>
            {
                Assert.Equal(64, file.Sha256!.Length);
                Assert.StartsWith("https://", file.Url);
            });
        }
    }

    /// <summary>4.1 · 17: Standard is Gemma 4 E2B, in a folder of its own, so 4.0's Qwen3-1.7B is
    /// never taken for it.</summary>
    [Fact]
    public void Standard_IsGemma_InItsOwnFolder()
    {
        Assert.Equal("llm-gemma4-e2b", SmartCleanupPacks.Standard.Directory);
        Assert.Equal(["llm-qwen3-4b", "llm-qwen3-1.7b"], SmartCleanupPacks.Retired.Select(model => model.Directory));
        Assert.Contains(SmartCleanupPacks.Standard.Files, file => file.Sha256 == "740185b21d22ceb83a11c3aa62ad5842ef32c70f6096d756bbee85a1e4ec34b8");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
