using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// Deterministic, regex-based cleanup for offline transcription output. The local ASR model is
/// transcription-only: no instruction-following, no self-correction handling, unlike the prompt
/// rules in <see cref="GeminiTranscriptionClient"/>. This closes part of that gap cheaply and
/// predictably; it is not a substitute for the Online-mode cleanup quality.
///
/// Two things Online does are deliberately not attempted here. Self-correction ("send it to John,
/// actually, no, Sarah") needs to know which span the speaker retracted, and spoken-number
/// normalisation needs to know whether "twenty twenty four" is a year, a quantity or an address.
/// Both are judgement calls a regex cannot make, and a wrong guess silently corrupts meaning,
/// which is worse than leaving the words alone.
/// </summary>
public static partial class OfflineTextPostProcessor
{
    /// <summary>
    /// The rules every Offline transcript gets. Spoken symbols ("slash", "comma") are not touched here:
    /// <see cref="SpokenSymbolRules"/> turns them into characters later, after Smart cleanup has had a
    /// chance to judge the sentence (ticket 31). Line breaks are handled here, unconditionally, since
    /// "new paragraph" is far more likely to be a command than a phrase, and the guards on those
    /// patterns cover the cases where it is not.
    /// </summary>
    public static string Clean(string rawText)
    {
        string text = rawText.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        text = FillerInsidePhrasePattern().Replace(text, " ");
        text = FillerWordPattern().Replace(text, " ");
        text = RepeatedWordPattern().Replace(text, "$1");

        // Collapsed early so every pattern below can assume single spaces, which is what lets the
        // break-command guards use a fixed-width lookbehind instead of an unbounded one.
        text = HorizontalWhitespacePattern().Replace(text, " ");

        text = NewParagraphPattern().Replace(text, "\n\n");
        text = SkipALinePattern().Replace(text, "\n\n");
        text = NewLinePattern().Replace(text, "\n");

        text = TidyPunctuation(text);

        if (text.Length == 0)
        {
            return text;
        }

        text = StandalonePronounIPattern().Replace(text, "I");
        text = char.ToUpperInvariant(text[0]) + text[1..];
        text = SentenceStartPattern().Replace(text, match => match.Value.ToUpperInvariant());

        if (!EndsWithPunctuationPattern().IsMatch(text))
        {
            text += ".";
        }

        // "at 2:30 p.m." keeps the abbreviation's full stop before its question mark.
        return QuestionPattern().Replace(text, match =>
            match.Groups["question"].Value + (EndsInDottedAbbreviation().IsMatch(match.Groups["question"].Value) ? ".?" : "?"));
    }

    /// <summary>
    /// Repairs the punctuation the passes above leave stranded. Removing a filler from between two
    /// commas ("uh" in "so, uh, roll it out") leaves ", ," behind, and an utterance that opened
    /// with a filler leaves the text starting on a comma. Both were visible in real offline
    /// transcripts. Inserting a line break has the same effect at the seam, where the comma that
    /// used to join two clauses is now dangling at the end or start of a line.
    /// </summary>
    private static string TidyPunctuation(string text)
    {
        text = SpaceBeforePunctuationPattern().Replace(text, "$1");
        text = DuplicatePunctuationPattern().Replace(text, "$1");
        text = PunctuationAroundNewlinePattern().Replace(text, "$1");
        text = LeadingPunctuationPattern().Replace(text, string.Empty);
        return text.Trim();
    }

    [GeneratedRegex(@"\b(um+|uh+|erm+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex FillerWordPattern();

    /// <summary>
    /// A filler the recogniser set off with commas, right after a word no clause ends on: a question's
    /// opening ("can you"), a modal ("we should"), an article, preposition or possessive ("to the").
    /// The commas were only there for the filler, so both go with it ("Can you, um, do" is "Can you
    /// do"). After any other word ("Hi Sarah, um, thanks") one comma stays, as before.
    /// </summary>
    [GeneratedRegex(
        @"(?<=\b(?:(?:can|could|would|will|should|shall|do|does|did|is|are|was|were|have|has|may|might|must)\s+(?:you|i|we|they|he|she|it)|" +
        @"can|could|would|should|shall|must|might|may|" +
        @"the|a|an|to|of|for|with|from|in|on|at|by|about|into|my|your|our|their|his|her|its))" +
        @"[^\S\n]*,[^\S\n]*(?:um+|uh+|erm+)[^\S\n]*,[^\S\n]*",
        RegexOptions.IgnoreCase)]
    private static partial Regex FillerInsidePhrasePattern();

    /// <summary>"the the" is a stammer; "dash dash" and "dot dot dot" are Spoken symbols.</summary>
    [GeneratedRegex(@"\b(?!(?:dash|dot)\b)(\w+)(\s+\1\b)+", RegexOptions.IgnoreCase)]
    private static partial Regex RepeatedWordPattern();

    /// <summary>Spaces and tabs only. A blanket \s+ would flatten the line breaks inserted below
    /// back into single spaces.</summary>
    [GeneratedRegex(@"[^\S\n]+")]
    private static partial Regex HorizontalWhitespacePattern();

    // The lookbehind rejects "a new paragraph", "the new line", "my new paragraph" and friends,
    // where the words describe something rather than ask for a break. The lookahead rejects the
    // determiner-less version of the same thing, "new line of business". Without these two guards
    // an always-on break command would corrupt ordinary sentences, which is the reason Online's
    // equivalent rule can be a prompt instruction and this one cannot.
    private const string BreakCommandGuards =
        @"(?<!\b(?:a|an|the|this|that|each|every|any|another|some|one|no|my|your|his|her|its|our|their) )";

    [GeneratedRegex(BreakCommandGuards + @"\bnew paragraphs?\b(?! of\b)", RegexOptions.IgnoreCase)]
    private static partial Regex NewParagraphPattern();

    [GeneratedRegex(BreakCommandGuards + @"\b(?:new|next) lines?\b(?! of\b)|" + BreakCommandGuards + @"\bline breaks?\b(?! of\b)", RegexOptions.IgnoreCase)]
    private static partial Regex NewLinePattern();

    // "skip a line" is a blank line, the same as a new paragraph. Its own "a" is part of the phrase,
    // so only "of" afterwards ("skip a line of defence") marks it as ordinary English.
    [GeneratedRegex(@"\bskip a line\b(?! of\b)", RegexOptions.IgnoreCase)]
    private static partial Regex SkipALinePattern();

    [GeneratedRegex(@"[^\S\n]+([,.;:!?])")]
    private static partial Regex SpaceBeforePunctuationPattern();

    [GeneratedRegex(@"([,;:])(?:[^\S\n]*[,;:])+")]
    private static partial Regex DuplicatePunctuationPattern();

    /// <summary>Absorbs the spaces and the joining comma/colon on either side of an inserted break.
    /// A sentence-ending "." on the line above is left alone: that one is still correct.</summary>
    [GeneratedRegex(@"[^\S\n]*[,;:]?[^\S\n]*(\n+)[^\S\n]*[,;:]?[^\S\n]*")]
    private static partial Regex PunctuationAroundNewlinePattern();

    [GeneratedRegex(@"^[\s,;:.!?]+")]
    private static partial Regex LeadingPunctuationPattern();

    /// <summary>The trailing (?![\w'.]) keeps "i.e." and contractions intact.</summary>
    [GeneratedRegex(@"(?<![\w'])i(?![\w'.])")]
    private static partial Regex StandalonePronounIPattern();

    /// <summary>A lowercase letter opening a new line or a new sentence. The very first character
    /// is handled directly by the caller, so this only deals with the interior of the text.
    ///
    /// The second lookbehind excludes a full stop that ends an abbreviation rather than a sentence,
    /// which otherwise turns "ship it, i.e. today" into "i.e. Today". It covers dotted initialisms
    /// (i.e., e.g., a.m.) plus the two spelled-out abbreviations that actually turn up in speech.
    /// The cost is a genuine sentence opening straight after one of those, which is the rarer case
    /// and leaves a missing capital rather than a wrong one.</summary>
    [GeneratedRegex(@"(?<=[.!?][^\S\n]|\n)(?<!(?:\.\p{L}|\betc|\bvs)\.[^\S\n])\p{Ll}")]
    private static partial Regex SentenceStartPattern();

    [GeneratedRegex(@"[.!?]$")]
    private static partial Regex EndsWithPunctuationPattern();

    private const string QuestionSubject =
        @"(?:i|you|we|they|he|she|it|there|this|that|these|those|any(?:one|body|thing)|some(?:one|body|thing)|every(?:one|body|thing))\b";

    private const string QuestionDeterminer = @"(?:the|a|an|my|your|our|his|her|their|its|any|some|all)\b";

    private const string QuestionAuxiliary =
        @"(?:can|could|would|will|should|shall|is|are|am|was|were|does|did|has|may|might|" +
        @"can't|couldn't|wouldn't|won't|shouldn't|isn't|aren't|wasn't|weren't|doesn't|didn't|hasn't)";

    /// <summary>
    /// A sentence that opens like a question and ends in a full stop: the speech model sometimes hears
    /// a flat voice as a statement ("Can we move it to 3 o'clock."), and the owner wants a clear
    /// question to read as one (4.1 · 40). Only an auxiliary verb followed by its subject counts, after
    /// an optional short lead-in ("Hey Sam, could you"), or a question word with one. "Do" and "Have"
    /// take only a pronoun, so "Do the dishes." and "Don't forget." stay orders; "What a day.", "How
    /// nice." and "What is important is" have no subject after the verb; "Should you need anything,
    /// call me." is a condition. A subject straight after the question word ("When you have a minute,
    /// call me.", "How I did it is a secret.") makes a clause, not a question. The question runs on
    /// through a full stop inside "p.m.", "2.5" or "main.py", after a title ("Mr. Nguyen") and after
    /// "a.m." or "etc." when the sentence goes on in lower case: the 4.1 · 60 test got "Could you call
    /// Mr? New Year's Thursday at 2:30 p.m." from a question that stopped at "Mr.".
    /// </summary>
    [GeneratedRegex(
        @"(?<=^|[.!?] )(?<question>(?:[\w']+(?: [\w']+){0,2}, )?" +
        @"(?!(?:should|were)\b[^.!?\n]*, )" +
        @"(?:" + QuestionAuxiliary + " (?:" + QuestionSubject + "|" + QuestionDeterminer + ")" +
        @"|(?:do|have|don't|haven't) " + QuestionSubject +
        @"|(?:what|where|when|why|how|who|which)(?: (?!" + QuestionSubject + @")[\w']+)? (?:" + QuestionAuxiliary + "|do|have|don't|haven't) (?:" + QuestionSubject + "|" + QuestionDeterminer + ")" +
        @"|(?:how|what) about\b)" +
        @"(?:[^.!?\n]|\.(?=\w)|(?<=\b(?:Mr|Mrs|Ms|Dr|Prof|St))\.(?= )|(?<=\b(?:[ap]\.m|etc|vs|i\.e|e\.g))\.(?= (?-i:[\p{Ll}\d])))*)\.(?= |$)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex QuestionPattern();

    /// <summary>"p.m", "U.S" or "etc": the full stop after it is the abbreviation's own.</summary>
    [GeneratedRegex(@"(?:\b(?:\p{L}\.)+\p{L}|\betc)$", RegexOptions.IgnoreCase)]
    private static partial Regex EndsInDottedAbbreviation();
}
