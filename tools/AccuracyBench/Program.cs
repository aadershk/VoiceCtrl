using VoiceCtrl.Tools.AccuracyBench;

const string Usage = """
    AccuracyBench: the voice accuracy test set (ticket 34).

      check                          validate scripts.json (length, terms)
      record                         read the scripts into the microphone; resumable
      run <pipeline> [--dict]        replay the clips; pipeline = parakeet-v2 | parakeet-v3 | whisper-turbo | gemini
      files <pipeline> <folder> <out.json>   every .wav in a folder through an Offline pipeline, texts by file name (4.1 · 61)
      live-files <pipeline> <folder> <out.json>   every 16 kHz .wav fed live at speaking pace, texts and waits by file name
      replay <pipeline>              re-apply the current Dictionary corrector to a saved raw run (no audio)
      screen <pipeline>              Names from screen on a saved raw run: each clip's names on a made-up window, with and without a crowd or a busy inbox,
                                     then screen-texts.txt, words said as they are (4.1 · 21, 64)
      hotwords <pipeline> <score> <raw|tokens> [--corr] [--repeats N]   sherpa hotword biasing (ticket 36c); score 0 = greedy control
      live <pipeline> [--dict] [--join N] [--live N] [--clips N]   long Dictations (N clips joined), whole vs pieces, live-fed waits (ticket 16)
      stream <tcpp-pipeline> [--dict] [--join N] [--clips N]   transcribe.cpp streaming fed at speaking pace: wait and CPU (4.1 · 34)
      online-long <model> [--thinking L] [--variants system,json,no-original,orig-first] [--apps a,b] [--clips N] [--join N] [--tag T]
                                     one-minute Online Dictations as raw Gemini requests; keeps every reply whole (4.1 · 42)
      online-client [--models a,b] [--apps a,b] [--clips N] [--join N] [--pace S] [--tag T] [--log path]
                                     the same through the app's Gemini client: prompt, backup race and all (4.1 · 42)
      score [filter]                 print the tables for every saved run (or those whose file name holds filter)

    Pipelines tcpp-parakeet-v2 | -unified | -v3 | -ultra, tcpp-whisper-turbo run Handy's engine (4.1 · 34);
    parakeet-unified and parakeet-ultra run those models on sherpa-onnx.

    VOICECTRL_BENCH_CUTS=off decodes whole clips (before ticket 16); VOICECTRL_BENCH_THREADS sets the speech model's threads.
    """;

if (args.Length == 0)
{
    Console.WriteLine(Usage);
    return 2;
}

var set = new ScriptSet(ScriptSet.FindRoot());

switch (args[0])
{
    case "check":
        IReadOnlyList<string> problems = set.Validate();
        problems.ToList().ForEach(Console.WriteLine);
        Console.WriteLine($"{set.Scripts.Count} scripts, {set.Scripts.Sum(s => TextScoring.Words(s.Text, false).Length)} words, " +
            $"{set.Scripts.Sum(s => s.Terms.Length)} term occurrences ({set.AllTerms().Count} distinct), {problems.Count} problems.");
        return problems.Count == 0 ? 0 : 1;

    case "record":
        return Recorder.Run(set);

    case "run" when args.Length >= 2:
        return await Runner.RunAsync(set, args[1], withDictionary: args.Contains("--dict"));

    case "files" when args.Length >= 4:
        return await Runner.RunFilesAsync(args[1], args[2], args[3]);

    case "live-files" when args.Length >= 4:
        return await LiveBench.RunFilesAsync(args[1], args[2], args[3]);

    case "replay" when args.Length >= 2:
        return Runner.Replay(set, args[1]);

    case "screen" when args.Length >= 2:
        return ScreenBench.Run(set, args[1]);

    case "hotwords" when args.Length >= 4:
        // hotwords <pipeline> <score> <raw|tokens> [--corr] [--repeats N]
        int repeatsAt = Array.IndexOf(args, "--repeats");
        return HotwordExperiment.Run(set, args[1], double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture), args[3],
            args.Contains("--corr"), repeatsAt > 0 ? int.Parse(args[repeatsAt + 1]) : 1);

    case "live" when args.Length >= 2:
        // live <pipeline> [--dict] [--join N] [--live N]: long Dictations, whole against pieces (ticket 16)
        int joinAt = Array.IndexOf(args, "--join");
        int liveAt = Array.IndexOf(args, "--live");
        int clipsAt = Array.IndexOf(args, "--clips");
        Runner.ApplyBenchCuts();
        if (double.TryParse(Environment.GetEnvironmentVariable("VOICECTRL_BENCH_BUDGET"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double budget))
        {
            VoiceCtrl.Core.Transcription.CleanupTiming.ReleaseBudget = TimeSpan.FromSeconds(budget);
        }

        return await LiveBench.RunAsync(set, args[1], args.Contains("--dict"),
            joinAt > 0 ? int.Parse(args[joinAt + 1]) : 4, liveAt > 0 ? int.Parse(args[liveAt + 1]) : 3,
            clipsAt > 0 ? int.Parse(args[clipsAt + 1]) : int.MaxValue);

    case "stream" when args.Length >= 2:
    {
        int streamJoinAt = Array.IndexOf(args, "--join");
        int streamClipsAt = Array.IndexOf(args, "--clips");
        return await StreamBench.RunAsync(set, args[1], args.Contains("--dict"),
            streamJoinAt > 0 ? int.Parse(args[streamJoinAt + 1]) : 4, streamClipsAt > 0 ? int.Parse(args[streamClipsAt + 1]) : int.MaxValue);
    }

    case "online-long" when args.Length >= 2:
    {
        // online-long <model> [--thinking L] [--apps a,b] [--clips N] [--repeats N] [--tag T] (4.1 · 42)
        string Option(string name, string fallback) => Array.IndexOf(args, name) is > 0 and var at ? args[at + 1] : fallback;
        string thinking = Option("--thinking", "low");
        OnlineLongBench.Variants = Option("--variants", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        return await OnlineLongBench.RunAsync(set, args[1], thinking == "none" ? null : thinking,
            Option("--apps", "notepad,slack,outlook,windowsterminal").Split(','), int.Parse(Option("--clips", "10")),
            int.Parse(Option("--repeats", "1")), Option("--tag", args[1]), int.Parse(Option("--join", "4")));
    }

    case "online-client":
    {
        // online-client [--models a,b] [--apps a,b] [--clips N] [--join N] [--pace S] [--tag T] [--log path] (4.1 · 42)
        string Option(string name, string fallback) => Array.IndexOf(args, name) is > 0 and var at ? args[at + 1] : fallback;
        return await OnlineLongBench.RunClientAsync(set, Option("--models", "").Split(',', StringSplitOptions.RemoveEmptyEntries),
            Option("--apps", "notepad,slack,outlook,windowsterminal").Split(','), int.Parse(Option("--clips", "10")),
            int.Parse(Option("--join", "4")), double.Parse(Option("--pace", "0"), System.Globalization.CultureInfo.InvariantCulture),
            Option("--tag", "app"), Option("--log", Path.Combine(Path.GetTempPath(), "VoiceCtrlBench", "online-client.log")));
    }

    case "score":
        Console.WriteLine(Scorer.Report(set, Runner.LoadRuns(set, args.Length > 1 ? args[1] : null)));
        return 0;

    default:
        Console.WriteLine(Usage);
        return 2;
}
