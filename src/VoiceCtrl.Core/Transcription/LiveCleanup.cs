using System.Diagnostics;
using System.Text.RegularExpressions;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>The rules' and Smart cleanup's work on one part of a Dictation, before the paste layout.</summary>
/// <param name="Heard">The words as heard, with the Dictionary's spellings: what the Original shows.</param>
/// <param name="Text">The cleaned text.</param>
/// <param name="Changed">True when <paramref name="Text"/> says more than <paramref name="Heard"/> with
/// its spellings: a symbol, a mended word, Smart cleanup's edit.</param>
internal sealed record RefinedPart(string Heard, string Text, bool Changed);

/// <summary>What is left to clean when the person lets go.</summary>
/// <param name="Rest">Parts not started yet, and the text after the last part.</param>
/// <param name="Running">The part being cleaned, if any.</param>
/// <param name="RunningFor">How long it has been cleaning.</param>
/// <param name="Budget">The time left for all of it.</param>
internal sealed record CleanupLeft(IReadOnlyList<string> Rest, string? Running, TimeSpan RunningFor, TimeSpan Budget);

/// <summary>How much of what is left at the release this PC can clean in time: whether the part being
/// cleaned finishes (when not, it is stopped at once), and how many of the rest, in order, are cleaned;
/// the others get the lighter cleanup (4.1 · 86: as many sentences as fit, not all or none).</summary>
internal readonly record struct CleanupInTime(bool Running, int Rest)
{
    /// <summary>All of it.</summary>
    public static CleanupInTime All { get; } = new(true, int.MaxValue);

    /// <summary>The part being cleaned finishes; the rest gets the lighter cleanup.</summary>
    public static CleanupInTime RunningPart { get; } = new(true, 0);

    /// <summary>Not even the part being cleaned.</summary>
    public static CleanupInTime None { get; } = new(false, 0);
}

/// <summary>
/// Smart cleanup of a long Dictation a part at a time while it is still being spoken (4.1 · 16).
/// The text heard so far comes in after each speech piece; every part that is ready (CleanupParts)
/// is cleaned on one background worker, so after the release only the rest is left. A Dictation too
/// short to have a part is cleaned whole at the release, exactly as before. What is left at the
/// release, the part still being cleaned included, is weighed against this PC's speed together: when
/// it can't be cleaned in time, the rest gets the lighter cleanup, while parts already cleaned keep theirs,
/// and a part being cleaned that can't finish either is stopped at once rather than waited out (4.1 · 46).
/// The release has one budget for all of it: a part still being cleaned when it runs out is stopped
/// and keeps the rules' text.
/// </summary>
internal sealed partial class LiveCleanup : IDisposable
{
    private readonly Func<string, bool, TimeSpan?, CancellationToken, Task<RefinedPart>> _refine;
    private readonly Func<CleanupLeft, CleanupInTime> _canCleanInTime;
    private readonly int _minWords;
    private readonly object _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Part> _parts = [];

    // The start of the text that is already in parts.
    private string _taken = string.Empty;
    private bool _finishing;
    private Task _worker = Task.CompletedTask;

    /// <param name="refine">One part through the rules and, when told so, Smart cleanup, within the
    /// time given (none: the person is still talking, so nobody waits on it yet).</param>
    /// <param name="canCleanInTime">How much of what is left at the release can be cleaned on this PC
    /// within the longest wait.</param>
    /// <param name="minWords">The smallest part (CleanupParts.MinWordsFor).</param>
    public LiveCleanup(Func<string, bool, TimeSpan?, CancellationToken, Task<RefinedPart>> refine, Func<CleanupLeft, CleanupInTime> canCleanInTime, int minWords = CleanupParts.MinWords)
    {
        _refine = refine;
        _canCleanInTime = canCleanInTime;
        _minWords = minWords;
    }

    /// <summary>True once a part was cut while the person talked.</summary>
    public bool HasParts
    {
        get
        {
            lock (_lock)
            {
                return _parts.Count > 0;
            }
        }
    }

    /// <summary>The Dictation's text so far, as the speech model heard it; any part now ready starts
    /// cleaning. Called after each speech piece. While the person talks, text that ends a sentence is
    /// taken whole as a part (CleanupParts.EndCut), and the next sentence heard lets the cut stand or
    /// takes it back (4.1 · 46). Once <paramref name="released"/>, the text's end is left to the
    /// release, so a short Dictation is still cleaned whole there.</summary>
    public void Heard(string textSoFar, bool released = false)
    {
        lock (_lock)
        {
            if (_finishing || _stop.IsCancellationRequested || !textSoFar.StartsWith(_taken, StringComparison.Ordinal))
            {
                return;
            }

            CheckCutAtEnd(textSoFar[_taken.Length..]);
            int cut;
            while ((cut = CleanupParts.NextCut(textSoFar[_taken.Length..], _minWords)) > 0)
            {
                Take(textSoFar, cut, atEnd: false);
            }

            if (!released && (cut = CleanupParts.EndCut(textSoFar[_taken.Length..], _minWords)) > 0)
            {
                Take(textSoFar, cut, atEnd: true);
            }

            if (_worker.IsCompleted)
            {
                _worker = Task.Run(CleanPartsAsync);
            }
        }
    }

    /// <summary>Caller holds the lock.</summary>
    private void Take(string textSoFar, int length, bool atEnd)
    {
        _parts.Add(new Part(textSoFar.Substring(_taken.Length, length)) { AtEnd = atEnd });
        _taken = textSoFar[..(_taken.Length + length)];
    }

    /// <summary>Caller holds the lock. A part cut where the text then ended, now that
    /// <paramref name="after"/> follows it: it stands, or, when the next sentence takes back what came
    /// before it or goes on with a list, it is stopped and its words go back to the text still to cut.</summary>
    private void CheckCutAtEnd(string after)
    {
        if (_parts.Count == 0 || !_parts[^1].AtEnd || after.Trim().Length == 0)
        {
            return;
        }

        Part last = _parts[^1];
        last.AtEnd = false;
        if (CleanupParts.KeepsCutBefore(after))
        {
            return;
        }

        // Out of the list before the cancel: a cancel may run the worker's next step on this thread.
        _parts.RemoveAt(_parts.Count - 1);
        _taken = _taken[..^last.Raw.Length];
        last.Stop.Cancel();
    }

    /// <summary>
    /// The recording is over and <paramref name="text"/> is all of it: waits for the part being
    /// cleaned, then cleans the rest, all within <paramref name="budget"/>, or within
    /// <paramref name="correctionBudget"/> when what is left holds a spoken correction (without the
    /// model it would say the wrong thing). Returns every part's result in order.
    /// </summary>
    public async Task<IReadOnlyList<RefinedPart>> FinishAsync(string text, TimeSpan budget, TimeSpan correctionBudget, CancellationToken cancellationToken)
    {
        Stopwatch clock = Stopwatch.StartNew();
        List<Part> started;
        List<string> rest;
        Part? running;
        lock (_lock)
        {
            _stop.Token.ThrowIfCancellationRequested();
            _finishing = true;
            if (!text.StartsWith(_taken, StringComparison.Ordinal))
            {
                // Can't happen while parts are cut only where the text is final; if it ever does, the
                // whole text is cleaned once, as a Dictation with no parts is.
                SimpleFileLogger.LogInfo("Smart cleanup: the finished text no longer starts with the parts cleaned while talking; cleaning it whole.");
                _parts.Clear();
                _taken = string.Empty;
            }

            CheckCutAtEnd(text[_taken.Length..]);
            started = _parts.Where(part => part.Done is not null).ToList();
            running = _parts.FirstOrDefault(part => part.Done is { Task.IsCompleted: false });
            rest = _parts.Where(part => part.Done is null).Select(part => part.Raw).ToList();
            string tail = text[_taken.Length..];
            if (tail.Trim().Length > 0 || _parts.Count == 0)
            {
                rest.Add(tail);
            }
        }

        bool correction = rest.Any(SmartCleanupGate.HasSpokenCorrection) || running is not null && SmartCleanupGate.HasSpokenCorrection(running.Raw);
        if (correction)
        {
            budget = correctionBudget;
        }

        // With no part cut, this is a Dictation's one cleanup, planned by Smart cleanup as always.
        CleanupInTime inTime = started.Count == 0 && rest.Count <= 1 ? CleanupInTime.All : _canCleanInTime(new CleanupLeft(
            rest.Select(raw => raw.Trim()).ToList(), running?.Raw.Trim(), running is null ? TimeSpan.Zero : Stopwatch.GetElapsedTime(running.StartedAt),
            Left(budget, clock)));
        if (!inTime.Running && running is not null)
        {
            SimpleFileLogger.LogInfo("Smart cleanup: the part being cleaned can't finish in time either; it is stopped now and gets the lighter cleanup.");
            running.Stop.Cancel();
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        var results = new List<RefinedPart>();
        foreach (Part part in started)
        {
            results.Add(await WaitForAsync(part, Left(budget, clock), linked.Token).ConfigureAwait(false));
        }

        for (int i = 0; i < rest.Count; i++)
        {
            results.Add(await _refine(rest[i], i < inTime.Rest, Left(budget, clock), linked.Token).ConfigureAwait(false));
        }

        return results;
    }

    private static TimeSpan Left(TimeSpan budget, Stopwatch clock) =>
        budget - clock.Elapsed is { Ticks: > 0 } left ? left : TimeSpan.Zero;

    /// <summary>A part's cleanup, or, when it is still running once the budget is spent, the part
    /// with the rules' text only: the cleanup is stopped.</summary>
    private async Task<RefinedPart> WaitForAsync(Part part, TimeSpan left, CancellationToken cancellationToken)
    {
        try
        {
            return await part.Done!.Task.WaitAsync(left, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            SimpleFileLogger.LogInfo("Smart cleanup: a part was still being cleaned when the wait ran out; it gets the lighter cleanup.");
            part.Stop.Cancel();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Stopped already; the rules' text below.
        }

        return await _refine(part.Raw, false, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The worker: one part at a time, in order, until the release or none is left.</summary>
    private async Task CleanPartsAsync()
    {
        while (true)
        {
            Part? next;
            lock (_lock)
            {
                next = _finishing || _stop.IsCancellationRequested ? null : _parts.FirstOrDefault(part => part.Done is null);
                if (next is null)
                {
                    return;
                }

                next.Stop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);

                next.Done = new TaskCompletionSource<RefinedPart>(TaskCreationOptions.RunContinuationsAsynchronously);
                next.StartedAt = Stopwatch.GetTimestamp();
            }

            try
            {
                next.Done.SetResult(await _refine(next.Raw, true, null, next.Stop.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                next.Done.SetCanceled();
                if (_stop.IsCancellationRequested)
                {
                    return;
                }
            }
            catch (Exception ex)
            {
                next.Done.SetException(ex);
            }
        }
    }

    /// <summary>The cleaned parts as one text: a space between parts, a line break where a list
    /// ends or starts, so each item stays on its own line.</summary>
    public static string Join(IEnumerable<string> texts)
    {
        string joined = string.Empty;
        foreach (string text in texts.Select(text => text.Trim()).Where(text => text.Length > 0))
        {
            if (joined.Length == 0)
            {
                joined = text;
                continue;
            }

            string lastLine = joined[(joined.LastIndexOf('\n') + 1)..];
            string firstLine = text.Split('\n')[0];
            joined += ListItem().IsMatch(lastLine) || ListItem().IsMatch(firstLine) ? "\n" + text : " " + text;
        }

        return joined;
    }

    [GeneratedRegex(@"^\s*(?:\d+[.)]|[-*•])\s")]
    private static partial Regex ListItem();

    public void Dispose()
    {
        lock (_lock)
        {
            _stop.Cancel();
        }
    }

    private sealed class Part(string raw)
    {
        public string Raw { get; } = raw;

        /// <summary>Set when the worker takes the part; null while it waits.</summary>
        public TaskCompletionSource<RefinedPart>? Done { get; set; }

        public long StartedAt { get; set; }

        /// <summary>Cut where the text then ended: the next sentence heard may still take it back.</summary>
        public bool AtEnd { get; set; }

        /// <summary>Stops this part's cleanup alone, when the release's wait runs out.</summary>
        public CancellationTokenSource Stop { get; set; } = new();
    }
}
