using VoiceCtrl.Core.Audio;
using Xunit;

namespace VoiceCtrl.Core.Tests.Audio;

public class WasapiAudioRecorderTests
{
    /// <summary>4.1 · 46: the kept capture client is emptied through NAudio's private field. A NAudio
    /// update that renames it would quietly turn the faster start off.</summary>
    [Fact]
    public void NAudio_StillHasTheClientTheRecorderEmpties() => Assert.True(WasapiAudioRecorder.CanReset);

    [Fact]
    public void NAudio_CanStillSetTheClientUpWithoutStartingIt() => Assert.True(WasapiAudioRecorder.CanPrepare);
}
