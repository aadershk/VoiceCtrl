using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.EmailRequests;
using VoiceCtrl.Core.Online;
using VoiceCtrl.Core.Rewrite;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Tools.SmartCleanupBench;

/// <summary>
/// Which Online provider a bench runs against (ticket 60), from the options:
/// <c>--provider gemini|nvidia|openai</c> (Gemini when absent), <c>--model</c> to measure one
/// dictation model alone (no backup), <c>--text-model</c> likewise for text, and
/// <c>--two-step true</c> for "the audio model writes the words down, the text model cleans them".
/// The key comes from the environment (GEMINI_API_KEY, NVIDIA_API_KEY, OPENAI_API_KEY, process or
/// user scope) or VoiceCtrl's own secrets store. Never printed.
/// </summary>
internal sealed record OnlineBench(OnlineEndpoint Endpoint, string Key, bool SingleModel)
{
    /// <summary>The Spoken symbols setting (ticket 32); `--spoken-symbols false` measures a run without its prompt rule.</summary>
    public bool SpokenSymbols { get; init; } = true;

    public static OnlineBench From(IReadOnlyDictionary<string, string> options)
    {
        OnlineProvider provider = options.GetValueOrDefault("provider")?.ToLowerInvariant() switch
        {
            null or "gemini" => OnlineProvider.Gemini,
            "nvidia" => OnlineProvider.Nvidia,
            "openai" => OnlineProvider.OpenAi,
            string other => throw new ArgumentException($"Unknown provider {other}."),
        };

        OnlineEndpoint endpoint = OnlinePresets.For(provider, new OtherProviderSettings());
        bool single = false;
        if (options.TryGetValue("model", out string? model))
        {
            endpoint = endpoint with { AudioModel = model, AudioBackup = null };
            single = true;
        }

        if (options.TryGetValue("text-model", out string? textModel))
        {
            endpoint = endpoint with { TextModel = textModel, TextBackup = null };
        }

        if (options.GetValueOrDefault("two-step") == "true")
        {
            endpoint = endpoint with { TwoStep = true };
        }

        string variable = provider switch
        {
            OnlineProvider.Nvidia => "NVIDIA_API_KEY",
            OnlineProvider.OpenAi => "OPENAI_API_KEY",
            _ => "GEMINI_API_KEY",
        };
        string key = Environment.GetEnvironmentVariable(variable) is { Length: > 0 } fromProcess ? fromProcess
            : Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User) is { Length: > 0 } fromUser ? fromUser
            : SecretsStore.Load(UserDataPaths.Secrets).KeyFor(provider);
        if (!AppConfig.IsUsableApiKey(key))
        {
            throw new InvalidOperationException($"No {endpoint.Name} key: set {variable} or save one in VoiceCtrl's Settings.");
        }

        return new OnlineBench(endpoint, key, single)
        {
            SpokenSymbols = options.GetValueOrDefault("spoken-symbols") != "false",
            RawLog = options.GetValueOrDefault("raw"),
            Replay = options.GetValueOrDefault("replay"),
        };
    }

    /// <summary>`--raw file` (4.1 · 69): each Gemini answer as it came, before the app's own code, appended
    /// to the file; shows whether a model misheard a word or rewrote it.</summary>
    public string? RawLog { get; init; }

    /// <summary>`--replay file`: answers from a `--raw` file, served in order instead of asking Gemini, so the
    /// app's own code can be re-scored with no requests (the cases must run in the same order).</summary>
    public string? Replay { get; init; }

    private ReplayHandler? _replay;

    private HttpMessageHandler? RawHandler() =>
        Replay is not null ? _replay ??= new ReplayHandler(Replay)
        : RawLog is null ? null : new RawAnswerLogger(RawLog);

    private sealed class ReplayHandler(string path) : HttpMessageHandler
    {
        private readonly Queue<string> _answers = new(
            ("\n" + File.ReadAllText(path).Replace("\r\n", "\n")).Split("\n--- ")
                .Select(block => block[(block.IndexOf('\n') + 1)..].TrimEnd('\n'))
                .Where(answer => answer.Length > 0));

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string text = _answers.TryDequeue(out string? answer) ? answer : "";
            string json = System.Text.Json.JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text } } } } } });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class RawAnswerLogger(string path) : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken);
            string body = await response.Content.ReadAsStringAsync(cancellationToken);
            string? answer = response.IsSuccessStatusCode && request.Method == HttpMethod.Post
                ? System.Text.Json.JsonSerializer.Deserialize<GenerateContentResponse>(body)?.AnswerText()
                : null;
            if (answer is not null)
            {
                File.AppendAllText(path, $"--- {request.RequestUri?.Segments[^1]}\n{answer.Trim()}\n");
            }

            // The body was read for the log; the client reads it again.
            response.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            return response;
        }
    }

    public string Describe =>
        $"Online ({Endpoint.Name}: {(Endpoint.TwoStep ? "two steps, " : "")}dictation {string.Join(" then ", Endpoint.AudioModels)}; " +
        $"text {string.Join(" then ", Endpoint.TextModels)})";

    public AppConfig Config(UserSettings? settings = null) =>
        ConfigLoader.Load(
            Endpoint.Provider == OnlineProvider.Gemini
                ? (settings ?? new UserSettings()) with { Advanced = new AdvancedSection { GeminiModelId = Endpoint.AudioModel } }
                : settings ?? new UserSettings(),
            Endpoint.Provider == OnlineProvider.Gemini ? Key : string.Empty);

    /// <summary>The Dictation client the app would use for this provider.</summary>
    public ITranscriptionClient Transcriber(
        Func<string?> app, Func<string?> title, Func<StyleSettings> styles) =>
        Endpoint.Provider == OnlineProvider.Gemini
            ? new GeminiTranscriptionClient(
                Config(), foregroundProcessNameProvider: app, apiKey: () => Key, cleanupLevel: () => CleanupLevels.Standard,
                foregroundWindowTitleProvider: title, styles: styles, spokenSymbols: () => SpokenSymbols, handler: RawHandler())
            {
                Models = SingleModel ? [Endpoint.AudioModel] : GeminiTranscriptionClient.ModelsFor(Endpoint.AudioModel),
            }
            : new CompatibleTranscriptionClient(
                Config(), () => Endpoint, () => Key, localSpeech: null, cleanupLevel: () => CleanupLevels.Standard,
                styles: styles, foregroundProcessName: app, foregroundWindowTitle: title, spokenSymbols: () => SpokenSymbols);

    /// <summary>The rewrite client the app would use for this provider (it hears the instruction itself).</summary>
    public IRewriteClient Rewriter() =>
        Endpoint.Provider == OnlineProvider.Gemini
            ? new GeminiRewriteClient(Config(), null, () => Key)
            : new CompatibleRewriteClient(() => Endpoint, () => Key, null, null);

    /// <summary>The Email request body writer the app would use for this provider.</summary>
    internal IEmailBodyWriter EmailWriter() =>
        Endpoint.Provider == OnlineProvider.Gemini
            ? new GeminiEmailBodyWriter(Config(), () => Key)
            : new CompatibleEmailBodyWriter(() => Endpoint, () => Key);
}
