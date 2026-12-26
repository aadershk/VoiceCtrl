using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// "Two changes, first rename the helper, second add a test" is a lead-in plus a list, but the local
/// model often writes only the list, or shortens the lead-in ("Can you do three things for me. First
/// ..." comes back as "Three things for me:"), and the guard then refuses it for dropping words. The
/// lead-in is the speaker's own words before "first" (the sentence holding them, when it ends before
/// "first"), so it is put back in code rather than asking the model again. Only a model answer that is
/// already a list gets one.
/// </summary>
internal static partial class ListLeadIn
{
    private const int MaxLeadInWords = 12;

    public static string Restore(string input, string answer)
    {
        Match firstItem = ListLinePattern().Match(answer);
        if (!firstItem.Success)
        {
            return answer;
        }

        string? leadIn = LeadInOf(input);
        if (leadIn is null)
        {
            return answer;
        }

        int listStart = firstItem.Index + firstItem.Value.Length - firstItem.Value.TrimStart().Length;
        string beforeList = answer[..listStart].TrimEnd('\n');
        int lineStart = beforeList.LastIndexOf('\n') + 1;
        string lineAbove = beforeList[lineStart..];

        // A blank line before the list: the line above it is its own paragraph ("Hi Mark,"), not a lead-in.
        if (lineAbove.Length == 0 || answer[beforeList.Length..listStart].Contains("\n\n"))
        {
            leadIn = WithoutWordsAbove(leadIn, beforeList);
            if (leadIn.Length == 0)
            {
                return answer;
            }

            // Already there (or said in other words) higher up: leave the model's answer for the guard to judge.
            return SmartCleanupGuard.Words(beforeList).Contains(SmartCleanupGuard.Words(leadIn).First())
                ? answer
                : answer[..listStart] + leadIn + ":\n" + answer[listStart..];
        }

        // The line above the list ends in the model's version of the lead-in sentence. If that sentence
        // is only the lead-in with words left out, the speaker's own goes back in its place.
        int sentenceStart = LastSentenceStart().Match(lineAbove) is { Success: true } boundary ? boundary.Index : 0;
        leadIn = WithoutWordsAbove(leadIn, answer[..(lineStart + sentenceStart)]);
        if (leadIn.Length == 0)
        {
            return answer;
        }

        string[] leadWords = SmartCleanupGuard.Words(leadIn).ToArray();
        string[] modelWords = SmartCleanupGuard.Words(lineAbove[sentenceStart..]).ToArray();
        bool shortened = modelWords.Length > 0 && modelWords.Length < leadWords.Length && modelWords.All(leadWords.Contains);

        return shortened
            ? answer[..(lineStart + sentenceStart)] + leadIn + ":" + answer[(lineStart + lineAbove.Length)..]
            : answer;
    }

    /// <summary>The speaker's words before "first", from the start of their sentence, or null when
    /// there are none or too many to be a lead-in.</summary>
    private static string? LeadInOf(string input)
    {
        Match match = LeadInPattern().Match(input);
        if (!match.Success)
        {
            return null;
        }

        string before = match.Groups["lead"].Value.Trim().TrimEnd(',', ':', ';', '.').Trim();
        string leadIn = SentenceEnd().Split(before)[^1].Trim();
        int words = leadIn.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return words == 0 || words > MaxLeadInWords || !SmartCleanupGuard.Words(leadIn).Any() ? null : leadIn;
    }

    /// <summary>The lead-in without its first words when the answer already ends with them above the
    /// list: an email's "Hi Mark," on its own line, which would otherwise come back twice (ticket 71).</summary>
    private static string WithoutWordsAbove(string leadIn, string above)
    {
        string[] aboveWords = SmartCleanupGuard.Words(above).ToArray();
        MatchCollection leadWords = WordPattern().Matches(leadIn);
        for (int count = Math.Min(aboveWords.Length, leadWords.Count); count > 0; count--)
        {
            bool repeated = Enumerable.Range(0, count).All(i =>
                SmartCleanupGuard.Words(leadWords[i].Value).SequenceEqual([aboveWords[aboveWords.Length - count + i]]));
            if (repeated)
            {
                string rest = count == leadWords.Count ? string.Empty : leadIn[leadWords[count].Index..];
                return rest.Length == 0 ? rest : char.ToUpperInvariant(rest[0]) + rest[1..];
            }
        }

        return leadIn;
    }

    [GeneratedRegex(@"[\w'’]+")]
    private static partial Regex WordPattern();

    [GeneratedRegex(@"^\s*(?:\d+\.|-)\s", RegexOptions.Multiline)]
    private static partial Regex ListLinePattern();

    /// <summary>Words, then "first" (not the very first word), then the first item.</summary>
    [GeneratedRegex(@"^(?<lead>[^\n]+?)[,:.]?\s+first\b[,:]?\s+\S", RegexOptions.IgnoreCase)]
    private static partial Regex LeadInPattern();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"(?<=[.!?]\s+)(?=[^.!?]+$)")]
    private static partial Regex LastSentenceStart();
}
