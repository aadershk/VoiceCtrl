using System.Runtime.InteropServices;
using NAudio.Wave;
using VoiceCtrl.Core.Audio;

namespace VoiceCtrl.Core.Tests.Audio;

/// <summary>4.1 · 61: a last word still sounding at the release keeps the microphone open; one that
/// had ended does not.</summary>
public class SpeechTailTests
{
    private static readonly WaveFormat Float48kStereo = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);

    private const double Room = 0.0002;     // a quiet room's background
    private const double Voice = 0.05;      // speech
    private const double WordEnd = 0.002;   // the quiet end of a word: under the silence trim's 0.004

    [Fact]
    public void ReleasedWhileTheLastWordStillSounds_HasNotEnded_UntilItIsQuietFor100ms()
    {
        var tail = new SpeechTail(Float48kStereo);
        Feed(tail, Room, ms: 300);
        Feed(tail, Voice, ms: 1500);
        Feed(tail, WordEnd, ms: 80);
        Assert.False(tail.Ended);

        Feed(tail, Room, ms: 90);
        Assert.False(tail.Ended);
        Feed(tail, Room, ms: 10);
        Assert.True(tail.Ended);
    }

    [Fact]
    public void ReleasedAfterTheLastWordEnded_HasEnded_SoNobodyWaits()
    {
        var tail = new SpeechTail(Float48kStereo);
        Feed(tail, Room, ms: 300);
        Feed(tail, Voice, ms: 1500);
        Feed(tail, Room, ms: 120);

        Assert.True(tail.Ended);
    }

    [Fact]
    public void AMicThatRecordsDigitalSilence_JudgesQuietByAFixedFloor()
    {
        var tail = new SpeechTail(Float48kStereo);
        Feed(tail, 0, ms: 300);
        Feed(tail, Voice, ms: 1000);
        Assert.False(tail.Ended);

        Feed(tail, 0.0003, ms: 100);
        Assert.True(tail.Ended);
    }

    [Fact]
    public void SixteenBitBuffersInOddSizes_AreReadTheSameWay()
    {
        var pcm = new WaveFormat(44100, 16, 1);
        var tail = new SpeechTail(pcm);
        Feed(tail, Room, ms: 300, chunkBytes: 333, format: pcm);
        Feed(tail, Voice, ms: 1000, chunkBytes: 333, format: pcm);
        Assert.False(tail.Ended);

        Feed(tail, Room, ms: 110, chunkBytes: 333, format: pcm);
        Assert.True(tail.Ended);
    }

    [Fact]
    public void LessThan100msRecorded_IsNotWaitedOn() => Assert.True(new SpeechTail(Float48kStereo).Ended);

    /// <summary>A steady tone of the given RMS for <paramref name="ms"/>, in buffers of <paramref name="chunkBytes"/>.</summary>
    private static void Feed(SpeechTail tail, double rms, int ms, int chunkBytes = 3840, WaveFormat? format = null)
    {
        format ??= Float48kStereo;
        int samples = format.SampleRate * ms / 1000 * format.Channels;
        double amplitude = rms * Math.Sqrt(2);
        double Sample(int i) => amplitude * Math.Sin(i / format.Channels * 2 * Math.PI * 440 / format.SampleRate);
        byte[] bytes = format.Encoding == WaveFormatEncoding.IeeeFloat
            ? MemoryMarshal.AsBytes(Enumerable.Range(0, samples).Select(i => (float)Sample(i)).ToArray().AsSpan()).ToArray()
            : MemoryMarshal.AsBytes(Enumerable.Range(0, samples).Select(i => (short)(32767 * Sample(i))).ToArray().AsSpan()).ToArray();
        for (int at = 0; at < bytes.Length; at += chunkBytes)
        {
            tail.Feed(bytes.AsSpan(at, Math.Min(chunkBytes, bytes.Length - at)));
        }
    }
}
