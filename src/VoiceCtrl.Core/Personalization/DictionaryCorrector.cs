using System.Text;
using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Personalization;

/// <summary>
/// Snaps near-misses in an offline transcript onto the speaker's own vocabulary. Online mode does
/// not need this: the dictionary goes into the prompt and the model applies it while it still has
/// the audio to check against. The local model takes no instructions at all, so the only place
/// left to apply the terms is the text it has already produced.
///
/// Working from text alone means every correction is a guess, so the guesses are kept deliberately
/// timid. A miss costs the user one re-spoken word. A false correction silently rewrites a word
/// they did say, which they may not notice until it matters, and that asymmetry is what sets every
/// threshold below.
/// </summary>
public static partial class DictionaryCorrector
{
    /// <summary>
    /// Words common enough that a near-miss against a dictionary term is far more likely to be the
    /// speaker using ordinary English than a misheard proper noun. Without this, a two-letter
    /// difference is enough to turn "for" into a term like "Ford" on every dictation.
    /// </summary>
    internal static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "are", "but", "not", "you", "all", "any", "can", "had", "her", "was",
        "one", "our", "out", "day", "get", "has", "him", "his", "how", "its", "may", "new", "now",
        "old", "see", "two", "way", "who", "boy", "did", "man", "men", "put", "say", "she", "too",
        "use", "that", "with", "have", "this", "will", "your", "from", "they", "know", "want",
        "been", "good", "much", "some", "time", "very", "when", "come", "here", "just", "like",
        "long", "make", "many", "over", "such", "take", "than", "them", "well", "were", "what",
        "work", "back", "call", "each", "even", "find", "give", "hand", "high", "keep", "kind",
        "last", "left", "life", "live", "look", "made", "most", "move", "must", "name", "need",
        "next", "only", "open", "part", "play", "said", "same", "seem", "show", "side", "tell",
        "then", "thing", "think", "three", "under", "water", "where", "which", "while", "would",
        "about", "after", "again", "could", "every", "first", "found", "great", "house", "large",
        "learn", "never", "other", "place", "point", "right", "small", "sound", "still", "study",
        "their", "there", "these", "those", "thought", "through", "before", "because", "should",
        "a", "an", "as", "at", "be", "by", "do", "he", "if", "in", "is", "it", "me", "my", "no",
        "of", "on", "or", "so", "to", "up", "us", "we", "am", "i",
    };

    /// <summary>
    /// Applies the Dictionary to <paramref name="text"/>: first every "also heard as" phrase
    /// becomes its word, then the near-miss correction below runs on the words. The phrases are
    /// the user's own word for what the recogniser writes, so they are replaced exactly and
    /// without the guards the guesses need: whole words only, ignoring case, longest first.
    /// </summary>
    /// <param name="isOrdinaryWord">Ordinary English, from the built-in word list. Real words are
    /// rewritten only when they are a term's own pieces or a several-word term spelled a little
    /// differently (see <c>Pass</c>); null keeps the short <see cref="CommonWords"/> list as the
    /// only guard.</param>
    public static string Apply(string text, IReadOnlyList<DictionaryEntry> dictionary, Func<string, bool>? isOrdinaryWord = null)
    {
        if (dictionary.Count == 0 || string.IsNullOrEmpty(text))
        {
            return text;
        }

        var wordByPhrase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in dictionary)
        {
            foreach (string phrase in entry.AlsoHeardAs)
            {
                // Two words claiming the same phrase: the first listed wins, as in Parse.
                wordByPhrase.TryAdd(phrase, entry.Word);
            }
        }

        if (wordByPhrase.Count > 0)
        {
            string alternatives = string.Join('|', wordByPhrase.Keys.OrderByDescending(phrase => phrase.Length).Select(Regex.Escape));
            var pattern = new Regex(
                $@"(?<![\p{{L}}\p{{Nd}}])(?:{alternatives})(?![\p{{L}}\p{{Nd}}])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            text = pattern.Replace(text, match => wordByPhrase[match.Value]);
        }

        return Apply(text, dictionary.Select(entry => entry.Word).ToList(), isOrdinaryWord);
    }

    /// <summary>
    /// Applies the dictionary to <paramref name="text"/>. Terms are matched on whole words only,
    /// and each span of the transcript can be claimed once, so two similar terms cannot fight over
    /// the same words.
    /// </summary>
    public static string Apply(string text, IReadOnlyList<string> terms, Func<string, bool>? isOrdinaryWord = null)
    {
        if (terms.Count == 0 || string.IsNullOrEmpty(text))
        {
            return text;
        }

        MatchCollection words = WordPattern().Matches(text);
        if (words.Count == 0)
        {
            return text;
        }

        var pass = new Pass(text, words, isOrdinaryWord);

        // Longest first, measured in words then characters, so "Amsterdam Schiphol" gets the chance
        // to claim both words before a single-word "Schiphol" takes one of them.
        List<string> ordered = terms
            .OrderByDescending(CountWords)
            .ThenByDescending(term => term.Length)
            .ToList();

        // Spelling before sound, across every term. Words already written as a term, or spelled
        // like one, are settled before any guess by sound, the weaker evidence: "BibText" is
        // BibTeX, and a longer term that only sounds alike (Budapest) must not take it first.
        foreach (string term in ordered)
        {
            pass.MatchBySpelling(term);
        }

        foreach (string term in ordered)
        {
            pass.MatchBySound(term);
        }

        List<(int Start, int Length, string Replacement)> edits = pass.Edits;
        if (edits.Count == 0)
        {
            return text;
        }

        var builder = new StringBuilder(text);
        foreach ((int start, int length, string replacement) in edits.OrderByDescending(edit => edit.Start))
        {
            builder.Remove(start, length);
            builder.Insert(start, replacement);
        }

        return builder.ToString();
    }

    /// <summary>One run over a transcript: which words a term has claimed so far, and the edits.</summary>
    private sealed class Pass(string text, MatchCollection words, Func<string, bool>? isOrdinaryWord)
    {
        private readonly bool[] _claimed = new bool[words.Count];

        public List<(int Start, int Length, string Replacement)> Edits { get; } = [];

        /// <summary>
        /// Spans of the term's own length that are the term, or spelled within a few letters of
        /// it. A span already written as the term changes nothing but keeps its words, so no
        /// other term, nor this one with a neighbour swallowed ("TAP Air Portugal leaves"), can
        /// rewrite them.
        /// </summary>
        public void MatchBySpelling(string term)
        {
            int termWordCount = CountWords(term);
            for (int index = 0; index + termWordCount <= words.Count; index++)
            {
                if (IsAnyClaimed(index, termWordCount))
                {
                    continue;
                }

                (int start, int length) = SpanOf(index, termWordCount);
                ReadOnlySpan<char> candidate = text.AsSpan(start, length);
                if (candidate.SequenceEqual(term))
                {
                    Claim(index, termWordCount);
                    continue;
                }

                // A real word never becomes a one-word term by its spelling ("later" is not LaTeX);
                // a term of several words may still be just spelled differently ("kilometers").
                bool caseOnly = candidate.Equals(term, StringComparison.OrdinalIgnoreCase);
                if (!caseOnly && termWordCount == 1 && AllOrdinary(candidate))
                {
                    continue;
                }

                if (ShouldCorrect(candidate, term))
                {
                    Claim(index, termWordCount);
                    Edits.Add((start, length, term));
                }
            }
        }

        /// <summary>
        /// Spans that sound like the term. The recogniser may have split a term ("kuber netties")
        /// or run two words together ("sherpaonnx"), so the span tried is the term's own word
        /// count and one either side.
        /// </summary>
        public void MatchBySound(string term)
        {
            int termWordCount = CountWords(term);
            string termKey = PhoneticKey.Encode(term);
            foreach (int windowWords in WindowSizes(termWordCount))
            {
                for (int index = 0; index + windowWords <= words.Count; index++)
                {
                    if (IsAnyClaimed(index, windowWords))
                    {
                        continue;
                    }

                    (int start, int length) = SpanOf(index, windowWords);
                    ReadOnlySpan<char> candidate = text.AsSpan(start, length);

                    // Real words that only sound like a term were most likely said as they are
                    // ("both announced" is not Budapest). The one exception is a term said in
                    // parts, which the recogniser writes as the term's own pieces: "voice control"
                    // for VoiceCtrl, "stats models" for statsmodels. A span wider than the term
                    // takes no real word that isn't such a piece: "Priya, thanks" sounded close
                    // enough to a screen's "Berichtenbox" to lose the "thanks" (4.1 · 64).
                    bool wider = windowWords > termWordCount;
                    bool saidInParts = wider && StartsTerm(words[index].Value, term);
                    if (!saidInParts && (wider ? AnyOrdinary(candidate) : AllOrdinary(candidate)))
                    {
                        continue;
                    }

                    if (SoundsLike(candidate, term, termKey))
                    {
                        Claim(index, windowWords);
                        Edits.Add((start, length, term));
                    }
                }
            }
        }

        /// <summary>
        /// Whether every word in the span is ordinary English. The speech model writes a word it
        /// did not know as the nearest thing it does know, but a run of real words is far more
        /// often what was said: on the bench, guesses onto such spans turned "free later" into
        /// "free LaTeX", "weekend" into "conda" and "borrowed notes" into "parallel trends". Same
        /// rule as the built-in list's: rewrite only what the speech model plainly did not know.
        /// Without a word list (null) nothing counts as ordinary and only <see cref="CommonWords"/>
        /// guards.
        /// </summary>
        private bool AllOrdinary(ReadOnlySpan<char> candidate) =>
            isOrdinaryWord is not null && WordPattern().Matches(candidate.ToString()).All(word => isOrdinaryWord(word.Value));

        /// <summary>Whether any word in the span is ordinary English; never without a word list.</summary>
        private bool AnyOrdinary(ReadOnlySpan<char> candidate) =>
            isOrdinaryWord is not null && WordPattern().Matches(candidate.ToString()).Any(word => isOrdinaryWord(word.Value));

        private (int Start, int Length) SpanOf(int index, int count)
        {
            int start = words[index].Index;
            Match lastWord = words[index + count - 1];
            return (start, lastWord.Index + lastWord.Length - start);
        }

        private bool IsAnyClaimed(int index, int count)
        {
            for (int offset = 0; offset < count; offset++)
            {
                if (_claimed[index + offset])
                {
                    return true;
                }
            }

            return false;
        }

        private void Claim(int index, int count)
        {
            for (int offset = 0; offset < count; offset++)
            {
                _claimed[index + offset] = true;
            }
        }
    }

    /// <summary>Whether the term's letters begin with this word's ("voice" in VoiceCtrl). Three
    /// letters at least, so a stray "an" or "the" never counts as a piece of a term.</summary>
    private static bool StartsTerm(string firstWord, string term)
    {
        if (firstWord.Length < 3)
        {
            return false;
        }

        string termLetters = new(term.Where(char.IsLetterOrDigit).ToArray());
        return termLetters.StartsWith(firstWord, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The term's own length in words first, so an exact-shape match claims its words
    /// before a looser split or merge can.</summary>
    private static IEnumerable<int> WindowSizes(int termWordCount)
    {
        yield return termWordCount;
        yield return termWordCount + 1;
        if (termWordCount > 1)
        {
            yield return termWordCount - 1;
        }
    }

    /// <summary>
    /// Whether the transcript's words sound like the term. The key is a consonant skeleton, so the
    /// bar is high where little is left to compare: a short key must match exactly and the first
    /// sound must always agree, because a recogniser rarely gets the opening of a word wrong while
    /// getting the rest right, and agreeing there removes most false matches.
    /// </summary>
    private static bool SoundsLike(ReadOnlySpan<char> candidate, string term, string termKey)
    {
        if (termKey.Length < 3 || term.Length > CustomDictionary.MaxTermLength)
        {
            return false;
        }

        string candidateText = candidate.ToString();
        if (candidateText.Equals(term, StringComparison.Ordinal) || CommonWords.Contains(candidateText))
        {
            return false;
        }

        // A split or merge swallows neighbouring words into the span; if one of them is plain
        // English the speaker said it ("Kubectl on" must not become "Kubernetes").
        foreach (Match word in WordPattern().Matches(candidateText))
        {
            if (CommonWords.Contains(word.Value))
            {
                return false;
            }
        }

        string candidateKey = PhoneticKey.Encode(candidateText);
        if (candidateKey.Length == 0 || candidateKey[0] != termKey[0])
        {
            return false;
        }

        // Written in capitals, it was heard as letters: "ETOS" may be another acronym, never a word
        // like a screen's "Etsy" that only shares its sounds (4.1 · 64).
        if (!candidateText.Any(char.IsLower) && term.Any(char.IsLower))
        {
            return false;
        }

        int budget = termKey.Length switch
        {
            < 5 => 0,
            < 8 => 1,
            _ => 2,
        };

        return Math.Abs(candidateKey.Length - termKey.Length) <= budget
            && PhoneticKey.Distance(candidateKey, termKey) <= budget;
    }

    private static bool ShouldCorrect(ReadOnlySpan<char> candidate, string term)
    {
        if (candidate.SequenceEqual(term))
        {
            return false;
        }

        // Same word, wrong case. Always safe, and the single most common thing the dictionary is
        // there to fix, so it bypasses every guard below.
        if (candidate.Equals(term, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // The distance matrix below is stack-allocated, so an unbounded term length would be a
        // stack overflow rather than a slow correction. Parse already caps this; the guard is here
        // because the method is public and must be safe against any list it is handed.
        if (term.Length > CustomDictionary.MaxTermLength)
        {
            return false;
        }

        int budget = EditBudget(term.Length);
        if (budget == 0 || Math.Abs(candidate.Length - term.Length) > budget)
        {
            return false;
        }

        // Checked after the exact-match branch above, so a dictionary term that genuinely is a
        // common word still gets its capitalisation fixed; only fuzzy rewriting is blocked.
        if (CommonWords.Contains(candidate.ToString()))
        {
            return false;
        }

        return DistanceWithin(candidate, term, budget);
    }

    /// <summary>
    /// Roughly a quarter of the term's length, in bands. Short terms get no fuzzy budget at all:
    /// at four characters a single edit already reaches a large share of the English lexicon, so
    /// there is no threshold that catches real mishearings without also catching real words.
    /// </summary>
    private static int EditBudget(int termLength) => termLength switch
    {
        < 5 => 0,
        < 9 => 1,
        < 13 => 2,
        _ => 3,
    };

    /// <summary>
    /// Levenshtein distance, answered only as "within budget or not". Abandoning a row the moment
    /// every cell in it exceeds the budget is what keeps this affordable across 200 terms on every
    /// transcription, since almost every pair fails within the first row or two.
    /// </summary>
    private static bool DistanceWithin(ReadOnlySpan<char> candidate, string term, int budget)
    {
        int candidateLength = candidate.Length;
        int termLength = term.Length;

        Span<int> previous = stackalloc int[termLength + 1];
        Span<int> current = stackalloc int[termLength + 1];

        for (int column = 0; column <= termLength; column++)
        {
            previous[column] = column;
        }

        for (int row = 1; row <= candidateLength; row++)
        {
            current[0] = row;
            int rowMinimum = current[0];
            char candidateChar = char.ToLowerInvariant(candidate[row - 1]);

            for (int column = 1; column <= termLength; column++)
            {
                int substitutionCost = candidateChar == char.ToLowerInvariant(term[column - 1]) ? 0 : 1;
                current[column] = Math.Min(
                    Math.Min(current[column - 1] + 1, previous[column] + 1),
                    previous[column - 1] + substitutionCost);
                rowMinimum = Math.Min(rowMinimum, current[column]);
            }

            if (rowMinimum > budget)
            {
                return false;
            }

            current.CopyTo(previous);
        }

        return previous[termLength] <= budget;
    }

    private static int CountWords(string term) => WordPattern().Matches(term).Count;

    /// <summary>Letters, plus digits and apostrophes once a word is already under way. Terms built
    /// from symbols ("C#", ".NET") are outside what this can match on word boundaries; those are
    /// left to Online mode, where the model sees them as a spelling reference instead.</summary>
    [GeneratedRegex(@"\p{L}[\p{L}\p{Nd}'’]*")]
    private static partial Regex WordPattern();
}
