namespace VoiceCtrl.Core.Dictation;

/// <summary>The Overlay's view: what it shows, for how long, and where it rests. <see cref="SetView"/>
/// is the only place it changes. Kept apart so the controller stays under the 500-line limit.</summary>
public sealed partial class DictationController
{
    private static readonly OverlayView TranscribingView =
        new() { Phase = OverlayPhase.Transcribing, Controls = OverlayControls.Cancel };

    /// <summary>How long the pricier-provider question stays: long enough to read and answer it.</summary>
    internal static readonly TimeSpan PricierAskDuration = TimeSpan.FromSeconds(8);

    /// <summary>"Yes" (<paramref name="allow"/>) or "No" on the pricier-provider
    /// question (4.1 · 83): the answer is kept, and the pill goes back to rest.</summary>
    public void AnswerPricier(bool allow)
    {
        if (View is not { Phase: OverlayPhase.Notice, Notice: OverlayNotice.UsePricierProvider })
        {
            return;
        }

        _collaborators.AnswerPricier(allow);
        ReturnToRest();
    }

    private void ShowNotice(OverlayNotice notice, string? key = null) =>
        ShowForAWhile(new OverlayView { Phase = OverlayPhase.Notice, Notice = notice, NoticeKey = key }, NoticeDuration);

    /// <summary>Shows a passing outcome or message, then returns to rest unless something else
    /// has replaced it by then.</summary>
    private void ShowForAWhile(OverlayView view, TimeSpan duration)
    {
        SetView(view);
        _pendingReturn = _collaborators.Timer.Schedule(duration, ReturnToRest);
    }

    private void ReturnToRest() => ReturnToRest(afterCancel: false);

    /// <summary>Back to where the Overlay rests: "Ready for &lt;app&gt;" while text waits for its
    /// start box, else hidden, the handle or the Ready tile.</summary>
    private void ReturnToRest(bool afterCancel) =>
        SetView(_waiting.Count > 0
            ? WaitingView() with { AfterCancel = afterCancel }
            : _rest == OverlayPhase.Ready
            ? new OverlayView { Phase = OverlayPhase.Ready, Controls = OverlayControls.Start, AfterCancel = afterCancel }
            : (_alwaysShow ? OverlayView.Handle : OverlayView.Hidden) with { AfterCancel = afterCancel });

    /// <summary>The only way the view changes. Any view change also cancels a pending timed
    /// return, which belonged to the view being replaced.</summary>
    private void SetView(OverlayView view)
    {
        _pendingReturn?.Dispose();
        _pendingReturn = null;
        // Also while a notice sits over a running transcription: Esc is still its Cancel.
        _swallowEscape = view.Phase is OverlayPhase.Listening or OverlayPhase.Transcribing || _active is not null;
        _isListening = view.Phase == OverlayPhase.Listening;

        if (view == View)
        {
            return;
        }

        View = view;
        ViewChanged?.Invoke(view);
    }
}
