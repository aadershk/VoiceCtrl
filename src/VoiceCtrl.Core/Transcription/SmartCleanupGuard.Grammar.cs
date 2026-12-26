namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// The grammar fixes Clean and Polished may make (4.1 · 86): "we needs" to "we need", "I go there
/// yesterday" to "I went there yesterday", "me and Sarah are" to "Sarah and I are", "if is possible"
/// to "if it is possible". A fix changes a word's form or a small grammar word, never what the
/// sentence is about: a new content word, name or number is still an invention, and a "not" is never
/// added or taken away.
/// </summary>
internal static partial class SmartCleanupGuard
{
    /// <summary>Small words a grammar fix may add or drop on its own: the verbs that carry tense and
    /// agreement, articles, prepositions and the like ("I going" to "I am going").</summary>
    private static readonly HashSet<string> GrammarWords =
    [
        "am", "is", "are", "was", "were", "be", "been", "being", "has", "have", "had", "do", "does", "did",
        "a", "an", "the", "to", "of", "on", "in", "at", "for", "since", "from", "with", "by", "about", "into",
        "it", "there", "that", "than", "as", "any", "some", "and",
    ];

    /// <summary>Words a fix may only swap for another of the same group: a modal for a modal ("can you,
    /// could you" to "could you"), never one added to a sentence that had none.</summary>
    private static readonly HashSet<string> Modals = ["will", "would", "can", "could", "shall", "should", "may", "might", "must"];

    /// <summary>A pronoun and its other case: "me and him" to "he and I", "between you and I" to "between
    /// you and me". A fix may swap the case, never the person.</summary>
    private static readonly Dictionary<string, string> PronounCase = new(StringComparer.Ordinal)
    {
        ["i"] = "me", ["me"] = "i", ["he"] = "him", ["him"] = "he", ["she"] = "her", ["her"] = "she",
        ["we"] = "us", ["us"] = "we", ["they"] = "them", ["them"] = "they", ["who"] = "whom", ["whom"] = "who",
    };

    private static readonly HashSet<string> MovablePronouns = ["i", "me", "you", "he", "him", "she", "her", "we", "us", "they", "them", "it"];

    private static readonly HashSet<string> Negations = ["not", "no", "never", "nothing", "nobody", "none", "neither", "nor"];

    private static readonly HashSet<string> Prepositions = ["to", "of", "on", "in", "at", "for", "since", "from", "with", "by", "about", "into"];

    private static readonly HashSet<string> HaveForms = ["have", "has", "had"];

    /// <summary>The verbs that carry tense and agreement.</summary>
    private static readonly HashSet<string> Auxiliaries = ["am", "is", "are", "was", "were", "be", "been", "being", "has", "have", "had", "do", "does", "did"];

    /// <summary>Irregular past forms, each to its base: "went" and "gone" are "go".</summary>
    private static readonly Dictionary<string, string> IrregularBase = BuildIrregulars(
        "go goes went gone", "be was were been", "have has had", "do does did done", "send sent", "meet met", "pay paid",
        "buy bought", "bring brought", "think thought", "teach taught", "catch caught", "fight fought", "seek sought",
        "come came", "become became", "get got gotten", "give gave given", "take took taken", "make made",
        "say said says", "tell told", "see saw seen", "know knew known", "write wrote written", "speak spoke spoken",
        "break broke broken", "choose chose chosen", "drive drove driven", "eat ate eaten", "fall fell fallen",
        "forget forgot forgotten", "begin began begun", "drink drank drunk", "ring rang rung", "sing sang sung",
        "swim swam swum", "run ran", "sit sat", "stand stood", "understand understood", "win won", "lose lost",
        "leave left", "feel felt", "keep kept", "sleep slept", "spend spent", "lend lent", "build built",
        "find found", "hold held", "hear heard", "mean meant", "read", "put", "set", "cut", "let", "hit", "cost",
        "shut", "quit", "fly flew flown", "grow grew grown", "throw threw thrown", "draw drew drawn",
        "wear wore worn", "tear tore torn", "steal stole stolen", "wake woke woken", "rise rose risen",
        "ride rode ridden", "hide hid hidden", "bite bit bitten", "shake shook shaken", "forgive forgave forgiven",
        "lie lay lain", "lay laid", "sell sold", "deal dealt", "light lit", "feed fed", "lead led", "bleed bled",
        "show showed shown", "child children", "person people", "man men", "woman women", "foot feet", "tooth teeth");

    /// <summary>The most words in a row a grammar fix drops ("more", "could you").</summary>
    private const int MaxGrammarRun = 2;

    /// <summary>The same word in British and American spelling: "kilometres" and "kilometers",
    /// "colour" and "color", "organise" and "organize", "travelled" and "traveled". The speaker's
    /// spelling stays (4.1 · 86): with Clean reading every Dictation, a repair turned "kilometres"
    /// into "kilometers".</summary>
    internal static bool IsSpellingVariant(string a, string b) => a != b && American(a) == American(b);

    /// <summary>The model's answer with the speaker's spelling put back: a word it respelled the other
    /// side of the Atlantic ("colours" as "colors", "Summarise" as "Summarize") is written as said, in
    /// the answer's capitals. Otherwise the guard would throw the whole cleanup away for it.</summary>
    internal static string KeepSpelling(string raw, string output)
    {
        HashSet<string> said = Words(raw).ToHashSet(StringComparer.Ordinal);
        return LetterRun().Replace(output, match =>
        {
            string lower = match.Value.ToLowerInvariant();
            if (said.Contains(lower) || said.FirstOrDefault(word => IsSpellingVariant(word, lower)) is not { } spelled)
            {
                return match.Value;
            }

            return char.IsUpper(match.Value[0]) ? char.ToUpperInvariant(spelled[0]) + spelled[1..] : spelled;
        });
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\p{L}+")]
    private static partial System.Text.RegularExpressions.Regex LetterRun();

    private static string American(string word) =>
        SpellingPattern().Replace(word, match => match.Groups["re"].Success ? "ter" + match.Groups["re"].Value[3..]
            : match.Groups["our"].Success ? "or"
            : match.Groups["ise"].Success ? "iz" + match.Groups["ise"].Value[2..]
            : match.Groups["yse"].Success ? "yz" + match.Groups["yse"].Value[2..]
            : match.Groups["ll"].Success ? "l" + match.Groups["ll"].Value[2..]
            : match.Groups["ogue"].Success ? "og"
            : "ense");

    [System.Text.RegularExpressions.GeneratedRegex(
        @"(?<re>tre(?:s|d)?)$|(?<our>our)(?=s?$|ed$|ing$|ite|able)|(?<ise>is(?:e|es|ed|ing|ation|ations))$|(?<yse>ys(?:e|es|ed|ing))$|(?<ll>ll(?:ed|ing|er|ers))$|(?<ogue>ogue)$|(?<ence>ence)$")]
    private static partial System.Text.RegularExpressions.Regex SpellingPattern();

    /// <summary>The most grammar edits (words added, dropped or swapped) a text of
    /// <paramref name="rawWords"/> words may take: a short sentence can need several ("I am waiting
    /// since two weeks" to "I have been waiting for two weeks" is five).</summary>
    private static int MaxGrammarEdits(int rawWords) => 4 + (rawWords / 3);

    /// <summary>A word the model added that a grammar fix explains.</summary>
    private static bool IsGrammarInsertion(string word, List<string> dropped, List<string> outWords)
    {
        if (Negations.Contains(word))
        {
            return false;
        }

        if (GrammarWords.Contains(word) || dropped.Any(said => SameWordForm(said, word)))
        {
            return true;
        }

        // "Why you didn't tell me" to "Why didn't you tell me": a question's word order moves a
        // pronoun or a helper verb, which the alignment sees as dropped in one place and added in another.
        if (dropped.Contains(word) && (Modals.Contains(word) || MovablePronouns.Contains(word)))
        {
            return true;
        }

        if (Modals.Contains(word))
        {
            return dropped.Any(Modals.Contains);
        }

        if (PronounCase.TryGetValue(word, out string? other))
        {
            return dropped.Contains(other);
        }

        // "ain't got" to "don't have"
        return HaveForms.Contains(word) && dropped.Contains("got");
    }

    /// <summary>A word the model dropped that a grammar fix explains.</summary>
    private static bool IsGrammarDeletion(string word, int at, List<string> rawWords, List<string> inserted, List<string> outWords, bool layoutOut)
    {
        // "The next steps are first..." laid out as a heading lost its verb: in laid-out text a verb
        // may only be swapped ("is" for "are"), never just dropped.
        if (layoutOut && Auxiliaries.Contains(word) && !inserted.Any(Auxiliaries.Contains))
        {
            return false;
        }

        if (word == "no")
        {
            // "don't need no help" to "don't need any help": the sentence stays negative.
            return inserted.Contains("any") && outWords.Any(Negations.Contains);
        }

        if (Negations.Contains(word))
        {
            return false;
        }

        // "since two weeks" to "for two weeks", "at Monday" to "on Monday": a preposition is swapped,
        // never just dropped ("In do I, I first write" lost "In DoWhy" that way).
        if (Prepositions.Contains(word))
        {
            return inserted.Any(Prepositions.Contains);
        }

        if (GrammarWords.Contains(word) || inserted.Any(added => SameWordForm(word, added)))
        {
            return true;
        }

        // A pronoun the fix moved, still in the text.
        if (MovablePronouns.Contains(word) && outWords.Contains(word))
        {
            return true;
        }

        if (Modals.Contains(word))
        {
            return outWords.Any(Modals.Contains);
        }

        if (PronounCase.TryGetValue(word, out string? other))
        {
            return inserted.Contains(other) || outWords.Contains(word);
        }

        // "more faster" to "faster"
        if (word is "more" or "most")
        {
            return at + 1 < rawWords.Count && rawWords[at + 1] is { Length: > 4 } next && (next.EndsWith("er", StringComparison.Ordinal) || next.EndsWith("est", StringComparison.Ordinal));
        }

        return word == "got" && outWords.Any(HaveForms.Contains);
    }

    /// <summary>Two forms of one word: "need" and "needs", "discuss" and "discussed", "go" and
    /// "went", "chair" and "chairs", "study" and "studies".</summary>
    internal static bool SameWordForm(string a, string b)
    {
        if (a == b || HasDigit(a) || HasDigit(b))
        {
            return false;
        }

        HashSet<string> stems = Bases(a);
        return Bases(b).Any(stem => stem.Length >= 2 && stems.Contains(stem));
    }

    /// <summary>The word's stems, and for an irregular verb or noun its base ("goes" and "went" are both "go").</summary>
    private static HashSet<string> Bases(string word)
    {
        HashSet<string> stems = Stems(word);
        foreach (string stem in stems.ToList())
        {
            if (IrregularBase.TryGetValue(stem, out string? irregular))
            {
                stems.Add(irregular);
            }
        }

        // A regular stem shorter than three letters says nothing ("as" is no form of "a").
        stems.RemoveWhere(stem => stem.Length < 3 && !IrregularBase.ContainsValue(stem));
        return stems;
    }

    /// <summary>The word and what it is with a regular ending taken off.</summary>
    private static HashSet<string> Stems(string word)
    {
        HashSet<string> stems = [word];
        foreach ((string ending, string replacement) in (ReadOnlySpan<(string, string)>)
                 [("ies", "y"), ("ied", "y"), ("es", ""), ("s", ""), ("ed", ""), ("ed", "e"), ("ing", ""), ("ing", "e")])
        {
            if (word.Length > ending.Length + 2 && word.EndsWith(ending, StringComparison.Ordinal))
            {
                string stem = word[..^ending.Length] + replacement;
                stems.Add(stem);

                // "stopped" and "stopping": the doubled consonant goes too.
                if (replacement.Length == 0 && ending is "ed" or "ing" && stem.Length > 3 && stem[^1] == stem[^2])
                {
                    stems.Add(stem[..^1]);
                }
            }
        }

        return stems;
    }

    private static Dictionary<string, string> BuildIrregulars(params string[] families)
    {
        Dictionary<string, string> forms = new(StringComparer.Ordinal);
        foreach (string family in families)
        {
            string[] words = family.Split(' ');
            foreach (string form in words)
            {
                forms[form] = words[0];
            }
        }

        return forms;
    }
}
