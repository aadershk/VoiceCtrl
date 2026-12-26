using VoiceCtrl.Core.Transcription;
using Xunit;

namespace VoiceCtrl.Core.Tests.Transcription;

public class LiveCleanupTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(8);

    private static string Sentence(string word, int words = 25) => "We " + string.Join(" ", Enumerable.Repeat(word, words - 1)) + ".";

    /// <summary>Upper-cases what Smart cleanup was given, so a cleaned part can be told apart.</summary>
    private sealed class FakeRefine
    {
        public List<(string Text, bool Smart)> Calls { get; } = [];

        public TaskCompletionSource? Gate { get; set; }

        public CleanupInTime Answer { get; set; } = CleanupInTime.All;

        public List<IReadOnlyList<string>> PlanAsked { get; } = [];

        public List<string?> RunningAsked { get; } = [];

        public async Task<RefinedPart> Refine(string text, bool smart, TimeSpan? within, CancellationToken cancellationToken)
        {
            lock (Calls)
            {
                Calls.Add((text.Trim(), smart));
            }

            if (Gate is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken);
            }

            return new RefinedPart(text.Trim(), smart ? text.Trim().ToUpperInvariant() : text.Trim(), Changed: smart);
        }

        public CleanupInTime Plan(CleanupLeft left)
        {
            PlanAsked.Add(left.Rest);
            RunningAsked.Add(left.Running);
            return Answer;
        }
    }

    [Fact]
    public async Task AShortDictation_IsCleanedWholeAtTheRelease_AsBefore()
    {
        var refine = new FakeRefine();
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);

        cleanup.Heard(Sentence("talked", 10) + " More.");
        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(Sentence("talked", 10) + " More.", Budget, Budget, CancellationToken.None);

        Assert.False(cleanup.HasParts);
        Assert.Equal([(Sentence("talked", 10) + " More.", true)], refine.Calls);
        Assert.Single(parts);
    }

    [Fact]
    public async Task ALongDictation_IsCleanedAPartAtATime_WhileItIsSpoken()
    {
        var refine = new FakeRefine();
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");
        string soFar = first + " " + Sentence("went", 5);

        cleanup.Heard(soFar);
        await WaitUntil(() => refine.Calls.Count == 1);
        Assert.Equal((first, true), refine.Calls[0]);

        string all = soFar + " " + Sentence("left", 8);
        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(all, Budget, Budget, CancellationToken.None);

        Assert.True(cleanup.HasParts);
        Assert.Equal([first.ToUpperInvariant(), (Sentence("went", 5) + " " + Sentence("left", 8)).ToUpperInvariant()], parts.Select(p => p.Text));
        Assert.Equal(all, string.Join(" ", parts.Select(p => p.Heard)));
    }

    [Fact]
    public async Task WhatIsLeftAtTheRelease_GetsTheLighterCleanup_WhenThisPCCantCleanItInTime()
    {
        var refine = new FakeRefine { Answer = CleanupInTime.None };
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");
        string soFar = first + " " + Sentence("went", 5);
        cleanup.Heard(soFar);
        await WaitUntil(() => refine.Calls.Count == 1);

        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(soFar, Budget, Budget, CancellationToken.None);

        Assert.Equal([first.ToUpperInvariant(), Sentence("went", 5)], parts.Select(p => p.Text));
        Assert.Equal([Sentence("went", 5)], Assert.Single(refine.PlanAsked));
    }

    [Fact]
    public async Task AsManySentencesAsFit_AreCleanedAtTheRelease_InOrder()
    {
        var refine = new FakeRefine { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Answer = new CleanupInTime(true, 1) };
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan, CleanupParts.SentenceWords);
        string[] sentences = [Sentence("talked", 10), Sentence("spoke", 10), Sentence("went", 10), Sentence("left", 10)];
        string all = string.Join(" ", sentences);
        cleanup.Heard(all);
        await WaitUntil(() => refine.Calls.Count == 1);

        Task<IReadOnlyList<RefinedPart>> finishing = cleanup.FinishAsync(all, Budget, Budget, CancellationToken.None);
        await WaitUntil(() => refine.PlanAsked.Count == 1);
        refine.Gate!.SetResult();
        IReadOnlyList<RefinedPart> parts = await finishing;

        Assert.Equal(
            [sentences[0].ToUpperInvariant(), sentences[1].ToUpperInvariant(), sentences[2], sentences[3]],
            parts.Select(p => p.Text));
    }

    [Fact]
    public async Task PartsNotStartedByTheRelease_AreWeighedTogetherWithTheRest()
    {
        var refine = new FakeRefine { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string one = Sentence("talked") + " " + Sentence("spoke");
        string two = Sentence("went") + " " + Sentence("came");
        cleanup.Heard(one + " " + two + " " + Sentence("left", 5));
        await WaitUntil(() => refine.Calls.Count == 1);

        Task<IReadOnlyList<RefinedPart>> finishing = cleanup.FinishAsync(one + " " + two + " " + Sentence("left", 5), Budget, Budget, CancellationToken.None);
        refine.Gate.SetResult();
        IReadOnlyList<RefinedPart> parts = await finishing;

        Assert.Equal([two, Sentence("left", 5)], Assert.Single(refine.PlanAsked));
        Assert.Equal(one, Assert.Single(refine.RunningAsked));
        Assert.Equal(3, parts.Count);
    }

    [Fact]
    public async Task APartStillCleaningWhenTheWaitRunsOut_IsStopped_AndKeepsTheRulesText()
    {
        var refine = new FakeRefine { Gate = new TaskCompletionSource() };
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");
        cleanup.Heard(first + " " + Sentence("went", 5));
        await WaitUntil(() => refine.Calls.Count == 1);

        refine.Gate = null;
        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(first + " " + Sentence("went", 5), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(50), CancellationToken.None);

        Assert.Equal(first, parts[0].Text);
        Assert.Contains((first, false), refine.Calls);
    }

    /// <summary>4.1 · 46: 38 saw the release wait out its 8 s for a part that then got the rules' text anyway.</summary>
    [Fact]
    public async Task APartThatCantFinishInTime_IsStoppedAtTheRelease_NotWaitedFor()
    {
        var refine = new FakeRefine { Gate = new TaskCompletionSource(), Answer = CleanupInTime.None };
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");
        cleanup.Heard(first + " " + Sentence("went", 5));
        await WaitUntil(() => refine.Calls.Count == 1);

        refine.Gate = null;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(first + " " + Sentence("went", 5), Budget, Budget, CancellationToken.None);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"waited {clock.Elapsed}");
        Assert.Equal([first, Sentence("went", 5)], parts.Select(p => p.Text));
    }

    [Fact]
    public async Task APartThatCanFinish_KeepsItsCleanup_WhileTheRestGetsTheLighterOne()
    {
        var refine = new FakeRefine { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), Answer = CleanupInTime.RunningPart };
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");
        cleanup.Heard(first + " " + Sentence("went", 5));
        await WaitUntil(() => refine.Calls.Count == 1);

        TaskCompletionSource gate = refine.Gate;
        refine.Gate = null;
        Task<IReadOnlyList<RefinedPart>> finishing = cleanup.FinishAsync(first + " " + Sentence("went", 5), Budget, Budget, CancellationToken.None);
        gate.SetResult();
        IReadOnlyList<RefinedPart> parts = await finishing;

        Assert.Equal([first.ToUpperInvariant(), Sentence("went", 5)], parts.Select(p => p.Text));
    }

    [Fact]
    public async Task TextEndingASentence_IsCleanedWhileTheNextIsSpoken()
    {
        var refine = new FakeRefine();
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");

        cleanup.Heard(first);
        await WaitUntil(() => refine.Calls.Count == 1);
        Assert.Equal((first, true), refine.Calls[0]);

        string all = first + " " + Sentence("went", 8);
        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(all, Budget, Budget, CancellationToken.None);

        Assert.Equal([first.ToUpperInvariant(), Sentence("went", 8).ToUpperInvariant()], parts.Select(p => p.Text));
    }

    [Fact]
    public async Task ACutWhereTheTextEnded_IsTakenBack_WhenTheNextSentenceCorrectsIt()
    {
        var refine = new FakeRefine { Gate = new TaskCompletionSource() };
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");
        cleanup.Heard(first);
        await WaitUntil(() => refine.Calls.Count == 1);

        refine.Gate = null;
        string corrected = first + " Actually, make that Friday.";
        string all = corrected + " " + Sentence("went", 5);
        cleanup.Heard(all);
        await WaitUntil(() => refine.Calls.Count == 2);
        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(all, Budget, Budget, CancellationToken.None);

        Assert.Equal((corrected, true), refine.Calls[1]);
        Assert.Equal([corrected.ToUpperInvariant(), Sentence("went", 5).ToUpperInvariant()], parts.Select(p => p.Text));
    }

    [Fact]
    public async Task ACutWhereTheTextEnded_IsTakenBack_WhenTheReleaseBringsACorrection()
    {
        var refine = new FakeRefine();
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string first = Sentence("talked") + " " + Sentence("spoke");
        cleanup.Heard(first);
        await WaitUntil(() => refine.Calls.Count == 1);

        string all = first + " Sorry, I mean Thursday.";
        IReadOnlyList<RefinedPart> parts = await cleanup.FinishAsync(all, Budget, Budget, CancellationToken.None);

        Assert.Equal(all.ToUpperInvariant(), Assert.Single(parts).Text);
    }

    [Fact]
    public async Task AtTheRelease_TheTextsEndIsNotCut_SoAShortDictationIsStillCleanedWhole()
    {
        var refine = new FakeRefine();
        using var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        string text = Sentence("talked") + " " + Sentence("spoke");

        cleanup.Heard(text, released: true);
        await Task.Delay(50);

        Assert.False(cleanup.HasParts);
        Assert.Empty(refine.Calls);
    }

    [Fact]
    public async Task Dispose_StopsThePartBeingCleaned()
    {
        var refine = new FakeRefine { Gate = new TaskCompletionSource() };
        var cleanup = new LiveCleanup(refine.Refine, refine.Plan);
        cleanup.Heard(Sentence("talked") + " " + Sentence("spoke") + " " + Sentence("went", 5));
        await WaitUntil(() => refine.Calls.Count == 1);

        cleanup.Dispose();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cleanup.FinishAsync("anything", Budget, Budget, CancellationToken.None));
    }

    [Fact]
    public void CleanedParts_AreJoinedAsOneText_KeepingListsOnTheirOwnLines()
    {
        Assert.Equal("First part. Second part.", LiveCleanup.Join(["First part.", "Second part."]));
        Assert.Equal("We need:\n1. Budget\n2. Room\nThat is all.", LiveCleanup.Join(["We need:\n1. Budget\n2. Room", "That is all."]));
        Assert.Equal("Intro.\n- One\n- Two", LiveCleanup.Join(["Intro.", " ", "- One\n- Two"]));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }
}
