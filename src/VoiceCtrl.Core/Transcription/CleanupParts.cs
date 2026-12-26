using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Where a long Dictation's text may be split so Smart cleanup can clean it a part at a time while
/// the person is still talking (4.1 · 16). A part ends at a sentence end with more text after it
/// (the text's own end can still change when the next piece is heard), once it holds enough words
/// for the model to see what each sentence is doing. A spoken correction stays with the sentence it
/// corrects, and a spoken list stays in one part, so the model sees the whole of it. When a piece
/// ends a sentence, the text so far may be cleaned whole before more is heard (4.1 · 46), and the
/// next sentence then confirms that cut or takes it back.
/// </summary>
internal static partial class CleanupParts
{
    /// <summary>About 15 s of speech: cleaned in a few seconds, and enough to read in context.</summary>
    public const int MinWords = 40;

    /// <summary>About a sentence (4.1 · 86): Clean and Polished fix grammar a sentence at a time while
    /// the person talks, so at the release only the last sentence is left, however long the Dictation.
    /// Chat paragraphs and emails keep <see cref="MinWords"/>: the model groups their sentences.</summary>
    public const int SentenceWords = 10;

    /// <summary>The smallest part for this Dictation: <see cref="SentenceWords"/> or <see cref="MinWords"/>.</summary>
    public static int MinWordsFor(PromptContext context) =>
        context.CleanupLevel is CleanupLevels.Standard or CleanupLevels.Aggressive && !context.EmailLayout && context.Chat != ChatLayout.Paragraphs
            ? SentenceWords
            : MinWords;

    /// <summary>The length of the first part of <paramref name="text"/> that is ready to clean on its
    /// own, or 0 when none is yet.</summary>
    public static int NextCut(string text, int minWords = MinWords)
    {
        int sentenceStart = 0;
        foreach (Match end in SentenceEnd().Matches(text))
        {
            int cut = end.Index + 1;
            if (IsTitle(text, end.Index))
            {
                continue;
            }

            string before = text[sentenceStart..cut];
            string after = NextSentence(text, cut);
            sentenceStart = cut;
            if (WordCount(text[..cut]) < minWords || ListCue().IsMatch(before) || ListCue().IsMatch(after) ||
                CorrectionStart().IsMatch(after))
            {
                continue;
            }

            return cut;
        }

        return 0;
    }

    /// <summary>
    /// The length of <paramref name="text"/> when all of it may be cleaned as one part although nothing
    /// is heard after it yet, or 0 (4.1 · 46). It must end a sentence for good (the next piece never takes
    /// that full stop back, PieceJoiner) and not end on a list going on. Whether the next sentence lets
    /// the cut stand is asked once it is heard (<see cref="KeepsCutBefore"/>).
    /// </summary>
    public static int EndCut(string text, int minWords = MinWords)
    {
        string whole = text.TrimEnd();
        bool endsSentence = whole.Length > 0 && whole[^1] is '.' or '!' or '?' && !IsTitle(whole, whole.Length - 1);
        return WordCount(whole) >= minWords && endsSentence && PieceJoiner.KeepsEnd(whole) &&
               !ListCue().IsMatch(LastSentence(whole))
            ? whole.Length
            : 0;
    }

    /// <summary>Whether a cut made where the text ended stands, now that <paramref name="after"/> is
    /// heard: not when the next sentence takes back what came before it or goes on with a list.</summary>
    public static bool KeepsCutBefore(string after)
    {
        string next = NextSentence(after, 0);
        return !ListCue().IsMatch(next) && !CorrectionStart().IsMatch(next);
    }

    /// <summary>The sentence that ends <paramref name="text"/>.</summary>
    private static string LastSentence(string text)
    {
        int start = 0;
        foreach (Match end in SentenceEnd().Matches(text))
        {
            if (!IsTitle(text, end.Index))
            {
                start = end.Index + 1;
            }
        }

        return text[start..];
    }

    /// <summary>The sentence that starts at <paramref name="from"/>, as far as it has been heard.</summary>
    private static string NextSentence(string text, int from)
    {
        Match next = SentenceEnd().Match(text, from);
        return text[from..(next.Success ? next.Index + 1 : text.Length)].Trim();
    }

    /// <summary>"Dr." or "Mr." before a name, or an initial ("J. Smith"): not a sentence's end.</summary>
    private static bool IsTitle(string text, int dot)
    {
        Match word = WordBefore().Match(text[..dot]);
        return text[dot] == '.' && word.Success && (word.Value.Length == 1 || Titles.Contains(word.Value));
    }

    private static readonly HashSet<string> Titles = new(StringComparer.OrdinalIgnoreCase)
    {
        "mr", "mrs", "ms", "dr", "prof", "st", "mt", "vs", "etc", "eg", "ie", "no", "inc", "ltd", "jr", "sr",
    };

    private static int WordCount(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>A sentence end with more of the text after it.</summary>
    [GeneratedRegex(@"[.!?](?=\s+\S)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"[\p{L}]+$")]
    private static partial Regex WordBefore();

    /// <summary>A spoken list in the making: ordinals, "number one", a counted lead-in ("three
    /// things"), a bullet, or a lead-in ending with a colon. An ordinal after "the", "a" or "my" is
    /// an adjective ("the first part of the lecture"), unless a list word follows ("the first thing").</summary>
    [GeneratedRegex(
        @"\b(?:first|second|third|fourth|fifth) (?:thing|point|step|reason|item|option|question|issue|idea|task|topic)s?\b|" +
        @"(?<!\b(?:the|a|an|my|your|our|their|his|her|its|this|that|every)\s+)\b(?:first(?:ly)?|second(?:ly)?|third(?:ly)?|fourth|fifth)\b|" +
        @"\b(?:finally|lastly|number (?:one|two|three|four|five)|" +
        @"bullet(?: points?)?|numbered list|(?:two|three|four|five|six|seven|eight|nine|ten) (?:things|items|points|steps|tasks|reasons|questions|options|ideas|issues|topics))\b|:\s*$",
        RegexOptions.IgnoreCase)]
    private static partial Regex ListCue();

    /// <summary>A sentence that takes back what came before it.</summary>
    [GeneratedRegex(@"^(?:actually|no|wait|sorry|scratch that|make (?:that|it)|correction|i mean|or rather|rather)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CorrectionStart();
}
