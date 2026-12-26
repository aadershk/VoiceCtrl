using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using VoiceCtrl.Core.Interop;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Transcription;

/// <summary>Where one answer's time went, as the server counts it.</summary>
/// <param name="CachedTokens">Prompt tokens the server already held from an earlier request.</param>
/// <param name="PromptTokens">Prompt tokens it had to read for this one.</param>
internal sealed record ModelTimings(int CachedTokens, int PromptTokens, double PromptMs, int WrittenTokens, double WrittenMs);

/// <summary>
/// The local language model, run as <c>llama-server</c> in a child process (research 33 §3). A crash
/// or hang in the model cannot take dictation down, since the engine then pastes the rule-cleaned
/// text; killing the process is the unload. It listens only on loopback, on a port the system picks,
/// and a job object ends it with VoiceCtrl.
/// </summary>
internal sealed partial class LlamaServerModel : ISmartCleanupModel
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    /// <summary>A prime is saved whenever it read this much afresh: the first time, after the user's
    /// notes changed the rules, and after a switch to another kind of app, whose notes (about 400
    /// tokens) took 7–8.5 s to read again after every start on the Better model when only the first
    /// app's rules were kept (4.1 · 41). The saved rules then follow the app last dictated into.</summary>
    private const int ColdCacheTokens = 64;
    private const int SlotCount = 2;

    /// <summary>How many kinds of app keep their cleanup rules on disk, the ones used last: about
    /// 250 MB each on the Better model, so up to 1 GB (owner, 4.1 · 65).</summary>
    internal const int KeptPerAppCopies = 4;

    private readonly string _serverExe;
    private readonly string _modelPath;
    private readonly int _threads;
    private readonly IReadOnlyList<string> _extraArguments;
    private readonly string? _slotFolder;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly HttpClient _http = new();

    /// <summary>The server answers only requests carrying this key, made up for each run. Without it any
    /// program on this PC, or a web page that finds the port, could read or swap the rules and text in
    /// its slots. It goes to the server in its environment, never on the command line.</summary>
    private readonly string _apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    /// <summary>The rules each slot was last given, by file name; null when none. Read and written
    /// under that slot's gate.</summary>
    private readonly string?[] _holding = new string?[SlotCount];

    private readonly SemaphoreSlim[] _slotGates = [new(1, 1), new(1, 1)];

    private Process? _process;
    private ChildProcessJob? _job;
    private Uri? _baseAddress;

    /// <summary>Speech steps running now; while any is, the server is paused.</summary>
    private int _speechSteps;

    /// <summary>Whether the server is paused now. Read and written under <see cref="_pauseGate"/>.</summary>
    private Process? _paused;

    private readonly object _pauseGate = new();

    public void SpeechFirst(bool on)
    {
        Interlocked.Add(ref _speechSteps, on ? 1 : -1);
        Pause(_process);
    }

    /// <summary>On a 4-core laptop the server's start, or a prime landing on the release, took the
    /// cores the speech model needed and tripled its time (4.1 · 68). Below normal priority wasn't
    /// enough: a first read after a start then made speech slower still, so the server is paused
    /// outright for the half second the speech step takes. Requests sent meanwhile wait for it.</summary>
    private void Pause(Process? process)
    {
        lock (_pauseGate)
        {
            bool pause = Volatile.Read(ref _speechSteps) > 0 && process is not null;
            if (pause == (_paused is not null && _paused == process))
            {
                return;
            }

            try
            {
                if (pause)
                {
                    if (!process!.HasExited && NativeMethods.NtSuspendProcess(process.Handle) == 0)
                    {
                        _paused = process;
                    }
                }
                else if (_paused is { } paused)
                {
                    _paused = null;
                    if (!paused.HasExited)
                    {
                        NativeMethods.NtResumeProcess(paused.Handle);
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Stopped or stopping: a killed process needs no resume.
                _paused = null;
            }
        }
    }

    /// <param name="extraArguments">Appended to the server's command line: the speed settings the
    /// bench found best, or a GPU layer count.</param>
    /// <param name="slotFolder">Where primed rules are kept between runs of the server; null keeps
    /// nothing (the benches).</param>
    public LlamaServerModel(
        string serverExe, string modelPath, int threads, IReadOnlyList<string>? extraArguments = null, string? slotFolder = null)
    {
        _serverExe = serverExe;
        _modelPath = modelPath;
        _threads = threads;
        _extraArguments = extraArguments ?? [];
        _slotFolder = slotFolder;
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
    }

    /// <summary>Starts the server if it is not running and waits until it has loaded the model.
    /// Called when the Overlay appears, so the load overlaps with the user speaking.</summary>
    public async Task WarmUpAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string?> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        Uri baseAddress;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
            baseAddress = _baseAddress!;
        }
        finally
        {
            _gate.Release();
        }

        JsonArray messages = [new JsonObject { ["role"] = "system", ["content"] = request.System }];
        foreach ((string user, string assistant) in request.Examples)
        {
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = user });
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = assistant });
        }

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = request.User });

        JsonObject body = new()
        {
            ["messages"] = messages,
            ["temperature"] = 0,
            ["max_tokens"] = request.MaxTokens,

            // The static prompt (rules, hints, examples) is the same for every Dictation into one app,
            // so the server keeps its processed form and only reads the transcript afresh.
            ["cache_prompt"] = true,

            // Qwen3 answers inside <think> unless told not to, which costs seconds for nothing here.
            ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
        };

        if (request.Rules is not { } rules)
        {
            return await SendAsync(baseAddress, request, body, cancellationToken).ConfigureAwait(false);
        }

        // One kept-rules request at a time per slot, from putting its rules back to saving them: the
        // server runs slot actions and requests in the order they come, so a rewrite arriving while a
        // Dictation's prime used the same slot pushed the mending rules out from under it (4.1 · 40).
        string file = FileFor(rules, request);
        body["id_slot"] = rules.Slot;
        await _slotGates[rules.Slot].WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await HoldAsync(baseAddress, rules, file, cancellationToken).ConfigureAwait(false);
            return await SendAsync(baseAddress, request, body, cancellationToken, file).ConfigureAwait(false);
        }
        finally
        {
            _slotGates[rules.Slot].Release();
        }
    }

    private async Task<string?> SendAsync(
        Uri baseAddress, ModelRequest request, JsonObject body, CancellationToken cancellationToken, string? keptFile = null)
    {
        using HttpResponseMessage response = await _http
            .PostAsJsonAsync(new Uri(baseAddress, "v1/chat/completions"), body, cancellationToken)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        JsonNode? json = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken).ConfigureAwait(false);
        ModelTimings? measured = ReportTimings(json?["timings"]);
        if (measured is not null)
        {
            request.Timed?.Invoke(measured);
        }

        if (request is { Keep: true, Rules: { } kept } && keptFile is not null && measured is { PromptTokens: >= ColdCacheTokens } &&
            await SlotActionAsync(baseAddress, kept.Slot, keptFile, "save", cancellationToken).ConfigureAwait(false) && kept.PerApp)
        {
            foreach (string stale in Copies(kept).OrderByDescending(File.GetLastWriteTimeUtc).Skip(KeptPerAppCopies))
            {
                TryDelete(stale);
            }
        }

        return json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
    }

    /// <summary>Raised with the server's own count of each answer's work: tokens read (and how many
    /// of those came from its cache) and tokens written, with the time each took. For the benches.</summary>
    internal static event Action<ModelTimings>? Timed;

    /// <summary>Logs where an answer's time went: reading the prompt or writing the answer. Counts
    /// and times only, never text. Returns the counts, or null when the server sent none.</summary>
    private static ModelTimings? ReportTimings(JsonNode? timings)
    {
        if (timings is null)
        {
            return null;
        }

        try
        {
            ModelTimings measured = new(
                timings["cache_n"]?.GetValue<int>() ?? 0,
                timings["prompt_n"]?.GetValue<int>() ?? 0,
                timings["prompt_ms"]?.GetValue<double>() ?? 0,
                timings["predicted_n"]?.GetValue<int>() ?? 0,
                timings["predicted_ms"]?.GetValue<double>() ?? 0);
            SimpleFileLogger.LogInfo(
                $"Language model: read {measured.PromptTokens} tokens in {measured.PromptMs:0} ms ({measured.CachedTokens} cached), " +
                $"wrote {measured.WrittenTokens} in {measured.WrittenMs:0} ms.");
            Timed?.Invoke(measured);
            return measured;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            // A server version that reports these differently costs only the log line.
            return null;
        }
    }

    /// <summary>Caller holds the gate.</summary>
    private async Task EnsureRunningAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false })
        {
            return;
        }

        StopProcess();

        int port = FreeLoopbackPort();
        ProcessStartInfo start = new(_serverExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_serverExe)!,
        };
        start.Environment["LLAMA_API_KEY"] = _apiKey;

        // Loopback only, no web page, and a context just big enough for the rules plus a long
        // Dictation: a larger context only costs memory. Two slots of 4096 tokens, so the cleanup
        // rules and the word-mending rules each stay read in a slot of their own; with one slot every
        // call would evict the other's rules and read them again (12 s cold on the Better model).
        // Writing is memory-bound, so extra threads add nothing there; reading the prompt is compute-bound
        // and runs on every logical core with flash attention: 57 to 77 tokens/s on the Better model
        // (llama-bench, Ryzen 7 4800HS, ticket 40).
        // Cleanup mostly copies its input back, so n-gram speculation guesses the copied stretches from
        // the prompt and checks them in one batch: the same text, long cleanups about 15% faster on the
        // Better model (4.1 · 11). Shorter n-grams and a Qwen3-0.6B draft model were slower on a CPU.
        // Gemma (Standard) keeps most layers only for a sliding window of recent tokens, so a restored
        // slot lacked the start of its rules and every start re-read them all: 30–39 s on 4 cores. A
        // full-size cache makes the saved rules usable for about 75 MB more; Qwen has no window
        // (4.1 · 41).
        // Memory (4.1 · 66), measured with the same answers and speed. No prompt cache in memory: every
        // rules state it kept is already saved on disk per app and put back from there, and it grew the
        // server to 7 GB over a day of apps. The Better model's weights are read in rather than mapped
        // from the file: the CPU works from its own repacked copy, and the mapped file kept a second,
        // unused 1.7 GB of them in the server (5.6 GB in all, now 3.9). Standard stays mapped: read in,
        // its per-layer tables, mostly left on disk, took 0.7 GB more (2.8 GB, 3.5 read in).
        // Gemma 4's MTP drafter, when its file is next to the model (4.1 · 88): writing ~1.3–1.7× faster
        // on a CPU, and n-gram speculation keeps drafting copied stretches alongside it. It is server-
        // wide, so Clean and Polished get it too.
        string drafter = Path.Combine(Path.GetDirectoryName(_modelPath)!, SmartCleanupPacks.DrafterFile);
        string[] speculation = File.Exists(drafter)
            ? ["--spec-type", "ngram-mod,draft-mtp", "--spec-draft-model", drafter]
            : ["--spec-type", "ngram-mod"];
        foreach (string argument in new[]
                 {
                     "--model", _modelPath, "--host", "127.0.0.1", "--port", port.ToString(), "--threads", _threads.ToString(),
                     "--threads-batch", Math.Max(_threads, Environment.ProcessorCount).ToString(), "--flash-attn", "on",
                     "--ctx-size", "8192", "--parallel", "2", "--no-webui", "--no-warmup", "--swa-full",
                     "--cache-ram", "0",
                 }.Concat(speculation))
        {
            start.ArgumentList.Add(argument);
        }

        if (Path.GetFileName(Path.GetDirectoryName(_modelPath)) == SmartCleanupPacks.Better.Directory)
        {
            start.ArgumentList.Add("--load-mode");
            start.ArgumentList.Add("none");
        }

        foreach (string argument in _extraArguments)
        {
            start.ArgumentList.Add(argument);
        }

        if (_slotFolder is not null)
        {
            Directory.CreateDirectory(_slotFolder);
            start.ArgumentList.Add("--slot-save-path");
            start.ArgumentList.Add(_slotFolder);
        }

        SimpleFileLogger.LogInfo("Starting the Smart cleanup model...");
        _job ??= new ChildProcessJob();
        _process = Process.Start(start) ?? throw new InvalidOperationException("llama-server did not start.");
        _job.Add(_process);
        Pause(_process);
        _baseAddress = new Uri($"http://127.0.0.1:{port}/");

        await WaitUntilReadyAsync(cancellationToken).ConfigureAwait(false);
        SimpleFileLogger.LogInfo("Smart cleanup model ready.");

        // The rules a previous run primed, back in their slots before the next prime asks for them: of
        // the cleanup rules, the app's used last. A rewrite or an email puts its own back when it comes.
        foreach (KeptRules rules in new[] { KeptRules.Cleanup, KeptRules.Mend })
        {
            string? name = rules.PerApp ? NewestCopy(rules) : rules.File;
            bool restored = name is not null && await SlotActionAsync(_baseAddress, rules.Slot, name, "restore", cancellationToken).ConfigureAwait(false);
            _holding[rules.Slot] = restored ? name : null;
        }
    }

    private async Task WaitUntilReadyAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(StartTimeout);

        try
        {
            while (true)
            {
                if (_process!.HasExited)
                {
                    throw new InvalidOperationException($"llama-server stopped with code {_process.ExitCode}.");
                }

                try
                {
                    using HttpResponseMessage health = await _http.GetAsync(new Uri(_baseAddress!, "health"), timeout.Token).ConfigureAwait(false);
                    if (health.StatusCode == HttpStatusCode.OK)
                    {
                        return;
                    }
                }
                catch (HttpRequestException)
                {
                    // Not listening yet.
                }

                await Task.Delay(100, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            StopProcess();
            throw new TimeoutException("llama-server did not become ready in time.");
        }
        catch
        {
            StopProcess();
            throw;
        }
    }

    private static int FreeLoopbackPort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Unloads the model by ending the process. The next call starts it again.</summary>
    public void Unload()
    {
        _gate.Wait();
        try
        {
            StopProcess();
        }
        finally
        {
            _gate.Release();
        }
    }

    private void StopProcess()
    {
        Process? process = _process;
        _process = null;
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
        finally
        {
            process.Dispose();
        }
    }

    public void Dispose()
    {
        StopProcess();
        _job?.Dispose();
        _http.Dispose();
        _gate.Dispose();
    }
}
