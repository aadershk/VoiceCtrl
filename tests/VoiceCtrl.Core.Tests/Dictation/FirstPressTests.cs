using VoiceCtrl.Core.Dictation;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>4.1 · 73: the first press after a start or a long idle also starts the Smart cleanup
/// model, a process launch and a 2–4 GB read. That work must not hold up the pill, and a short hold
/// must not be taken for a tap because the press itself was slow.</summary>
public class FirstPressTests
{
    [Fact]
    public async Task APrimeThatBlocks_DoesNotHoldUpTheListeningPill()
    {
        var rig = new Rig();
        using var launchDone = new ManualResetEventSlim(false);
        // Like llama-server's start: Process.Start and the rest run before the prime's first await.
        rig.Transcriber.Primed = () => launchDone.Wait(TimeSpan.FromSeconds(5));

        Task press = Task.Run(() => rig.Controller.HoldStart());
        bool shownWhileStarting = SpinWait.SpinUntil(() => rig.Controller.View.Phase == OverlayPhase.Listening, TimeSpan.FromSeconds(2));
        launchDone.Set();
        await press;

        Assert.True(shownWhileStarting, "the pill waited for the Smart cleanup model to start");
    }

    [Fact]
    public async Task AShortHold_IsTimedFromThePress_NotFromAfterSlowPressWork()
    {
        var rig = new Rig();
        rig.Transcriber.Returns("yes");
        // The press's own work (the microphone opening after an idle) takes 400 ms.
        rig.Recorder.Started = () => rig.Timer.AdvanceMs(400);

        await rig.Controller.HoldStart();
        rig.Timer.AdvanceMs(200);
        await rig.Controller.HoldEnd();

        // Held 600 ms: a real hold, not a tap, so the word is transcribed and pasted.
        Assert.Equal(["yes"], rig.Injector.Pasted);
    }
}
