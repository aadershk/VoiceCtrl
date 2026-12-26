using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Personalization;

/// <summary>The box a Dictation landed in, held so it can be read again while the user edits it.</summary>
public interface IWatchedBox
{
    /// <summary>The window it is in: typing in another window ends the watch.</summary>
    IntPtr Window { get; }

    /// <summary>The box's text (around the caret, in a long document), or null when it can't be
    /// read right now. Never throws, and gives up after a short deadline.</summary>
    Task<string?> ReadAsync();
}

public interface IWatchedBoxes
{
    /// <summary>The focused box, or null when it can't or mustn't be watched: a password box, a
    /// terminal, or nothing readable (WhatsApp shows other programs no box at all).</summary>
    Task<IWatchedBox?> FocusedAsync();
}

/// <summary>
/// Learned words (4.1 · 22): after a Dictation lands, the box it went into is read again whenever
/// the user stops typing in that window for a moment. The watch ends when they type in another
/// window, start the next Dictation, or after <see cref="WatchFor"/>; the box is read once more then.
/// The last reading that still held the paste is judged (<see cref="LearnedWords.LearnFromEdit"/>),
/// so a chat message that was fixed and then sent still counts. Only reads that box, and only
/// while the switch is on; reads nothing until the user types. All calls on the host's UI thread.
/// </summary>
public sealed class PasteEditWatcher(
    IWatchedBoxes boxes,
    IDictationTimer timer,
    Func<IntPtr> foregroundWindow,
    Func<bool> isOn,
    Func<string, bool> isOrdinaryWord,
    Action<string, string> onEnded) : IPasteEdits
{
    /// <summary>"Right after it was pasted": long enough to read it back and fix a name.</summary>
    public static readonly TimeSpan WatchFor = TimeSpan.FromMinutes(2);

    /// <summary>The box is read once typing pauses this long, not on every key.</summary>
    public static readonly TimeSpan ReadAfterTyping = TimeSpan.FromMilliseconds(300);

    private Session? _session;

    public void Watch(string pasted)
    {
        Stop();
        if (!isOn())
        {
            return;
        }

        var session = new Session(pasted);
        _session = session;
        _ = BeginAsync(session);
    }

    public void Stop()
    {
        if (_session is { } session)
        {
            End(session);
        }
    }

    /// <summary>A key went down that reached an app (from the keyboard hook).</summary>
    public void OnKeyTyped()
    {
        if (_session is not { Box: { } box } session)
        {
            return;
        }

        if (foregroundWindow() != box.Window)
        {
            End(session);
            return;
        }

        session.PendingRead?.Dispose();
        session.PendingRead = timer.Schedule(ReadAfterTyping, () => _ = ReadAsync(session));
    }

    private async Task BeginAsync(Session session)
    {
        IWatchedBox? box = await boxes.FocusedAsync().ConfigureAwait(true);
        if (_session != session)
        {
            return;
        }

        if (box is null)
        {
            _session = null;
            SimpleFileLogger.LogInfo("Learned words: the box can't be read, so nothing is learned from it");
            return;
        }

        session.Box = box;
        session.Deadline = timer.Schedule(WatchFor, () => End(session));
    }

    private void End(Session session)
    {
        if (_session != session)
        {
            return;
        }

        _session = null;
        session.Deadline?.Dispose();
        session.PendingRead?.Dispose();
        if (session.Box is not null)
        {
            _ = FinishAsync(session);
        }
    }

    private async Task ReadAsync(Session session)
    {
        if (_session == session)
        {
            await TakeReadingAsync(session).ConfigureAwait(true);
        }
    }

    private async Task FinishAsync(Session session)
    {
        await TakeReadingAsync(session).ConfigureAwait(true);
        if (session.Last is { } last && isOn())
        {
            onEnded(session.Pasted, last);
        }
    }

    /// <summary>Keeps the reading unless the paste is gone from it (sent, cleared, undone).</summary>
    private async Task TakeReadingAsync(Session session)
    {
        string? text = await session.Box!.ReadAsync().ConfigureAwait(true);
        if (text is not null && SpellingFix.Find(session.Pasted, text, isOrdinaryWord).Kind != PasteEditKind.NotFound)
        {
            session.Last = text;
        }
    }

    private sealed class Session(string pasted)
    {
        public string Pasted { get; } = pasted;

        public IWatchedBox? Box { get; set; }

        public IDisposable? Deadline { get; set; }

        public IDisposable? PendingRead { get; set; }

        /// <summary>The newest reading that still held the paste.</summary>
        public string? Last { get; set; }
    }
}
