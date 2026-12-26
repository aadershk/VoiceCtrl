using VoiceCtrl.Core.Injection;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Dictation;

/// <summary>
/// Rewrite by voice (ticket 39): hold the Rewrite key, say what to do to a text ("make this shorter",
/// "turn this into bullets", "translate to Dutch"), let go, and the result replaces it. The text is
/// the selection, or with nothing selected the last Dictation; in an email app with nothing selected
/// the instruction may instead ask for a new email (DictationController.EmailRequest.cs). The words
/// before are kept as the Dictation's Original, and the paste is one undo step in the app, so a
/// rewrite is never final. A Saved rewrite (DictationController.SavedRewrite.cs) shares the tail.
/// Kept apart so the controller stays under the 500-line limit.
/// </summary>
public sealed partial class DictationController
{
    /// <summary>Rewrite key hold: starts recording the instruction at once from any state, unless a
    /// Dictation or another rewrite is already Listening or Transcribing. Does nothing when the
    /// feature has no rewriter or selection reader.</summary>
    public Task RewriteHoldStart() =>
        _active is { IsListening: false }
            ? PillPressed()
            : _collaborators is { Rewriter: not null, Selection: not null } && View.Phase is not (OverlayPhase.Listening or OverlayPhase.Transcribing)
                ? StartDictation(startedByHold: true, isRewrite: true)
                : Task.CompletedTask;

    /// <summary>Rewrite key release: ends the instruction its own hold started, and only that.</summary>
    public Task RewriteHoldEnd() =>
        View.Phase == OverlayPhase.Listening && _active is { StartedByHold: true, IsRewrite: true }
            ? EndHold(_active)
            : Task.CompletedTask;

    /// <summary>Another key was pressed during the Rewrite hold, so it was a shortcut (Ctrl + Shift +
    /// arrow), not a rewrite: throws the recording away. Only while it is still being recorded, and
    /// never a Dictation.</summary>
    public void CancelRewrite()
    {
        if (View.Phase == OverlayPhase.Listening && _active is { IsRewrite: true })
        {
            Cancel();
        }
    }

    /// <summary>4.0's Rewrite keys were held (4.1 · 43): says the Rewrite key is now
    /// <paramref name="keys"/>. Only while nothing else is on the pill; true when it was said.</summary>
    public bool TellRewriteKeyMoved(string keys)
    {
        if (_active is not null || View.Phase is not (OverlayPhase.Hidden or OverlayPhase.Handle or OverlayPhase.Ready))
        {
            return false;
        }

        ShowNotice(OverlayNotice.RewriteKeyMoved, keys);
        return true;
    }

    /// <summary>The tail of a rewrite by voice: take the text found at the press, have the spoken
    /// instruction applied, paste the result over the text, and show how it went. Never changes the
    /// user's text unless it pastes.</summary>
    private async Task RewriteAndPasteAsync(ActiveDictation dictation, byte[] instructionAudio)
    {
        CancellationToken token = dictation.Cancellation.Token;
        RewriteSource found = await (dictation.Source ??= FindRewriteSourceAsync(dictation)).ConfigureAwait(true);
        if (IsSuperseded(dictation))
        {
            return;
        }

        // Nothing selected in an email app: the instruction may ask for a new email (ticket 57), so it
        // is heard first. A request is written at the caret; anything else edits the last Dictation.
        string? heard = null;
        if (found.Selected is null && EmailWriterHere() is { } writer)
        {
            (bool done, heard) = await WriteEmailIfRequestedAsync(dictation, writer, instructionAudio, token).ConfigureAwait(true);
            if (done)
            {
                return;
            }
        }

        await RewriteTextAndPasteAsync(
            dictation, found, (source, cancel) => _collaborators.Rewriter!.RewriteAsync(instructionAudio, source, cancel, heard)).ConfigureAwait(true);
    }

    /// <summary>
    /// Finds what a rewrite applies to, as soon as it starts (4.1 · 84): the user's selection, or
    /// else the last Dictation, selected in the app it was pasted into so the user sees what will be
    /// replaced while they speak. Runs once the keys are up, which a Rewrite hold makes at once; keys
    /// once sent always finish, so a cancel can let the selection go cleanly. Never throws.
    /// </summary>
    private async Task<RewriteSource> FindRewriteSourceAsync(ActiveDictation dictation)
    {
        ISelectionAccess selection = _collaborators.Selection!;
        try
        {
            if (!await selection.WaitForKeysUpAsync(dictation.Cancellation.Token).ConfigureAwait(true))
            {
                return RewriteSource.Nothing;
            }

            string? selected = await selection.CopySelectionAsync(CancellationToken.None).ConfigureAwait(true);
            if (!string.IsNullOrEmpty(selected))
            {
                return new RewriteSource(selected, null, PrecedingText.NotThere);
            }

            // Cancelled meanwhile: nothing is selected for a rewrite that is gone.
            if (dictation.Cancellation.IsCancellationRequested || _collaborators.LastTranscription.Text is not { Length: > 0 } last)
            {
                return RewriteSource.Nothing;
            }

            return new RewriteSource(null, last, await selection.SelectPrecedingAsync(last, CancellationToken.None).ConfigureAwait(true));
        }
        catch (OperationCanceledException)
        {
            return RewriteSource.Nothing;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("RewriteSelection", ex);
            return RewriteSource.Nothing;
        }
    }

    /// <summary>Once the text is found, the local model reads it while the user is still speaking
    /// (4.1 · 88), so after the release it reads only the instruction. Never throws.</summary>
    private async Task ReadRewriteSourceAheadAsync(ActiveDictation dictation)
    {
        try
        {
            RewriteSource found = await dictation.Source!.ConfigureAwait(false);
            string? text = found.Selected ?? (found.Last == PrecedingText.NotThere ? null : found.LastDictation);
            if (!string.IsNullOrEmpty(text))
            {
                await _collaborators.Rewriter!.ReadAheadAsync(text, dictation.Cancellation.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("RewriteReadAhead", ex);
        }
    }

    /// <summary>Lets go of the last Dictation a rewrite selected and did not replace (cancelled, no
    /// instruction heard, failed, kept for later): the caret goes back after it, as if nothing
    /// happened. Once per rewrite. Never throws.</summary>
    private async Task ReleaseRewriteSourceAsync(ActiveDictation dictation)
    {
        if (dictation.Source is not { } finding || dictation.SourceSettled)
        {
            return;
        }

        dictation.SourceSettled = true;
        if (await finding.ConfigureAwait(true) is { Last: PrecedingText.Selected })
        {
            await _collaborators.Selection!.UnselectAsync().ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The shared tail of every rewrite, spoken or Saved: <paramref name="apply"/> rewrites the
    /// selection, or with nothing selected the last Dictation; the result is kept with the text before
    /// as its Original, pasted over that text, and the pill says how it went.
    /// </summary>
    private async Task RewriteTextAndPasteAsync(
        ActiveDictation dictation, RewriteSource found, Func<string, CancellationToken, Task<RewriteOutcome>> apply)
    {
        CancellationToken token = dictation.Cancellation.Token;

        // The last Dictation is what the user means by "just dictated, now change it" with nothing
        // selected. Not before the caret where it was pasted: nothing to rewrite, said at once.
        string? selected = found.Selected;
        bool fromSelection = selected is not null;
        string? source = fromSelection ? selected : found.LastDictation;
        if (string.IsNullOrEmpty(source) || (!fromSelection && found.Last == PrecedingText.NotThere))
        {
            _active = null;
            ShowNotice(OverlayNotice.NothingToRewrite);
            return;
        }

        RewriteOutcome outcome;
        try
        {
            outcome = await apply(source, token).ConfigureAwait(true);
        }
        catch (Exception) when (IsSuperseded(dictation))
        {
            return;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("Rewrite", ex);
            _active = null;
            ShowNotice(OverlayNotice.RewriteFailed);
            return;
        }

        if (IsSuperseded(dictation))
        {
            return;
        }

        if (outcome.Kind != RewriteOutcomeKind.Rewritten || string.IsNullOrEmpty(outcome.Text))
        {
            _active = null;
            ShowRewriteOutcome(outcome.Kind);
            return;
        }

        string rewritten = outcome.Text;

        // With Paste where I started on, a rewrite never waits (ticket 08): the user left the box, and
        // a selection made since is easy to destroy. Nothing is replaced; the result is kept.
        if (!await RewriteMayPasteHereAsync(dictation, fromSelection ? selected : null).ConfigureAwait(true))
        {
            if (IsSuperseded(dictation))
            {
                return;
            }

            _active = null;
            KeepRewrite(dictation, rewritten, source);
            ShowNotice(OverlayNotice.RewriteKept, ReadPasteAgainKey());
            return;
        }

        if (IsSuperseded(dictation)
            || (!fromSelection && !await ReadyToReplaceAsync(dictation, found.Last, token).ConfigureAwait(true)))
        {
            return;
        }

        dictation.SourceSettled = true;
        _active = null;

        // Kept before the paste, like a Dictation: Paste Again can recover it if the paste misses,
        // and the next rewrite or Dictations screen finds it. The text before is its Original.
        Guid? kept = KeepRewrite(dictation, rewritten, source);

        InjectionResult result = await _collaborators.Injector.InjectAsync(rewritten).ConfigureAwait(true);
        switch (result)
        {
            // A Saved rewrite ran without a word said, so the pill offers a look at what it did.
            case InjectionResult.Injected when dictation.SavedRewrite is not null && kept is { } id:
                _collaborators.SoundCues.Play(SoundCue.Done);
                ShowForAWhile(
                    new OverlayView { Phase = OverlayPhase.Notice, Notice = OverlayNotice.Rewritten, Controls = OverlayControls.SeeChanges, DictationId = id },
                    RewrittenDuration);
                break;

            case InjectionResult.Injected:
                _collaborators.SoundCues.Play(SoundCue.Done);
                ShowForAWhile(new OverlayView { Phase = OverlayPhase.Pasted }, PastedDuration);
                break;

            default:
                ShowPasteNotice(result);
                break;
        }
    }

    /// <summary>How long "Rewritten · See what changed" stays: long enough to reach the button.</summary>
    internal static readonly TimeSpan RewrittenDuration = TimeSpan.FromSeconds(4);

    /// <summary>Keeps a rewrite's result for Paste Again and the Dictations screen, with the text it
    /// replaced as its Original; the kept row's id, or null when Dictations are not kept.</summary>
    private Guid? KeepRewrite(ActiveDictation dictation, string rewritten, string source)
    {
        _collaborators.LastTranscription.Set(rewritten);
        return _collaborators.History.AddRewrite(rewritten, dictation.AppName, original: source, dictation.SavedRewrite?.Name);
    }

    /// <summary>Right before the paste: the last Dictation selected at the press is still what is
    /// selected, or in a command line it is erased now, so the paste replaces it and nothing else.
    /// False (and a notice) when it is not there any more, so nothing is replaced by mistake.</summary>
    private async Task<bool> ReadyToReplaceAsync(ActiveDictation dictation, PrecedingText where, CancellationToken token)
    {
        ISelectionAccess selection = _collaborators.Selection!;
        bool ready;
        try
        {
            ready = where == PrecedingText.InTerminal
                ? await selection.EraseInTerminalAsync(token).ConfigureAwait(true)
                : await selection.IsStillSelectedAsync(token).ConfigureAwait(true);
        }
        catch (Exception) when (IsSuperseded(dictation))
        {
            return false;
        }
        catch (Exception ex)
        {
            SimpleFileLogger.LogError("RewriteSelectLast", ex);
            ready = false;
        }

        if (IsSuperseded(dictation))
        {
            return false;
        }

        if (!ready)
        {
            _active = null;
            ShowNotice(OverlayNotice.NothingToRewrite);
        }

        return ready;
    }

    private void ShowRewriteOutcome(RewriteOutcomeKind kind)
    {
        switch (kind)
        {
            case RewriteOutcomeKind.NoInstruction:
                ShowForAWhile(new OverlayView { Phase = OverlayPhase.NoSpeech }, NoSpeechDuration);
                break;

            case RewriteOutcomeKind.NeedsLanguageModel:
                ShowNotice(OverlayNotice.RewriteNeedsLanguageModel);
                break;

            default:
                ShowNotice(OverlayNotice.RewriteFailed);
                break;
        }
    }
}

/// <summary>What a rewrite applies to (4.1 · 84): the user's <paramref name="Selected"/> text, or
/// else the <paramref name="LastDictation"/> and where it is.</summary>
internal sealed record RewriteSource(string? Selected, string? LastDictation, PrecedingText Last)
{
    public static RewriteSource Nothing { get; } = new(null, null, PrecedingText.NotThere);
}
