using VoiceCtrl.Core.Audio;
using Xunit;

namespace VoiceCtrl.Core.Tests.Audio;

public class SpeechSplitterTests
{
    private const int Rate = 16000;

    private static float[] Tone(double seconds, float amplitude = 0.3f) =>
        Enumerable.Range(0, (int)(seconds * Rate)).Select(i => amplitude * (float)Math.Sin(i * 0.1)).ToArray();

    private static float[] Silence(double seconds) => new float[(int)(seconds * Rate)];

    [Fact]
    public void AClipThatFits_ComesBackWhole()
    {
        float[] clip = Tone(28);
        Assert.Same(clip, Assert.Single(SpeechSplitter.Split(clip)));
    }

    [Fact]
    public void ALongClip_IsCutAtItsPause_AndNothingIsLost()
    {
        // 45 s of talk with one breath at 24 s: the cut must land in the breath, not mid-word.
        float[] clip = [.. Tone(24), .. Silence(0.4), .. Tone(20.6)];

        IReadOnlyList<float[]> pieces = SpeechSplitter.Split(clip);

        Assert.Equal(2, pieces.Count);
        Assert.Equal(clip.Length, pieces.Sum(piece => piece.Length));
        Assert.InRange(pieces[0].Length, 24 * Rate, (int)(24.4 * Rate));
        Assert.Equal(clip, pieces.SelectMany(piece => piece));
    }

    [Fact]
    public void ADictationOfSeveralMinutes_GivesPiecesUnderWhispersLimit()
    {
        float[] clip = [];
        for (int sentence = 0; sentence < 20; sentence++)
        {
            clip = [.. clip, .. Tone(9), .. Silence(0.3)];
        }

        IReadOnlyList<float[]> pieces = SpeechSplitter.Split(clip);

        Assert.All(pieces, piece => Assert.InRange(piece.Length, 1, SpeechSplitter.WhisperMaxSamples));
        Assert.Equal(clip, pieces.SelectMany(piece => piece));
    }

    [Fact]
    public void TalkWithNoPauseAtAll_IsStillCutUnderTheLimit()
    {
        float[] clip = Tone(70);

        IReadOnlyList<float[]> pieces = SpeechSplitter.Split(clip);

        Assert.InRange(pieces.Count, 3, 4);
        Assert.All(pieces, piece => Assert.True(piece.Length <= SpeechSplitter.WhisperMaxSamples));
        Assert.Equal(clip.Length, pieces.Sum(piece => piece.Length));
    }
}
