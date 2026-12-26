using VoiceCtrl.Core.Injection;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Dictation;

/// <summary>
/// Paste where I started (ticket 08, VED-92; CONTEXT: Paste target, Waiting paste). With the switch
/// on, a Dictation's text goes into the box it began in. VoiceCtrl never changes the user's window
/// for it: if they moved on, an old-style plain text box gets the text in the background, and any
/// other box gets a Waiting paste that goes in once the cursor is back in it. Kept apart so the
/// controller stays under the 500-line limit.
/// </summary>
public sealed partial class DictationController
{
    /// <summary>How often the waiting pastes look for their box. Short enough that the text is in
    /// before the user starts typing, long enough that the checks cost nothing noticeable.</summary>
    internal static readonly TimeSpan WaitCheckInterval = TimeSpan.FromMilliseconds(300);

    /// <summary>Text held for its start box, oldest first. Several can wait, each for its own box.</summary>
    private readonly List<WaitingPaste> _waiting = [];

    private IDisposable? _waitCheck;
    private bool _checkingWaits;

    private sealed record WaitingPaste(PasteTarget Target, string Text);

    /// <summary>True while at least one Waiting paste is held.</summary>
    public bool HasWaitingPaste => _waiting.Count > 0;

    /// <summary>
    /// Esc reached the app (nothing was Listening or Transcribing, so it wasn't kept from it): ends
    /// every wait. The text is kept for Paste Again, as it already was. The key is not swallowed:
    /// the user may be pressing it for the app they are in.
    /// </summary>
    public void EscapePassed()
    {
        if (_active is null && _waiting.Count > 0)
        {
            EndWaits();
        }
    }

    /// <summary>Records where a new Dictation begins. Null with the switch off or nothing to record
    /// with, which pastes wherever the cursor is when the text is ready, as before.</summary>
    private PasteTarget? CapturePasteTarget()
    {
        if (_collaborators.PasteTargets is not { } targets)
        {
            return null;
        }

        try
        {
            // Captured with the switch off too: per-app formatting reads the start window either way.
            bool on = _collaborators.PasteWhereIStarted();
            PasteTarget target = targets.Capture(recordBox: on);
            return on ? target : null;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("PasteTargetCapture", ex);
            return null;
        }
    }

    private async Task<PasteTargetCheck> CheckTargetAsync(PasteTarget target, bool exactBox = false)
    {
        try
        {
            return await _collaborators.PasteTargets!.CheckAsync(target, exactBox).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("PasteTargetCheck", ex);
            return PasteTargetCheck.Elsewhere;
        }
    }

    /// <summary>
    /// Puts a finished Dictation's (or Email request's) text where it belongs and shows how it went.
    /// The text has already been kept for Paste Again. Enter is pressed only after a paste into the
    /// box the user is in now; never after a background insert or a Waiting paste.
    /// </summary>
    private async Task DeliverAsync(ActiveDictation dictation, string text, bool pressEnter)
    {
        if (dictation.Target is { } target)
        {
            PasteTargetCheck where = await CheckTargetAsync(target).ConfigureAwait(true);
            if (where != PasteTargetCheck.InTheBox && text.Length == 0)
            {
                // Only "press enter" was said, and its Enter belongs in the start box only.
                ReturnToRest();
                return;
            }

            switch (where)
            {
                case PasteTargetCheck.Gone:
                    ShowNotice(OverlayNotice.StartBoxGone);
                    return;

                case PasteTargetCheck.Elsewhere:
                    if (await TryInsertInBackgroundAsync(target, text).ConfigureAwait(true))
                    {
                        ShowPasted(dictation.HitLimit);
                    }
                    else
                    {
                        _waiting.Add(new WaitingPaste(target, text));
                        ScheduleWaitCheck();
                        ReturnToRest();
                    }

                    return;
            }
        }

        InjectionResult result = text.Length == 0
            ? InjectionResult.Injected
            : await _collaborators.Injector.InjectAsync(text).ConfigureAwait(true);

        if (result != InjectionResult.Injected)
        {
            ShowPasteNotice(result);
            return;
        }

        // Only after a paste that landed: Enter into the wrong window, or with the text missing,
        // would send something the user never meant to send.
        if (pressEnter)
        {
            PressEnter();
        }
        else if (!dictation.IsRewrite)
        {
            // Learned words: a sent message can't be fixed, and an Email request (Rewrite key) is
            // written, not heard, so neither is watched.
            _collaborators.PasteEdits?.Watch(text);
        }

        ShowPasted(dictation.HitLimit);
    }

    /// <summary>
    /// A rewrite never waits (ticket 08): with the switch on and the user gone from the box it began
    /// in, nothing is replaced. Some apps can't show other programs which chat is open (WhatsApp), so
    /// a rewrite of a selection also copies the selection again: it must still be the text that was
    /// rewritten, or the rewrite would land in another chat. True when the rewrite may go ahead.
    /// </summary>
    private async Task<bool> RewriteMayPasteHereAsync(ActiveDictation dictation, string? selectedAtStart)
    {
        if (dictation.Target is not { } target)
        {
            return true;
        }

        if (await CheckTargetAsync(target, exactBox: true).ConfigureAwait(true) != PasteTargetCheck.InTheBox)
        {
            return false;
        }

        if (selectedAtStart is null || IsSuperseded(dictation))
        {
            return true;
        }

        string? selectedNow;
        try
        {
            selectedNow = await _collaborators.Selection!.CopySelectionAsync(dictation.Cancellation.Token).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            if (!IsSuperseded(dictation))
            {
                SimpleFileLogger.LogError("RewriteSelectionAgain", ex);
            }

            return false;
        }

        return selectedNow is not null && SameText(selectedNow) == SameText(selectedAtStart);
    }

    private static string SameText(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Trim();

    private async Task<bool> TryInsertInBackgroundAsync(PasteTarget target, string text)
    {
        try
        {
            return await _collaborators.PasteTargets!.TryInsertInBackgroundAsync(target, text).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("PasteInBackground", ex);
            return false;
        }
    }

    private void ShowPasted(bool hitLimit)
    {
        _collaborators.SoundCues.Play(SoundCue.Done);
        if (hitLimit)
        {
            ShowNotice(OverlayNotice.RecordingLimitReached);
        }
        else if (_collaborators.TakeMemoryNotice() is { } memory)
        {
            ShowNotice(memory);
        }
        else if (_collaborators.TakePricierAsk() is { } ask)
        {
            ShowForAWhile(
                new OverlayView { Phase = OverlayPhase.Notice, Notice = OverlayNotice.UsePricierProvider, Controls = OverlayControls.AnswerPricier, PricierAsk = ask },
                PricierAskDuration);
        }
        else if (_collaborators.TakeLighterCleanupNotice())
        {
            ShowNotice(OverlayNotice.LighterCleanup);
        }
        else
        {
            ShowForAWhile(new OverlayView { Phase = OverlayPhase.Pasted }, PastedDuration);
        }
    }

    /// <summary>The pill while text waits: "Ready for &lt;app&gt;" for the newest wait, with ✕ to
    /// end the waits. Where the Overlay rests while any wait is held.</summary>
    private OverlayView WaitingView() => new()
    {
        Phase = OverlayPhase.Notice,
        Notice = OverlayNotice.ReadyFor,
        NoticeApp = _waiting[^1].Target.AppName,
        Controls = OverlayControls.Cancel,
    };

    private void EndWaits()
    {
        _waiting.Clear();
        _waitCheck?.Dispose();
        _waitCheck = null;
        ReturnToRest();
    }

    private void ScheduleWaitCheck()
    {
        if (_waitCheck is null && !_checkingWaits)
        {
            _waitCheck = _collaborators.Timer.Schedule(WaitCheckInterval, () =>
            {
                _waitCheck = null;
                _ = CheckWaitsAsync();
            });
        }
    }

    /// <summary>
    /// One look for every waiting box. A box the cursor is back in gets its text (one paste per
    /// look, so two never share the clipboard); a box that is gone says so. Skipped while a
    /// Dictation is Transcribing, whose own paste is about to use the clipboard.
    /// </summary>
    private async Task CheckWaitsAsync()
    {
        _checkingWaits = true;
        try
        {
            if (_active is { IsListening: false })
            {
                return;
            }

            foreach (WaitingPaste waiting in _waiting.ToList())
            {
                PasteTargetCheck where = await CheckTargetAsync(waiting.Target).ConfigureAwait(true);
                if (!_waiting.Contains(waiting))
                {
                    continue;
                }

                if (where == PasteTargetCheck.Gone)
                {
                    _waiting.Remove(waiting);
                    if (_active is null)
                    {
                        ShowNotice(OverlayNotice.StartBoxGone);
                    }
                }
                else if (where == PasteTargetCheck.InTheBox)
                {
                    _waiting.Remove(waiting);
                    await PasteWaitingAsync(waiting).ConfigureAwait(true);
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("WaitingPaste", ex);
        }
        finally
        {
            _checkingWaits = false;
            if (_waiting.Count > 0)
            {
                ScheduleWaitCheck();
            }
        }
    }

    /// <summary>The user is back in the box: the text goes in. Never followed by Enter (ticket 08):
    /// the user sends it. A Dictation running meanwhile keeps the pill.</summary>
    private async Task PasteWaitingAsync(WaitingPaste waiting)
    {
        InjectionResult result;
        try
        {
            result = await _collaborators.Injector.InjectAsync(waiting.Text).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("WaitingPasteInject", ex);
            result = InjectionResult.Failed;
        }

        if (_active is not null)
        {
            return;
        }

        if (result == InjectionResult.Injected)
        {
            _collaborators.PasteEdits?.Watch(waiting.Text);
            ShowPasted(hitLimit: false);
        }
        else
        {
            ShowPasteNotice(result);
        }
    }
}
