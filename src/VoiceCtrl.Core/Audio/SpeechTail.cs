using NAudio.Wave;

namespace VoiceCtrl.Core.Audio;

/// <summary>
/// Whether the last word is still sounding (4.1 · 61). People often let go of the talk key while
/// the quiet end of the last word (an "s", a "t", a fading vowel) is still being said, and cut there
/// the speech model drops the word, which silence added afterwards does not bring back (results in
/// .scratch/v4-ship/accuracy/41-61-results.md). Fed the recording as captured; quiet means near
/// this recording's background (three times its
/// quietest tenth), far below the silence trim's bar, because the end of a word is that quiet.
/// </summary>
public sealed class SpeechTail
{
    /// <summary>The longest the microphone stays open after the release for a word still sounding.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromMilliseconds(400);

    /// <summary>The word is over once this many 10 ms frames in a row are quiet.</summary>
    private const int QuietFramesToEnd = 10;

    /// <summary>About -66 dBFS: the least a frame must have to count as sound, for a microphone
    /// whose background is digital silence.</summary>
    private const double AbsoluteQuiet = 0.0005;

    // Frame loudness in 1 dB steps from -120 dBFS, so the background is read off the whole
    // recording so far (as PauseCutter reads it).
    private const int Bins = 120;
    private readonly int[] _histogram = new int[Bins];

    private readonly bool _isFloat;
    private readonly int _bitsPerSample;
    private readonly byte[] _frame;
    private int _frameFill;
    private int _frames;
    private int _quietRun;

    public SpeechTail(WaveFormat format)
    {
        _isFloat = SpeechRateConverter.IsFloatEncoded(format);
        _bitsPerSample = format.BitsPerSample;
        _frame = new byte[Math.Max(format.BlockAlign, format.AverageBytesPerSecond / 100 / format.BlockAlign * format.BlockAlign)];
    }

    /// <summary>True once the last word has ended, or nothing long enough was recorded to judge.</summary>
    public bool Ended => _frames < QuietFramesToEnd || _quietRun >= QuietFramesToEnd;

    /// <summary>The next captured bytes, in the format given at construction.</summary>
    public void Feed(ReadOnlySpan<byte> buffer)
    {
        while (!buffer.IsEmpty)
        {
            int take = Math.Min(_frame.Length - _frameFill, buffer.Length);
            buffer[..take].CopyTo(_frame.AsSpan(_frameFill));
            _frameFill += take;
            buffer = buffer[take..];
            if (_frameFill == _frame.Length)
            {
                Add(AudioLevelMeter.Rms(_frame, _isFloat, _bitsPerSample));
                _frameFill = 0;
            }
        }
    }

    private void Add(double loudness)
    {
        _frames++;
        if (loudness > 0)
        {
            _histogram[BinOf(loudness)]++;
        }

        _quietRun = loudness <= QuietBar() ? _quietRun + 1 : 0;
    }

    /// <summary>Three times the background (the quietest tenth of the frames), but never more than a
    /// quarter of the speech's level: when nearly every frame so far is talk, the "background" is talk.</summary>
    private double QuietBar() => Math.Min(Math.Max(Percentile(0.10) * 3, AbsoluteQuiet), Percentile(0.95) / 4);

    /// <summary>The loudness below which this share of the frames with any sound at all lies.</summary>
    private double Percentile(double share)
    {
        int total = _histogram.Sum();
        int wanted = Math.Max(1, (int)Math.Ceiling(total * share));
        int seen = 0;
        for (int bin = 0; bin < Bins; bin++)
        {
            seen += _histogram[bin];
            if (seen >= wanted)
            {
                return Math.Pow(10, (bin + 1) / 20.0 - 6);
            }
        }

        return 0;
    }

    private static int BinOf(double loudness) => Math.Clamp((int)((Math.Log10(loudness) + 6) * 20), 0, Bins - 1);
}
