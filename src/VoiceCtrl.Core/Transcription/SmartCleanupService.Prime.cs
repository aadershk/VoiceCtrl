using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Personalization;

namespace VoiceCtrl.Core.Transcription;

/// <summary>The primes: the model reading a Dictation's, a rewrite's or an email's rules ahead, and
/// the waits for them. Kept apart so the service stays under the 500-line limit.</summary>
public sealed partial class SmartCleanupService
{
    /// <summary>
    /// Loads the model and has it read the rules for this app now, so the wait after the user stops
    /// speaking is only the transcript. Best-effort: never throws, and does nothing when Smart
    /// cleanup is off or not installed.
    /// </summary>
    internal Task PrimeAsync(
        PromptContext context, string styleNotes, IReadOnlyList<DictionaryEntry> dictionary, CancellationToken cancellationToken)
    {
        InterruptSpeedCheck();
        _lastUsedAt = Environment.TickCount64;
        Task priming = PrimeCoreAsync(context, styleNotes, dictionary, cancellationToken);
        lock (_gate)
        {
            _priming = priming;
        }

        return priming;
    }

    /// <summary>Has the loaded model wait for the speech model until disposed (4.1 · 68), on a PC
    /// without the cores for both: the speech model's <paramref name="speechThreads"/> and the
    /// model's together need more than it has. Null when the PC has them or no model is loaded.</summary>
    internal IDisposable? SpeechFirst(int speechThreads)
    {
        if (speechThreads + _threads <= Environment.ProcessorCount)
        {
            return null;
        }

        Counted? loaded;
        lock (_gate)
        {
            loaded = _model;
        }

        loaded?.SpeechFirst(true);
        return loaded is null ? null : new SpeechStep(loaded);
    }

    private sealed class SpeechStep(ISmartCleanupModel model) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                model.SpeechFirst(false);
            }
        }
    }

    /// <summary>A rewrite's or an Email request's prime. They take turns in one slot, so a request
    /// waits for every one in flight (4.1 · 40).</summary>
    private Task TrackRulesPrime(Task priming)
    {
        lock (_gate)
        {
            _rulesPriming = _rulesPriming.IsCompleted ? priming : Task.WhenAll(_rulesPriming, priming);
        }

        return priming;
    }

    /// <summary>
    /// Waits for the prime in flight, if any (ticket 55): a Dictation's, or with <paramref name="rules"/>
    /// a rewrite's or an email's. The server answers each request in a slot of
    /// its own: a cleanup sent while the prime is still reading lands in the other slot and reads the
    /// whole prompt cold, which costs far more than finishing the read. The wait comes before the
    /// call's own timeout, since reading the app's notes is not the model being slow. False when the
    /// prime was still reading after the wait; a later call doesn't wait for that prime again.
    /// </summary>
    private async Task<bool> WaitForPrimeAsync(CancellationToken cancellationToken, bool rules = false)
    {
        Task priming;
        lock (_gate)
        {
            priming = rules ? _rulesPriming : _priming;
            if (!priming.IsCompleted && priming == _gaveUpOn)
            {
                return false;
            }
        }

        try
        {
            await priming.WaitAsync(MaxPrimeWait, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            SimpleFileLogger.LogInfo("Smart cleanup: the model was still reading its rules; going ahead without waiting longer.");
            lock (_gate)
            {
                _gaveUpOn = priming;
            }

            return false;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The prime itself was cancelled: nothing left to wait for.
        }

        return true;
    }

    /// <summary>The prime a wait gave up on.</summary>
    private Task? _gaveUpOn;

    /// <summary>
    /// Whether a Dictation can use the model now, after waiting for its prime (4.1 · 41). Not while the
    /// prime reads rules that were never saved: that read takes 30–40 s on a laptop, and a call sent
    /// beside it reads them cold in the other slot and times out. The Dictation then gets the
    /// rule-cleaned text at once, and the read carries on for the next one.
    /// </summary>
    private async Task<bool> PrimeReadyAsync(ISmartCleanupModel model, CancellationToken cancellationToken)
    {
        Task priming;
        lock (_gate)
        {
            priming = _priming;
        }

        if (!priming.IsCompleted && !model.HasSavedRules(KeptRules.Cleanup))
        {
            SimpleFileLogger.LogInfo("Smart cleanup: the model is reading its rules for the first time; this Dictation goes ahead without it.");
            return false;
        }

        return await WaitForPrimeAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task PrimeCoreAsync(
        PromptContext context, string styleNotes, IReadOnlyList<DictionaryEntry> dictionary, CancellationToken cancellationToken)
    {
        try
        {
            if (!IsAvailable || ModelNow() is not { } model)
            {
                return;
            }

            // The same rules, examples and app notes a Dictation will send, with a one-word transcript
            // and room for a single token: the server keeps the processed prefix for the next call.
            ModelRequest request = SmartCleanupPrompt.Request(context, styleNotes, dictionary, "hello", maxTokens: 1) with
            {
                Rules = KeptRules.Cleanup,
                Keep = true,
            };
            await model.CompleteAsync(request, cancellationToken).ConfigureAwait(false);

            // The mending rules never change, so the server keeps them for good once read; a rewrite or
            // an email may have used their slot since, and then their saved copy goes back first.
            if (MendWords && context.CleanupLevel != CleanupLevels.Verbatim)
            {
                await model.CompleteAsync(SmartCleanupMender.Request("hello", []) with { Rules = KeptRules.Mend, Keep = true }, cancellationToken).ConfigureAwait(false);
            }

            ResetIdleTimer();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            SimpleFileLogger.LogError("SmartCleanupPrime", ex);
        }
    }
}
