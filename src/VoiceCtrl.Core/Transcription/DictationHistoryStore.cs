using System.IO;
using System.Text.Json;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// The kept Dictations (CONTEXT: Dictations, Retention) in %LocalAppData%\VoiceCtrl\history.json:
/// text, time and app, never audio. What is kept follows Keep Dictations: the last 50, the last
/// 24 hours, or nothing on disk (spec §5.3). The Dictations screen reads it; deleting a row can be
/// undone, Clear all can't.
/// <para>
/// Separate from <see cref="LastTranscriptionStore"/>, which holds the latest Transcription in
/// memory for Paste Again, so Paste Again still works when nothing is kept.
/// </para>
/// </summary>
public sealed class DictationHistoryStore
{
    /// <summary>How many Keep Dictations' "last 50" keeps.</summary>
    public const int MaxEntries = 50;

    private static readonly TimeSpan DayWindow = TimeSpan.FromHours(24);

    /// <summary>How many deleted rows Undo can still bring back. The toast's Undo only ever needs
    /// the latest; a few more cover deleting several rows in quick succession.</summary>
    private const int UndoCapacity = 10;

    /// <summary>What the stats strip's counts are saved in, beside history.json (4.1 · 24).</summary>
    public const string TotalsFileName = "stats.json";

    private readonly string _filePath;
    private readonly string _totalsPath;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private readonly List<DictationRecord> _entriesOldestFirst;
    private readonly List<DictationRecord> _recentlyRemoved = [];
    private KeepDictations _keep;
    private DictationTotals? _totals;

    /// <summary>
    /// Raised after every change: a Dictation added, deleted, undone or cleared, or Keep Dictations
    /// pruning something. Raised outside the lock, on the thread that made the change (the UI
    /// thread, for every caller today).
    /// </summary>
    public event Action? Changed;

    private DictationHistoryStore(string filePath, List<DictationRecord> entriesOldestFirst, KeepDictations keep, TimeProvider clock)
    {
        _filePath = filePath;
        _totalsPath = filePath.Length == 0 ? string.Empty : Path.Combine(Path.GetDirectoryName(filePath) ?? string.Empty, TotalsFileName);
        _totals = ReadTotals(_totalsPath);
        _entriesOldestFirst = entriesOldestFirst;
        _keep = keep;
        _clock = clock;

        // A shorter Keep Dictations chosen last run (or a clock that moved on) applies from the start.
        if (Prune())
        {
            Save();
        }
    }

    public static DictationHistoryStore Load(KeepDictations keep) => Load(UserDataPaths.History, keep, TimeProvider.System);

    /// <summary>Test seam: an in-memory store with no backing file.</summary>
    internal static DictationHistoryStore ForTesting(KeepDictations keep = KeepDictations.Last50, TimeProvider? clock = null) =>
        new(filePath: string.Empty, [], keep, clock ?? TimeProvider.System);

    internal static DictationHistoryStore Load(string filePath, KeepDictations keep, TimeProvider clock) =>
        new(filePath, ReadPersisted(filePath), keep, clock);

    /// <summary>Keep Dictations. A shorter choice prunes at once, on disk too.</summary>
    public KeepDictations Keep
    {
        get
        {
            lock (_gate)
            {
                return _keep;
            }
        }

        set
        {
            lock (_gate)
            {
                if (_keep == value)
                {
                    return;
                }

                _keep = value;
                if (!Prune())
                {
                    return;
                }

                Save();
            }

            Changed?.Invoke();
        }
    }

    /// <summary>The stats strip's counts; null when nothing has been counted, since Clear all, or
    /// while Keep Dictations is None.</summary>
    public DictationTotals? Totals
    {
        get
        {
            lock (_gate)
            {
                return _totals;
            }
        }
    }

    /// <summary>How many kept Dictations choosing <paramref name="keep"/> would delete, so
    /// Settings can say so before it does.</summary>
    public int WouldRemove(KeepDictations keep)
    {
        lock (_gate)
        {
            return keep switch
            {
                KeepDictations.None => _entriesOldestFirst.Count,
                KeepDictations.Last24Hours => _entriesOldestFirst.Count(e => e.TimestampUtc < _clock.GetUtcNow().UtcDateTime - DayWindow),
                _ => Math.Max(0, _entriesOldestFirst.Count - MaxEntries),
            };
        }
    }

    /// <summary>Newest first, as the Dictations screen lists them. In "last 24 hours", anything
    /// that has aged out since the last change is dropped here.</summary>
    public IReadOnlyList<DictationRecord> Entries
    {
        get
        {
            lock (_gate)
            {
                if (Prune())
                {
                    Save();
                }

                return Enumerable.Reverse(_entriesOldestFirst).ToList();
            }
        }
    }

    /// <summary>Records a completed Dictation and saves at once, whether or not the Hub is open.
    /// Does nothing when Keep Dictations is None.</summary>
    /// <param name="original">The text before Smart cleanup edited it, or null when it did not.</param>
    /// <param name="spoken">How long the recording was, for the stats strip's speed and time saved.</param>
    /// <returns>The kept row's id, for "See what changed"; null when nothing is kept.</returns>
    public Guid? Add(string text, string? appName = null, string? original = null, TimeSpan spoken = default) =>
        Record(text, appName, original, isRewrite: false, rewriteName: null, spoken);

    /// <summary>Records a rewrite's result, with the text it replaced as its Original (4.1 · 19).</summary>
    /// <param name="rewriteName">The Saved rewrite that made it; null for a rewrite by voice.</param>
    public Guid? AddRewrite(string text, string? appName, string original, string? rewriteName) =>
        Record(text, appName, original, isRewrite: true, rewriteName, spoken: TimeSpan.Zero);

    private Guid? Record(string text, string? appName, string? original, bool isRewrite, string? rewriteName, TimeSpan spoken)
    {
        DictationRecord record;
        lock (_gate)
        {
            if (_keep == KeepDictations.None)
            {
                return null;
            }

            record = new DictationRecord
            {
                Text = text,
                TimestampUtc = _clock.GetUtcNow().UtcDateTime,
                AppName = appName,
                Original = original,
                IsRewrite = isRewrite,
                RewriteName = rewriteName,
            };
            _entriesOldestFirst.Add(record);

            // The stats count the words said: the Original is what Smart cleanup started from, and an
            // email request's is the request. A rewrite's words weren't said, so it isn't counted.
            if (!isRewrite)
            {
                DictationTotals totals = _totals ?? new DictationTotals(0, 0, record.TimestampUtc);
                _totals = totals with
                {
                    Words = totals.Words + DictationTotals.CountWords(original ?? text),
                    SpokenSeconds = totals.SpokenSeconds + spoken.TotalSeconds,
                };
            }

            Prune();
            Save();
        }

        Changed?.Invoke();
        return record.Id;
    }

    /// <summary>Puts a Dictation's Original back as its text and drops the Original: the one-click
    /// restore after Smart cleanup. False when there is no such Dictation or nothing to restore.</summary>
    public bool RestoreOriginal(Guid id)
    {
        lock (_gate)
        {
            int index = _entriesOldestFirst.FindIndex(e => e.Id == id);
            if (index < 0 || _entriesOldestFirst[index].Original is not { } original)
            {
                return false;
            }

            DictationRecord record = _entriesOldestFirst[index];
            _entriesOldestFirst[index] = new DictationRecord
            {
                Id = record.Id,
                Text = original,
                TimestampUtc = record.TimestampUtc,
                AppName = record.AppName,
            };
            Save();
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Deletes one Dictation and saves. It stays in memory for <see cref="Undo"/>.</summary>
    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            int index = _entriesOldestFirst.FindIndex(e => e.Id == id);
            if (index < 0)
            {
                return false;
            }

            _recentlyRemoved.Add(_entriesOldestFirst[index]);
            if (_recentlyRemoved.Count > UndoCapacity)
            {
                _recentlyRemoved.RemoveAt(0);
            }

            _entriesOldestFirst.RemoveAt(index);
            Save();
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>The delete toast's Undo: puts a deleted Dictation back where its time places it.
    /// False if it wasn't recently deleted, or Clear all has run since.</summary>
    public bool Undo(Guid id)
    {
        lock (_gate)
        {
            int removed = _recentlyRemoved.FindIndex(e => e.Id == id);
            if (removed < 0)
            {
                return false;
            }

            DictationRecord record = _recentlyRemoved[removed];
            _recentlyRemoved.RemoveAt(removed);
            int at = _entriesOldestFirst.FindIndex(e => e.TimestampUtc > record.TimestampUtc);
            _entriesOldestFirst.Insert(at < 0 ? _entriesOldestFirst.Count : at, record);
            Prune();
            Save();
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Clear all Dictations: removes every one from this PC and sets the stats back to zero.
    /// It can't be undone.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entriesOldestFirst.Clear();
            _recentlyRemoved.Clear();
            _totals = null;
            Save();
        }

        Changed?.Invoke();
    }

    /// <summary>Drops whatever Keep Dictations no longer keeps, the stats too under None. Call under
    /// the lock; true if anything went, so the caller saves.</summary>
    private bool Prune()
    {
        int before = _entriesOldestFirst.Count;
        bool hadTotals = _totals is not null;
        switch (_keep)
        {
            case KeepDictations.None:
                _entriesOldestFirst.Clear();
                _recentlyRemoved.Clear();
                _totals = null;
                break;

            case KeepDictations.Last24Hours:
                DateTime cutoff = _clock.GetUtcNow().UtcDateTime - DayWindow;
                _entriesOldestFirst.RemoveAll(e => e.TimestampUtc < cutoff);
                break;

            default:
                if (_entriesOldestFirst.Count > MaxEntries)
                {
                    _entriesOldestFirst.RemoveRange(0, _entriesOldestFirst.Count - MaxEntries);
                }

                break;
        }

        return _entriesOldestFirst.Count != before || hadTotals != (_totals is not null);
    }

    /// <summary>Written atomically, so a crash mid-save can't leave a half file that reads as
    /// corrupt and loses every Dictation. A failed write is logged, never thrown: the history
    /// must not break the Dictation that is being recorded.</summary>
    private void Save()
    {
        if (_filePath.Length == 0)
        {
            return;
        }

        try
        {
            AtomicFile.WriteAllBytes(_filePath, JsonSerializer.SerializeToUtf8Bytes(_entriesOldestFirst));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SimpleFileLogger.LogInfo($"Couldn't save history.json: {ex.Message}");
        }

        try
        {
            if (_totals is null)
            {
                File.Delete(_totalsPath);
            }
            else
            {
                AtomicFile.WriteAllBytes(_totalsPath, JsonSerializer.SerializeToUtf8Bytes(_totals));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SimpleFileLogger.LogInfo($"Couldn't save {TotalsFileName}: {ex.Message}");
        }
    }

    private static DictationTotals? ReadTotals(string path)
    {
        if (path.Length == 0 || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<DictationTotals>(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Unreadable counts start again from zero rather than stopping startup.
            SimpleFileLogger.LogInfo($"Couldn't read {TotalsFileName}, starting the stats again: {ex.Message}");
            return null;
        }
    }

    private static List<DictationRecord> ReadPersisted(string filePath)
    {
        if (filePath.Length == 0 || !File.Exists(filePath))
        {
            return [];
        }

        try
        {
            List<DictationRecord>? persisted = JsonSerializer.Deserialize<List<DictationRecord>>(File.ReadAllText(filePath));

            // Oldest first on disk, but a restored backup or a hand edit could be out of order.
            return persisted?.OrderBy(e => e.TimestampUtc).ToList() ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        catch (JsonException ex)
        {
            // A corrupt history.json reads as empty rather than stopping startup; the next change
            // overwrites it.
            SimpleFileLogger.LogInfo($"history.json is not valid JSON, ignoring it: {ex.Message}");
            return [];
        }
    }
}
