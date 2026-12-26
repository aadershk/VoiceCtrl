using System.Diagnostics;
using NAudio.Wave;
using VoiceCtrl.Core.Audio;
using VoiceCtrl.Core.Personalization;
using VoiceCtrl.Core.Transcription;

namespace VoiceCtrl.Tools.AccuracyBench;

/// <summary>
/// Long Dictations (ticket 16). The dev clips are joined a few at a time into about a minute of
/// talk each, every clip's own silence trimmed as the app trims it, so the gaps between them are
/// short breaths rather than easy cuts. Each long clip is decoded three ways: whole, as before
/// ticket 16 (timed from the release, the old wait); in pieces after the fact (the same cuts a live
/// recording gets, for the text); and, for the first few, live: fed at the pace of speech and timed
/// from the end of the feed, the wait a person now has.
/// </summary>
public static class LiveBench
{
    private const int Rate = 16000;

    public static async Task<int> RunAsync(ScriptSet set, string pipeline, bool withDictionary, int clipsPerDictation, int liveCount, int maxDictations = int.MaxValue)
    {
        List<LongClip> clips = JoinClips(set, clipsPerDictation, maxDictations);
        if (clips.Count == 0)
        {
            Console.Error.WriteLine("No recorded clips to join.");
            return 2;
        }

        PersonalizationStore personalization = withDictionary ? Runner.BuildBenchDictionary(set) : PersonalizationStore.Empty;
        CutRules cuts = CutRules.Current;
        using ITranscriptionClient client = Runner.CreateClient(pipeline, Runner.BenchConfig(), personalization);
        if (client is not ILiveTranscription live)
        {
            Console.Error.WriteLine(pipeline + " is not an Offline pipeline.");
            return 2;
        }

        Console.WriteLine($"{pipeline}{(withDictionary ? "+dict" : "")}: {clips.Count} long Dictations of {clipsPerDictation} clips; loading...");
        if (Runner.LastSmartCleanup is { } smart)
        {
            // As after Setup: the limits come from this PC's measured speed.
            await smart.CheckSpeedIfNeededAsync();
            Console.WriteLine(smart.CurrentSpeed() is { } speed
                ? $"Smart cleanup speed: reads {speed.ReadTokensPerSecond:0} tokens a second, writes {speed.WriteTokensPerSecond:0.0}"
                : "Smart cleanup speed: not measured");
        }

        await client.PrewarmConnectionAsync();
        await client.TranscribeAsync(clips[0].Wav);

        var rows = new List<Row>();
        foreach (LongClip clip in clips)
        {
            CutRules.Current = Runner.WholeClips;
            (string whole, double wholeWait) = await TimedAsync(() => client.TranscribeAsync(clip.Wav));

            CutRules.Current = cuts;
            (string pieces, _) = await TimedAsync(() => client.TranscribeAsync(clip.Wav));
            IReadOnlyList<CutPiece> split = PauseCutter.Split(clip.Samples, cuts);
            int pieceCount = split.Count;

            // What is left at the release when the live decoding kept up: the last piece with speech.
            CutPiece last = split.LastOrDefault(piece => piece.HasSpeech) ?? split[^1];
            (_, double tailWait) = await TimedAsync(() => client.TranscribeAsync(LongClip.ToWav(last.Samples)));

            double? liveWait = null;
            string? liveText = null;
            if (rows.Count < liveCount)
            {
                (liveText, double wait) = await FeedLiveAsync(live, clip);
                liveWait = wait;
            }

            var row = new Row(clip, pieceCount, whole, pieces, wholeWait, liveWait, tailWait, last.Samples.Length / (double)Rate, liveText);
            rows.Add(row);
            Console.WriteLine($"  {clip.Name}  {clip.Seconds,5:0.0} s  {pieceCount} pieces  WER {row.WholeErrors.Rate,6:P1} -> {row.PieceErrors.Rate,6:P1}" +
                $"  wait {wholeWait,5:0.0} s -> last piece {row.TailSeconds,4:0.0} s in {tailWait,4:0.0} s{(liveWait is { } w ? $", {w,4:0.0} s live" : "")}");
            if (Environment.GetEnvironmentVariable("VOICECTRL_BENCH_SHOW") == "1")
            {
                Console.WriteLine("    whole:  " + whole);
                Console.WriteLine("    pieces: " + pieces);
                if (liveText is not null)
                {
                    Console.WriteLine($"    live ({row.LiveErrors.Rate:P1}): " + liveText.ReplaceLineEndings(" / "));
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine(Report(rows));
        return 0;
    }

    /// <summary>
    /// Every .wav (16 kHz mono) in <paramref name="folder"/> fed live at speaking pace, as the app hears a
    /// Dictation, with the limits this PC gets after Setup. Texts and waits go to <paramref name="outFile"/>
    /// for an outside scorer (Voice Arena's Dictation Bench).
    /// </summary>
    public static async Task<int> RunFilesAsync(string pipeline, string folder, string outFile)
    {
        using ITranscriptionClient client = Runner.CreateClient(pipeline, Runner.BenchConfig(), PersonalizationStore.Empty);
        string[] files = Directory.GetFiles(folder, "*.wav").Order(StringComparer.Ordinal).ToArray();
        if (client is not ILiveTranscription live || files.Length == 0)
        {
            Console.Error.WriteLine($"Need an Offline pipeline and .wav files in {folder}.");
            return 2;
        }

        if (Runner.LastSmartCleanup is { } smart)
        {
            await smart.CheckSpeedIfNeededAsync();
            Console.WriteLine($"Smart cleanup speed: {smart.CurrentSpeed()}");
        }

        await client.PrewarmConnectionAsync();
        await client.TranscribeAsync(File.ReadAllBytes(files[0]));

        var rows = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (string file in files)
        {
            string id = Path.GetFileNameWithoutExtension(file);
            var clip = new LongClip(id, LongClip.Read(file), File.ReadAllBytes(file), string.Empty, []);
            (string text, double wait) = await FeedLiveAsync(live, clip);
            rows[id] = new { text, wait, seconds = clip.Seconds };
            Console.WriteLine($"  {id}  {clip.Seconds,5:0.0} s  wait {wait:0.00} s  {text.ReplaceLineEndings(" / ")}");
            File.WriteAllText(outFile, System.Text.Json.JsonSerializer.Serialize(rows));
        }

        return 0;
    }

    /// <summary>The dev clips in id order, joined <paramref name="clipsPerDictation"/> at a time.</summary>
    internal static List<LongClip> JoinClips(ScriptSet set, int clipsPerDictation, int maxDictations) =>
        set.Scripts.Where(s => File.Exists(set.AudioPath(s))).OrderBy(s => s.Id, StringComparer.Ordinal)
            .Chunk(clipsPerDictation).Where(group => group.Length == clipsPerDictation)
            .Take(maxDictations).Select(group => LongClip.Join(set, group)).ToList();

    /// <summary>Feeds the clip as a recorder would, 10 ms at a time at the pace it was spoken, then
    /// times the release: from the last sample to the finished text.</summary>
    private static async Task<(string Text, double Wait)> FeedLiveAsync(ILiveTranscription engine, LongClip clip)
    {
        using ILiveTranscript transcript = engine.BeginLive()!;
        Process self = Process.GetCurrentProcess();
        TimeSpan cpuBefore = self.TotalProcessorTime;
        var clock = Stopwatch.StartNew();
        int fed = 0;
        while (fed < clip.Samples.Length)
        {
            int due = Math.Min(clip.Samples.Length, (int)(clock.Elapsed.TotalSeconds * Rate));
            while (fed + 160 <= due || (due == clip.Samples.Length && fed < due))
            {
                int count = Math.Min(160, clip.Samples.Length - fed);
                transcript.Feed(clip.Samples[fed..(fed + count)]);
                fed += count;
            }

            await Task.Delay(5);
        }

        double released = clock.Elapsed.TotalSeconds;
        self.Refresh();
        // 4.1 · 34: what decoding while talking costs, comparable with Parakeet Unified's streaming.
        Console.WriteLine($"    CPU while talking: {(self.TotalProcessorTime - cpuBefore).TotalSeconds / released:0.0} cores of {Environment.ProcessorCount}");
        string text = await transcript.TranscribeAsync(clip.Wav, CancellationToken.None) ?? string.Empty;
        return (text, clock.Elapsed.TotalSeconds - released);
    }

    private static async Task<(string Text, double Seconds)> TimedAsync(Func<Task<string?>> transcribe)
    {
        var clock = Stopwatch.StartNew();
        string text = await transcribe() ?? string.Empty;
        return (text, clock.Elapsed.TotalSeconds);
    }

    private static string Report(List<Row> rows)
    {
        WordErrors whole = default, pieces = default;
        int terms = 0, wholeTerms = 0, pieceTerms = 0;
        foreach (Row row in rows)
        {
            whole += row.WholeErrors;
            pieces += row.PieceErrors;
            foreach (string term in row.Clip.Terms)
            {
                terms++;
                wholeTerms += TextScoring.TermFound(term, row.Whole, keepCase: false) ? 1 : 0;
                pieceTerms += TextScoring.TermFound(term, row.Pieces, keepCase: false) ? 1 : 0;
            }
        }

        double[] wholeWaits = rows.Select(r => r.WholeWait).Order().ToArray();
        double[] liveWaits = rows.Where(r => r.LiveWait is not null).Select(r => r.LiveWait!.Value).Order().ToArray();
        double[] tailWaits = rows.Select(r => r.TailWait).Order().ToArray();
        List<Row> fed = rows.Where(r => r.Live is not null).ToList();
        WordErrors fedWhole = fed.Aggregate(default(WordErrors), (sum, r) => sum + r.WholeErrors);
        WordErrors fedLive = fed.Aggregate(default(WordErrors), (sum, r) => sum + r.LiveErrors);
        return $"""
            | | Whole (before) | Pieces (ticket 16) |
            |---|---|---|
            | WER over {rows.Count} long Dictations ({rows.Sum(r => r.Clip.Seconds):0} s) | {whole.Rate:P1} ({whole.Substitutions}/{whole.Deletions}/{whole.Insertions}) | {pieces.Rate:P1} ({pieces.Substitutions}/{pieces.Deletions}/{pieces.Insertions}) |
            | Terms found | {wholeTerms}/{terms} | {pieceTerms}/{terms} |
            | Wait after the release, median (max) | {Median(wholeWaits):0.0} s ({wholeWaits.Max():0.0}) | {(liveWaits.Length == 0 ? "-" : $"{Median(liveWaits):0.0} s ({liveWaits.Max():0.0}), {liveWaits.Length} fed live")} |
            | Last piece alone, median (max) | - | {Median(tailWaits):0.0} s ({tailWaits.Max():0.0}) |
            | WER of the {fed.Count} fed live, as pasted | {(fed.Count == 0 ? "-" : fedWhole.Rate.ToString("P1"))} | {(fed.Count == 0 ? "-" : fedLive.Rate.ToString("P1"))} |
            | Pieces per Dictation | 1 | {rows.Average(r => r.PieceCount):0.0} |
            """;
    }

    private static double Median(double[] sorted) => sorted.Length == 0 ? 0 : sorted[sorted.Length / 2];

    private sealed record Row(LongClip Clip, int PieceCount, string Whole, string Pieces, double WholeWait, double? LiveWait, double TailWait, double TailSeconds, string? Live)
    {
        public WordErrors LiveErrors { get; } = Live is null ? default : TextScoring.Compare(Clip.Reference, Live);

        public WordErrors WholeErrors { get; } = TextScoring.Compare(Clip.Reference, Whole);

        public WordErrors PieceErrors { get; } = TextScoring.Compare(Clip.Reference, Pieces);
    }

    internal sealed record LongClip(string Name, float[] Samples, byte[] Wav, string Reference, string[] Terms)
    {
        public double Seconds => Samples.Length / (double)Rate;

        public static LongClip Join(ScriptSet set, TestScript[] group)
        {
            float[] samples = group.SelectMany(script => SpeechConditioner.Condition(Read(set.AudioPath(script)), SpeechConditioner.AppDefault)).ToArray();
            return new LongClip(
                string.Join("+", group.Select(s => s.Id)), samples, ToWav(samples),
                string.Join(" ", group.Select(s => s.Text)), group.SelectMany(s => s.Terms).ToArray());
        }

        internal static float[] Read(string path)
        {
            using var reader = new WaveFileReader(path);
            ISampleProvider provider = reader.ToSampleProvider();
            var samples = new float[reader.SampleCount];
            int read = provider.Read(samples, 0, samples.Length);
            return samples[..read];
        }

        public static byte[] ToWav(float[] samples)
        {
            using var stream = new MemoryStream();
            using (var writer = new WaveFileWriter(stream, new WaveFormat(Rate, 16, 1)))
            {
                foreach (float sample in samples)
                {
                    writer.WriteSample(sample);
                }
            }

            return stream.ToArray();
        }
    }
}
