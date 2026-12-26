using VoiceCtrl.Core.Dictation;
using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>Learned words (4.1 · 22): which pastes are watched for a spelling fix, and when the
/// watch ends.</summary>
public class LearnedWordsControllerTests
{
    private static async Task<Rig> DictateAsync(Rig rig, string transcription)
    {
        if (rig.Phase == OverlayPhase.Hidden)
        {
            await rig.Controller.ToggleBar();
        }

        rig.Transcriber.Returns(transcription);
        await rig.Controller.Tap();
        await rig.Controller.Tap();
        return rig;
    }

    [Fact]
    public async Task A_landed_dictation_is_watched()
    {
        Rig rig = await DictateAsync(new Rig(), "Send it to Adarsh.");

        Assert.Equal(["stop", "watch:Send it to Adarsh."], rig.PasteEdits.Calls);
    }

    [Fact]
    public async Task The_next_dictation_ends_the_watch_as_it_starts()
    {
        Rig rig = await DictateAsync(new Rig(), "Send it to Adarsh.");
        await DictateAsync(rig, "Thanks.");

        Assert.Equal(["stop", "watch:Send it to Adarsh.", "stop", "watch:Thanks."], rig.PasteEdits.Calls);
    }

    [Fact]
    public async Task A_paste_that_failed_is_not_watched()
    {
        var rig = new Rig();
        rig.Injector.Result = InjectionResult.Failed;
        await DictateAsync(rig, "Send it to Adarsh.");

        Assert.DoesNotContain(rig.PasteEdits.Calls, call => call.StartsWith("watch:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_sent_message_is_not_watched()
    {
        Rig rig = await DictateAsync(new Rig { PressEnter = true }, "See you at noon, press enter.");

        Assert.DoesNotContain(rig.PasteEdits.Calls, call => call.StartsWith("watch:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rewrite_ends_the_watch_and_is_not_watched()
    {
        Rig rig = await DictateAsync(new Rig(), "Send it to Adarsh.");
        rig.Selection.Selected = "Send it to Adarsh.";

        await rig.Controller.RewriteHoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.RewriteHoldEnd();

        Assert.Equal(["stop", "watch:Send it to Adarsh.", "stop"], rig.PasteEdits.Calls);
    }
}
