using VoiceCtrl.Core.Audio;
using Xunit;

namespace VoiceCtrl.Core.Tests.Audio;

public class PauseCutterTests
{
    private const int Rate = 16000;

    /// <summary>The rules these tests describe; the app's tuned values are checked on their own.</summary>
    private static readonly CutRules Rules = new(
        TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(0.6), TimeSpan.FromSeconds(16), TimeSpan.FromSeconds(0.3), TimeSpan.FromSeconds(24));

    /// <summary>Stands in for talk: loud enough to be speech against the quiet room below.</summary>
    private static float[] Talk(double seconds, float amplitude = 0.1f) =>
        Enumerable.Range(0, (int)(seconds * Rate)).Select(i => amplitude * (float)Math.Sin(i * 0.1)).ToArray();

    /// <summary>A quiet room: a little hiss, never digital zero.</summary>
    private static float[] Room(double seconds, float amplitude = 0.0005f)
    {
        var random = new Random(7);
        return Enumerable.Range(0, (int)(seconds * Rate)).Select(_ => amplitude * (float)(random.NextDouble() * 2 - 1)).ToArray();
    }

    private static List<int> CutsOf(float[] clip, int chunkSamples = 160)
    {
        var cutter = new PauseCutter(Rules);
        var cuts = new List<int>();
        for (int start = 0; start < clip.Length; start += chunkSamples)
        {
            cuts.AddRange(cutter.Add(clip.AsSpan(start, Math.Min(chunkSamples, clip.Length - start))).Select(end => end.Position));
        }

        return cuts;
    }

    [Fact]
    public void AShortDictation_IsNeverCut_EvenAtALongPause()
    {
        float[] clip = [.. Talk(4), .. Room(1.5), .. Talk(3)];

        Assert.Empty(CutsOf(clip));
    }

    [Fact]
    public void APauseAfterTheMinimumLength_EndsThePiece_InsideThePause()
    {
        float[] clip = [.. Talk(11), .. Room(0.8), .. Talk(5)];

        int cut = Assert.Single(CutsOf(clip));

        Assert.InRange(cut, 11 * Rate, (int)(11.8 * Rate));
    }

    [Fact]
    public void ABreathIsNotEnoughEarlyOn_ButIsOnceThePieceIsLong()
    {
        // A short pause at 11 s is passed over; the next one, after 16 s, is taken.
        float[] clip = [.. Talk(11), .. Room(0.4), .. Talk(6), .. Room(0.4), .. Talk(4)];

        int cut = Assert.Single(CutsOf(clip));

        Assert.InRange(cut, (int)(17.4 * Rate), (int)(17.8 * Rate));
    }

    [Fact]
    public void TalkWithNoPause_IsCutAtItsQuietestMoment_BeforeTheLongestPiece()
    {
        // A slightly softer stretch at 21 s is the best place left to cut.
        float[] clip = [.. Talk(21), .. Talk(0.1, amplitude: 0.03f), .. Talk(10)];

        int cut = Assert.Single(CutsOf(clip));

        Assert.InRange(cut, 21 * Rate, (int)(21.1 * Rate));
    }

    [Fact]
    public void ANoisyRoom_IsJudgedByItsOwnFloor()
    {
        float[] clip = [.. Talk(11, amplitude: 0.2f), .. Room(0.8, amplitude: 0.01f), .. Talk(5, amplitude: 0.2f)];
        float[] noisy = clip.Select((sample, i) => sample + 0.01f * (float)Math.Sin(i * 1.3)).ToArray();

        int cut = Assert.Single(CutsOf(noisy));

        Assert.InRange(cut, 11 * Rate, (int)(11.8 * Rate));
    }

    [Fact]
    public void HowTheAudioArrives_DoesNotChangeWhereItIsCut()
    {
        float[] clip = [.. Talk(12), .. Room(0.7), .. Talk(9), .. Room(0.35), .. Talk(14), .. Room(1), .. Talk(3)];

        Assert.Equal(CutsOf(clip, chunkSamples: clip.Length), CutsOf(clip, chunkSamples: 37));
    }

    [Fact]
    public void Split_GivesPiecesThatAddUpToTheClip_InOrder()
    {
        float[] clip = [.. Talk(12), .. Room(0.7), .. Talk(30), .. Room(0.7), .. Talk(5)];

        IReadOnlyList<CutPiece> pieces = PauseCutter.Split(clip, Rules);

        Assert.True(pieces.Count >= 3);
        Assert.All(pieces, piece => Assert.True(piece.Samples.Length <= Rules.MaxPiece.TotalSeconds * Rate));
        Assert.All(pieces, piece => Assert.True(piece.HasSpeech));
        Assert.Equal(clip, pieces.SelectMany(piece => piece.Samples));
    }

    [Fact]
    public void ThePauseAfterTheLastWord_IsAPieceWithNoSpeech()
    {
        // Talk, then the second or so before the key is let go.
        float[] clip = [.. Talk(12), .. Room(1.2)];

        IReadOnlyList<CutPiece> pieces = PauseCutter.Split(clip, Rules);

        Assert.Equal([true, false], pieces.Select(piece => piece.HasSpeech));
    }

    [Fact]
    public void AShortLastWord_AfterAPause_StillCountsAsSpeech()
    {
        float[] clip = [.. Talk(12), .. Room(0.8), .. Talk(0.3), .. Room(1)];

        IReadOnlyList<CutPiece> pieces = PauseCutter.Split(clip, Rules);

        Assert.Equal([true, true], pieces.Select(piece => piece.HasSpeech));
    }

    [Fact]
    public void AKeyClickInTheSilence_IsNotSpeech()
    {
        float[] clip = [.. Talk(12), .. Room(1), .. Talk(0.06, amplitude: 0.3f), .. Room(0.5)];

        Assert.False(PauseCutter.Split(clip, Rules)[^1].HasSpeech);
    }

    [Fact]
    public void Split_LeavesAClipWithNoCutWhole()
    {
        float[] clip = Talk(9);

        Assert.Same(clip, Assert.Single(PauseCutter.Split(clip, Rules)).Samples);
    }

    [Fact]
    public void TheAppsPieces_AreTwentyToTwentySixSeconds()
    {
        float[] clip = [];
        for (int sentence = 0; sentence < 12; sentence++)
        {
            clip = [.. clip, .. Talk(7), .. Room(0.7)];
        }

        IReadOnlyList<CutPiece> pieces = PauseCutter.Split(clip, CutRules.Standard);

        Assert.All(pieces.SkipLast(1), piece => Assert.InRange(piece.Samples.Length / (double)Rate, 20, 26));
    }
}
