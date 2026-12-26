using System.IO;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// This PC's speed with the installed model (4.1 · 17): the speed check that measures it once, the
/// real answers that keep it current. Kept apart so the service stays under the 500-line limit.
/// </summary>
public sealed partial class SmartCleanupService
{
    /// <summary>The check's transcript: about 70 words of a work note with fillers and a correction,
    /// cleaned like a 30 s Dictation.</summary>
    private const string CheckText =
        "So, um, I was thinking we could move the team meeting to Thursday afternoon, because half of us are out on " +
        "Wednesday and the budget review is not ready yet. Can you check whether the big room is free at three, " +
        "actually, make that half past three, and let everyone know? If it is not, we can use the small room on the " +
        "second floor and keep it to forty-five minutes. Thanks.";

    /// <summary>
    /// The check is a real cleanup, rules and all (4.1 · 17): measured on the owner's PC, a short
    /// request with no rules wrote a third faster than cleanups do (10 against 7.5 tokens a second),
    /// because writing slows as the context grows. It reads the rules cold, which a slow laptop takes
    /// over a minute to do; longer than this is a stuck server, not a measurement.
    /// </summary>
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromMinutes(3);

    /// <summary>What the check's cleanup is told about the app: none, the plain rules.</summary>
    private static readonly PromptContext CheckContext = new("standard", null, null, null, false);

    /// <summary>The check starts the model afresh, so it waits while the model was in use this
    /// recently: a Dictation may still be cleaning. It then runs when the model goes idle.</summary>
    private static readonly TimeSpan BusyWindow = TimeSpan.FromSeconds(30);

    private CleanupSpeed? _speed;
    private CancellationTokenSource? _checking;
    private long _lastUsedAt = long.MinValue / 2;

    /// <summary>True once since the last call when a long Dictation got the lighter cleanup for the
    /// first time on this PC: the pill says so once (4.1 · 10 decision 4).</summary>
    public bool TakeLighterCleanupNotice()
    {
        lock (_gate)
        {
            if (!_lighterNoticeDue)
            {
                return false;
            }

            _lighterNoticeDue = false;
        }

        _settings.Update(s => s with { Transcription = s.Transcription with { LighterCleanupExplained = true } });
        return true;
    }

    private bool _lighterNoticeDue;

    /// <summary>The installed model's measured speed, or null until the check has run with it.</summary>
    internal CleanupSpeed? CurrentSpeed()
    {
        string? model = InstalledModelName();
        lock (_gate)
        {
            if (_speed is not null && _speed.Model == model)
            {
                return _speed;
            }

            CleanupSpeed? saved = _settings.Current.Transcription.SmartCleanupSpeed;
            _speed = saved is not null && saved.Model == model ? saved : null;
            return _speed;
        }
    }

    private string? InstalledModelName() => _packs.CurrentFolder() is { } folder ? Path.GetFileName(folder) : null;

    /// <summary>A long Dictation was pasted with the rule cleanup because this PC can't clean it in
    /// time: the first time ever, the pill explains.</summary>
    private void NoteLighterCleanup()
    {
        if (_settings.Current.Transcription.LighterCleanupExplained)
        {
            return;
        }

        lock (_gate)
        {
            _lighterNoticeDue = true;
        }
    }

    /// <summary>One real cleanup answer's speed, blended in; saved when it moved enough to matter.</summary>
    private void Observe(ModelTimings timings)
    {
        CleanupSpeed? current = CurrentSpeed();
        if (current is not null)
        {
            Keep(current.With(timings));
        }
    }

    /// <summary>A cleanup ran past its limit: the next limits assume a slower PC.</summary>
    private void ObserveTimeout()
    {
        if (CurrentSpeed() is { } current)
        {
            SimpleFileLogger.LogInfo("Smart cleanup: slower than this PC's measured speed; the limits now allow for that.");
            Keep(current.Slower());
        }
    }

    private void Keep(CleanupSpeed speed)
    {
        bool save;
        lock (_gate)
        {
            _speed = speed;
            save = speed.DiffersFrom(_settings.Current.Transcription.SmartCleanupSpeed);
        }

        if (save)
        {
            _settings.Update(s => s with { Transcription = s.Transcription with { SmartCleanupSpeed = speed } });
        }
    }

    /// <summary>
    /// Runs the speed check when the installed model has none yet: on start, when a model finishes
    /// downloading, and at the idle unload after a check was interrupted (<paramref name="onLoadedModel"/>:
    /// on the model still loaded, let go when done). Best-effort and quiet: never throws, and a
    /// Dictation starting cancels it, to run again later.
    /// </summary>
    public async Task CheckSpeedIfNeededAsync(bool onLoadedModel = false)
    {
        if (!IsInstalled || CurrentSpeed() is not null || _disposed
            || (!onLoadedModel && Environment.TickCount64 - Interlocked.Read(ref _lastUsedAt) < BusyWindow.TotalMilliseconds))
        {
            return;
        }

        CancellationTokenSource checking = new(CheckTimeout);
        lock (_gate)
        {
            if (_checking is not null)
            {
                checking.Dispose();
                return;
            }

            _checking = checking;
        }

        try
        {
            CleanupSpeed? speed = await MeasureSpeedAsync(onLoadedModel, checking.Token).ConfigureAwait(false);
            if (speed is null)
            {
                return;
            }

            SimpleFileLogger.LogInfo(
                $"Smart cleanup speed check ({speed.Model}): reads {speed.ReadTokensPerSecond:0} tokens a second, writes {speed.WriteTokensPerSecond:0.0}.");
            lock (_gate)
            {
                _speed = speed;
            }

            // A retired model's speed says nothing about Standard's: the fit waits for Standard (4.1 · 82).
            bool fit = !_packs.State.Retired;
            bool moved = false;
            _settings.Update(s =>
            {
                UserSettings measured = s with { Transcription = s.Transcription with { SmartCleanupSpeed = speed } };
                UserSettings fitted = fit ? PolishFit.AfterSpeedCheck(measured, speed, Setup.PcProfile.Current.MemoryGigabytes) : measured;
                moved = fitted.Transcription.DefaultCleanup != s.Transcription.DefaultCleanup;
                return fitted;
            });
            if (moved)
            {
                SimpleFileLogger.LogInfo("How polished: Polished is heavier than this PC suits; moved to Clean after the update.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SimpleFileLogger.LogError("SmartCleanupSpeedCheck", ex);
        }
        catch (OperationCanceledException)
        {
            SimpleFileLogger.LogInfo("Smart cleanup speed check interrupted; it runs again when the model is idle.");
        }
        finally
        {
            lock (_gate)
            {
                _checking = null;
            }

            // At the idle unload, a check that failed still lets the model go; one a press cancelled
            // leaves it to that Dictation, whose idle timer is running.
            if (onLoadedModel && !checking.IsCancellationRequested && SpeedCheckPending())
            {
                Unload();
            }

            checking.Dispose();
        }
    }

    /// <summary>True when the installed model has no speed yet and is loaded: the idle unload then runs
    /// the check on it first.</summary>
    private bool SpeedCheckPending()
    {
        lock (_gate)
        {
            return _model is not null && !_disposed && CurrentSpeed() is null;
        }
    }

    /// <summary>
    /// Times one cleanup of the check text on a server started for it: n-gram speculation remembers
    /// what a server already wrote, and the same answer a second time came back four times as fast.
    /// The model is let go after a finished check, so the next Dictation starts it with its saved
    /// rules restored. Null when there is no model or the server gave no timings.
    /// </summary>
    private async Task<CleanupSpeed?> MeasureSpeedAsync(bool onLoadedModel, CancellationToken cancellationToken)
    {
        string? name = InstalledModelName();
        ISmartCleanupModel? model;
        if (onLoadedModel)
        {
            lock (_gate)
            {
                model = _model;
            }
        }
        else
        {
            Unload();
            model = ModelNow();
        }

        if (name is null || model is null)
        {
            return null;
        }

        ModelTimings? timed = null;
        ModelRequest request = SmartCleanupPrompt.Request(CheckContext, "", [], CheckText, CheckMaxTokens) with
        {
            Timed = timings => timed = timings,
        };

        // Not let go when a Dictation interrupted the check: that Dictation is using the model now.
        await model.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
        if (await ReadRulesAheadAsync(cancellationToken).ConfigureAwait(false))
        {
            Unload();
        }
        else
        {
            ResetIdleTimer();
        }

        if (timed is not { PromptTokens: > 0, PromptMs: > 0, WrittenTokens: > 0, WrittenMs: > 0 } t)
        {
            return null;
        }

        return new CleanupSpeed(name, t.PromptTokens / (t.PromptMs / 1000), t.WrittenTokens / (t.WrittenMs / 1000));
    }

    /// <summary>
    /// Whether what is left of a long Dictation at the release can be cleaned on this PC within the
    /// time left (4.1 · 16), the rest having been cleaned while the person talked: the part still
    /// being cleaned, then the others one after another. Only parts the gate sends to the model count,
    /// and a spoken correction is always cleaned, as for a whole Dictation (4.1 · 10). Until the speed
    /// check has run, each call's own limit applies. Anything short of all of it notes the lighter
    /// cleanup, so the pill says so the first time. The part being cleaned may finish on its own when
    /// it fits; when even it can't, it is stopped at once rather than waited out (4.1 · 46).
    /// </summary>
    internal CleanupInTime CanCleanInTime(CleanupLeft left, PromptContext context)
    {
        if (!IsAvailable || CurrentSpeed() is not { } speed)
        {
            return CleanupInTime.All;
        }

        TimeSpan EstimateFor(string part) => speed.EstimateCleanup(part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);

        List<string> asked = left.Rest.Where(part => SmartCleanupGate.ShouldRun(part, context)).ToList();
        TimeSpan runningLeft = TimeSpan.Zero;
        bool runningCorrects = false;
        if (left.Running is { } running && SmartCleanupGate.ShouldRun(running, context))
        {
            runningLeft = EstimateFor(running) - left.RunningFor;
            runningLeft = runningLeft > TimeSpan.Zero ? runningLeft : TimeSpan.Zero;
            runningCorrects = SmartCleanupGate.HasSpokenCorrection(running);
        }

        TimeSpan estimate = asked.Aggregate(runningLeft, (total, part) => total + EstimateFor(part));
        if (estimate <= left.Budget || asked.Any(SmartCleanupGate.HasSpokenCorrection))
        {
            return CleanupInTime.All;
        }

        // A spoken correction is always cleaned, as for a whole Dictation (4.1 · 10). Then the rest, in
        // order, as many as fit (4.1 · 86).
        bool runningFits = runningLeft <= left.Budget || runningCorrects;
        TimeSpan time = left.Budget - (runningFits ? runningLeft : TimeSpan.Zero);
        int fit = 0;
        foreach (string part in left.Rest)
        {
            TimeSpan cost = SmartCleanupGate.ShouldRun(part, context) ? EstimateFor(part) : TimeSpan.Zero;
            if (cost > time)
            {
                break;
            }

            time -= cost;
            fit++;
        }

        // Only grammar left undone is not a lighter cleanup: Clean pastes what the rules made, as for a
        // short Dictation it has no time for (4.1 · 86).
        IEnumerable<string> missed = left.Rest.Skip(fit).Concat(!runningFits && left.Running is { } stopped ? [stopped] : []);
        if (missed.Any(part => SmartCleanupGate.ShouldRun(part, context) && !SmartCleanupGate.ForGrammarOnly(part, context)))
        {
            SimpleFileLogger.LogInfo("Smart cleanup: the end of this long Dictation can't be cleaned in time on this PC; it gets the lighter cleanup.");
            NoteLighterCleanup();
        }
        else
        {
            SimpleFileLogger.LogInfo($"Smart cleanup: no time for a grammar check on {left.Rest.Count - fit} of the {left.Rest.Count} parts left; they keep the rules' text.");
        }

        return new CleanupInTime(runningFits, fit);
    }

    /// <summary>
    /// While the check has the model loaded, it reads the rewrite and email rules too and keeps them on
    /// disk (4.1 · 40), so the very first rewrite and Email request after Setup start in a fraction of
    /// a second instead of reading them cold (16 s and 32 s in the first-time walkthrough). Once per
    /// model, like the check. False when a Dictation interrupted it (it then uses the model) or the
    /// check ran out of time; the first rewrite or email reads its rules then, as before.
    /// </summary>
    private async Task<bool> ReadRulesAheadAsync(CancellationToken cancellationToken)
    {
        try
        {
            await PrimeRewriteCoreAsync(cancellationToken).ConfigureAwait(false);
            await PrimeEmailCoreAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            SimpleFileLogger.LogInfo("Smart cleanup: reading the rewrite and email rules ahead was interrupted; the first of each reads them.");
            return false;
        }
    }

    /// <summary>Room for the check's cleanup: its text and a little more.</summary>
    internal const int CheckMaxTokens = 140;

    /// <summary>A Dictation is starting: a speed check in flight would slow it and be slowed by it.</summary>
    private void InterruptSpeedCheck()
    {
        lock (_gate)
        {
            _checking?.Cancel();
        }
    }
}
