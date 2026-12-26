using System.Runtime.ExceptionServices;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Status;

namespace VoiceCtrl.Core.Online;

/// <summary>
/// The live Online setup: which provider is chosen, each provider's key and endpoint, and the order
/// a fallback walks (ticket 60). Everything is read at each use, so a change in Settings or Setup
/// applies to the next Dictation without a restart.
/// </summary>
public sealed class OnlineAccess
{
    private readonly Func<OnlineProvider> _chosen;
    private readonly Func<OnlineProvider, string> _key;
    private readonly Func<OtherProviderSettings> _other;
    private readonly Func<string> _geminiModel;
    private readonly Func<OnlineProvider, string?> _model;
    private readonly Func<bool?> _pricierFallback;
    private readonly object _askGate = new();
    private (OnlineProvider Provider, DateTimeOffset At)? _pricierAsk;

    /// <param name="geminiModel">Gemini's model when none was picked: the advanced settings' override or the default.</param>
    /// <param name="model">The model picked on the Settings Model row, or null (4.1 · 83).</param>
    /// <param name="pricierFallback">The answer to "OpenAI costs more · Use it?", null until
    /// asked. Defaults to yes, for the benches and tests that have no settings.</param>
    public OnlineAccess(
        Func<OnlineProvider> chosen,
        Func<OnlineProvider, string> key,
        Func<OtherProviderSettings>? other = null,
        ApiKeyHealth? health = null,
        Func<string>? geminiModel = null,
        Func<OnlineProvider, string?>? model = null,
        Func<bool?>? pricierFallback = null)
    {
        _chosen = chosen;
        _key = key;
        _other = other ?? (() => new OtherProviderSettings());
        _geminiModel = geminiModel ?? (() => ConfigLoader.DefaultModelId);
        _model = model ?? (_ => null);
        _pricierFallback = pricierFallback ?? (() => true);
        Health = health ?? new ApiKeyHealth(chosen);
    }

    /// <summary>The real thing: the settings store's choice and the secrets store's keys.</summary>
    public static OnlineAccess From(SettingsStore settings, SecretsStore secrets, ApiKeyHealth health, string geminiModel) =>
        new(
            () => settings.Current.Transcription.Provider ?? OnlineProvider.Gemini,
            secrets.KeyFor,
            () => settings.Current.Transcription.Other,
            health,
            () => geminiModel,
            provider => settings.Current.Transcription.ModelFor(provider),
            () => settings.Current.Transcription.PricierFallback);

    /// <summary>OpenAI and Other cost several times what Gemini and NVIDIA do (or an unknown amount),
    /// so a fallback moves to them only once the person said yes (4.1 · 83).</summary>
    public static bool IsPricier(OnlineProvider provider) => provider is OnlineProvider.OpenAi or OnlineProvider.Other;

    /// <summary>One provider and one key, nothing to fall back to: the benches.</summary>
    public static OnlineAccess Single(OnlineProvider provider, string key, OtherProviderSettings? other = null, string? geminiModel = null) =>
        new(() => provider, p => p == provider ? key : string.Empty, () => other ?? new OtherProviderSettings(),
            geminiModel: geminiModel is null ? null : () => geminiModel);

    public ApiKeyHealth Health { get; }

    public OnlineProvider Chosen => _chosen();

    public string KeyFor(OnlineProvider provider) => _key(provider);

    public OnlineEndpoint EndpointFor(OnlineProvider provider) =>
        OnlinePresets.For(provider, _other(), _model(provider) ?? (provider == OnlineProvider.Gemini ? _geminiModel() : null));

    /// <summary>A key is saved, and for Other an address and a model too.</summary>
    public bool IsUsable(OnlineProvider provider) =>
        AppConfig.IsUsableApiKey(_key(provider)) && (provider != OnlineProvider.Other || _other().IsComplete());

    /// <summary>
    /// Who to ask, in order: the chosen provider, then every other provider with a saved key. One
    /// whose key was refused or that is used up goes last, so a working key answers first, but it
    /// is still tried when nothing else is left (the provider may have taken the key back). A
    /// pricier provider is left out until the person said yes to it (4.1 · 83), unless nothing else
    /// has a key.
    /// </summary>
    public IReadOnlyList<OnlineProvider> Chain()
    {
        OnlineProvider chosen = _chosen();
        List<OnlineProvider> usable = [.. OnlinePresets.FallbackOrder
            .Where(p => p != chosen)
            .Prepend(chosen)
            .Where(IsUsable)];
        if (_pricierFallback() != true && usable.Any(p => p == chosen || !IsPricier(p)))
        {
            usable.RemoveAll(p => p != chosen && IsPricier(p));
        }

        return usable.OrderBy(p => Health.IsUnavailableFor(p) ? 1 : 0).ToList();
    }

    /// <summary>The pricier provider with a key that <see cref="Chain"/> leaves out for now, or null.</summary>
    public OnlineProvider? HeldBackPricier()
    {
        IReadOnlyList<OnlineProvider> chain = Chain();
        OnlineProvider chosen = _chosen();
        foreach (OnlineProvider provider in OnlinePresets.FallbackOrder)
        {
            if (provider != chosen && IsPricier(provider) && IsUsable(provider) && !chain.Contains(provider))
            {
                return provider;
            }
        }

        return null;
    }

    /// <summary>
    /// The pricier provider to ask about on the pill once a Dictation that couldn't go Online is
    /// pasted: "OpenAI costs more · Use it?" Taken once, and only
    /// within two minutes of the failure and while the question is still open.
    /// </summary>
    public OnlineProvider? TakePricierAsk()
    {
        lock (_askGate)
        {
            (OnlineProvider Provider, DateTimeOffset At)? ask = _pricierAsk;
            _pricierAsk = null;
            return ask is { } pending && _pricierFallback() is null && Health.Now - pending.At < TimeSpan.FromMinutes(2)
                ? pending.Provider
                : null;
        }
    }

    /// <summary>Some provider can be asked.</summary>
    public bool HasAny => OnlinePresets.FallbackOrder.Any(IsUsable);

    /// <summary>
    /// Runs <paramref name="attempt"/> against each provider of <see cref="Chain"/> until one
    /// answers. A provider that is busy, unreachable or refuses its key passes the job on (the key
    /// refusal is reported to <see cref="Health"/>); any other error, and the last provider's error,
    /// is thrown as it was.
    /// </summary>
    public async Task<T> RunAsync<T>(string job, Func<OnlineProvider, Task<T>> attempt, CancellationToken cancellationToken)
    {
        IReadOnlyList<OnlineProvider> chain = Chain();
        if (chain.Count == 0)
        {
            throw new OnlineServiceException(System.Net.HttpStatusCode.Unauthorized, "No Online provider has an API key.");
        }

        for (int i = 0; ; i++)
        {
            OnlineProvider provider = chain[i];
            try
            {
                T result = await attempt(provider).ConfigureAwait(false);
                Health.ReportAccepted(provider);
                if (i > 0)
                {
                    SimpleFileLogger.LogInfo($"{job}: served by {OnlinePresets.NameOf(provider)} after a fallback");
                }

                return result;
            }
            catch (Exception ex) when (OnlineFailures.IsWorthAnotherTry(ex, cancellationToken))
            {
                if (ex is OnlineServiceException service && OnlineFailures.IsKeyRejection(service))
                {
                    Health.ReportRejected(provider);
                }

                NoteUsedUp(provider, ex);
                bool last = i == chain.Count - 1;
                SimpleFileLogger.LogInfo(
                    $"{job}: {OnlinePresets.NameOf(provider)} failed ({OnlineFailures.Describe(ex)})" +
                    (last ? "" : $", trying {OnlinePresets.NameOf(chain[i + 1])}"));
                if (last)
                {
                    if (_pricierFallback() is null && HeldBackPricier() is { } held)
                    {
                        lock (_askGate)
                        {
                            _pricierAsk = (held, Health.Now);
                        }
                    }

                    ExceptionDispatchInfo.Throw(ex);
                }
            }
        }
    }

    /// <summary>Out of credit or of today's requests: the provider rests, and the status card says why.</summary>
    private void NoteUsedUp(OnlineProvider provider, Exception ex)
    {
        if (ex is not OnlineServiceException service)
        {
            return;
        }

        if (OnlineFailures.IsOutOfCredit(service))
        {
            Health.ReportUsedUp(provider, UsedUpReason.Credit, Health.Now + ApiKeyHealth.CreditRetry);
        }
        else if (ModelAttempts.IsDailyCap(service))
        {
            Health.ReportUsedUp(provider, UsedUpReason.DailyLimit, ModelAttempts.NextPacificMidnight(Health.Now));
        }
    }
}
