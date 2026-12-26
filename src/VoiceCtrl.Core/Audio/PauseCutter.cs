namespace VoiceCtrl.Core.Audio;

/// <summary>When a Dictation may be cut into pieces (4.1 · 16). Every cut costs the recogniser the
/// words either side of it, so pieces are long; the last piece is the one left for the release,
/// so they are not too long either.</summary>
/// <param name="MinPiece">No piece is shorter than this.</param>
/// <param name="LongPause">A pause this long ends a piece once it is <paramref name="MinPiece"/> long:
/// most often the end of a sentence.</param>
/// <param name="ShortPauseAfter">From this length on, a shorter pause ends the piece too.</param>
/// <param name="ShortPause">The pause that will do once the piece is <paramref name="ShortPauseAfter"/> long: a breath.</param>
/// <param name="MaxPiece">No piece is longer: talk with no pause in it is cut at its quietest
/// moment. Under Whisper's 30 s, so the All languages pack hears each piece whole.</param>
public sealed record CutRules(TimeSpan MinPiece, TimeSpan LongPause, TimeSpan ShortPauseAfter, TimeSpan ShortPause, TimeSpan MaxPiece)
{
    /// <summary>What the app uses. Pieces of 20 to 26 s: on 40 spoken clips and ten one-minute
    /// Dictations, 10 s pieces cost 0.3 to 0.6 points of word error against decoding whole, while 20 s
    /// pieces matched whole clips and beat a minute decoded whole (8.7% against 9.3%; ticket 16's
    /// bench). The 26 s cap keeps the last piece under 4 s to decode on a 4-core laptop.</summary>
    public static readonly CutRules Standard = new(
        TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(0.6), TimeSpan.FromSeconds(23), TimeSpan.FromSeconds(0.35), TimeSpan.FromSeconds(26));

    /// <summary>The rules in force: <see cref="Standard"/>, unless a bench is comparing others.</summary>
    public static CutRules Current { get; set; } = Standard;
}

/// <summary>Where a piece ends in the whole recording, and whether anyone spoke in it.</summary>
public readonly record struct PieceEnd(int Position, bool HasSpeech);

/// <summary>One piece of a finished clip.</summary>
/// <param name="HasSpeech">False for a piece of silence, such as the pause after the last word: the
/// speech model invents words ("Mm-hmm.") for those, so they are not decoded.</param>
public sealed record CutPiece(float[] Samples, bool HasSpeech);

/// <summary>
/// Finds where a Dictation can be cut while it is still being spoken (4.1 · 16), so each piece is
/// transcribed while the person goes on talking and only the last one waits for the release. A
/// cut falls in the middle of a pause, so no word is split and no overlap is needed (Handy's
/// chunker cuts the same way, research 41-33). Fed 16 kHz mono samples as they arrive; the same
/// samples give the same cuts however they are chunked, so <see cref="Split"/> cuts a finished
/// clip exactly as the live recording was cut.
/// </summary>
public sealed class PauseCutter
{
    private const int SampleRate = 16000;
    private const int FrameSamples = SampleRate / 50; // 20 ms

    // A histogram of frame loudness in 1 dB steps from -120 dB, so the room's floor and the
    // speech's level are read off the whole recording so far at the cost of one pass over 120 bins.
    private const int Bins = 120;
    private const double BinsPerDecade = 20;
    private const double LowestLog = -6;

    /// <summary>A frame this quiet is silence whatever the room (about -48 dBFS), as in <see cref="SpeechConditioner"/>.</summary>
    private const float AbsoluteQuiet = 0.004f;

    /// <summary>A piece with less speech than this (200 ms) is silence, or a key's click.</summary>
    private const int MinSpeechFrames = 10;

    /// <summary>Where a cut with no pause looks for the quietest moment: the last 6 s before the longest piece.</summary>
    private static readonly TimeSpan ForcedSearch = TimeSpan.FromSeconds(6);

    private readonly int _minFrames;
    private readonly int _longPauseFrames;
    private readonly int _shortPauseAfterFrames;
    private readonly int _shortPauseFrames;
    private readonly int _maxFrames;
    private readonly int _forcedSearchFrames;

    private readonly int[] _histogram = new int[Bins];
    private int _frames;

    // The frame being filled.
    private double _frameEnergy;
    private int _frameFill;

    // Loudness of every frame since the current piece began (for a cut with no pause), and whether
    // each was louder than a pause (for whether the piece holds speech).
    private readonly List<float> _pieceLoudness = [];
    private readonly List<bool> _pieceSpoken = [];
    private int _pieceStartFrame;
    private int _silentRun;

    public PauseCutter(CutRules rules)
    {
        _minFrames = FramesIn(rules.MinPiece);
        _longPauseFrames = FramesIn(rules.LongPause);
        _shortPauseAfterFrames = FramesIn(rules.ShortPauseAfter);
        _shortPauseFrames = FramesIn(rules.ShortPause);
        _maxFrames = FramesIn(rules.MaxPiece);
        _forcedSearchFrames = Math.Min(FramesIn(ForcedSearch), _maxFrames / 2);
    }

    /// <summary>True when the piece since the last cut holds speech: at the release, whether the
    /// last piece is worth decoding.</summary>
    public bool TailHasSpeech => _pieceSpoken.Count(spoken => spoken) >= MinSpeechFrames;

    /// <summary>Takes the next samples and returns where pieces end among them, as positions in
    /// the whole recording, in order. Usually none.</summary>
    public IReadOnlyList<PieceEnd> Add(ReadOnlySpan<float> samples)
    {
        List<PieceEnd>? cuts = null;
        foreach (float sample in samples)
        {
            _frameEnergy += sample * sample;
            if (++_frameFill < FrameSamples)
            {
                continue;
            }

            float loudness = (float)Math.Sqrt(_frameEnergy / FrameSamples);
            _frameEnergy = 0;
            _frameFill = 0;
            if (TakeFrame(loudness) is { } cut)
            {
                (cuts ??= []).Add(cut);
            }
        }

        return cuts ?? (IReadOnlyList<PieceEnd>)[];
    }

    /// <summary>A finished clip in pieces, cut where a live recording of it would have been. A clip
    /// with no cut comes back as itself.</summary>
    public static IReadOnlyList<CutPiece> Split(float[] samples, CutRules rules)
    {
        var cutter = new PauseCutter(rules);
        IReadOnlyList<PieceEnd> cuts = cutter.Add(samples);
        if (cuts.Count == 0)
        {
            return [new CutPiece(samples, cutter.TailHasSpeech)];
        }

        var pieces = new List<CutPiece>(cuts.Count + 1);
        int start = 0;
        foreach (PieceEnd cut in cuts)
        {
            pieces.Add(new CutPiece(samples[start..cut.Position], cut.HasSpeech));
            start = cut.Position;
        }

        pieces.Add(new CutPiece(samples[start..], cutter.TailHasSpeech));
        return pieces;
    }

    /// <summary>Judges one 20 ms frame; returns the piece it ends when it decides a cut.</summary>
    private PieceEnd? TakeFrame(float loudness)
    {
        int frame = _frames++;
        _histogram[BinOf(loudness)]++;
        bool pause = loudness <= PauseThreshold();
        _pieceLoudness.Add(loudness);
        _pieceSpoken.Add(!pause);

        _silentRun = pause ? _silentRun + 1 : 0;

        // The cut goes in the middle of the pause heard so far; the rest of it starts the next piece.
        int pauseMiddle = frame + 1 - _silentRun + _silentRun / 2;
        int lengthAtCut = pauseMiddle - _pieceStartFrame;
        bool longPause = _silentRun >= _longPauseFrames && lengthAtCut >= _minFrames;
        bool breath = _silentRun >= _shortPauseFrames && lengthAtCut >= _shortPauseAfterFrames;
        if (longPause || breath)
        {
            return CutAt(pauseMiddle);
        }

        if (frame + 1 - _pieceStartFrame >= _maxFrames)
        {
            return CutAt(QuietestRecentFrame());
        }

        return null;
    }

    private PieceEnd CutAt(int frame)
    {
        int length = frame - _pieceStartFrame;
        bool hasSpeech = _pieceSpoken.Take(length).Count(spoken => spoken) >= MinSpeechFrames;
        _pieceLoudness.RemoveRange(0, length);
        _pieceSpoken.RemoveRange(0, length);
        _pieceStartFrame = frame;
        _silentRun = 0;
        return new PieceEnd(frame * FrameSamples, hasSpeech);
    }

    /// <summary>The quietest frame of the piece's last few seconds; a later one wins a tie, so the
    /// piece is as long as it can be.</summary>
    private int QuietestRecentFrame()
    {
        int from = _pieceLoudness.Count - _forcedSearchFrames;
        int best = from;
        for (int i = from; i < _pieceLoudness.Count; i++)
        {
            if (_pieceLoudness[i] <= _pieceLoudness[best])
            {
                best = i;
            }
        }

        return _pieceStartFrame + best;
    }

    /// <summary>
    /// How quiet a frame must be to count as a pause: clearly above the room's own floor is speech
    /// (four times the quietest tenth, as the silence trim judges it), but never more than a quarter
    /// of the speech's level. That cap matters when nearly every frame so far is talk: the "floor"
    /// is then talk too, and without it every frame would be a pause.
    /// </summary>
    private float PauseThreshold()
    {
        float floor = Percentile(0.10);
        float speech = Percentile(0.95);
        return Math.Min(Math.Max(floor * 4, AbsoluteQuiet), speech / 4);
    }

    private float Percentile(double share)
    {
        int wanted = Math.Max(1, (int)Math.Ceiling(_frames * share));
        int seen = 0;
        for (int bin = 0; bin < Bins; bin++)
        {
            seen += _histogram[bin];
            if (seen >= wanted)
            {
                return (float)Math.Pow(10, LowestLog + (bin + 1) / BinsPerDecade);
            }
        }

        return 1;
    }

    private static int BinOf(float loudness) => loudness <= 0
        ? 0
        : Math.Clamp((int)((Math.Log10(loudness) - LowestLog) * BinsPerDecade), 0, Bins - 1);

    private static int FramesIn(TimeSpan length) => (int)Math.Round(length.TotalSeconds * SampleRate / FrameSamples);
}
