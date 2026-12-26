using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Core.Online;

/// <summary>One line of the Settings Model row's list.</summary>
/// <param name="Id">The model id the provider expects.</param>
/// <param name="Name">What the list shows.</param>
/// <param name="Note">"Recommended · ~$1/mo", "~$2/mo", or null for a model VoiceCtrl didn't test.</param>
/// <param name="Tested">VoiceCtrl tested it; false for a newer model read from the provider's list.</param>
public sealed record ModelOption(string Id, string Name, string? Note, bool Tested);

/// <summary>The Model row (4.1 · 83): the model in use and VoiceCtrl's tested ones. The newer ones
/// are read from the provider when the list opens.</summary>
/// <param name="Picked">The model Dictations use now.</param>
/// <param name="Options">The tested models, recommended first, then the picked one if it isn't among them.</param>
public sealed record ModelRow(string Picked, IReadOnlyList<ModelOption> Options);

/// <summary>What the check of a custom model found.</summary>
public enum ModelCheck
{
    /// <summary>It wrote back the words of a spoken clip, sent the way VoiceCtrl sends Dictations.</summary>
    Works,

    /// <summary>It answered without the words, or refused the clip: it can't hear audio.</summary>
    CantHearAudio,

    /// <summary>No answer to judge: a wrong name, no internet, a busy provider or a refused key.</summary>
    CouldNotCheck,
}

/// <summary>
/// The Settings Model row's models (4.1 · 83, owner: VoiceCtrl recognises the latest models and lets
/// people add one of their own): VoiceCtrl's tested ones with a month's cost, the newer ones a
/// provider lists for the key, and the check a custom model passes before it is saved.
/// </summary>
public static partial class OnlineModels
{
    private const int MaxNewer = 5;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Gemini models that can't take a Dictation: speech out, images, live, embeddings.</summary>
    private static readonly string[] GeminiNotForDictation =
        ["tts", "image", "live", "embedding", "native-audio", "computer-use", "robotics", "aqa"];

    /// <summary>The row for <paramref name="provider"/>; null for Other, which has its own Model field.</summary>
    public static ModelRow? RowFor(OnlineProvider provider, string picked)
    {
        IReadOnlyList<TestedModel> tested = OnlinePresets.TestedModels(provider);
        if (tested.Count == 0)
        {
            return null;
        }

        List<ModelOption> options = [.. tested.Select((model, i) =>
            new ModelOption(model.Id, model.Name, i == 0 ? $"Recommended · {model.MonthlyCost}" : model.MonthlyCost, Tested: true))];
        if (options.All(option => option.Id != picked))
        {
            options.Add(new ModelOption(picked, picked, null, Tested: false));
        }

        return new ModelRow(picked, options);
    }

    /// <summary>
    /// The models the provider lists for this key that VoiceCtrl could use and didn't test, newest
    /// first: Gemini models that hear audio and are at least as new as the tested ones, OpenAI's audio
    /// models, NVIDIA's omni models. Empty when the list can't be read; the row then shows the tested
    /// ones only.
    /// </summary>
    public static async Task<IReadOnlyList<ModelOption>> ListNewerAsync(
        OnlineEndpoint endpoint, string key, HttpClient http, CancellationToken cancellationToken = default)
    {
        HashSet<string> tested = [.. OnlinePresets.TestedModels(endpoint.Provider).Select(model => model.Id)];
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(RequestTimeout);
            if (endpoint.Provider == OnlineProvider.Gemini)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{endpoint.BaseUrl}/models?pageSize=1000");
                request.Headers.Add("x-goog-api-key", key);
                return NewerGemini(await ReadJsonAsync(http, request, cts.Token).ConfigureAwait(false), tested);
            }

            if (endpoint.Provider is OnlineProvider.Nvidia or OnlineProvider.OpenAi)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{endpoint.BaseUrl}/models");
                request.Headers.Add("Authorization", "Bearer " + key);
                return NewerCompatible(endpoint.Provider, await ReadJsonAsync(http, request, cts.Token).ConfigureAwait(false), tested);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException
                                   && !cancellationToken.IsCancellationRequested)
        {
            // No list to show: the tested models still are.
        }

        return [];
    }

    /// <summary>Gemini's <c>models.list</c>: generateContent models named flash or pro, no older than
    /// the newest tested one, newest first.</summary>
    internal static IReadOnlyList<ModelOption> NewerGemini(JsonNode? list, IReadOnlySet<string> tested)
    {
        double floor = tested.Select(GeminiVersion).DefaultIfEmpty(0).Max();
        return [.. (list?["models"]?.AsArray() ?? [])
            .Select(model => (
                Id: (model?["name"]?.GetValue<string>() ?? "").Replace("models/", "", StringComparison.Ordinal),
                Name: model?["displayName"]?.GetValue<string>(),
                Methods: model?["supportedGenerationMethods"]?.AsArray().Select(m => m?.GetValue<string>()).ToList() ?? []))
            .Where(model => model.Id.StartsWith("gemini-", StringComparison.Ordinal)
                && model.Methods.Contains("generateContent")
                && (model.Id.Contains("flash", StringComparison.Ordinal) || model.Id.Contains("pro", StringComparison.Ordinal))
                && !GeminiNotForDictation.Any(word => model.Id.Contains(word, StringComparison.Ordinal))
                && !tested.Contains(model.Id)
                && GeminiVersion(model.Id) >= floor)
            .OrderByDescending(model => GeminiVersion(model.Id))
            .ThenBy(model => model.Id, StringComparer.Ordinal)
            .Take(MaxNewer)
            .Select(model => new ModelOption(model.Id, model.Name is { Length: > 0 } name ? name : model.Id, null, Tested: false))];
    }

    /// <summary>An OpenAI-style <c>/models</c> list: OpenAI's chat audio models or NVIDIA's omni models,
    /// without dated snapshots, newest first.</summary>
    internal static IReadOnlyList<ModelOption> NewerCompatible(OnlineProvider provider, JsonNode? list, IReadOnlySet<string> tested)
    {
        Func<string, bool> hears = provider == OnlineProvider.OpenAi
            ? id => id.StartsWith("gpt-audio", StringComparison.Ordinal)
            : id => id.Contains("omni", StringComparison.Ordinal);
        return [.. (list?["data"]?.AsArray() ?? [])
            .Select(model => (Id: model?["id"]?.GetValue<string>() ?? "", Created: model?["created"]?.GetValue<long>() ?? 0))
            .Where(model => hears(model.Id) && !tested.Contains(model.Id) && !DatedSnapshot().IsMatch(model.Id))
            .OrderByDescending(model => model.Created)
            .ThenByDescending(model => model.Id, StringComparer.Ordinal)
            .Take(MaxNewer)
            .Select(model => new ModelOption(model.Id, model.Id, null, Tested: false))];
    }

    /// <summary>
    /// Checks a custom model the way the Other provider's audio is checked: the clip of three spoken
    /// digits goes to it, shaped as VoiceCtrl sends Dictations to this provider, and a model that
    /// hears it writes them back.
    /// </summary>
    public static async Task<ModelCheck> CheckAsync(OnlineEndpoint endpoint, string key, HttpClient http, CancellationToken cancellationToken = default)
    {
        if (endpoint.Provider != OnlineProvider.Gemini)
        {
            AudioInput heard = await OnlineKeyValidator.DetectAudioAsync(http, endpoint, key, cancellationToken).ConfigureAwait(false);
            return heard == endpoint.Audio ? ModelCheck.Works
                : heard == AudioInput.Unknown ? ModelCheck.CouldNotCheck
                : ModelCheck.CantHearAudio;
        }

        try
        {
            var body = new JsonObject
            {
                ["contents"] = new JsonArray(new JsonObject
                {
                    ["role"] = "user",
                    ["parts"] = new JsonArray(
                        new JsonObject { ["text"] = "Write down the words spoken in the attached audio. Reply with the words only." },
                        new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = "audio/wav", ["data"] = Convert.ToBase64String(OnlineKeyValidator.ProbeClip.Value) } }),
                }),
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint.BaseUrl}/models/{endpoint.AudioModel}:generateContent")
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("x-goog-api-key", key);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using HttpResponseMessage response = await http.SendAsync(request, cts.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                return ModelCheck.CantHearAudio;
            }

            if (!response.IsSuccessStatusCode)
            {
                return ModelCheck.CouldNotCheck;
            }

            JsonNode? answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            string text = string.Concat((answer?["candidates"]?[0]?["content"]?["parts"]?.AsArray() ?? [])
                .Select(part => part?["text"]?.GetValue<string>() ?? ""));
            return OnlineKeyValidator.HeardTheDigits(text) ? ModelCheck.Works : ModelCheck.CantHearAudio;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException
                                   && !cancellationToken.IsCancellationRequested)
        {
            return ModelCheck.CouldNotCheck;
        }
    }

    /// <summary>A model id a person may type: letters, digits and <c>. _ - : /</c>, at most 120 long.</summary>
    public static bool IsModelId(string id) => id.Length is > 0 and <= 120 && ModelIdShape().IsMatch(id);

    /// <summary>3.6 for <c>gemini-3.6-flash</c>, 3 for <c>gemini-3-pro</c>; 0 when there's no number.</summary>
    internal static double GeminiVersion(string id) =>
        GeminiVersionNumber().Match(id) is { Success: true } match &&
        double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double version)
            ? version
            : 0;

    private static async Task<JsonNode?> ReadJsonAsync(HttpClient http, HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode
            ? JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))
            : null;
    }

    [GeneratedRegex(@"^gemini-(\d+(?:\.\d+)?)")]
    private static partial Regex GeminiVersionNumber();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}")]
    private static partial Regex DatedSnapshot();

    [GeneratedRegex(@"^[A-Za-z0-9._:/-]+$")]
    private static partial Regex ModelIdShape();
}
