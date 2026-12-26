using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Injection;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>4.1 · 19: a Saved rewrite's key rewrites the selection, or the last Dictation, with its
/// written instruction, through the same tail as a spoken rewrite.</summary>
public class SavedRewriteControllerTests
{
    private static async Task<Rig> RunAsync(string? selected = "the quick brown fox", Action<Rig>? arrange = null)
    {
        var rig = new Rig();
        rig.Selection.Selected = selected;
        arrange?.Invoke(rig);
        await rig.Controller.RunSavedRewrite(SavedRewrite.Polish);
        return rig;
    }

    [Fact]
    public async Task TheSelection_IsRewrittenWithItsInstruction_AndPastedOverIt()
    {
        Rig rig = await RunAsync("the quick brown fox");

        Assert.Equal([(SavedRewrite.Polish.Instruction, "the quick brown fox")], rig.Rewriter.Applied);
        Assert.Equal(["REWRITTEN"], rig.Injector.Pasted);
        Assert.Empty(rig.Rewriter.Calls);
    }

    [Fact]
    public async Task NothingIsRecorded_SoThereIsNoListeningAndNoStartSound()
    {
        Rig rig = await RunAsync();

        Assert.Equal(0, rig.Recorder.Starts);
        Assert.DoesNotContain(rig.Views, v => v.Phase == OverlayPhase.Listening);
        Assert.Equal([SoundCue.Done], rig.Cues.Played);
    }

    [Fact]
    public async Task WhileItWorks_ThePillShowsTheRewritesName()
    {
        var rig = new Rig();
        rig.Selection.Selected = "text";
        rig.Rewriter.Hold = new TaskCompletionSource<RewriteOutcome>();

        Task running = rig.Controller.RunSavedRewrite(SavedRewrite.Polish);

        Assert.Equal(OverlayPhase.Transcribing, rig.Phase);
        Assert.True(rig.Controller.View.Rewrite);
        Assert.Equal("Polish", rig.Controller.View.RewriteName);
        rig.Rewriter.Release();
        await running;
    }

    [Fact]
    public async Task AfterThePaste_ThePillOffersWhatChanged_ForAFewSeconds()
    {
        Rig rig = await RunAsync();

        OverlayView view = rig.Controller.View;
        Assert.Equal(OverlayNotice.Rewritten, view.Notice);
        Assert.True(view.Controls.HasFlag(OverlayControls.SeeChanges));
        Assert.Equal(rig.History.Entries[0].Id, view.DictationId);

        rig.Timer.AdvanceMs(3900);
        Assert.Equal(OverlayNotice.Rewritten, rig.Controller.View.Notice);
        rig.Timer.AdvanceMs(200);
        Assert.Equal(OverlayPhase.Hidden, rig.Phase);
    }

    [Fact]
    public async Task TheResult_IsKeptWithTheTextBeforeAndTheRewritesName()
    {
        Rig rig = await RunAsync("the quick brown fox");

        var kept = rig.History.Entries[0];
        Assert.Equal("REWRITTEN", kept.Text);
        Assert.Equal("the quick brown fox", kept.Original);
        Assert.True(kept.IsRewrite);
        Assert.Equal("Polish", kept.RewriteName);
        Assert.Equal("REWRITTEN", rig.Last.Text);
    }

    [Fact]
    public async Task WithDictationsNotKept_ItEndsOnPasted()
    {
        Rig rig = await RunAsync(arrange: rig => rig.History.Keep = KeepDictations.None);

        Assert.Equal(OverlayPhase.Pasted, rig.Phase);
    }

    [Fact]
    public async Task NothingSelected_RewritesTheLastDictationInPlace()
    {
        Rig rig = await RunAsync(selected: null, rig => rig.Last.Set("I just dictated this."));

        Assert.Equal([(SavedRewrite.Polish.Instruction, "I just dictated this.")], rig.Rewriter.Applied);
        Assert.Equal(["copy", "select:I just dictated this.", "still"], rig.Selection.Asked);
        Assert.Equal(["REWRITTEN"], rig.Injector.Pasted);
    }

    [Fact]
    public async Task NothingSelected_AndNothingDictated_SaysSelectSomething_WithoutAskingTheModel()
    {
        Rig rig = await RunAsync(selected: null);

        Assert.Equal(OverlayNotice.NothingToRewrite, rig.Controller.View.Notice);
        Assert.Empty(rig.Rewriter.Applied);
    }

    [Fact]
    public async Task NothingSelected_InAnEmailApp_IsNeverAnEmailRequest()
    {
        Rig rig = await RunAsync(selected: null, rig =>
        {
            rig.EmailWriter.InAnEmailApp = true;
            rig.Last.Set("I just dictated this.");
        });

        Assert.Equal(0, rig.Rewriter.Hearings);
        Assert.Empty(rig.EmailWriter.Writes);
        Assert.Equal(["REWRITTEN"], rig.Injector.Pasted);
    }

    [Fact]
    public async Task ARewriteThatCouldNotBeMade_LeavesTheTextAndSaysSo()
    {
        Rig rig = await RunAsync(arrange: rig => rig.Rewriter.Outcome = RewriteOutcome.CouldNotRewrite);

        Assert.Equal(OverlayNotice.RewriteFailed, rig.Controller.View.Notice);
        Assert.Empty(rig.Injector.Pasted);
        Assert.Empty(rig.History.Entries);
    }

    [Fact]
    public async Task AFailingService_LeavesTheTextAndSaysSo()
    {
        Rig rig = await RunAsync(arrange: rig => rig.Rewriter.Throws = Rig.NoInternet());

        Assert.Equal(OverlayNotice.RewriteFailed, rig.Controller.View.Notice);
        Assert.Empty(rig.Injector.Pasted);
    }

    [Fact]
    public async Task NoLanguageModelOffline_SaysSo()
    {
        Rig rig = await RunAsync(arrange: rig => rig.Rewriter.Outcome = RewriteOutcome.NeedsLanguageModel);

        Assert.Equal(OverlayNotice.RewriteNeedsLanguageModel, rig.Controller.View.Notice);
    }

    [Fact]
    public async Task MissingApiKey_AsksForOne_WithoutReadingTheSelection()
    {
        Rig rig = await RunAsync(arrange: rig => rig.ApiKeyMissing = true);

        Assert.Equal(OverlayNotice.AddApiKey, rig.Controller.View.Notice);
        Assert.Empty(rig.Selection.Asked);
    }

    [Fact]
    public async Task Esc_WhileItWorks_ChangesNothing()
    {
        var rig = new Rig();
        rig.Selection.Selected = "text";
        rig.Rewriter.Hold = new TaskCompletionSource<RewriteOutcome>();
        Task running = rig.Controller.RunSavedRewrite(SavedRewrite.Polish);

        rig.Controller.Cancel();
        await running;

        Assert.Empty(rig.Injector.Pasted);
        Assert.Empty(rig.History.Entries);
        Assert.Equal(OverlayPhase.Hidden, rig.Phase);
    }

    [Fact]
    public async Task WithPasteWhereIStarted_AfterTheUserLeftTheBox_NothingIsReplacedAndTheResultIsKept()
    {
        Rig rig = await RunAsync(arrange: rig =>
        {
            rig.PasteWhereIStarted = true;
            rig.PasteTargets.Where[0] = PasteTargetCheck.Elsewhere;
        });

        Assert.Empty(rig.Injector.Pasted);
        Assert.Equal(OverlayNotice.RewriteKept, rig.Controller.View.Notice);
        Assert.Equal("REWRITTEN", rig.Last.Text);
        Assert.Equal("Polish", rig.History.Entries[0].RewriteName);
    }

    [Fact]
    public async Task WhileADictationIsListening_TheKeyDoesNothing()
    {
        var rig = new Rig();
        await rig.Controller.HoldStart();

        await rig.Controller.RunSavedRewrite(SavedRewrite.Polish);

        Assert.Empty(rig.Rewriter.Applied);
        Assert.Equal(OverlayPhase.Listening, rig.Phase);
    }

    [Fact]
    public async Task WhileOneIsWorking_APressOffersCancel_AndTheFirstCarriesOn()
    {
        var rig = new Rig();
        rig.Selection.Selected = "text";
        rig.Rewriter.Hold = new TaskCompletionSource<RewriteOutcome>();
        Task running = rig.Controller.RunSavedRewrite(SavedRewrite.Polish);

        await rig.Controller.RunSavedRewrite(SavedRewrite.AiPrompt);

        Assert.Equal(OverlayNotice.StillTranscribing, rig.Controller.View.Notice);
        Assert.Single(rig.Rewriter.Applied);
        rig.Rewriter.Release();
        await running;
        Assert.Equal(["REWRITTEN"], rig.Injector.Pasted);
    }

    [Fact]
    public async Task WithoutARewriter_TheKeyDoesNothing()
    {
        var rig = new Rig(rewriteAvailable: false);

        await rig.Controller.RunSavedRewrite(SavedRewrite.Polish);

        Assert.Equal(OverlayPhase.Hidden, rig.Phase);
    }

    [Fact]
    public async Task ASpokenRewrite_KeepsItsPastedLook_AndIsKeptAsARewriteWithoutAName()
    {
        var rig = new Rig();
        rig.Selection.Selected = "text";
        await rig.Controller.RewriteHoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.RewriteHoldEnd();

        Assert.Equal(OverlayPhase.Pasted, rig.Phase);
        Assert.True(rig.History.Entries[0].IsRewrite);
        Assert.Null(rig.History.Entries[0].RewriteName);
    }
}
