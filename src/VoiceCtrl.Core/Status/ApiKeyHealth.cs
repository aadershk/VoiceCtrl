using VoiceCtrl.Core.Online;

namespace VoiceCtrl.Core.Status;

/// <summary>Why a provider can't answer for a while though its key is fine (4.1 · 83).</summary>
public enum UsedUpReason
{
    /// <summary>The prepaid balance or the spend limit is spent (Google's 402, OpenAI's
    /// <c>credit_balance_exhausted</c>). Tried again after an hour, or at once after a key save.</summary>
    Credit,

    /// <summary>Every model has used today's free requests; tried again at the reset.</summary>
    DailyLimit,
}

/// <summary>A provider is used up until <paramref name="Until"/>.</summary>
public sealed record UsedUp(UsedUpReason Reason, DateTimeOffset Until);

/// <summary>
/// Which Online providers refused their API key on the latest attempt (ticket 60: one key per
/// provider), and which are used up: out of credit or today's requests (4.1 · 83). The Online
/// clients report every answer here; the status card reads the chosen provider's ("NVIDIA key not
/// working", "Gemini credit used up"), Auto Mode uses Offline while it's set, and a fallback skips
/// such a provider. Held in memory only: a restart tries the keys again. Thread-safe, since reports
/// arrive from transcription continuations on the thread pool.
/// </summary>
public sealed class ApiKeyHealth
{
    /// <summary>How long an empty balance is believed: a top-up shows up within the hour.</summary>
    public static readonly TimeSpan CreditRetry = TimeSpan.FromHours(1);

    private readonly object _gate = new();
    private readonly HashSet<OnlineProvider> _rejected = [];
    private readonly Dictionary<OnlineProvider, UsedUp> _usedUp = [];
    private readonly Func<OnlineProvider> _chosen;
    private readonly Func<DateTimeOffset> _now;
    private readonly Timer _expiry;

    /// <param name="chosen">The provider Settings chose, read live; <see cref="IsRejected"/> and the
    /// overloads without a provider are about it. Defaults to Gemini, the one provider before ticket 60.</param>
    /// <param name="now">The clock; the real one by default.</param>
    public ApiKeyHealth(Func<OnlineProvider>? chosen = null, Func<DateTimeOffset>? now = null)
    {
        _chosen = chosen ?? (() => OnlineProvider.Gemini);
        _now = now ?? (() => DateTimeOffset.UtcNow);
        // A used-up provider comes back by itself at its time, so the status card has to hear of it.
        _expiry = new Timer(_ => Changed?.Invoke());
    }

    /// <summary>This tracker's clock, so a used-up time is set and read on the same one.</summary>
    public DateTimeOffset Now => _now();

    /// <summary>The chosen provider is used up, or null.</summary>
    public UsedUp? UsedUp => UsedUpFor(_chosen());

    /// <summary>Why <paramref name="provider"/> can't answer for now, or null when it can.</summary>
    public UsedUp? UsedUpFor(OnlineProvider provider)
    {
        lock (_gate)
        {
            return _usedUp.TryGetValue(provider, out UsedUp? usedUp) && usedUp.Until > _now() ? usedUp : null;
        }
    }

    /// <summary>Refused its key or used up: not worth asking first.</summary>
    public bool IsUnavailableFor(OnlineProvider provider) => IsRejectedFor(provider) || UsedUpFor(provider) is not null;

    public void ReportUsedUp(OnlineProvider provider, UsedUpReason reason, DateTimeOffset until)
    {
        lock (_gate)
        {
            if (_usedUp.TryGetValue(provider, out UsedUp? known) && known == new UsedUp(reason, until))
            {
                return;
            }

            _usedUp[provider] = new UsedUp(reason, until);
            ScheduleExpiry();
        }

        Changed?.Invoke();
    }

    // Called under the gate: one timer, set for the soonest provider to come back.
    private void ScheduleExpiry()
    {
        DateTimeOffset now = _now();
        TimeSpan[] waits = [.. _usedUp.Values.Where(u => u.Until > now).Select(u => u.Until - now)];
        _expiry.Change(waits.Length == 0 ? Timeout.InfiniteTimeSpan : waits.Min() + TimeSpan.FromSeconds(1), Timeout.InfiniteTimeSpan);
    }

    /// <summary>Raised after a provider's state changed, on the reporting thread.</summary>
    public event Action? Changed;

    /// <summary>The chosen provider refused its key.</summary>
    public bool IsRejected => IsRejectedFor(_chosen());

    public bool IsRejectedFor(OnlineProvider provider)
    {
        lock (_gate)
        {
            return _rejected.Contains(provider);
        }
    }

    public void ReportRejected() => ReportRejected(_chosen());

    /// <summary>The chosen provider answered, so its key works. Also the reset for a newly saved key.</summary>
    public void ReportAccepted() => ReportAccepted(_chosen());

    public void ReportRejected(OnlineProvider provider) => Set(provider, true);

    /// <summary>The provider answered: its key works and it isn't used up.</summary>
    public void ReportAccepted(OnlineProvider provider)
    {
        bool cleared;
        lock (_gate)
        {
            cleared = _usedUp.Remove(provider);
        }

        if (cleared)
        {
            Changed?.Invoke();
        }

        Set(provider, false);
    }

    /// <summary>Forgets every refusal and every used-up provider: a key was saved or removed.</summary>
    public void Reset()
    {
        bool changed;
        lock (_gate)
        {
            changed = _rejected.Count > 0 || _usedUp.Count > 0;
            _rejected.Clear();
            _usedUp.Clear();
        }

        if (changed)
        {
            Changed?.Invoke();
        }
    }

    private void Set(OnlineProvider provider, bool rejected)
    {
        lock (_gate)
        {
            bool changed = rejected ? _rejected.Add(provider) : _rejected.Remove(provider);
            if (!changed)
            {
                return;
            }
        }

        Changed?.Invoke();
    }
}
