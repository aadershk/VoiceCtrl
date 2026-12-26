using System.Net.Http;
using VoiceCtrl.Core.Online;

namespace VoiceCtrl.Core.Transcription;

/// <summary>The Settings Model row (4.1 · 83): the provider's newer models, and picking one.</summary>
public sealed partial class TranscriptionSettingsService
{
    private static readonly HttpClient SharedHttp = new();
    private readonly HashSet<string> _listedModels = [];

    /// <summary>Where the model list and the custom-model check go; the network by default.</summary>
    internal HttpClient ModelHttp { get; init; } = SharedHttp;

    /// <summary>The newer models the chosen provider lists for its key, read when the list opens.
    /// Empty without a key, for Other, or when the list can't be read.</summary>
    public async Task<IReadOnlyList<ModelOption>> NewerModelsAsync(CancellationToken cancellationToken = default)
    {
        OnlineProvider provider = Chosen;
        string key = _secrets.KeyFor(provider);
        if (key.Length == 0 || OnlinePresets.TestedModels(provider).Count == 0)
        {
            return [];
        }

        IReadOnlyList<ModelOption> newer = await OnlineModels.ListNewerAsync(_access.EndpointFor(provider), key, ModelHttp, cancellationToken)
            .ConfigureAwait(false);
        lock (_gate)
        {
            _listedModels.UnionWith(newer.Select(option => option.Id));
        }

        return newer;
    }

    /// <summary>
    /// Picks the chosen provider's model. A tested model, or one the provider listed, is saved at once
    /// and returns null; any other is checked first and saved only when it hears the clip. Picking the
    /// recommended model clears the pick, so a later release can move it.
    /// </summary>
    public async Task<ModelCheck?> PickModelAsync(string model, CancellationToken cancellationToken = default)
    {
        model = (model ?? "").Trim();
        OnlineProvider provider = Chosen;
        IReadOnlyList<TestedModel> tested = OnlinePresets.TestedModels(provider);
        if (tested.Count == 0 || !OnlineModels.IsModelId(model))
        {
            throw new ArgumentException("Not a model this provider's row can pick.", nameof(model));
        }

        bool known;
        lock (_gate)
        {
            known = tested.Any(t => t.Id == model) || _listedModels.Contains(model);
        }

        ModelCheck? check = null;
        if (!known)
        {
            string key = _secrets.KeyFor(provider);
            OnlineEndpoint endpoint = OnlinePresets.For(provider, _settings.Current.Transcription.Other, model);
            check = key.Length == 0
                ? ModelCheck.CouldNotCheck
                : await OnlineModels.CheckAsync(endpoint, key, ModelHttp, cancellationToken).ConfigureAwait(false);
            if (check != ModelCheck.Works)
            {
                return check;
            }
        }

        string? picked = model == tested[0].Id ? null : model;
        _settings.Update(s => s with { Transcription = s.Transcription.WithModel(provider, picked) });
        return check;
    }
}
