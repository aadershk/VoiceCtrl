using VoiceCtrl.Core.Config;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// How fast this PC runs one Smart cleanup model, measured rather than assumed (4.1 · 10, research
/// 41-03 option D): the model reads the transcript, then writes the cleaned text back token by token,
/// and writing dominates (bandwidth-bound, 3 to 10 tokens a second on a laptop CPU). Measured once by
/// the speed check after the model is installed, then kept current from every real answer.
/// </summary>
/// <param name="Model">The pack it was measured with (its folder name): another model's speed says
/// nothing about this one.</param>
public sealed record CleanupSpeed(string Model, double ReadTokensPerSecond, double WriteTokensPerSecond)
{
    /// <summary>English text with its punctuation runs about 1.3 tokens a word in these models'
    /// vocabularies; a little over, so the estimate errs long.</summary>
    internal const double TokensPerWord = 1.4;

    /// <summary>What a call costs before it reads anything: the request, the chat template around
    /// the transcript, the first token. Measured at 0.4-0.5 s on the owner's PC (Better, 2026-11).</summary>
    private const double CallSeconds = 0.5;

    /// <summary>Each real answer moves the speed this far toward what it measured, so one slow call
    /// (a game running, a laptop on battery) shifts the limits a little and a lasting change soon.</summary>
    private const double BlendWeight = 0.3;

    /// <summary>Counts too small to time: a 1-token prime or a 2-token mend says nothing about speed.</summary>
    private const int MinTimedTokens = 16;

    /// <summary>How long a cleanup of <paramref name="words"/> words takes here: it reads the
    /// transcript (the rules are already read) and writes about as much back.</summary>
    public TimeSpan EstimateCleanup(int words)
    {
        double tokens = words * TokensPerWord + 8;
        return TimeSpan.FromSeconds(CallSeconds + tokens / ReadTokensPerSecond + tokens / WriteTokensPerSecond);
    }

    /// <summary>This speed moved toward one real answer's, as the server timed it. Unchanged when the
    /// answer was too short to time.</summary>
    internal CleanupSpeed With(ModelTimings timings)
    {
        double read = ReadTokensPerSecond;
        if (timings.PromptTokens >= MinTimedTokens && timings.PromptMs > 0)
        {
            read = Blend(read, timings.PromptTokens / (timings.PromptMs / 1000));
        }

        double write = WriteTokensPerSecond;
        if (timings.WrittenTokens >= MinTimedTokens && timings.WrittenMs > 0)
        {
            write = Blend(write, timings.WrittenTokens / (timings.WrittenMs / 1000));
        }

        return this with { ReadTokensPerSecond = read, WriteTokensPerSecond = write };
    }

    /// <summary>
    /// After a cleanup ran past its limit: the server never said how long it would have taken, only
    /// that it was longer than this speed predicted, so writing is taken as a quarter slower. This
    /// replaces 4.0's rule that three slow calls turned Smart cleanup off until a restart: the limits
    /// adapt instead, and long texts this PC can't keep up with get the lighter cleanup.
    /// </summary>
    internal CleanupSpeed Slower() => this with { WriteTokensPerSecond = WriteTokensPerSecond * 0.75 };

    /// <summary>True when this speed is worth saving over <paramref name="saved"/>: it moved by a
    /// tenth or more. Every Dictation would otherwise rewrite settings.json.</summary>
    internal bool DiffersFrom(CleanupSpeed? saved) =>
        saved is null || saved.Model != Model
        || Math.Abs(WriteTokensPerSecond / saved.WriteTokensPerSecond - 1) >= 0.1
        || Math.Abs(ReadTokensPerSecond / saved.ReadTokensPerSecond - 1) >= 0.1;

    private static double Blend(double current, double measured) => current + BlendWeight * (measured - current);
}

/// <summary>Whether a Dictation's Smart cleanup is started, and how long it may take.</summary>
/// <param name="Run">False when this PC can't clean a text this long in time: the rule-cleaned text
/// is pasted at once, the lighter cleanup.</param>
internal readonly record struct CleanupPlan(bool Run, TimeSpan Limit);

/// <summary>
/// Smart cleanup's time limits from this PC's measured speed (4.1 · 10): the limit is the estimate
/// with a margin, never more than 20 s, and a long text whose estimate is already over its wait is not
/// started, so nobody waits out a limit and then gets plain text anyway. A long Dictation waits at
/// most about 4 s after the release for its cleanup (owner, 4.1 · 76, on a Typical laptop; 4.1 · 16's
/// 8 s before that): its parts are cleaned while the person talks, and what can't be cleaned in that
/// time gets the lighter cleanup. Polished may take longer and keeps 8 s. A spoken correction still
/// gets up to 20 s.
/// </summary>
internal static class CleanupTiming
{
    /// <summary>Past this many words (about 25 s of speech) a Dictation is long: it is cleaned only
    /// if this PC keeps up. Shorter texts and spoken corrections are always cleaned (owner, 4.1 · 10).</summary>
    public const int LongWords = 60;

    /// <summary>The most any cleanup waits: 4.0's limit for its slower model, and what a long text
    /// holding a spoken correction may take.</summary>
    public static readonly TimeSpan MaxLimit = TimeSpan.FromSeconds(20);

    /// <summary>The most a long Dictation waits after the release for its cleanup (owner, 4.1 · 76).</summary>
    public static readonly TimeSpan LongWait = TimeSpan.FromSeconds(4);

    /// <summary>Polished's: it may take longer (owner, 4.1 · 76), so it keeps 4.1 · 16's 8 s.</summary>
    public static readonly TimeSpan PolishedLongWait = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan MinLimit = TimeSpan.FromSeconds(3);

    /// <summary>The most a long Dictation cleaned while it was spoken waits after the release, for
    /// the end of its speech and the rest of its cleanup together (4.1 · 16). Settable for the bench.</summary>
    public static TimeSpan ReleaseBudget { get; set; } = LongWait;

    /// <summary>The release budget at <paramref name="level"/>: Polished's is never shorter than 8 s.</summary>
    public static TimeSpan ReleaseBudgetFor(string? level) =>
        level == CleanupLevels.Aggressive && ReleaseBudget < PolishedLongWait ? PolishedLongWait : ReleaseBudget;

    /// <summary>The plan for a text of <paramref name="words"/> words. Until the speed check has
    /// run, 4.0's fixed limits apply. A text holding a spoken correction
    /// is never left to the lighter cleanup: without the model it would say the wrong thing. A part of a
    /// long Dictation cleaned while the person still talks (<paramref name="waiting"/> false) has nobody
    /// waiting on it yet, so it may take the longest limit (4.1 · 46).</summary>
    /// <param name="grammarOnly">Clean runs the model only for grammar (4.1 · 86): at any length it
    /// keeps to the release wait, and is skipped where this PC can't make it.</param>
    public static CleanupPlan Plan(
        CleanupSpeed? speed, int words, bool spokenCorrection = false, bool waiting = true, string? level = null, bool grammarOnly = false)
    {
        if (speed is null)
        {
            TimeSpan timeout = SmartCleanupService.TimeoutFor(words);
            return new CleanupPlan(true, grammarOnly && waiting && timeout > LongWait ? LongWait : timeout);
        }

        TimeSpan estimate = speed.EstimateCleanup(words);
        bool isLong = (words > LongWords || grammarOnly) && !spokenCorrection;
        TimeSpan wait = isLong && waiting ? (level == CleanupLevels.Aggressive ? PolishedLongWait : LongWait) : MaxLimit;
        if (isLong && estimate > wait)
        {
            return new CleanupPlan(false, TimeSpan.Zero);
        }

        // Half again the estimate plus a little: one answer runs slower than the average.
        TimeSpan limit = estimate * 1.5 + TimeSpan.FromSeconds(1.5);
        return new CleanupPlan(true, limit < MinLimit ? MinLimit : limit > wait ? wait : limit);
    }

    /// <summary>True when this PC's speed means a long Dictation (about a minute, 150 words) gets the
    /// lighter cleanup: Settings then says so for good (4.1 · 10 decision 4).</summary>
    public static bool LongDictationsGetLighterCleanup(CleanupSpeed? speed) =>
        speed is not null && !Plan(speed, LongDictationWords).Run;

    private const int LongDictationWords = 150;
}
