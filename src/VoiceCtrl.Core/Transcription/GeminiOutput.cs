using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Splits Gemini's answer into the text to paste and, when it edited the transcript, the Original
/// (what was said, before the edit) that the Dictations screen offers back. One call returns both,
/// so Online keeps its single round trip.
/// </summary>
internal static partial class GeminiOutput
{
    public const string OriginalMarker = "[ORIGINAL_TRANSCRIPT]";

    /// <summary>An Original longer than this many times the text is the model rambling, not a
    /// transcript; the words are not worth keeping and the text is still good.</summary>
    private const int MaxOriginalToTextRatio = 5;

    public static (string Text, string? Original) Split(string answer)
    {
        int at = answer.IndexOf(OriginalMarker, StringComparison.Ordinal);
        if (at < 0)
        {
            return (answer.Trim(), null);
        }

        string text = answer[..at].Trim();
        string original = answer[(at + OriginalMarker.Length)..].Trim();
        if (text.Length == 0)
        {
            // The model put the marker first: what follows is all there is, so never lose it.
            return (original, null);
        }

        return (text, IsWorthKeeping(text, original) ? original : null);
    }

    /// <summary>The text of a long Dictation's JSON answer, {"text": "..."}, or null when the answer
    /// holds none. Read from the last such object, so reasoning Gemini sent ahead of it is left out
    /// (3.6 Flash sent 4,000-5,000 characters of it as an unmarked first part, 4.1 · 42).</summary>
    public static string? WholeText(string answer)
    {
        Match last = TextObject().Matches(answer).LastOrDefault() ?? Match.Empty;
        if (!last.Success)
        {
            return null;
        }

        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(answer[last.Index..]));
            using JsonDocument json = JsonDocument.ParseValue(ref reader);
            return json.RootElement.GetProperty("text").GetString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex("""\{\s*"text"\s*:""")]
    private static partial Regex TextObject();

    private static bool IsWorthKeeping(string text, string original)
    {
        List<string> textWords = SmartCleanupGuard.Words(text);
        List<string> originalWords = SmartCleanupGuard.Words(original);

        return originalWords.Count > 0 &&
               originalWords.Count <= (textWords.Count + 10) * MaxOriginalToTextRatio &&
               !originalWords.SequenceEqual(textWords);
    }
}
