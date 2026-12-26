using NAudio.Wave;

namespace VoiceCtrl.Core.Audio;

/// <summary>
/// Turns the microphone's own buffers into 16 kHz mono samples as they arrive (4.1 · 16), so the
/// speech model can hear a Dictation while it is still being spoken. The finished clip is still
/// resampled whole after the release (<see cref="WasapiAudioRecorder"/>); this is the live copy.
/// It keeps its place to the fraction of a sample from one buffer to the next, so the irregular
/// buffers WASAPI delivers neither drift nor leave seams. (NAudio's WDL resampler, driven by its
/// input, came out up to 7% long on small buffers.)
/// </summary>
internal sealed class SpeechRateConverter
{
    private const int TargetRate = 16000;

    /// <summary>The low-pass's edge, under the 8 kHz a 16 kHz signal can hold; speech recognisers
    /// hear little above it.</summary>
    private const double CutoffHz = 7200;

    private const int Taps = 63;

    private readonly int _channels;
    private readonly int _bytesPerSample;
    private readonly bool _isFloat;

    /// <summary>Source samples per output sample.</summary>
    private readonly double _step;

    // A low-pass before taking every third (or so) sample, so nothing above 8 kHz folds back into
    // the speech; null when the source is not faster than 16 kHz.
    private readonly float[]? _lowPass;
    private readonly float[] _recent = new float[Taps];
    private int _recentAt;

    private long _filteredCount;
    private float _lastFiltered;
    private double _nextPosition;

    // A buffer can end partway through a frame; its bytes wait for the next buffer.
    private readonly byte[] _partialFrame;
    private int _partialBytes;

    public SpeechRateConverter(WaveFormat source)
    {
        _channels = source.Channels;
        _bytesPerSample = source.BitsPerSample / 8;
        _isFloat = IsFloatEncoded(source);
        _partialFrame = new byte[_channels * _bytesPerSample];
        _step = (double)source.SampleRate / TargetRate;
        _lowPass = source.SampleRate > TargetRate ? LowPass(CutoffHz / source.SampleRate) : null;
    }

    /// <summary>The 16 kHz mono samples these bytes make, after what came before them.</summary>
    public float[] Convert(ReadOnlySpan<byte> bytes)
    {
        float[] mono = ToMono(bytes);
        if (_step == 1)
        {
            return mono;
        }

        var output = new List<float>((int)(mono.Length / _step) + 2);
        foreach (float sample in mono)
        {
            float filtered = Filter(sample);
            long index = _filteredCount++;

            // Every output position that falls between the previous filtered sample and this one.
            while (_nextPosition <= index)
            {
                double fraction = _nextPosition - (index - 1);
                output.Add((float)(_lastFiltered + (filtered - _lastFiltered) * fraction));
                _nextPosition += _step;
            }

            _lastFiltered = filtered;
        }

        return [.. output];
    }

    private float Filter(float sample)
    {
        if (_lowPass is null)
        {
            return sample;
        }

        _recent[_recentAt] = sample;
        _recentAt = (_recentAt + 1) % Taps;

        float sum = 0;
        int at = _recentAt;
        for (int tap = 0; tap < Taps; tap++)
        {
            sum += _lowPass[tap] * _recent[at];
            at = at + 1 == Taps ? 0 : at + 1;
        }

        return sum;
    }

    /// <summary>A Hann-windowed sinc low-pass at <paramref name="cutoff"/> (a share of the source
    /// rate), scaled to pass speech at its own level.</summary>
    private static float[] LowPass(double cutoff)
    {
        double[] taps = new double[Taps];
        int middle = Taps / 2;
        for (int i = 0; i < Taps; i++)
        {
            double x = i - middle;
            double sinc = x == 0 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
            double window = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (Taps - 1));
            taps[i] = sinc * window;
        }

        double total = taps.Sum();
        return taps.Select(tap => (float)(tap / total)).ToArray();
    }

    /// <summary>Whole frames of these bytes (plus any left from the last buffer), each the average
    /// of its channels.</summary>
    private float[] ToMono(ReadOnlySpan<byte> bytes)
    {
        int frameBytes = _partialFrame.Length;
        int frames = (_partialBytes + bytes.Length) / frameBytes;
        float[] mono = new float[frames];

        int consumed = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            ReadOnlySpan<byte> frameData;
            if (frame == 0 && _partialBytes > 0)
            {
                int needed = frameBytes - _partialBytes;
                bytes[..needed].CopyTo(_partialFrame.AsSpan(_partialBytes));
                frameData = _partialFrame;
                consumed = needed;
                _partialBytes = 0;
            }
            else
            {
                frameData = bytes.Slice(consumed, frameBytes);
                consumed += frameBytes;
            }

            float sum = 0;
            for (int channel = 0; channel < _channels; channel++)
            {
                sum += SampleAt(frameData.Slice(channel * _bytesPerSample, _bytesPerSample));
            }

            mono[frame] = sum / _channels;
        }

        ReadOnlySpan<byte> rest = bytes[consumed..];
        rest.CopyTo(_partialFrame.AsSpan(_partialBytes));
        _partialBytes += rest.Length;
        return mono;
    }

    private float SampleAt(ReadOnlySpan<byte> sample) => (_isFloat, _bytesPerSample) switch
    {
        (true, 4) => BitConverter.ToSingle(sample),
        (true, 8) => (float)BitConverter.ToDouble(sample),
        (false, 2) => BitConverter.ToInt16(sample) / 32768f,
        (false, 3) => ((sample[2] << 24) | (sample[1] << 16) | (sample[0] << 8)) / 2147483648f,
        (false, 4) => BitConverter.ToInt32(sample) / 2147483648f,
        (false, 1) => (sample[0] - 128) / 128f,
        _ => 0f,
    };

    /// <summary>
    /// WASAPI shared mode usually reports its mix format as WAVE_FORMAT_EXTENSIBLE, whose own
    /// Encoding is just "Extensible" and says nothing about the samples. The real encoding is in
    /// the sub-format GUID, which is what ToStandardWaveFormat resolves. It throws for sub-formats
    /// it does not recognise; those are read as PCM.
    /// </summary>
    internal static bool IsFloatEncoded(WaveFormat format)
    {
        if (format.Encoding == WaveFormatEncoding.IeeeFloat)
        {
            return true;
        }

        if (format is WaveFormatExtensible extensible)
        {
            try
            {
                return extensible.ToStandardWaveFormat().Encoding == WaveFormatEncoding.IeeeFloat;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        return false;
    }
}
