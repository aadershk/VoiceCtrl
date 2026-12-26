using System.IO;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Setup;

namespace VoiceCtrl.Core.Transcription;

/// <summary>The Offline models row: the installed pack, and the pack being downloaded, if any.</summary>
/// <param name="Installed">The pack Offline uses now; <see cref="OfflinePack.None"/> is English only.
/// A pack whose files have gone missing counts as not installed.</param>
/// <param name="Target">The pack being downloaded, or whose download stopped.</param>
/// <param name="Download">Progress of <paramref name="Target"/>'s download.</param>
/// <param name="Legacy">The model Offline runs for <paramref name="Installed"/> is 4.0's, which 4.1
/// replaced: Settings offers the new one (4.1 · 35). While that downloads, <paramref name="Target"/>
/// is <paramref name="Installed"/>.</param>
public sealed record OfflinePackState(OfflinePack Installed, OfflinePack? Target, ModelDownloadStatus? Download, bool Legacy = false);

/// <summary>
/// Installs, replaces and removes the one extra Offline language pack (spec §5.3), and moves an
/// install from 4.0's English or European model to 4.1's when the person accepts the offer. Picking
/// a pack downloads it while the current one keeps working; when it is complete the setting switches
/// and the old pack's files go. Cancel discards a half-downloaded pack, but a download that
/// <i>failed</i> keeps its partial files, so trying again resumes. Everything is testable without a
/// network: the download itself is passed in.
/// </summary>
public sealed class OfflinePackManager
{
    private readonly SettingsStore _settings;
    private readonly string _modelsRoot;
    private readonly Func<OfflineModel, IProgress<long>, CancellationToken, Task> _download;
    private readonly Func<Task> _releaseModel;
    private readonly Func<TimeSpan> _clock;
    private readonly string? _englishFolder;
    private readonly object _gate = new();
    private ActiveDownload? _active;

    /// <param name="modelsRoot">Where model folders live (<c>UserDataPaths.Models</c>).</param>
    /// <param name="download">Downloads what is missing of a model into its folder, reporting bytes.</param>
    /// <param name="releaseModel">Lets go of the loaded recognizer before a pack's files are
    /// deleted; Windows will not delete a model that is still open.</param>
    /// <param name="clock">A monotonic clock, for the download rate.</param>
    /// <param name="englishFolder">The advanced setting's folder for 4.0's English model
    /// (<see cref="AppConfig.LocalModelVariant"/>); null lets the manager choose.</param>
    public OfflinePackManager(
        SettingsStore settings,
        string modelsRoot,
        Func<OfflineModel, IProgress<long>, CancellationToken, Task> download,
        Func<Task> releaseModel,
        Func<TimeSpan> clock,
        string? englishFolder = null)
    {
        _settings = settings;
        _modelsRoot = modelsRoot;
        _download = download;
        _releaseModel = releaseModel;
        _clock = clock;
        _englishFolder = englishFolder;

        // A pack left complete but unused (a replaced pack whose delete failed, say) is dead weight,
        // and so is 4.0's model beside a complete 4.1 one. Partial folders stay, for a download to resume.
        OfflinePack installed = Installed;
        foreach (OfflinePackInfo info in OfflinePackCatalog.All)
        {
            if (info.Pack != installed && Runs(info.Pack))
            {
                DeleteFolders(info.Pack);
            }
        }

        foreach (OfflinePack pack in new[] { OfflinePack.None, OfflinePack.European })
        {
            if (LegacyFolderReplacedBy(pack) is { } folder)
            {
                DeleteDirectory(folder, $"4.0 {pack} model");
            }
        }
    }

    /// <summary>The state or a download's progress changed. Raised on the thread that caused it.</summary>
    public event Action? Changed;

    /// <summary>The pack Offline uses changed: it is time to load the new model.</summary>
    public event Action? InstalledChanged;

    public OfflinePackState State
    {
        get
        {
            lock (_gate)
            {
                OfflinePack installed = Installed;
                return new OfflinePackState(installed, _active?.Pack, _active?.Download.Status, RunsLegacy(installed));
            }
        }
    }

    /// <summary>The model Offline should run now: the installed extra pack, else English. For each,
    /// 4.1's model once it is complete, else 4.0's where the install has it.</summary>
    public OfflineModel CurrentModel() => RunningModel(Installed);

    private OfflinePack Installed
    {
        get
        {
            OfflinePack chosen = _settings.Current.Transcription.OfflinePack;
            return chosen != OfflinePack.None && Runs(chosen) ? chosen : OfflinePack.None;
        }
    }

    /// <summary>
    /// The model that runs for <paramref name="pack"/>: 4.1's when complete; otherwise 4.0's when that
    /// is complete, so an update never switches a model by itself; otherwise 4.1's, to download. The
    /// advanced folder setting pins English to 4.0's model in that folder.
    /// </summary>
    private OfflineModel RunningModel(OfflinePack pack)
    {
        if (pack == OfflinePack.None && _englishFolder is { } folder)
        {
            return OfflineModels.LegacyEnglish with { Directory = folder };
        }

        OfflineModel current = OfflineModels.For(pack);
        return OfflineModels.LegacyFor(pack) is { } legacy && !IsComplete(current) && IsComplete(legacy) ? legacy : current;
    }

    private bool RunsLegacy(OfflinePack pack) => RunningModel(pack) == OfflineModels.LegacyFor(pack);

    /// <summary>A pack can run: its 4.1 model or its 4.0 one is complete.</summary>
    private bool Runs(OfflinePack pack) =>
        IsComplete(OfflineModels.For(pack)) || (OfflineModels.LegacyFor(pack) is { } legacy && IsComplete(legacy));

    /// <summary>
    /// Makes <paramref name="pack"/> the installed pack: a no-op when it already is, a removal of the
    /// extra pack for <see cref="OfflinePack.None"/>, otherwise a download. The task settles when
    /// this pick has (the page does not wait on it; progress arrives through <see cref="Changed"/>).
    /// </summary>
    public async Task Pick(OfflinePack pack)
    {
        if (!Enum.IsDefined(pack))
        {
            return;
        }

        CancelActive();

        if (pack == Installed)
        {
            return;
        }

        if (pack == OfflinePack.None)
        {
            await SwitchToAsync(OfflinePack.None).ConfigureAwait(false);
            return;
        }

        await DownloadThenSwitchAsync(pack).ConfigureAwait(false);
    }

    /// <summary>
    /// The offer's button (4.1 · 35): downloads 4.1's model for the installed pack while 4.0's keeps
    /// running, then switches Offline to it and deletes 4.0's files. Does nothing when the pack already
    /// runs 4.1's model. Also Try again and resume for that download.
    /// </summary>
    public async Task Upgrade()
    {
        OfflinePack pack = Installed;
        if (!RunsLegacy(pack))
        {
            return;
        }

        CancelActive();
        await DownloadThenSwitchAsync(pack).ConfigureAwait(false);
    }

    private async Task DownloadThenSwitchAsync(OfflinePack pack)
    {
        OfflineModel model = OfflineModels.For(pack);
        string directory = model.PathUnder(_modelsRoot);
        ActiveDownload active = new(pack, new ModelDownload(
            (progress, token) => _download(model, progress, token),
            () => LocalModelDownloader.IsFullyDownloaded(directory, model),
            () => LocalModelDownloader.BytesOnDisk(directory, model),
            model.ApproxBytes,
            _clock));
        active.Download.Changed += _ => Changed?.Invoke();

        lock (_gate)
        {
            _active = active;
        }

        Changed?.Invoke();
        await active.Download.Start().ConfigureAwait(false);

        bool finished;
        bool discard;
        lock (_gate)
        {
            // A Cancel or a newer pick took over while it ran: their state stands.
            finished = _active == active && active.Download.Status.State == ModelDownloadState.Done;
            if (finished)
            {
                _active = null;
            }

            // Only once the download has settled are its files closed and deletable. Not when a
            // newer pick of the same pack is already writing into the folder.
            discard = active.Discarded && _active?.Pack != pack;
        }

        if (finished)
        {
            await SwitchToAsync(pack).ConfigureAwait(false);
        }
        else if (discard && directory != CurrentModel().PathUnder(_modelsRoot))
        {
            // Only what this download wrote: 4.0's model of the same pack keeps running beside it.
            DeleteDirectory(directory, pack.ToString());
        }
    }

    /// <summary>The row's Cancel: stops the download and discards what it had fetched.</summary>
    public void Cancel()
    {
        if (CancelActive())
        {
            Changed?.Invoke();
        }
    }

    private bool CancelActive()
    {
        ActiveDownload? active;
        lock (_gate)
        {
            active = _active;
            _active = null;
        }

        if (active is null)
        {
            return false;
        }

        // The files are deleted by the pick that started the download, once it has settled: the
        // stream may still be open here, and Windows will not delete an open file.
        active.Discarded = true;
        active.Download.Stop();
        return true;
    }

    /// <summary>Saves the new pack, lets go of the loaded model, deletes the files it replaces (the old
    /// pack's, and 4.0's model of this pack once 4.1's is complete), then tells the app to load the new one.</summary>
    private async Task SwitchToAsync(OfflinePack pack)
    {
        OfflinePack previous = _settings.Current.Transcription.OfflinePack;
        _settings.Update(s => s with { Transcription = s.Transcription with { OfflinePack = pack } });

        bool dropPrevious = previous != OfflinePack.None && previous != pack;
        string? legacyFolder = LegacyFolderReplacedBy(pack);
        if (dropPrevious || legacyFolder is not null)
        {
            try
            {
                await _releaseModel().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                SimpleFileLogger.LogError("Releasing the offline model", ex);
            }

            if (dropPrevious)
            {
                DeleteFolders(previous);
            }

            if (legacyFolder is not null)
            {
                DeleteDirectory(legacyFolder, $"4.0 {pack} model");
            }
        }

        Changed?.Invoke();
        InstalledChanged?.Invoke();
    }

    /// <summary>4.0's model folder for <paramref name="pack"/> when 4.1's model is complete beside it,
    /// so nothing runs it any more; null otherwise.</summary>
    private string? LegacyFolderReplacedBy(OfflinePack pack)
    {
        if ((pack == OfflinePack.None && _englishFolder is not null) || OfflineModels.LegacyFor(pack) is not { } legacy)
        {
            return null;
        }

        string folder = legacy.PathUnder(_modelsRoot);
        return IsComplete(OfflineModels.For(pack)) && Directory.Exists(folder) ? folder : null;
    }

    private bool IsComplete(OfflineModel model) =>
        LocalModelDownloader.IsFullyDownloaded(model.PathUnder(_modelsRoot), model);

    /// <summary>Deletes an extra pack's files, 4.1's and 4.0's. Never English, which is always kept.</summary>
    private void DeleteFolders(OfflinePack pack)
    {
        if (pack == OfflinePack.None)
        {
            return;
        }

        DeleteDirectory(OfflineModels.For(pack).PathUnder(_modelsRoot), $"{pack} language pack");
        if (OfflineModels.LegacyFor(pack) is { } legacy)
        {
            DeleteDirectory(legacy.PathUnder(_modelsRoot), $"4.0 {pack} language pack");
        }
    }

    private static void DeleteDirectory(string directory, string name)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Swept at the next start, once nothing has the model open.
            SimpleFileLogger.LogError($"Could not delete the {name}", ex);
        }
    }

    private sealed class ActiveDownload(OfflinePack pack, ModelDownload download)
    {
        public OfflinePack Pack { get; } = pack;

        public ModelDownload Download { get; } = download;

        /// <summary>Cancelled or replaced: what it fetched is to be deleted once it has settled.</summary>
        public bool Discarded { get; set; }
    }
}
