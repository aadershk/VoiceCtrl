using System.Text.RegularExpressions;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Personalization;

namespace VoiceCtrl.Core.Transcription;

/// <summary>One call to the local language model: the rules, a few worked examples, the transcript.</summary>
/// <param name="MaxTokens">How long an answer may be; a copy of the input plus a little never needs more.</param>
internal sealed record ModelRequest(
    string System, IReadOnlyList<(string User, string Assistant)> Examples, string User, int MaxTokens)
{
    /// <summary>The rules this prompt starts with, kept in a server slot of their own: the request runs
    /// in that slot, whose saved copy is put back first when other rules were using it.</summary>
    public KeptRules? Rules { get; init; }

    /// <summary>For a prime only: rules read afresh are saved to disk, so a restarted model has them back
    /// in a fraction of a second instead of reading them again (36 s cold on the Better model). Never set
    /// for a Dictation, a rewrite or an email, whose own words must not be written to disk.</summary>
    public bool Keep { get; init; }

    /// <summary>Given the server's count of this answer's work, when it sends one: how this PC's
    /// speed is kept current (4.1 · 17).</summary>
    public Action<ModelTimings>? Timed { get; init; }
}

/// <summary>
/// Rules the server keeps read in one of its two slots, and on disk as <c>{File}.bin</c>. Dictations
/// keep the cleanup rules in slot 0 and the word-mending rules in slot 1. A rewrite and an Email
/// request are rare next to those, so they take turns in slot 1 (4.1 · 40): putting a saved copy back
/// takes 0.2 s where reading cold took 15 s, and the cleanup rules, which end in the app's own notes,
/// are never pushed out.
/// </summary>
internal sealed record KeptRules(string File, int Slot)
{
    /// <summary>4.0's file names, so an update keeps the rules a PC has already read.</summary>
    public static readonly KeptRules Cleanup = new("slot0", 0) { PerApp = true };

    public static readonly KeptRules Mend = new("slot1", 1);

    public static readonly KeptRules Rewrite = new("rewrite", 1);

    public static readonly KeptRules Email = new("email", 1);

    /// <summary>The rules end in the app's own notes, so each kind of app's are saved apart, as
    /// <c>{File}-{key}.bin</c> (4.1 · 65): after a switch the next Dictation waited 8.4 s for Word's
    /// notes to be read again.</summary>
    public bool PerApp { get; init; }
}

/// <summary>The local language model behind Smart cleanup. A seam so the engine is tested without
/// starting a process.</summary>
internal interface ISmartCleanupModel : IDisposable
{
    /// <summary>The model's reply, or null when it gave none.</summary>
    Task<string?> CompleteAsync(ModelRequest request, CancellationToken cancellationToken);

    /// <summary>False while <paramref name="rules"/> have never been saved, so reading them is cold.</summary>
    bool HasSavedRules(KeptRules rules) => true;

    /// <summary>On while the speech model turns a release into words: the model waits for it
    /// (4.1 · 68). Calls nest; each on is matched by an off.</summary>
    void SpeechFirst(bool on)
    {
    }
}

/// <param name="Applied">True when the model's text replaced <paramref name="Text"/>'s input.</param>
/// <param name="Reason">Why the rule-cleaned text was kept, for the log. Null when applied.</param>
internal sealed record SmartCleanupResult(string Text, bool Applied, string? Reason);

/// <summary>
/// Smart cleanup (VED-58): the rules have already cleaned the transcript, so this only improves on
/// that, and every way it can go wrong ends in the rule-cleaned text. The gate skips the model when
/// it cannot help, a timeout bounds the wait, and the guard refuses invented or dropped words.
/// </summary>
internal sealed partial class SmartCleanupEngine
{
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Why a long text was pasted with the rule cleanup without asking the model: this PC
    /// can't clean it in time (4.1 · 17).</summary>
    public const string LighterReason = "lighter: too long for this PC";

    private readonly Func<ISmartCleanupModel?> _model;
    private readonly Func<int, TimeSpan> _timeoutFor;
    private readonly Action<ModelTimings>? _timed;

    /// <param name="model">The model to use now, or null when none is installed or Smart cleanup is off.</param>
    /// <param name="timeoutFor">The wait for a transcript of this many words. Defaults to <see cref="DefaultTimeout"/>.</param>
    /// <param name="timed">Given the server's timing of the answer, to keep this PC's speed current.</param>
    public SmartCleanupEngine(Func<ISmartCleanupModel?> model, Func<int, TimeSpan>? timeoutFor = null, Action<ModelTimings>? timed = null)
    {
        _model = model;
        _timeoutFor = timeoutFor ?? DefaultTimeout;
        _timed = timed;
    }

    /// <summary>1 s plus 0.08 s a word, at most 5 s (research 33 §4): 3.2 s for a 10 s dictation.</summary>
    public static TimeSpan DefaultTimeout(int words) =>
        TimeSpan.FromSeconds(Math.Min(MaxTimeout.TotalSeconds, 1 + 0.08 * words));

    public async Task<SmartCleanupResult> CleanAsync(
        string ruleCleanedText,
        PromptContext context,
        string styleNotes,
        IReadOnlyList<DictionaryEntry> dictionary,
        CancellationToken cancellationToken)
    {
        if (!SmartCleanupGate.ShouldRun(ruleCleanedText, context))
        {
            return new SmartCleanupResult(ruleCleanedText, false, "gate: nothing to improve");
        }

        ISmartCleanupModel? model = _model();
        if (model is null)
        {
            return new SmartCleanupResult(ruleCleanedText, false, "no model");
        }

        int words = ruleCleanedText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        ModelRequest request = SmartCleanupPrompt.Request(
            context, styleNotes, dictionary, ruleCleanedText, maxTokens: (int)(ruleCleanedText.Length / 2.5 * 1.5) + 16) with { Timed = _timed };

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeoutFor(words));

        string? reply;
        try
        {
            reply = await model.CompleteAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Kept(ruleCleanedText, "timed out");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SimpleFileLogger.LogError("SmartCleanup", ex);
            return Kept(ruleCleanedText, $"model failed: {ex.GetType().Name}");
        }

        cancellationToken.ThrowIfCancellationRequested();

        string answer = SmartCleanupGuard.KeepSpelling(ruleCleanedText, WithoutInventedSignOff(ruleCleanedText, ListLeadIn.Restore(ruleCleanedText, Unwrap(reply))));
        GuardResult verdict = SmartCleanupGuard.Check(ruleCleanedText, answer, context.CleanupLevel, dictionary);
        return verdict.Accepted
            ? new SmartCleanupResult(answer, true, null)
            : Kept(ruleCleanedText, $"guard: {verdict.Reason}");
    }

    private static SmartCleanupResult Kept(string ruleCleanedText, string reason)
    {
        SimpleFileLogger.LogInfo($"Smart cleanup kept the rule-cleaned text ({reason}).");
        return new SmartCleanupResult(ruleCleanedText, false, reason);
    }

    /// <summary>The answer without a sign-off the speaker didn't end with. The 4B signs emails off by
    /// habit ("Best regards,\nMark" under a list), and the guard would refuse the whole answer for it
    /// (ticket 71). A sign-off the speaker said is kept; code lays it out (PasteLayout).</summary>
    private static string WithoutInventedSignOff(string ruleCleanedText, string answer)
    {
        if (PasteLayout.SignOff().Match(answer) is not { Success: true, Index: > 0 } bye)
        {
            return answer;
        }

        List<string> signOff = SmartCleanupGuard.Words(bye.Value);
        List<string> said = SmartCleanupGuard.Words(ruleCleanedText);
        bool spoken = signOff.Count > 0 && said.Count >= signOff.Count && said[^signOff.Count..].SequenceEqual(signOff);
        return spoken ? answer : answer[..bye.Index].TrimEnd();
    }

    /// <summary>Takes off what small models wrap their answer in: an empty thinking block, notes they
    /// echoed, the transcript tags they were shown, surrounding whitespace.</summary>
    private static string Unwrap(string? reply)
    {
        string text = ThinkBlockPattern().Replace(reply ?? string.Empty, string.Empty);
        text = NotesBlockPattern().Replace(text, string.Empty);
        text = TranscriptTagPattern().Replace(text, string.Empty);
        return text.Trim();
    }

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline)]
    private static partial Regex ThinkBlockPattern();

    [GeneratedRegex(@"<notes>.*?</notes>", RegexOptions.Singleline)]
    private static partial Regex NotesBlockPattern();

    [GeneratedRegex(@"</?transcript>")]
    private static partial Regex TranscriptTagPattern();
}
