using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Transcription;
using VoiceCtrl.Core.Updates;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public sealed class PolishFitTests
{
    private const string Standard = "llm-gemma4-e2b";

    /// <summary>4.1 · 75's emulated Typical laptop on Standard, busy (speed check of 2026-12-15).</summary>
    private static readonly CleanupSpeed TypicalLaptop = new(Standard, 68, 9.1);

    /// <summary>The owner's 24 GB PC on Standard (75).</summary>
    private static readonly CleanupSpeed OwnersPc = new(Standard, 120, 10.9);

    /// <summary>A laptop slower than the Typical one, like Vedarth's office laptop.</summary>
    private static readonly CleanupSpeed SlowLaptop = new(Standard, 50, 6.5);

    /// <summary>A 2-core PC.</summary>
    private static readonly CleanupSpeed TwoCores = new(Standard, 30, 4.5);

    /// <summary>A Typical laptop's memory, and the owner's PC's.</summary>
    private const int Laptop16 = 16;
    private const int Pc24 = 24;

    [Fact]
    public void PolishedSuitsOnlyPcsWithMoreThan16GbThatAreFastEnough_TheSlowestAreOfferedOnline()
    {
        Assert.Equal(PcFit.Polished, PolishFit.For(OwnersPc, Pc24));
        Assert.Equal(PcFit.Polished, PolishFit.For(null, Pc24));
        Assert.Equal(PcFit.Clean, PolishFit.For(TypicalLaptop, Laptop16));
        Assert.Equal(PcFit.Clean, PolishFit.For(OwnersPc, Laptop16));
        Assert.Equal(PcFit.Clean, PolishFit.For(null, Laptop16));
        Assert.Equal(PcFit.Clean, PolishFit.For(SlowLaptop, Pc24));
        Assert.Equal(PcFit.Online, PolishFit.For(TwoCores, Pc24));
        Assert.Equal(PcFit.Online, PolishFit.For(TwoCores, Laptop16));
    }

    [Fact]
    public void OnlyPolishedIsEverTooHeavy()
    {
        Assert.True(PolishFit.TooSlow(CleanupLevels.Aggressive, TypicalLaptop, Laptop16));
        Assert.True(PolishFit.TooSlow(CleanupLevels.Aggressive, SlowLaptop, Pc24));
        Assert.False(PolishFit.TooSlow(CleanupLevels.Aggressive, OwnersPc, Pc24));
        Assert.False(PolishFit.TooSlow(CleanupLevels.Standard, TwoCores, Laptop16));
        Assert.False(PolishFit.TooSlow(CleanupLevels.Light, TwoCores, Laptop16));
    }

    [Fact]
    public void AfterAnUpdate_PolishedOnATypicalLaptop_MovesToClean_AndTheCardSaysSo()
    {
        UserSettings after = PolishFit.AfterSpeedCheck(Updated(CleanupLevels.Aggressive), TypicalLaptop, Laptop16);

        Assert.Equal(CleanupLevels.Standard, after.Transcription.DefaultCleanup);
        Assert.Equal("We moved you to Clean so dictation stays fast on this PC.", after.App.UpdateCard?.Note);
        Assert.False(after.Transcription.FitDue);
    }

    [Theory]
    [InlineData(CleanupLevels.Standard)]
    [InlineData(CleanupLevels.Light)]
    [InlineData(CleanupLevels.Verbatim)]
    public void ALevelThePcHandles_IsLeftAlone(string level)
    {
        UserSettings after = PolishFit.AfterSpeedCheck(Updated(level), TwoCores, Laptop16);

        Assert.Equal(level, after.Transcription.DefaultCleanup);
        Assert.Null(after.App.UpdateCard?.Note);
        Assert.False(after.Transcription.FitDue);
    }

    [Fact]
    public void PolishedOnAPcThatHandlesIt_IsLeftAlone()
    {
        UserSettings after = PolishFit.AfterSpeedCheck(Updated(CleanupLevels.Aggressive), OwnersPc, Pc24);

        Assert.Equal(CleanupLevels.Aggressive, after.Transcription.DefaultCleanup);
        Assert.Null(after.App.UpdateCard?.Note);
    }

    [Fact]
    public void PolishedPickedAgainAfterTheMove_StaysUntilTheNextUpdate()
    {
        UserSettings moved = PolishFit.AfterSpeedCheck(Updated(CleanupLevels.Aggressive), TypicalLaptop, Laptop16);
        UserSettings repicked = moved with { Transcription = moved.Transcription with { DefaultCleanup = CleanupLevels.Aggressive } };

        // Later speed checks (an interrupted one rerun, a new model) leave the person's pick alone.
        UserSettings later = PolishFit.AfterSpeedCheck(repicked, TypicalLaptop, Laptop16);
        Assert.Equal(CleanupLevels.Aggressive, later.Transcription.DefaultCleanup);

        // The next update fits it again.
        UserSettings nextUpdate = later with
        {
            Transcription = PolishFit.AfterUpdate(later.Transcription),
            App = later.App with { UpdateCard = new UpdateCardState("4.1.1", DateTimeOffset.Now) },
        };
        Assert.Null(nextUpdate.Transcription.SmartCleanupSpeed);
        Assert.Equal(CleanupLevels.Standard, PolishFit.AfterSpeedCheck(nextUpdate, TypicalLaptop, Laptop16).Transcription.DefaultCleanup);
    }

    [Fact]
    public void WithNoUpdateCardToSaySo_OrInOnlineMode_NothingMoves()
    {
        UserSettings noCard = Updated(CleanupLevels.Aggressive) with { App = new AppSection() };
        UserSettings online = Updated(CleanupLevels.Aggressive);
        online = online with { Transcription = online.Transcription with { Mode = TranscriptionModePreference.Online } };

        Assert.Equal(CleanupLevels.Aggressive, PolishFit.AfterSpeedCheck(noCard, TwoCores, Laptop16).Transcription.DefaultCleanup);
        Assert.Equal(CleanupLevels.Aggressive, PolishFit.AfterSpeedCheck(online, TwoCores, Laptop16).Transcription.DefaultCleanup);
        Assert.False(PolishFit.AfterSpeedCheck(online, TwoCores, Laptop16).Transcription.FitDue);
    }

    [Fact]
    public void TheLineFollowsALineTheCardAlreadyHas()
    {
        UserSettings withNote = Updated(CleanupLevels.Aggressive);
        withNote = withNote with { App = UpdateCard.WithNote(withNote.App, "Smart cleanup moves to Standard: lighter and faster.") };

        UserSettings after = PolishFit.AfterSpeedCheck(withNote, TypicalLaptop, Laptop16);

        Assert.Equal(
            "Smart cleanup moves to Standard: lighter and faster. We moved you to Clean so dictation stays fast on this PC.",
            after.App.UpdateCard?.Note);
    }

    [Fact]
    public void AtTheStartAfterAnUpdate_MemoryAloneMoves16GbPcs_OthersWaitForTheSpeedCheck()
    {
        UserSettings laptop = PolishFit.AfterSpeedCheck(Updated(CleanupLevels.Aggressive), null, Laptop16);
        Assert.Equal(CleanupLevels.Standard, laptop.Transcription.DefaultCleanup);
        Assert.False(laptop.Transcription.FitDue);

        UserSettings pc = PolishFit.AfterSpeedCheck(Updated(CleanupLevels.Aggressive), null, Pc24);
        Assert.Equal(CleanupLevels.Aggressive, pc.Transcription.DefaultCleanup);
        Assert.True(pc.Transcription.FitDue);
    }

    [Fact]
    public void WithoutAnUpdate_ASpeedCheckMovesNothing()
    {
        UserSettings settings = new() { Transcription = new TranscriptionSection { DefaultCleanup = CleanupLevels.Aggressive } };

        Assert.Same(settings, PolishFit.AfterSpeedCheck(settings, TwoCores, Laptop16));
    }

    /// <summary>Settings at the first start after an update, with the Updated card up.</summary>
    private static UserSettings Updated(string level)
    {
        UserSettings settings = new()
        {
            Transcription = new TranscriptionSection { DefaultCleanup = level, SmartCleanupSpeed = OwnersPc },
            App = new AppSection { UpdateCard = new UpdateCardState("4.1.0", DateTimeOffset.Now) },
        };
        return settings with { Transcription = PolishFit.AfterUpdate(settings.Transcription) };
    }
}
