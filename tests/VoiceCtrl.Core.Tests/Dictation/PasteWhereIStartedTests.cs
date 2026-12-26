using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>Paste where I started (ticket 08, VED-92): the text goes into the box the Dictation began
/// in. VoiceCtrl never changes the window; text for a box the user left waits for them.</summary>
public class PasteWhereIStartedTests
{
    private static Rig SwitchedOn() => new() { PasteWhereIStarted = true };

    private static async Task DictateAsync(Rig rig)
    {
        await rig.Controller.HoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.HoldEnd();
    }

    /// <summary>Lets the waits look for their boxes once.</summary>
    private static async Task LookAsync(Rig rig)
    {
        rig.Timer.Advance(DictationController.WaitCheckInterval);
        await Task.Yield();
    }

    [Fact]
    public async Task SwitchOff_RecordsNoBox_AndPastesWhereTheCursorIs()
    {
        var rig = new Rig();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;

        await DictateAsync(rig);

        // The start window is still noted, so per-app formatting reads the app the Dictation began in.
        Assert.Equal([false], rig.PasteTargets.RecordBoxAsked);
        Assert.Equal(["hello world"], rig.Injector.Pasted);
        Assert.Equal(OverlayPhase.Pasted, rig.Phase);
    }

    [Fact]
    public async Task TheStartWindowIsNoted_BeforeTheModelReadsTheAppsRules()
    {
        // 4.1 · 65: noted after the prime, the prime read the last Dictation's app.
        var rig = new Rig();
        List<int> notedAtPrime = [];
        rig.Transcriber.Primed = () => notedAtPrime.Add(rig.PasteTargets.Captured.Count);

        await DictateAsync(rig);

        // The prime runs off the UI thread (4.1 · 73).
        Assert.True(SpinWait.SpinUntil(() => notedAtPrime.Count > 0, TimeSpan.FromSeconds(10)));
        Assert.Equal([1], notedAtPrime);
    }

    [Fact]
    public async Task StillInTheBox_PastesAsUsual_AndPressEnterStillSends()
    {
        var rig = SwitchedOn();
        rig.PressEnter = true;
        rig.Transcriber.Returns("see you soon press enter");

        await DictateAsync(rig);

        Assert.Equal([true], rig.PasteTargets.RecordBoxAsked);
        Assert.Equal(["see you soon", "⏎"], rig.Injector.Sent);
        Assert.Equal(OverlayPhase.Pasted, rig.Phase);
    }

    [Fact]
    public async Task MovedOn_AnOldStylePlainBox_GetsTheTextInTheBackground_WithoutEnter()
    {
        var rig = SwitchedOn();
        rig.PressEnter = true;
        rig.Transcriber.Returns("see you soon press enter");
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        rig.PasteTargets.TakesTextInBackground = true;

        await DictateAsync(rig);

        Assert.Equal(["see you soon"], rig.PasteTargets.InsertedInBackground);
        Assert.Empty(rig.Injector.Sent);
        Assert.Equal(OverlayPhase.Pasted, rig.Phase);
    }

    [Fact]
    public async Task MovedOn_TheTextWaits_SayingWhichAppItIsReadyFor()
    {
        var rig = SwitchedOn();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;

        await DictateAsync(rig);

        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayNotice.ReadyFor, rig.Controller.View.Notice);
        Assert.Equal("Slack", rig.Controller.View.NoticeApp);
        Assert.True(rig.Controller.View.Controls.HasFlag(OverlayControls.Cancel));
        Assert.Equal("hello world", rig.Last.Text);

        // Esc is left for the app the user is working in.
        Assert.False(rig.Controller.ShouldSwallowEscape);

        // It stays up however long the user is away.
        await LookAsync(rig);
        rig.Timer.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(OverlayNotice.ReadyFor, rig.Controller.View.Notice);
    }

    [Fact]
    public async Task BackInTheBox_TheWaitingTextGoesIn_WithoutEnter()
    {
        var rig = SwitchedOn();
        rig.PressEnter = true;
        rig.Transcriber.Returns("see you soon press enter");
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        await DictateAsync(rig);

        rig.PasteTargets.Where[0] = PasteTargetCheck.InTheBox;
        await LookAsync(rig);

        Assert.Equal(["see you soon"], rig.Injector.Sent);
        Assert.Equal(OverlayPhase.Pasted, rig.Phase);
        Assert.False(rig.Controller.HasWaitingPaste);
    }

    [Fact]
    public async Task TheBoxIsGone_NothingIsPasted_AndThePillSaysSo()
    {
        var rig = SwitchedOn();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Gone;

        await DictateAsync(rig);

        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayNotice.StartBoxGone, rig.Controller.View.Notice);
        Assert.Equal("hello world", rig.Last.Text);
    }

    [Fact]
    public async Task TheBoxGoesWhileWaiting_NothingIsPasted_AndThePillSaysSo()
    {
        var rig = SwitchedOn();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        await DictateAsync(rig);

        rig.PasteTargets.Where[0] = PasteTargetCheck.Gone;
        await LookAsync(rig);

        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayNotice.StartBoxGone, rig.Controller.View.Notice);
        rig.Timer.Advance(DictationController.NoticeDuration);
        Assert.Equal(OverlayPhase.Hidden, rig.Phase);
    }

    [Fact]
    public async Task EscThatReachesTheApp_EndsTheWait_AndTheTextStaysForPasteAgain()
    {
        var rig = SwitchedOn();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        await DictateAsync(rig);

        rig.Controller.EscapePassed();
        rig.PasteTargets.Where[0] = PasteTargetCheck.InTheBox;
        await LookAsync(rig);

        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayPhase.Hidden, rig.Phase);
        Assert.Equal("hello world", rig.Last.Text);
    }

    [Fact]
    public async Task TheCancelButton_EndsTheWait()
    {
        var rig = SwitchedOn();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        await DictateAsync(rig);

        rig.Controller.Cancel();

        Assert.False(rig.Controller.HasWaitingPaste);
        Assert.Equal(OverlayPhase.Hidden, rig.Phase);
    }

    [Fact]
    public async Task TwoWaits_EachGoesIntoItsOwnBox()
    {
        var rig = SwitchedOn();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        rig.Transcriber.Returns("for slack");
        await DictateAsync(rig);

        rig.PasteTargets.AppName = "Word";
        rig.PasteTargets.Where[1] = PasteTargetCheck.Elsewhere;
        rig.Transcriber.Returns("for word");
        await DictateAsync(rig);
        Assert.Equal("Word", rig.Controller.View.NoticeApp);

        rig.PasteTargets.Where[1] = PasteTargetCheck.InTheBox;
        await LookAsync(rig);
        Assert.Equal(["for word"], rig.Injector.Pasted);

        // After "Pasted", the pill goes back to the text still waiting.
        rig.Timer.Advance(DictationController.PastedDuration);
        Assert.Equal(OverlayNotice.ReadyFor, rig.Controller.View.Notice);
        Assert.Equal("Slack", rig.Controller.View.NoticeApp);

        rig.PasteTargets.Where[0] = PasteTargetCheck.InTheBox;
        await LookAsync(rig);
        Assert.Equal(["for word", "for slack"], rig.Injector.Pasted);
    }

    [Fact]
    public async Task ANewDictationWhileOneWaits_ShowsListening_ThenGoesBackToTheWait()
    {
        var rig = SwitchedOn();
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        await DictateAsync(rig);

        await rig.Controller.HoldStart();
        Assert.Equal(OverlayPhase.Listening, rig.Phase);
        rig.Timer.AdvanceMs(600);
        await rig.Controller.HoldEnd();
        Assert.Equal(OverlayPhase.Pasted, rig.Phase);

        rig.Timer.Advance(DictationController.PastedDuration);
        Assert.Equal(OverlayNotice.ReadyFor, rig.Controller.View.Notice);
    }

    [Fact]
    public async Task ARewrite_AfterTheUserLeftTheWindow_ReplacesNothing_AndKeepsTheResult()
    {
        var rig = SwitchedOn();
        rig.Selection.Selected = "a long text";
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;

        await rig.Controller.RewriteHoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.RewriteHoldEnd();

        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayNotice.RewriteKept, rig.Controller.View.Notice);
        Assert.Equal("Ctrl+Shift+V", rig.Controller.View.NoticeKey);
        Assert.Equal("REWRITTEN", rig.Last.Text);
        Assert.False(rig.Controller.HasWaitingPaste);
    }

    [Fact]
    public async Task ARewrite_StillInTheBox_PastesAsUsual()
    {
        var rig = SwitchedOn();
        rig.Selection.Selected = "a long text";

        await rig.Controller.RewriteHoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.RewriteHoldEnd();

        Assert.Equal(["REWRITTEN"], rig.Injector.Pasted);

        // Only the very box counts for a rewrite: a chat's message box in another chat is elsewhere.
        Assert.Equal([true], rig.PasteTargets.ExactBoxAsked);
    }

    [Fact]
    public async Task ARewrite_WhoseSelectionIsNoLongerThere_ReplacesNothing()
    {
        // WhatsApp can't show which chat is open, so the box looks the same in another chat; the
        // selection copied again at the end is what tells.
        var rig = SwitchedOn();
        rig.Selection.Copies.Enqueue("a long text");
        rig.Selection.Copies.Enqueue(null);

        await rig.Controller.RewriteHoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.RewriteHoldEnd();

        Assert.Equal(["copy", "copy"], rig.Selection.Asked);
        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayNotice.RewriteKept, rig.Controller.View.Notice);
        Assert.Equal("REWRITTEN", rig.Last.Text);
    }

    [Fact]
    public async Task ARewrite_WhoseSelectionIsStillThere_Pastes_AndWithTheSwitchOffCopiesOnce()
    {
        var on = SwitchedOn();
        on.Selection.Selected = "a long text\r\n";
        await on.Controller.RewriteHoldStart();
        on.Timer.AdvanceMs(600);
        await on.Controller.RewriteHoldEnd();
        Assert.Equal(["REWRITTEN"], on.Injector.Pasted);

        var off = new Rig();
        off.Selection.Selected = "a long text";
        await off.Controller.RewriteHoldStart();
        off.Timer.AdvanceMs(600);
        await off.Controller.RewriteHoldEnd();
        Assert.Equal(["copy"], off.Selection.Asked);
        Assert.Equal(["REWRITTEN"], off.Injector.Pasted);
    }

    [Fact]
    public async Task AnEmailRequest_AfterTheUserLeftTheWindow_WaitsLikeADictation()
    {
        var rig = SwitchedOn();
        rig.Selection.Selected = null;
        rig.EmailWriter.InAnEmailApp = true;
        rig.EmailWriter.RequestWords = "Write an email to Mark.";
        rig.Rewriter.Heard = "Write an email to Mark.";
        rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;

        await rig.Controller.RewriteHoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.RewriteHoldEnd();

        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayNotice.ReadyFor, rig.Controller.View.Notice);

        rig.PasteTargets.Where[0] = PasteTargetCheck.InTheBox;
        await LookAsync(rig);
        Assert.Equal([rig.EmailWriter.Email!], rig.Injector.Pasted);
    }

    [Fact]
    public async Task APasteThatNeverShowedUp_SaysPasteFailed_AndSendsNoEnter()
    {
        var rig = new Rig { PressEnter = true };
        rig.Transcriber.Returns("see you soon press enter");
        rig.Injector.Result = InjectionResult.NotLanded;

        await DictateAsync(rig);

        Assert.Equal(0, rig.Injector.Enters);
        Assert.Equal(OverlayNotice.PasteFailed, rig.Controller.View.Notice);
    }
}
