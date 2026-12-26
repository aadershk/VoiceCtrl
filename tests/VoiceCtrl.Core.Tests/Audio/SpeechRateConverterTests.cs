using NAudio.Wave;
using VoiceCtrl.Core.Audio;
using Xunit;

namespace VoiceCtrl.Core.Tests.Audio;

public class SpeechRateConverterTests
{
    /// <summary>One second of a 440 Hz tone at 0.5, as the capture device delivers it.</summary>
    private static byte[] Tone(WaveFormat format, double seconds = 1)
    {
        int frames = (int)(format.SampleRate * seconds);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        for (int frame = 0; frame < frames; frame++)
        {
            float value = 0.5f * (float)Math.Sin(2 * Math.PI * 440 * frame / format.SampleRate);
            for (int channel = 0; channel < format.Channels; channel++)
            {
                if (format.Encoding == WaveFormatEncoding.IeeeFloat || format is WaveFormatExtensible)
                {
                    writer.Write(value);
                }
                else
                {
                    writer.Write((short)(value * short.MaxValue));
                }
            }
        }

        return stream.ToArray();
    }

    /// <summary>Feeds the bytes in 10 ms buffers, as WASAPI does.</summary>
    private static float[] Convert(WaveFormat format, byte[] bytes)
    {
        var converter = new SpeechRateConverter(format);
        int bufferBytes = format.AverageBytesPerSecond / 100;
        var output = new List<float>();
        for (int offset = 0; offset < bytes.Length; offset += bufferBytes)
        {
            int count = Math.Min(bufferBytes, bytes.Length - offset);
            output.AddRange(converter.Convert(bytes.AsSpan(offset, count)));
        }

        return [.. output];
    }

    private static double Rms(float[] samples) => Math.Sqrt(samples.Average(sample => (double)sample * sample));

    private static int ZeroCrossings(float[] samples) =>
        samples.Zip(samples.Skip(1)).Count(pair => pair.First < 0 != pair.Second < 0);

    public static TheoryData<WaveFormat> CaptureFormats => new()
    {
        WaveFormat.CreateIeeeFloatWaveFormat(48000, 2),
        new WaveFormatExtensible(48000, 32, 2),
        new WaveFormat(44100, 16, 1),
        WaveFormat.CreateIeeeFloatWaveFormat(16000, 1),
    };

    [Theory]
    [MemberData(nameof(CaptureFormats))]
    public void AnyCaptureFormat_ComesOutAs16kHzMono_WithTheSameSound(WaveFormat format)
    {
        float[] samples = Convert(format, Tone(format));

        Assert.InRange(samples.Length, 15800, 16000);

        // Skip the resampler's start-up; the tone keeps its level and its pitch (880 crossings a second).
        float[] steady = samples[1600..14400];
        Assert.InRange(Rms(steady), 0.33, 0.38);
        Assert.InRange(ZeroCrossings(steady) / (steady.Length / 16000.0), 870, 890);
    }

    [Fact]
    public void ABufferCutMidSample_LosesNothing()
    {
        WaveFormat format = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        byte[] bytes = Tone(format);
        var converter = new SpeechRateConverter(format);

        int total = 0;
        for (int offset = 0; offset < bytes.Length; offset += 1001)
        {
            total += converter.Convert(bytes.AsSpan(offset, Math.Min(1001, bytes.Length - offset))).Length;
        }

        Assert.InRange(total, 15800, 16000);
    }
}
