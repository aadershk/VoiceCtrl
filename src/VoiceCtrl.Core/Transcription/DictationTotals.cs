namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// The counts behind the Dictations screen's stats strip (4.1 · 24): the words said in Dictations
/// and the seconds of recording they took, since <paramref name="SinceUtc"/>. Kept in stats.json
/// beside history.json, apart from the text, so they outlive Keep Dictations' last 50. No words and
/// no app names; Keep Dictations None deletes them and Clear all starts them again.
/// </summary>
public sealed record DictationTotals(long Words, double SpokenSeconds, DateTime SinceUtc)
{
    /// <summary>Words as the strip counts them: runs of characters between spaces or line breaks.</summary>
    public static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}
