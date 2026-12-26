using System.IO;
using System.Timers;
using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Logging;
using Timer = System.Timers.Timer;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Smart cleanup on a PC short of memory (4.1 · 66). Owner's two steps: when memory is nearly full
/// the model still runs and the pill warns once; when it is critical, so loading or keeping the
/// model could hang the PC, the model isn't started, a loaded one is let go once it is idle, and
/// Dictations get the lighter cleanup until memory frees up. Each pill line is said once, then not
/// again until memory has recovered and runs short again.
/// </summary>
public sealed partial class SmartCleanupService
{
    private const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>How often a loaded model checks whether the PC has run critically short.</summary>
    private static readonly TimeSpan MemoryCheckEvery = TimeSpan.FromSeconds(15);

    private readonly Func<PcMemory> _memory;
    private readonly Timer _memoryTimer;

    /// <summary>The step the pill has told the user about since memory last had room.</summary>
    private MemoryRoom _told = MemoryRoom.Enough;

    private MemoryRoom? _memoryNoticeDue;

    /// <summary>The model was last refused for memory: a Dictation that wanted it got the lighter
    /// cleanup because of that.</summary>
    private bool _steppedBack;

    /// <summary>The pill's line for the last paste, once per step: null when there's none.</summary>
    public OverlayNotice? TakeMemoryNotice()
    {
        lock (_gate)
        {
            MemoryRoom? due = _memoryNoticeDue;
            _memoryNoticeDue = null;
            return due switch
            {
                MemoryRoom.NearlyFull => OverlayNotice.MemoryNearlyFull,
                MemoryRoom.Critical => OverlayNotice.MemoryCritical,
                _ => null,
            };
        }
    }

    /// <summary>
    /// What loading the model in <paramref name="folder"/> takes from the PC's memory. Measured
    /// (4.1 · 66): the Better model's 2.3 GB file loads to 3.9 GB, its cache for two slots and working
    /// buffers on top, and holds that all day; Standard's 2.9 GB file to 2.8 GB, since part of it
    /// stays on disk. 4.0's Standard counts as Better does. The drafter's 98 MB file adds 185 MB
    /// (4.1 · 88), so twice its size.
    /// </summary>
    internal static long LoadBytes(string folder)
    {
        try
        {
            long file = new FileInfo(SmartCleanupPacks.ModelPath(folder)).Length;
            FileInfo drafter = new(Path.Combine(folder, SmartCleanupPacks.DrafterFile));
            return Path.GetFileName(folder) == SmartCleanupPacks.Standard.Directory
                ? file + (drafter.Exists ? 2 * drafter.Length : 0)
                : file + 3 * Gigabyte / 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 4 * Gigabyte;
        }
    }

    /// <summary>The room memory leaves now, with the model loaded or, for <paramref name="loading"/>,
    /// once that model is loaded. Room again ends the told step.</summary>
    private MemoryRoom RoomNow(string? loading)
    {
        MemoryRoom room = _memory().RoomFor(loading is null ? 0 : LoadBytes(loading));
        if (room == MemoryRoom.Enough)
        {
            lock (_gate)
            {
                _told = MemoryRoom.Enough;
            }
        }

        return room;
    }

    /// <summary>A paste was changed by memory: the pill says so, unless it already has this time.</summary>
    private void TellMemory(MemoryRoom room)
    {
        lock (_gate)
        {
            if (room > _told)
            {
                _told = room;
                _memoryNoticeDue = room;
            }
        }
    }

    /// <summary>A Dictation the model would have cleaned: warn when memory was nearly full, or say
    /// it got the lighter cleanup because the model was refused for memory.</summary>
    private void NoteMemoryAfterCleanup(bool modelRan)
    {
        if (modelRan)
        {
            if (RoomNow(null) == MemoryRoom.NearlyFull)
            {
                TellMemory(MemoryRoom.NearlyFull);
            }
        }
        else if (_steppedBack)
        {
            TellMemory(MemoryRoom.Critical);
        }
    }

    private void OnMemoryCheck(object? sender, ElapsedEventArgs e) => CheckMemory();

    /// <summary>Every <see cref="MemoryCheckEvery"/> while the model is loaded: lets it go when the PC
    /// is critically short and no request is using it.</summary>
    internal void CheckMemory()
    {
        Counted? loaded;
        lock (_gate)
        {
            loaded = _model;
        }

        if (loaded is null)
        {
            _memoryTimer.Stop();
            return;
        }

        if (RoomNow(null) != MemoryRoom.Critical || loaded.Busy)
        {
            return;
        }

        SimpleFileLogger.LogInfo("Smart cleanup: the PC is critically short of memory; the model is let go until memory frees up.");
        Unload();
        lock (_gate)
        {
            _steppedBack = true;
        }
    }

    /// <summary>The model, counting the requests in flight, so it is only let go when idle.</summary>
    private sealed class Counted(ISmartCleanupModel inner) : ISmartCleanupModel
    {
        private int _inFlight;

        public bool Busy => Volatile.Read(ref _inFlight) > 0;

        public async Task<string?> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _inFlight);
            try
            {
                return await inner.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public bool HasSavedRules(KeptRules rules) => inner.HasSavedRules(rules);

        public void SpeechFirst(bool on) => inner.SpeechFirst(on);

        public void Dispose() => inner.Dispose();
    }
}
