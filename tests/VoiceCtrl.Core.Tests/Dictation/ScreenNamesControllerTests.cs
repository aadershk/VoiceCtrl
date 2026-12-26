using VoiceCtrl.Core.Dictation;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>Names from screen (4.1 · 21): the window is read as each Dictation starts, and the
/// transcription waits for the read only briefly.</summary>
public class ScreenNamesControllerTests
{
    [Fact]
    public async Task Each_dictation_reads_the_window_as_it_starts()
    {
        var rig = new Rig();
        await rig.Controller.ToggleBar();
        rig.Transcriber.Returns("Hi Priya.");

        await rig.Controller.Tap();

        Assert.Equal(1, rig.ScreenNames.Reads);
    }

    [Fact]
    public async Task A_read_finishing_after_the_release_is_waited_for()
    {
        var rig = new Rig();
        rig.ScreenNames.Slow = true;
        await rig.Controller.ToggleBar();
        rig.Transcriber.ReturnsFrom(() => rig.ScreenNames.Finished ? "Hi Priya." : "too early");

        await rig.Controller.Tap();
        Task stop = rig.Controller.Tap();
        await Task.Delay(50);
        rig.ScreenNames.Finish();
        await stop;

        Assert.Equal(["Hi Priya."], rig.Injector.Pasted);
    }

    [Fact]
    public async Task A_window_too_slow_to_read_does_not_hold_the_dictation()
    {
        var rig = new Rig();
        rig.ScreenNames.Slow = true;
        await rig.Controller.ToggleBar();
        rig.Transcriber.Returns("Hi Priya.");

        await rig.Controller.Tap();
        await rig.Controller.Tap();

        Assert.False(rig.ScreenNames.Finished);
        Assert.Equal(["Hi Priya."], rig.Injector.Pasted);
    }
}
