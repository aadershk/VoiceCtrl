using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Tests.Dictation;

/// <summary>Answers each rewrite with <see cref="Outcome"/> (or throws <see cref="Throws"/>), and
/// notes what it was asked.</summary>
internal sealed class FakeRewriter : IRewriteClient
{
    public RewriteOutcome Outcome { get; set; } = RewriteOutcome.Rewritten("REWRITTEN");

    public Exception? Throws { get; set; }

    public List<(byte[] Audio, string Source)> Calls { get; } = [];

    /// <summary>What <see cref="HearAsync"/> writes down for the instruction.</summary>
    public string? Heard { get; set; } = "make it shorter";

    public int Hearings { get; private set; }

    /// <summary>The words each rewrite was handed from an earlier hearing, if any.</summary>
    public List<string?> HeardPassed { get; } = [];

    public int Prewarms { get; private set; }

    public Task<RewriteOutcome> RewriteAsync(byte[] instructionAudio, string source, CancellationToken cancellationToken, string? heard = null)
    {
        Calls.Add((instructionAudio, source));
        HeardPassed.Add(heard);
        return Throws is null ? Task.FromResult(Outcome) : Task.FromException<RewriteOutcome>(Throws);
    }

    public Task<string?> HearAsync(byte[] instructionAudio, CancellationToken cancellationToken)
    {
        Hearings++;
        return Throws is null ? Task.FromResult(Heard) : Task.FromException<string?>(Throws);
    }

    /// <summary>Each Saved rewrite applied: its instruction and the text it was given.</summary>
    public List<(string Instruction, string Source)> Applied { get; } = [];

    /// <summary>When set, a Saved rewrite waits for <see cref="Release"/> before answering.</summary>
    public TaskCompletionSource<RewriteOutcome>? Hold { get; set; }

    public void Release() => Hold!.SetResult(Outcome);

    public Task<RewriteOutcome> ApplyAsync(string instruction, string source, CancellationToken cancellationToken)
    {
        Applied.Add((instruction, source));
        if (Throws is not null)
        {
            return Task.FromException<RewriteOutcome>(Throws);
        }

        if (Hold is { } held)
        {
            cancellationToken.Register(() => held.TrySetCanceled(cancellationToken));
            return held.Task;
        }

        return Task.FromResult(Outcome);
    }

    /// <summary>The texts read ahead while the instruction was spoken (4.1 · 88).</summary>
    public List<string> ReadAhead { get; } = [];

    public Task ReadAheadAsync(string source, CancellationToken cancellationToken)
    {
        lock (ReadAhead)
        {
            ReadAhead.Add(source);
        }

        return Task.CompletedTask;
    }

    public Task PrewarmAsync(CancellationToken cancellationToken = default)
    {
        Prewarms++;
        return Task.CompletedTask;
    }
}
