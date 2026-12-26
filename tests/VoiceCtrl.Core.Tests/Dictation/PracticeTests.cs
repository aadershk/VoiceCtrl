using VoiceCtrl.Core.Dictation;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>Setup's try (4.1 · 25): a Dictation during it reaches Setup's box and nowhere else.</summary>
public class PracticeTests
{
    private static async Task DictateAsync(Rig rig, string transcription)
    {
        await rig.Controller.ToggleBar();
        rig.Transcriber.Returns(transcription);
        await rig.Controller.Tap();
        await rig.Controller.Tap();
    }

    [Fact]
    public async Task A_practice_dictation_goes_to_setup_and_is_not_pasted_kept_or_counted()
    {
        var rig = new Rig();
        var tried = new List<string>();
        rig.Controller.Practice = text =>
        {
            tried.Add(text);
            return true;
        };

        await DictateAsync(rig, "Can we move tomorrow's meeting to three o'clock?");

        Assert.Equal(["Can we move tomorrow's meeting to three o'clock?"], tried);
        Assert.Empty(rig.Injector.Pasted);
        Assert.Null(rig.Last.Text);
        Assert.Empty(rig.History.Entries);
        Assert.Null(rig.History.Totals);
        Assert.DoesNotContain(rig.PasteEdits.Calls, call => call.StartsWith("watch:", StringComparison.Ordinal));
        Assert.Equal(OverlayPhase.Pasted, rig.Phase);
    }

    [Fact]
    public async Task A_dictation_made_while_setup_is_not_in_front_pastes_as_usual()
    {
        var rig = new Rig();
        rig.Controller.Practice = _ => false;

        await DictateAsync(rig, "Meet at noon.");

        Assert.Equal(["Meet at noon."], rig.Injector.Pasted);
        Assert.Single(rig.History.Entries);
    }

    [Fact]
    public async Task Once_the_try_ends_dictations_paste_again()
    {
        var rig = new Rig();
        rig.Controller.Practice = _ => true;
        rig.Controller.Practice = null;

        await DictateAsync(rig, "Meet at noon.");

        Assert.Equal(["Meet at noon."], rig.Injector.Pasted);
    }
}
