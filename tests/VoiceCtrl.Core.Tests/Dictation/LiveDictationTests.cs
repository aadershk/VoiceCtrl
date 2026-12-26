using VoiceCtrl.Core.Dictation;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>Transcribing while the person talks (4.1 · 16): an Offline Dictation's samples reach its
/// live transcript, and nothing listens once the recording is over.</summary>
public class LiveDictationTests
{
    [Fact]
    public async Task AnOfflineDictation_IsHeardWhileItIsSpoken_AndItsLiveTranscriptGivesTheText()
    {
        var rig = new Rig();
        rig.Transcriber.OffersLive = true;
        rig.Transcriber.Returns("Meet at noon.");

        await rig.Controller.HoldStart();
        Assert.True(rig.Recorder.HasSampleListener);
        rig.Recorder.Speak([0.1f, 0.2f]);
        rig.Recorder.Speak([0.3f]);
        rig.Timer.AdvanceMs(600);
        await rig.Controller.HoldEnd();

        FakeLiveTranscript live = Assert.Single(rig.Transcriber.LiveTranscripts);
        Assert.Equal([0.1f, 0.2f, 0.3f], live.Heard);
        Assert.True(live.Finished);
        Assert.True(live.Disposed);
        Assert.Equal(["Meet at noon."], rig.Injector.Pasted);
        Assert.False(rig.Recorder.HasSampleListener);
    }

    [Fact]
    public async Task AnOnlineDictation_IsSentWhole_AndNothingListensToTheRecording()
    {
        var rig = new Rig();

        await rig.Controller.HoldStart();
        Assert.False(rig.Recorder.HasSampleListener);
        rig.Timer.AdvanceMs(600);
        await rig.Controller.HoldEnd();

        Assert.Empty(rig.Transcriber.LiveTranscripts);
        Assert.Single(rig.Transcriber.Calls);
        Assert.Single(rig.Injector.Pasted);
    }

    [Fact]
    public async Task ARewriteInstruction_IsNeverTranscribedLive()
    {
        var rig = new Rig();
        rig.Transcriber.OffersLive = true;
        rig.Selection.Selected = "Some text.";

        await rig.Controller.RewriteHoldStart();

        Assert.Empty(rig.Transcriber.LiveTranscripts);
        Assert.False(rig.Recorder.HasSampleListener);
    }

    [Fact]
    public async Task CancelWhileListening_DropsTheLiveTranscript_AndStopsFeedingIt()
    {
        var rig = new Rig();
        rig.Transcriber.OffersLive = true;
        await rig.Controller.HoldStart();

        rig.Controller.Cancel();
        rig.Recorder.Speak([0.5f]);

        FakeLiveTranscript live = Assert.Single(rig.Transcriber.LiveTranscripts);
        Assert.True(live.Disposed);
        Assert.False(live.Finished);
        Assert.Empty(live.Heard);
        Assert.False(rig.Recorder.HasSampleListener);
    }

    [Fact]
    public async Task AMicThatWontStart_LeavesNothingListening()
    {
        var rig = new Rig();
        rig.Transcriber.OffersLive = true;
        rig.Recorder.StartThrows = new InvalidOperationException("no microphone");

        await rig.Controller.HoldStart();

        Assert.True(Assert.Single(rig.Transcriber.LiveTranscripts).Disposed);
        Assert.False(rig.Recorder.HasSampleListener);
    }

    [Fact]
    public async Task TheNextDictation_GetsAFreshLiveTranscript()
    {
        var rig = new Rig();
        rig.Transcriber.OffersLive = true;
        await rig.Controller.HoldStart();
        rig.Timer.AdvanceMs(600);
        await rig.Controller.HoldEnd();
        rig.Timer.Advance(DictationController.PastedDuration);

        await rig.Controller.HoldStart();
        rig.Recorder.Speak([0.7f]);

        Assert.Equal(2, rig.Transcriber.LiveTranscripts.Count);
        Assert.Empty(rig.Transcriber.LiveTranscripts[0].Heard);
        Assert.Equal([0.7f], rig.Transcriber.LiveTranscripts[1].Heard);
    }
}
