using System.IO;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Setup;

namespace VoiceCtrl.Core.Transcription;

/// <summary>Smart cleanup's model: whether one runs, and the download of Standard, if any.</summary>
/// <param name="Installed">A model runs now: Standard, or a retired one until Standard is in.</param>
/// <param name="Downloading">Standard is being downloaded, or its download stopped.</param>
/// <param name="Download">Progress of that download.</param>
/// <param name="Retired">The model that runs is a retired one (Better, or 4.0's Standard), cleaning
/// until Standard is in (4.1 · 79).</param>
public sealed record SmartCleanupPackState(bool Installed, bool Downloading, ModelDownloadStatus? Download, bool Retired = false);

/// <summary>
/// Installs and removes Smart cleanup's language model, the way <see cref="OfflinePackManager"/>
/// does for the speech packs. Since 4.1 · 79 there is one model, Standard: Better and 4.0's Standard
/// are retired. One of those keeps cleaning while Standard downloads, then its files go, and
/// <see cref="RetireOldModels"/> deletes what is left of them on every start, so a delete that
/// failed, or a move that VoiceCtrl was closed in the middle of, finishes later. Cancel discards a
/// half-downloaded model, but a download that <i>failed</i> keeps its partial files so trying again
/// resumes. The download itself is passed in, so nothing here needs a network.
/// </summary>
public sealed class SmartCleanupPackManager
{
    private readonly SettingsStore _settings;
    private readonly string _modelsRoot;
    private readonly Func<OfflineModel, IProgress<long>, CancellationToken, Task> _download;
    private readonly Func<Task> _releaseModel;
    private readonly Func<TimeSpan> _clock;
    private readonly object _gate = new();
    private ModelDownload? _active;
    private bool _discarded;

    /// <param name="modelsRoot">Where model folders live (<c>UserDataPaths.Models</c>).</param>
    /// <param name="download">Downloads what is missing of a model into its folder, reporting bytes.</param>
    /// <param name="releaseModel">Ends the running <c>llama-server</c> before its files are deleted;
    /// Windows will not delete a model that is still open.</param>
    public SmartCleanupPackManager(
        SettingsStore settings,
        string modelsRoot,
        Func<OfflineModel, IProgress<long>, CancellationToken, Task> download,
        Func<Task> releaseModel,
        Func<TimeSpan> clock)
    {
        _settings = settings;
        _modelsRoot = modelsRoot;
        _download = download;
        _releaseModel = releaseModel;
        _clock = clock;
    }

    /// <summary>The state or a download's progress changed. Raised on the thread that caused it.</summary>
    public event Action? Changed;

    /// <summary>The model that runs changed: it is time to load the new one, or to stop.</summary>
    public event Action? InstalledChanged;

    public SmartCleanupPackState State
    {
        get
        {
            lock (_gate)
            {
                string? current = CurrentFolder();
                return new SmartCleanupPackState(
                    current is not null, _active is not null, _active?.Status, current is not null && current != StandardFolder);
            }
        }
    }

    /// <summary>The folder of the model that runs now: Standard when it is complete, otherwise a
    /// complete retired model, which cleans until Standard is in; null when none is on disk.</summary>
    public string? CurrentFolder() =>
        StandardRuns
            ? StandardFolder
            : SmartCleanupPacks.Retired.Where(IsComplete).Select(FolderOf).FirstOrDefault();

    /// <summary>Standard runs but its drafter is not on disk yet (an rc.4 or earlier 4.1 install, or a
    /// stopped download): the caller fetches it, ~98 MB, and the model reloads with it (4.1 · 88).</summary>
    public bool MissesDrafter => StandardRuns && !IsComplete(SmartCleanupPacks.Standard);

    private bool StandardRuns =>
        LocalModelDownloader.IsFullyDownloaded(StandardFolder, SmartCleanupPacks.WithoutDrafter(SmartCleanupPacks.Standard));

    /// <summary>
    /// Deletes the retired models that have no more work to do (4.1 · 79), at start, before a model
    /// loads: every one once Standard is complete, and any that is incomplete (a download stopped
    /// half-way). A complete one stays only while Standard is missing. True when one does, so the
    /// caller downloads Standard: it replaces it, whatever the Smart cleanup switch says, since a
    /// rewrite by voice uses the model too. A delete that fails is logged and tried at the next start.
    /// </summary>
    public bool RetireOldModels()
    {
        string? current = CurrentFolder();
        foreach (OfflineModel retired in SmartCleanupPacks.Retired)
        {
            if (FolderOf(retired) != current)
            {
                DeleteDirectory(FolderOf(retired), retired.Directory);
            }
        }

        return current is not null && current != StandardFolder;
    }

    /// <summary>
    /// Downloads Standard while whatever runs keeps working, then makes it the model that runs; a
    /// no-op when it already is. The task settles when the download has (the page does not wait on
    /// it; progress arrives through <see cref="Changed"/>).
    /// </summary>
    public async Task Install()
    {
        CancelActive();

        OfflineModel model = SmartCleanupPacks.Standard;
        if (IsComplete(model))
        {
            await SwitchToStandardAsync().ConfigureAwait(false);
            return;
        }

        ModelDownload active = new(
            (progress, token) => _download(model, progress, token),
            () => IsComplete(model),
            () => LocalModelDownloader.BytesOnDisk(StandardFolder, model),
            model.ApproxBytes,
            _clock);
        active.Changed += _ => Changed?.Invoke();

        lock (_gate)
        {
            _active = active;
            _discarded = false;
        }

        Changed?.Invoke();
        await active.Start().ConfigureAwait(false);

        bool finished;
        bool discard;
        lock (_gate)
        {
            // A Cancel or a newer download took over while it ran: their state stands.
            finished = _active == active && active.Status.State == ModelDownloadState.Done;
            discard = _discarded && _active is null;
            if (finished)
            {
                _active = null;
            }
        }

        if (finished)
        {
            await SwitchToStandardAsync().ConfigureAwait(false);
        }
        else if (discard)
        {
            DeleteDirectory(StandardFolder, model.Directory);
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

    /// <summary>Deletes every Smart cleanup model and turns Smart cleanup off.</summary>
    public async Task Remove()
    {
        CancelActive();
        _settings.Update(s => s with { Transcription = s.Transcription with { SmartCleanup = false } });

        try
        {
            await _releaseModel().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("Releasing the Smart cleanup model", ex);
        }

        foreach (OfflineModel model in SmartCleanupPacks.Retired.Prepend(SmartCleanupPacks.Standard))
        {
            DeleteDirectory(FolderOf(model), model.Directory);
        }

        Changed?.Invoke();
        InstalledChanged?.Invoke();
    }

    private bool CancelActive()
    {
        ModelDownload? active;
        lock (_gate)
        {
            active = _active;
            _active = null;
            _discarded = active is not null;
        }

        // The files are deleted by the download's own Install once it has settled: the stream may
        // still be open here, and Windows will not delete an open file.
        active?.Stop();
        return active is not null;
    }

    /// <summary>Ends the running server when it runs a retired model, deletes the retired models'
    /// files, then tells the app to load Standard.</summary>
    private async Task SwitchToStandardAsync()
    {
        if (SmartCleanupPacks.Retired.Any(retired => Directory.Exists(FolderOf(retired))))
        {
            try
            {
                await _releaseModel().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                SimpleFileLogger.LogError("Releasing the Smart cleanup model", ex);
            }

            RetireOldModels();
        }

        Changed?.Invoke();
        InstalledChanged?.Invoke();
    }

    private string StandardFolder => FolderOf(SmartCleanupPacks.Standard);

    private string FolderOf(OfflineModel model) => model.PathUnder(_modelsRoot);

    private bool IsComplete(OfflineModel model) => LocalModelDownloader.IsFullyDownloaded(FolderOf(model), model);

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
            SimpleFileLogger.LogError($"Could not delete the {name} Smart cleanup model", ex);
        }
    }
}
