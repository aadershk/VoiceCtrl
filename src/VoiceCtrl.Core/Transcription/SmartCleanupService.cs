using System.Diagnostics;
using System.IO;
using System.Timers;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Rewrite;
using Timer = System.Timers.Timer;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Owns Smart cleanup at run time (ticket 37): which model runs, when it is loaded and let go, and
/// what happens when it is too slow. Settings and the installed model are read at every Dictation,
/// so a change applies to the next one without a restart. <see cref="Clean"/> never throws: any
/// failure leaves the rule-cleaned text. Its time limits come from this PC's measured speed
/// (4.1 · 17), and a long text this PC can't clean in time is not started at all.
/// </summary>
public sealed partial class SmartCleanupService : IDisposable
{
    /// <summary>The model is let go after this long without a Dictation, like the speech model
    /// (owner, 4.1 · 76: 10 minutes; not sooner when memory is short, 66's rules still apply).</summary>
    private static readonly TimeSpan IdleUnloadDelay = TimeSpan.FromMinutes(10);

    private readonly SettingsStore _settings;
    private readonly SmartCleanupPackManager _packs;
    private readonly Func<string, string, ISmartCleanupModel> _createModel;

    /// <summary>The threads the model computes on.</summary>
    private readonly int _threads;
    private readonly Timer _idleTimer;
    private readonly object _gate = new();

    /// <summary>The longest a Dictation waits for the prime in flight before going ahead without it.</summary>
    private static readonly TimeSpan MaxPrimeWait = TimeSpan.FromSeconds(20);

    /// <summary>Why a Dictation got the rule-cleaned text without asking the model: it was still
    /// reading its rules (4.1 · 41).</summary>
    internal const string StillReadingReason = "still reading its rules";

    /// <summary>Clean had only grammar to check and this PC can't within the release wait (4.1 · 86).</summary>
    internal const string GrammarNoTimeReason = "no time for grammar";

    private Counted? _model;
    private string? _loadedFolder;
    private bool _disposed;
    private Task _priming = Task.CompletedTask;
    private Task _rulesPriming = Task.CompletedTask;

    public SmartCleanupService(SettingsStore settings, SmartCleanupPackManager packs, int threads)
        : this(settings, packs, threads, (serverExe, modelPath) => new LlamaServerModel(
            serverExe, modelPath, threads, slotFolder: Path.Combine(Path.GetDirectoryName(modelPath)!, "slots")), PcMemory.Now)
    {
    }

    /// <summary>Test seam: lets the lifecycle be exercised without starting a process. Without
    /// <paramref name="memory"/> the PC has plenty.</summary>
    internal SmartCleanupService(
        SettingsStore settings, SmartCleanupPackManager packs, int threads, Func<string, string, ISmartCleanupModel> createModel,
        Func<PcMemory>? memory = null)
    {
        _settings = settings;
        _packs = packs;
        _threads = threads;
        _createModel = createModel;
        _memory = memory ?? (() => new PcMemory(16 * Gigabyte, 16 * Gigabyte, 16 * Gigabyte));
        _memoryTimer = new Timer(MemoryCheckEvery.TotalMilliseconds) { AutoReset = true };
        _memoryTimer.Elapsed += OnMemoryCheck;

        _idleTimer = new Timer(IdleUnloadDelay.TotalMilliseconds) { AutoReset = false };
        _idleTimer.Elapsed += OnIdle;
        _packs.InstalledChanged += Unload;
    }

    /// <summary>True when Smart cleanup is on and a model is on disk.</summary>
    public bool IsAvailable => _settings.Current.Transcription.SmartCleanup && _packs.CurrentFolder() is not null;

    /// <summary>True when a model is on disk, whatever the Smart cleanup switch says: a rewrite by
    /// voice needs the model, not the switch, which is about Dictations.</summary>
    public bool IsInstalled => _packs.CurrentFolder() is not null;

    /// <summary>The cleanup's plan for <paramref name="text"/> on this PC.</summary>
    private CleanupPlan PlanFor(string text, PromptContext context) => CleanupTiming.Plan(
        CurrentSpeed(),
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length,
        SmartCleanupGate.HasSpokenCorrection(text),
        waiting: !context.WhileTalking,
        context.CleanupLevel,
        SmartCleanupGate.ForGrammarOnly(text, context));

    /// <summary>The wait for a transcript of <paramref name="words"/> words until the speed check has
    /// measured this PC: a base plus a share per word. It is 4.0's wait for its slower model, since
    /// 4.0's fast-model wait (1 s plus 0.08 s a word) is too short for Gemma, which writes a quarter
    /// slower than the model it was set for (4.1 · 11), and a timeout costs the whole wait and then
    /// pastes the plainer text. Ticket 55 measured about 1.5 s plus 0.17 s a word with the prompt cached.
    /// A retired model cleaning until Standard is in (4.1 · 79) gets the same.</summary>
    public static TimeSpan TimeoutFor(int words) => TimeSpan.FromSeconds(Math.Min(20, 2 + 0.3 * words));

    /// <summary>
    /// Wait for a rewrite of a text of <paramref name="words"/> words. A rewrite can write more than
    /// it reads ("turn this into an email" from one line), so the base is a whole short answer at
    /// the decoding speeds above (about 70 words), plus the text's own length as a margin. The
    /// bench's timeouts at 4 + 0.21 s a word cut such answers off (research 39, rewrite-4b).
    /// </summary>
    public static TimeSpan RewriteTimeoutFor(int words) => TimeSpan.FromSeconds(Math.Min(60, 6.0 + 0.12 * words));

    /// <summary>
    /// Applies a spoken <paramref name="instruction"/> to <paramref name="text"/> with the local model
    /// (ticket 39). Null when there is no model, it is too slow, it fails or its reply is not a
    /// usable text; the caller then leaves the user's text alone. Never throws, and does not count
    /// toward giving up on Smart cleanup: a long rewrite on a slow PC is not a broken model.
    /// </summary>
    internal async Task<string?> Rewrite(
        string instruction, string text, IReadOnlyList<DictionaryEntry> dictionary, CancellationToken cancellationToken)
    {
        ISmartCleanupModel? model = ModelNow();
        if (model is null)
        {
            return null;
        }

        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        ModelRequest request = RewriteRequest(instruction, text, dictionary);

        // Reading the rewrite rules is not this call's wait (4.1 · 40): the first rewrite after start
        // timed out while its own prime was still reading them.
        await WaitForPrimeAsync(cancellationToken, rules: true).ConfigureAwait(false);
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RewriteTimeoutFor(words));

        try
        {
            string? reply = await model.CompleteAsync(request, timeout.Token).ConfigureAwait(false);
            ResetIdleTimer();
            string? rewritten = RewriteText.Clean(reply, text);
            if (rewritten is null)
            {
                SimpleFileLogger.LogInfo("Rewrite: the language model's reply was not usable; the text is unchanged.");
            }

            return rewritten;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            SimpleFileLogger.LogInfo("Rewrite: the language model timed out; the text is unchanged.");
            return null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SimpleFileLogger.LogError("Rewrite", ex);
            return null;
        }
    }

    /// <summary>The local model's request for a rewrite; the bench sends the same.</summary>
    internal static ModelRequest RewriteRequest(string instruction, string text, IReadOnlyList<DictionaryEntry> dictionary) => new(
        RewriteText.System([]),
        RewriteText.ExamplePairs,
        RewriteText.LocalUser(instruction, text, dictionary),
        MaxTokens: (int)(text.Length / 2.5 * 2) + 160) { Rules = KeptRules.Rewrite };

    /// <summary>Loads the model and has it read the rewrite rules now, so the wait after the user
    /// stops speaking is only the rewrite. Best-effort: never throws but for cancellation.</summary>
    internal Task PrimeRewrite(CancellationToken cancellationToken) => TrackRulesPrime(PrimeRewriteCoreAsync(cancellationToken));

    private async Task PrimeRewriteCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (ModelNow() is not { } model)
            {
                return;
            }

            await model.CompleteAsync(RewriteRequest("fix it", "Hello.", []) with { MaxTokens = 1, Keep = true }, cancellationToken).ConfigureAwait(false);
            ResetIdleTimer();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SimpleFileLogger.LogError("RewritePrime", ex);
        }
    }

    /// <summary>
    /// Has the model read <paramref name="text"/> while the user is still saying the instruction
    /// (4.1 · 88): the rewrite then reads only the instruction, 0.42 → 0.15 s here, 1.5–2 s → 0.2 s for
    /// a long text (4.1 · 87). Best-effort: never throws but for cancellation.
    /// </summary>
    internal async Task ReadAhead(string text, IReadOnlyList<DictionaryEntry> dictionary, CancellationToken cancellationToken)
    {
        // Without the drafter, n-gram speculation stopped drafting after a long text was read this way
        // (87: one answer 2.2 → 5.6 s). shortcut: short texts only then, until the cause is found.
        try
        {
            if (ModelNow() is not { } model || (!HasDrafter && text.Length > ReadAheadWithoutDrafterChars))
            {
                return;
            }

            await WaitForPrimeAsync(cancellationToken, rules: true).ConfigureAwait(false);
            await model.CompleteAsync(ReadAheadRequest(text, dictionary), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SimpleFileLogger.LogError("RewriteReadAhead", ex);
        }
    }

    /// <summary>The rewrite prompt up to "Instruction:", one token written; the bench sends the same.</summary>
    internal static ModelRequest ReadAheadRequest(string text, IReadOnlyList<DictionaryEntry> dictionary)
    {
        ModelRequest request = RewriteRequest("", text, dictionary);
        return request with { User = request.User.TrimEnd(), MaxTokens = 1 };
    }

    private const int ReadAheadWithoutDrafterChars = 250;

    private bool HasDrafter => _packs.CurrentFolder() is { } folder && File.Exists(Path.Combine(folder, SmartCleanupPacks.DrafterFile));

    /// <summary>Whether Dictations are checked for mis-heard words (ticket 43). A switch for the
    /// benchmarks, which compare the pipeline with and without it.</summary>
    public static bool MendWords { get; set; } = true;

    /// <summary>The wait for the model to list mis-heard words: its reading of the text and a few
    /// short lines, which is far less than a rewrite.</summary>
    private static TimeSpan MendTimeoutFor(int words) => TimeSpan.FromSeconds(Math.Min(6, 2.5 + 0.04 * words));

    /// <summary>Less time than this left in a long Dictation's wait is not worth a model call.</summary>
    private static readonly TimeSpan MinUsefulWait = TimeSpan.FromSeconds(1.5);

    private static TimeSpan Shorter(TimeSpan limit, TimeSpan? within) => within is { } budget && budget < limit ? budget : limit;

    /// <summary>
    /// Mends words the speech model got wrong and the sentence gives away ("a table for sex"). Returns
    /// <paramref name="text"/> unchanged for Word for word, short texts, no model, a slow or failing
    /// model, or a reply that is not a short list of plausible pairs. Never throws, and a slow call
    /// does not count toward giving up on Smart cleanup: this step is optional. <paramref name="within"/>
    /// is the most it may take, when a long Dictation's wait is nearly used up (4.1 · 16).
    /// </summary>
    internal async Task<string> Mend(
        string text,
        PromptContext context,
        IReadOnlyList<DictionaryEntry> dictionary,
        BuiltInVocabulary vocabulary,
        CancellationToken cancellationToken,
        EngineTrace? trace = null,
        TimeSpan? within = null)
    {
        int words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (!MendWords || context.CleanupLevel == CleanupLevels.Verbatim || words < SmartCleanupMender.MinWords || !IsAvailable ||
            within < MinUsefulWait)
        {
            return text;
        }

        // A long text this PC can't clean in time gets the lighter cleanup: no model call at all.
        if (!PlanFor(text, context).Run)
        {
            return text;
        }

        // Only a text holding a word the app has never seen is worth the call: that is where the
        // recogniser's slips show, and a plain sentence of known words has nothing to mend.
        string[] protectedWords = dictionary.SelectMany(entry => entry.AlsoHeardAs.Prepend(entry.Word)).ToArray();
        IReadOnlyList<string> unknown = SmartCleanupMender.UnknownWords(text, vocabulary, protectedWords);
        if (unknown.Count == 0 || ModelNow() is not { } model)
        {
            return text;
        }

        if (!await PrimeReadyAsync(model, cancellationToken).ConfigureAwait(false))
        {
            return text;
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Shorter(MendTimeoutFor(words), within));
        Stopwatch clock = Stopwatch.StartNew();

        try
        {
            string? reply = await model.CompleteAsync(SmartCleanupMender.Request(text, unknown), timeout.Token).ConfigureAwait(false);
            ResetIdleTimer();
            IReadOnlyList<WordMend> proposed = SmartCleanupMender.Parse(reply);
            List<WordMend> applied = [];
            string mended = SmartCleanupMender.Apply(text, proposed, unknown, vocabulary, protectedWords, applied);
            if (trace is not null)
            {
                trace.Mend = "ran";
                trace.ModelMs += (int)clock.ElapsedMilliseconds;
                trace.MendProposed = proposed.Count;
                trace.MendRefused = proposed.Count - applied.Count;
                trace.MendApplied.AddRange(applied.Select(mend => new WordPair(mend.From, mend.To)));
            }

            return mended;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            SimpleFileLogger.LogInfo("Smart cleanup: checking for mis-heard words timed out; the text is unchanged.");
            Note(trace, "timed out", clock);
            return text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SimpleFileLogger.LogError("SmartCleanupMend", ex);
            Note(trace, "failed", clock);
            return text;
        }
    }

    private static void Note(EngineTrace? trace, string outcome, Stopwatch clock)
    {
        if (trace is not null)
        {
            trace.Mend = outcome;
            trace.ModelMs += (int)clock.ElapsedMilliseconds;
        }
    }

    /// <summary>Edits <paramref name="ruleCleanedText"/> with the local model, or returns it as it was.
    /// <paramref name="within"/> is the most it may take, when a long Dictation's wait is partly used
    /// up (4.1 · 16); too little left gives the lighter cleanup.</summary>
    internal async Task<SmartCleanupResult> Clean(
        string ruleCleanedText,
        PromptContext context,
        string styleNotes,
        IReadOnlyList<DictionaryEntry> dictionary,
        CancellationToken cancellationToken,
        EngineTrace? trace = null,
        TimeSpan? within = null)
    {
        ISmartCleanupModel? model = IsAvailable ? ModelNow() : null;
        bool gateOpen = SmartCleanupGate.ShouldRun(ruleCleanedText, context);
        CleanupPlan plan = PlanFor(ruleCleanedText, context);
        plan = plan with { Run = plan.Run && !(within < MinUsefulWait), Limit = Shorter(plan.Limit, within) };
        // Only grammar to fix, and this PC can't within the release wait: the rules' text, as before
        // 4.1 · 86, and no "lighter cleanup" note, since nothing the person asked for is lost.
        if (model is not null && gateOpen && !plan.Run && SmartCleanupGate.ForGrammarOnly(ruleCleanedText, context))
        {
            SimpleFileLogger.LogInfo("Smart cleanup: no time for a grammar check on this PC; the rule-cleaned text is pasted.");
            SmartCleanupResult grammarSkipped = new(ruleCleanedText, false, GrammarNoTimeReason);
            trace?.RecordCleanup(grammarSkipped, 0);
            return grammarSkipped;
        }

        if (model is not null && gateOpen && !plan.Run)
        {
            SimpleFileLogger.LogInfo("Smart cleanup: too long to clean in time on this PC; the lighter cleanup is pasted.");
            NoteLighterCleanup();
            SmartCleanupResult lighter = new(ruleCleanedText, false, SmartCleanupEngine.LighterReason);
            trace?.RecordCleanup(lighter, 0);
            return lighter;
        }

        // Not a timeout: the PC isn't slow, the read is, so the limits stay as measured.
        if (model is not null && gateOpen && !await PrimeReadyAsync(model, cancellationToken).ConfigureAwait(false))
        {
            SimpleFileLogger.LogInfo("Smart cleanup kept the rule-cleaned text (still reading its rules).");
            SmartCleanupResult unread = new(ruleCleanedText, false, StillReadingReason);
            trace?.RecordCleanup(unread, 0);
            return unread;
        }

        SmartCleanupEngine engine = new(() => model, _ => plan.Limit, Observe);

        Stopwatch clock = Stopwatch.StartNew();
        SmartCleanupResult result = await engine.CleanAsync(ruleCleanedText, context, styleNotes, dictionary, cancellationToken).ConfigureAwait(false);
        trace?.RecordCleanup(result, clock.ElapsedMilliseconds);
        if (gateOpen && IsAvailable)
        {
            NoteMemoryAfterCleanup(modelRan: model is not null);
        }

        if (model is not null)
        {
            if (result.Reason == "timed out")
            {
                ObserveTimeout();
            }

            ResetIdleTimer();
        }

        return result;
    }

    /// <summary>The model for the installed tier, started if need be. Null when none is installed.</summary>
    private ISmartCleanupModel? ModelNow()
    {
        string? folder = _packs.CurrentFolder();
        if (folder is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (_model is not null && _loadedFolder == folder)
            {
                return _model;
            }

            string? serverExe = SmartCleanupPacks.ServerExe(folder);
            if (serverExe is null)
            {
                SimpleFileLogger.LogInfo("Smart cleanup: the language model server is missing from its folder.");
                return null;
            }

            // Loading the model where memory is critical could hang the PC (4.1 · 66): the rule
            // cleanup stands in until memory frees up.
            _model?.Dispose();
            _model = null;
            _loadedFolder = null;
            if (RoomNow(folder) == MemoryRoom.Critical)
            {
                if (!_steppedBack)
                {
                    SimpleFileLogger.LogInfo("Smart cleanup: too little memory free to load the model; the lighter cleanup is used until memory frees up.");
                }

                _steppedBack = true;
                return null;
            }

            _steppedBack = false;
            _model = new Counted(_createModel(serverExe, SmartCleanupPacks.ModelPath(folder)));
            _loadedFolder = folder;
            _memoryTimer.Start();
            return _model;
        }
    }

    /// <summary>Lets go of the model (ending its process), so its files can be deleted. The next
    /// Dictation starts it again.</summary>
    public void Unload()
    {
        lock (_gate)
        {
            _model?.Dispose();
            _model = null;
            _loadedFolder = null;
        }
    }

    private void ResetIdleTimer()
    {
        _lastUsedAt = Environment.TickCount64;
        if (_disposed)
        {
            return;
        }

        _idleTimer.Stop();
        _idleTimer.Start();
    }

    private void OnIdle(object? sender, ElapsedEventArgs e) => LetGoWhenIdle();

    /// <summary>The idle unload; a test calls it rather than waiting out the timer.</summary>
    internal void LetGoWhenIdle()
    {
        // A speed check a Dictation interrupted runs now, on the model still loaded, which it lets go
        // when done. Unloading first and starting a fresh server for it held the memory anyway and
        // made a press during the restart wait for it (4.1 · 75).
        if (SpeedCheckPending())
        {
            _ = CheckSpeedIfNeededAsync(onLoadedModel: true);
            return;
        }

        Unload();
        SimpleFileLogger.LogInfo("Smart cleanup model unloaded after idle timeout.");
    }

    public void Dispose()
    {
        _disposed = true;
        _packs.InstalledChanged -= Unload;
        _idleTimer.Elapsed -= OnIdle;
        _idleTimer.Dispose();
        _memoryTimer.Elapsed -= OnMemoryCheck;
        _memoryTimer.Dispose();
        Unload();
    }
}
