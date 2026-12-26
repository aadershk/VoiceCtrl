namespace VoiceCtrl.Core.Audio;

/// <summary>
/// Cuts a long clip into pieces a recogniser with a length limit can take whole. Whisper decodes at
/// most 30 s and silently drops the rest (ticket 09), so each piece ends at the quietest moment
/// near the limit: a breath between words, not the middle of one. Cutting at a pause means no
/// overlap is needed and no words are heard twice.
/// </summary>
public static class SpeechSplitter
{
    private const int SampleRate = 16000;
    private const int FrameSamples = SampleRate / 50; // 20 ms

    /// <summary>Under Whisper's 30 s, with room for the padding sherpa-onnx adds.</summary>
    public const int WhisperMaxSamples = 28 * SampleRate;

    /// <summary>How far back from the limit a cut may go to find a pause: pieces are 20 to 28 s.</summary>
    private const int SearchSamples = 8 * SampleRate;

    /// <summary>The clip in order, as pieces no longer than <paramref name="maxSamples"/>; a clip
    /// that already fits comes back as itself.</summary>
    public static IReadOnlyList<float[]> Split(float[] samples, int maxSamples = WhisperMaxSamples)
    {
        if (samples.Length <= maxSamples)
        {
            return [samples];
        }

        int searchSamples = Math.Min(SearchSamples, maxSamples / 2);
        var pieces = new List<float[]>();
        int start = 0;
        while (samples.Length - start > maxSamples)
        {
            int cut = QuietestFrameStart(samples, start + maxSamples - searchSamples, start + maxSamples);
            pieces.Add(samples[start..cut]);
            start = cut;
        }

        pieces.Add(samples[start..]);
        return pieces;
    }

    /// <summary>The start of the quietest 20 ms frame in [from, to); a later frame wins a tie, so
    /// a silent stretch is cut as late as it can be and the pieces stay few.</summary>
    private static int QuietestFrameStart(float[] samples, int from, int to)
    {
        int best = from;
        double bestEnergy = double.MaxValue;
        for (int frame = from; frame + FrameSamples <= to; frame += FrameSamples)
        {
            double sum = 0;
            for (int i = frame; i < frame + FrameSamples; i++)
            {
                sum += samples[i] * samples[i];
            }

            if (sum <= bestEnergy)
            {
                bestEnergy = sum;
                best = frame;
            }
        }

        return best;
    }
}
