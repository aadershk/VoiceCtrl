using VoiceCtrl.Core.Injection;

namespace VoiceCtrl.Core.Tests.Injection;

/// <summary>Did the paste land (gap B4): the read-back comparison, which forgives what apps do to a
/// paste (bullets, curly quotes, line breaks) but not a paste that never arrived.</summary>
public class PasteLandingTests
{
    [Theory]
    [InlineData("Thanks, see you at 3.", "Hello. Thanks, see you at 3.")]
    [InlineData("- milk\n- eggs", "• milk\r\n• eggs")]
    [InlineData("It's \"done\"", "It’s “done”")]
    [InlineData("A much longer Dictation that the box only shows the end of, as it should", "…the end of, as it should")]
    [InlineData("Three things:\n1. Book the flights\n2. Send the report to Maria\n3. Call the bank", "Three things:\rBook the flights\rSend the report to Maria\rCall the bank")]
    public void ShowsThePaste_WhenTheBoxEndsInIt(string pasted, string readBack)
    {
        string? tail = PasteLanding.TailOf(pasted);

        Assert.NotNull(tail);
        Assert.True(PasteLanding.Shows(tail, readBack));
    }

    [Fact]
    public void DoesNotShowThePaste_WhenTheBoxHoldsSomethingElse()
    {
        string tail = PasteLanding.TailOf("Thanks, see you at 3.")!;

        Assert.False(PasteLanding.Shows(tail, "Hello. "));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("ok")]
    [InlineData("")]
    public void TooShortToTell_IsNotChecked(string pasted) => Assert.Null(PasteLanding.TailOf(pasted));
}
