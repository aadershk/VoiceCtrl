using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public class PieceJoinerTests
{
    private static readonly HashSet<string> Ordinary = ["the", "big", "room", "is", "booked", "we", "then", "home", "next", "yes"];

    private static string Join(params string[] pieces) => PieceJoiner.Join(pieces, word => Ordinary.Contains(word.ToLowerInvariant()));

    [Fact]
    public void Sentences_EndingAtTheCut_AreJoinedAsTheyAre()
    {
        Assert.Equal("It is done. Next we ship.", Join("It is done.", "Next we ship."));
        Assert.Equal("Is it ready? Yes.", Join("Is it ready?", "Yes."));
    }

    [Fact]
    public void AFullStopAfterAWordNoSentenceEndsOn_WasTheCut_AndTheSentenceGoesOn()
    {
        Assert.Equal("We need the budget and the room is booked.", Join("We need the budget and.", "The room is booked."));
        Assert.Equal("Let's book the big room.", Join("Let's book the.", "Big room."));
    }

    [Fact]
    public void ANameOrI_KeepsItsCapital_WhenTheSentenceGoesOn()
    {
        Assert.Equal("I spoke to him and Sarah agreed.", Join("I spoke to him and.", "Sarah agreed."));
        Assert.Equal("We asked and I said yes.", Join("We asked and.", "I said yes."));
    }

    [Fact]
    public void ACommaOrNoMarkAtTheCut_GoesOnInLowerCase()
    {
        Assert.Equal("When it is ready, the room is booked.", Join("When it is ready,", "The room is booked."));
        Assert.Equal("We went out then home.", Join("We went out", "Then home."));
    }

    [Fact]
    public void EmptyPieces_AreLeftOut()
    {
        Assert.Equal("Hello there.", Join("", "  Hello there. ", " "));
        Assert.Equal("", Join("", " "));
    }

    [Fact]
    public void OnePiece_ComesBackTrimmed()
    {
        Assert.Equal("Just this.", Join(" Just this. "));
    }
}
