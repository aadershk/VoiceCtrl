using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public sealed class CleanupSpeedTests
{
    /// <summary>About the owner's PC with Better (Ryzen 7 4800HS, log of 2026-11): reads 55 tokens a
    /// second, writes 7.5.</summary>
    private static readonly CleanupSpeed OwnersPc = new("llm-qwen3-4b", 55, 7.5);

    /// <summary>About research 41-03's 4-core laptop with Better.</summary>
    private static readonly CleanupSpeed SlowLaptop = new("llm-qwen3-4b", 30, 4.5);

    /// <summary>A desktop that writes three times as fast.</summary>
    private static readonly CleanupSpeed FastDesktop = new("llm-qwen3-4b", 150, 25);

    [Fact]
    public void TheEstimate_GrowsWithTheText_AndIsMostlyWriting()
    {
        TimeSpan short15 = OwnersPc.EstimateCleanup(15);
        TimeSpan long150 = OwnersPc.EstimateCleanup(150);

        Assert.InRange(short15.TotalSeconds, 3, 5);
        Assert.InRange(long150.TotalSeconds, 30, 36); // 41-03 measured 34.9 s for a 66 s Dictation
        Assert.True(SlowLaptop.EstimateCleanup(15) > short15);
    }

    [Fact]
    public void BeforeTheSpeedCheck_4_0sLimitsApply()
    {
        CleanupPlan plan = CleanupTiming.Plan(null, 150);

        Assert.True(plan.Run);
        Assert.Equal(SmartCleanupService.TimeoutFor(150), plan.Limit);
    }

    [Fact]
    public void ALongText_ThisPcCantCleanInTime_IsNotStarted()
    {
        Assert.False(CleanupTiming.Plan(OwnersPc, 150).Run);
        Assert.False(CleanupTiming.Plan(SlowLaptop, 70).Run);
    }

    /// <summary>Owner, 4.1 · 16: a long Dictation waits at most 8 s after the release. On the owner's
    /// PC an 85-word one takes about 20 s to clean, so it gets the lighter cleanup.</summary>
    [Fact]
    public void ALongText_ThisPcCantCleanWithin8Seconds_GetsTheLighterCleanup()
    {
        Assert.False(CleanupTiming.Plan(OwnersPc, 85).Run);
    }

    /// <summary>4.1 · 46: a 70-word part cleaned while the person talks is not held to the 8 s after the
    /// release; a part that can't be cleaned even in the longest limit still isn't started.</summary>
    [Fact]
    public void APartCleanedWhileTalking_MayTakeTheLongestLimit()
    {
        CleanupPlan plan = CleanupTiming.Plan(OwnersPc, 70, waiting: false);

        Assert.True(plan.Run);
        Assert.Equal(CleanupTiming.MaxLimit, plan.Limit);
        Assert.False(CleanupTiming.Plan(OwnersPc, 70).Run);
        Assert.False(CleanupTiming.Plan(OwnersPc, 150, waiting: false).Run);
    }

    [Fact]
    public void PolishedKeepsTheLongerReleaseWait()
    {
        Assert.Equal(TimeSpan.FromSeconds(4), CleanupTiming.ReleaseBudgetFor(CleanupLevels.Standard));
        Assert.Equal(TimeSpan.FromSeconds(8), CleanupTiming.ReleaseBudgetFor(CleanupLevels.Aggressive));
    }

    [Fact]
    public void ALongText_AFastPcKeepsUpWith_IsCleaned_WithinTheLongWait()
    {
        // 4.1 · 80: the wait is 4 s, which takes a PC with a graphics card for 70 words.
        CleanupSpeed withGraphics = new("llm-gemma4-e2b", 600, 80);
        CleanupPlan plan = CleanupTiming.Plan(withGraphics, 70);

        Assert.True(plan.Run);
        Assert.True(plan.Limit <= CleanupTiming.LongWait);
        Assert.True(plan.Limit > withGraphics.EstimateCleanup(70));
        Assert.True(CleanupTiming.Plan(FastDesktop, 70, level: CleanupLevels.Aggressive).Run);
    }

    [Fact]
    public void ALongTextWithASpokenCorrection_IsCleaned_EvenOnASlowPc()
    {
        CleanupPlan plan = CleanupTiming.Plan(SlowLaptop, 150, spokenCorrection: true);

        Assert.True(plan.Run);
        Assert.Equal(CleanupTiming.MaxLimit, plan.Limit);
    }

    [Theory]
    [InlineData("Send it to John, actually, make that Sarah, by Friday.", true)]
    [InlineData("Meet at three. No wait, four.", true)]
    [InlineData("Scratch that, we'll do it tomorrow.", true)]
    [InlineData("I actually think the plan is good, you know.", false)]
    [InlineData("Sorry for the late reply, I mean it.", false)]
    public void SpokenCorrections_AreToldApartFromOrdinaryWords(string text, bool correction) =>
        Assert.Equal(correction, SmartCleanupGate.HasSpokenCorrection(text));

    /// <summary>Owner, 4.1 · 10: short texts and spoken corrections still get full cleanup on a slow PC.</summary>
    [Theory]
    [InlineData(8)]
    [InlineData(30)]
    [InlineData(60)]
    public void AShortOrMediumText_IsAlwaysCleaned_EvenOnASlowPc(int words)
    {
        CleanupPlan plan = CleanupTiming.Plan(SlowLaptop, words);

        Assert.True(plan.Run);
        Assert.True(plan.Limit > SlowLaptop.EstimateCleanup(words) || plan.Limit == CleanupTiming.MaxLimit);
        Assert.True(plan.Limit <= CleanupTiming.MaxLimit);
    }

    [Fact]
    public void AShortText_OnAFastPc_GetsAShortLimit_NotTheOldFixedOne()
    {
        CleanupPlan plan = CleanupTiming.Plan(FastDesktop, 10);

        Assert.True(plan.Limit < SmartCleanupService.TimeoutFor(10));
    }

    [Fact]
    public void ARealAnswer_MovesTheSpeedPartWayTowardWhatItMeasured()
    {
        // Wrote 100 tokens in 20 s: 5 a second, against the 7.5 measured before.
        CleanupSpeed after = OwnersPc.With(new ModelTimings(1200, 140, 2000, 100, 20_000));

        Assert.InRange(after.WriteTokensPerSecond, 6.5, 7.0);
        Assert.InRange(after.ReadTokensPerSecond, 59, 60);
    }

    [Fact]
    public void AnAnswerTooShortToTime_LeavesTheSpeedAsItWas()
    {
        // A prime (one token written) or a mend (two) says nothing about writing speed.
        Assert.Equal(OwnersPc, OwnersPc.With(new ModelTimings(889, 1, 124, 1, 0)));
        Assert.Equal(OwnersPc, OwnersPc.With(new ModelTimings(546, 1, 95, 2, 94)));
    }

    [Fact]
    public void ATimeout_MakesTheNextLimitsAllowForASlowerPc()
    {
        CleanupSpeed slower = OwnersPc.Slower();

        Assert.Equal(OwnersPc.WriteTokensPerSecond * 0.75, slower.WriteTokensPerSecond, 3);
        Assert.True(slower.EstimateCleanup(40) > OwnersPc.EstimateCleanup(40));
    }

    [Fact]
    public void OnlyAChangeOfATenthOrMore_IsWorthSaving()
    {
        Assert.True(OwnersPc.DiffersFrom(null));
        Assert.False((OwnersPc with { WriteTokensPerSecond = 7.9 }).DiffersFrom(OwnersPc));
        Assert.True((OwnersPc with { WriteTokensPerSecond = 6.5 }).DiffersFrom(OwnersPc));
        Assert.True((OwnersPc with { Model = "llm-gemma4-e2b" }).DiffersFrom(OwnersPc));
    }

    /// <summary>Settings says for good that long Dictations get the lighter cleanup only where a
    /// minute of speech can't be cleaned in time, and says nothing before the speed check.</summary>
    [Fact]
    public void LongDictationsGetLighterCleanup_OnlyWhereAMinuteCantBeCleanedInTime()
    {
        Assert.True(CleanupTiming.LongDictationsGetLighterCleanup(SlowLaptop));
        Assert.False(CleanupTiming.LongDictationsGetLighterCleanup(new CleanupSpeed("llm-gemma4-e2b", 600, 80)));
        Assert.False(CleanupTiming.LongDictationsGetLighterCleanup(null));
    }

    // ---- 4.1 · 86: Clean asks the model only for grammar

    [Fact]
    public void AGrammarOnlyCleanup_KeepsToTheReleaseWait()
    {
        CleanupPlan plan = CleanupTiming.Plan(FastDesktop, 40, grammarOnly: true);

        Assert.True(plan.Run);
        Assert.True(plan.Limit <= CleanupTiming.LongWait);
    }

    [Fact]
    public void AGrammarOnlyCleanup_IsSkipped_WhereThisPcCantMakeTheWait()
    {
        Assert.False(CleanupTiming.Plan(SlowLaptop, 40, grammarOnly: true).Run);
        Assert.True(CleanupTiming.Plan(SlowLaptop, 40).Run); // a list or a filler still waits for its cleanup
    }

    [Fact]
    public void AGrammarOnlyCleanup_BeforeTheSpeedCheck_WaitsNoLongerThanTheReleaseWait() =>
        Assert.Equal(CleanupTiming.LongWait, CleanupTiming.Plan(null, 40, grammarOnly: true).Limit);
}
