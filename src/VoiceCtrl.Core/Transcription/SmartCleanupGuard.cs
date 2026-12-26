using System.Text;
using System.Text.RegularExpressions;
using VoiceCtrl.Core.Personalization;

namespace VoiceCtrl.Core.Transcription;

/// <summary>Whether Smart cleanup's text may replace the rule-cleaned text, and if not, why.</summary>
public readonly record struct GuardResult(bool Accepted, string? Reason)
{
    public static GuardResult Accept { get; } = new(true, null);

    public static GuardResult Reject(string reason) => new(false, reason);
}

/// <summary>
/// The word-level check between the local language model and the user's text (research 33 §5).
/// A small model is a guarded editor, not an author: it may drop fillers and repeats, follow a
/// retraction, add punctuation, numbering and layout, respell a Dictionary term and mend a word the
/// recogniser garbled, but it must not add content or answer what was dictated. The guard compares
/// the model's output with the words the recogniser heard and accepts or rejects the whole text; on
/// a rejection the caller keeps the rule-cleaned text, which is always available.
/// </summary>
internal static partial class SmartCleanupGuard
{
    /// <summary>The longest span a retraction may remove ("send it to John actually no make that").</summary>
    private const int MaxRetractedRun = 12;

    /// <summary>How far before a retraction marker the words it takes back may start.</summary>
    private const int LeadInWords = 8;

    /// <summary>Insertions the light and standard levels tolerate, all of them function words.</summary>
    private const int MaxInsertions = 2;

    /// <summary>Words the model may mend, each within <see cref="MaxRepairDistance"/> letters of what
    /// the recogniser wrote ("refuctation" to "refutation").</summary>
    private const int MaxRepairs = 3;

    private const int MaxRepairDistance = 2;
    private const int MinRepairLength = 5;

    /// <summary>Letters the model may add to the end of an acronym the recogniser cut short ("SQ" to "SQL").</summary>
    private const int MaxAcronymCompletion = 2;

    /// <summary>Articles the light and standard levels let go ("a demo with the Salesforce" to "a demo
    /// with Salesforce"), plus one for each list line, whose item may drop its own.</summary>
    private const int MaxDroppedArticles = 2;

    private const double AggressiveMinRatio = 0.5;
    private const double AggressiveMaxRatio = 1.2;

    private static readonly HashSet<string> FunctionWords = ["a", "an", "the", "to", "of", "is", "are"];

    private static readonly HashSet<string> Articles = ["a", "an", "the"];

    /// <summary>How a model's own preamble opens ("Here's the cleaned text:", "Sure!"), in <see cref="Words"/>' form.</summary>
    private static readonly string[][] PreambleOpenings = [["here", "is"], ["sure"]];

    private static readonly HashSet<string> Fillers =
        ["um", "uh", "erm", "er", "ah", "hmm", "like", "you", "know", "i", "mean", "so", "well", "basically", "actually", "just", "kind", "sort",
         "okay", "ok", "alright"];

    private static readonly HashSet<string> Conjunctions = ["and", "or"];

    private static readonly HashSet<string> LayoutWords =
        ["bullet", "point", "points", "new", "paragraph", "line", "numbered", "list", "number", "next", "item", "heading", "title"];

    private static readonly HashSet<string> NumberWords =
    [
        "zero", "oh", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
        "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety", "hundred", "thousand",
        "million", "billion", "first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth",
        "ninth", "tenth", "percent", "dollar", "dollars", "point", "half", "quarter", "a.m", "am", "pm",
        "and", "euro", "euros", "pound", "pounds", "cents", "oclock",
    ];

    private static readonly string[] RetractionMarkers =
        ["actually", "no wait", "wait no", "wait", "no sorry", "scratch that", "make that", "i mean", "sorry", "rather", "correction"];

    public static GuardResult Check(string raw, string output, string cleanupLevel, IReadOnlyCollection<string> dictionaryTerms) =>
        Check(raw, output, cleanupLevel, dictionaryTerms.Select(term => new DictionaryEntry(term, [])).ToList());

    public static GuardResult Check(string raw, string output, string cleanupLevel, IReadOnlyList<DictionaryEntry> dictionary)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return GuardResult.Reject("empty output");
        }

        List<string> rawWords = Words(raw);
        List<string> outWords = Words(output);

        // "Here's the agenda for Monday:" is no preamble when the speaker opened that way too (4.1 · 62).
        if (output.Contains("```", StringComparison.Ordinal) ||
            PreambleOpenings.Any(opening => StartsWith(outWords, opening) && !StartsWith(rawWords, opening)))
        {
            return GuardResult.Reject("preamble or code fence");
        }

        if (outWords.Count == 0)
        {
            return GuardResult.Reject("no words in output");
        }

        // A code symbol nobody said ("/include" for "the slash command" is fine only if "slash" was
        // said and meant): more of it than the heard text holds, plus its names said aloud (ticket 31).
        foreach (char symbol in SpokenSymbols.CodeCharacters)
        {
            if (output.Count(c => c == symbol) > raw.Count(c => c == symbol) + SpokenSymbols.NamesSaid(rawWords, symbol))
            {
                return GuardResult.Reject($"invented symbol '{symbol}'");
            }
        }

        Dictionary<string, List<string>> heardAs = [];
        foreach (DictionaryEntry entry in dictionary)
        {
            string glued = string.Concat(Words(entry.Word));
            if (glued.Length > 0)
            {
                heardAs[glued] = entry.AlsoHeardAs.Select(phrase => string.Concat(Words(phrase))).Where(p => p.Length > 0).Prepend(glued).ToList();
            }
        }

        HashSet<string> terms = dictionary.SelectMany(entry => Words(entry.Word)).ToHashSet(StringComparer.Ordinal);

        (List<Run> deletions, List<string> insertions) = Align(rawWords, outWords);

        bool numberSpoken = rawWords.Any(IsNumberWord);
        bool numericOut = insertions.Any(HasDigit);
        bool layoutOut = output.Contains('\n');
        bool listOut = layoutOut && ListLine().IsMatch(output);
        bool verbatim = cleanupLevel == CleanupLevels.Verbatim;
        bool aggressive = cleanupLevel == CleanupLevels.Aggressive;
        HashSet<string> spoken = rawWords.ToHashSet(StringComparer.Ordinal);

        // A retraction moves a word: "tell Daniel... actually tell Elena" becomes "tell Elena".
        bool retracted = deletions.Any(run => run.HasRetraction);

        // Clean and Polished fix grammar (4.1 · 86): a word's form or a small grammar word may change.
        bool grammar = cleanupLevel is CleanupLevels.Standard || aggressive;
        List<string> dropped = deletions.SelectMany(run => run.Words).ToList();
        int grammarEdits = 0;
        int grammarAdded = 0;
        int grammarDropped = 0;
        HashSet<string> grammarDrops = [];
        if (grammar)
        {
            // "In do I, I first write" losing "In do I" (DoWhy, misheard): three small words in a row are
            // content, not a grammar slip, so a fix drops at most two together.
            foreach (Run run in deletions.Where(run => run.Words.Count <= MaxGrammarRun))
            {
                for (int i = 0; i < run.Words.Count; i++)
                {
                    if (IsGrammarDeletion(run.Words[i], run.Start + i, rawWords, insertions, outWords, layoutOut))
                    {
                        grammarDrops.Add(run.Words[i]);
                        grammarEdits++;
                        grammarDropped += GrammarWords.Contains(run.Words[i]) ? 1 : 0;
                    }
                }
            }
        }

        // Insertions: everything the model put in that the speaker did not say.
        int functionInsertions = 0;
        int repairs = 0;
        HashSet<string> repaired = [];
        foreach (string word in insertions)
        {
            // Tightening moves words around ("I was wondering if you could" -> "Could you"), which an
            // alignment sees as an insertion. A word the speaker did say is not an invention.
            if ((aggressive || retracted) && spoken.Contains(word))
            {
                continue;
            }

            if (HasDigit(word))
            {
                if (!numberSpoken)
                {
                    return GuardResult.Reject($"invented number '{word}'");
                }

                continue;
            }

            // A Dictionary term may only stand where the speaker said something close to it.
            if ((terms.Contains(word) || heardAs.ContainsKey(word)) && deletions.Any(run => SoundsLikeTerm(run, word, heardAs)))
            {
                continue;
            }

            // "type script" written "TypeScript": the words said, as one. The dropped run is let go
            // below for the same reason.
            if (deletions.Any(run => run.Words.Count > 1 && string.Concat(run.Words) == word))
            {
                continue;
            }

            if (grammar && IsGrammarInsertion(word, dropped, outWords))
            {
                grammarEdits++;
                grammarAdded += GrammarWords.Contains(word) ? 1 : 0;
                continue;
            }

            if (FunctionWords.Contains(word))
            {
                functionInsertions++;
                continue;
            }

            if (!verbatim && TryRepair(word, deletions, raw, output) is { } mended)
            {
                repairs++;
                repaired.Add(mended);
                continue;
            }

            return GuardResult.Reject($"invented word '{word}'");
        }

        if (functionInsertions > MaxInsertions)
        {
            return GuardResult.Reject("too many inserted words");
        }

        if (repairs > MaxRepairs)
        {
            return GuardResult.Reject("too many reworded words");
        }

        // "Ship it to the a today": small words a fix adds beyond the ones it swapped out stay as few
        // as the function words Light may add.
        if (grammarEdits > MaxGrammarEdits(rawWords.Count) || grammarAdded - grammarDropped > MaxInsertions)
        {
            return GuardResult.Reject("too many grammar changes");
        }

        HashSet<string> keptOutput = outWords.ToHashSet(StringComparer.Ordinal);

        if (!aggressive && !verbatim &&
            deletions.Count(run => run.Words is [var only] && Articles.Contains(only)) > MaxDroppedArticles + ListLine().Count(output))
        {
            return GuardResult.Reject("too many dropped words");
        }

        foreach (Run run in deletions)
        {
            List<string> judged = run.Words.Where(word => !repaired.Contains(word)).ToList();
            bool leadsIntoRetraction = deletions.Any(other =>
                other.HasRetraction && other.Start >= run.Start + run.Words.Count && other.Start - (run.Start + run.Words.Count) <= LeadInWords);
            GuardResult verdict = JudgeDeletion(
                run with { Words = judged, HasRetraction = run.HasRetraction || leadsIntoRetraction }, rawWords, keptOutput, numericOut || layoutOut, layoutOut, listOut, heardAs, outWords, verbatim, aggressive, output, grammarDrops);
            if (!verdict.Accepted)
            {
                return verdict;
            }
        }

        if (aggressive)
        {
            // Spoken layout commands are not content, so turning them into layout is not tightening.
            int contentWords = Math.Max(1, rawWords.Count - (layoutOut ? rawWords.Count(LayoutWords.Contains) : 0));
            double ratio = (double)outWords.Count / contentWords;
            if (ratio < AggressiveMinRatio || ratio > AggressiveMaxRatio)
            {
                return GuardResult.Reject($"length ratio {ratio:0.00} outside {AggressiveMinRatio}-{AggressiveMaxRatio}");
            }

            // A name or a number the speaker said stays, unless a retraction removed it.
            foreach (string token in ProtectedTokens(raw))
            {
                string normalised = Normalise(token);
                bool removedByRetraction = deletions.Any(run => run.HasRetraction && run.Words.Contains(normalised));
                if (normalised.Length > 0 && !GluedIn(outWords, normalised) && !removedByRetraction && !repaired.Contains(normalised))
                {
                    return GuardResult.Reject($"dropped '{token}'");
                }
            }
        }

        return GuardResult.Accept;
    }

    private static GuardResult JudgeDeletion(
        Run run,
        List<string> rawWords,
        HashSet<string> keptOutput,
        bool numericOut,
        bool layoutOut,
        bool listOut,
        Dictionary<string, List<string>> heardAs,
        List<string> outWords,
        bool verbatim,
        bool aggressive,
        string output,
        HashSet<string> grammarDrops)
    {
        if (run.Words.Count == 0)
        {
            return GuardResult.Accept;
        }

        // Digits for number words ("three thirty" -> "3:30"): the words the digits stand for.
        if (numericOut && run.Words.All(IsNumberWord))
        {
            return GuardResult.Accept;
        }

        // "bullet point", "new paragraph", "heading": spoken layout commands, once the output has the
        // layout. In a list, the "and" before its last item goes too ("and third send", "and keep"):
        // it joined that item, which is now a line of its own.
        if (layoutOut && run.Words.All(word => LayoutWords.Contains(word) || IsNumberWord(word) || (listOut && Conjunctions.Contains(word))))
        {
            return GuardResult.Accept;
        }

        // "slash research" -> "/research", "literal slash" -> "slash": a Spoken symbol's name gave way to
        // its character, which holds at Word for word too. Not where the name was talked about ("the
        // slash command"): there the word must stay (ticket 31).
        if (IsSpokenSymbol(run, rawWords, output))
        {
            return GuardResult.Accept;
        }

        // "blue peak" -> "Bluepeak": a run that, glued, is a Dictionary term now in the output.
        string gluedRun = string.Concat(run.Words);
        if (heardAs.Values.Any(heard => heard.Contains(gluedRun)) ||
            (run.Words.Count > 1 && outWords.Contains(gluedRun)) ||
            outWords.Any(word => heardAs.ContainsKey(word) && SoundsLikeTerm(run, word, heardAs)))
        {
            return GuardResult.Accept;
        }

        if (verbatim)
        {
            return GuardResult.Reject($"word for word, but '{string.Join(' ', run.Words)}' was removed");
        }

        if (run.HasRetraction && run.Words.Count <= MaxRetractedRun)
        {
            return GuardResult.Accept;
        }

        if (aggressive)
        {
            return GuardResult.Accept;
        }

        // Light and standard: fillers, repeats, a false start, a list's "and" that became a comma and
        // a lone article (counted against a limit in Check).
        if (IsFalseStart(run, rawWords))
        {
            return GuardResult.Accept;
        }

        foreach (string word in run.Words)
        {
            bool filler = (Fillers.Contains(word) || IsHedgeOf(word, run)) && run.Words.Count <= 4;
            bool repeat = keptOutput.Contains(word) && run.Words.Count <= 2 && IsAdjacentRepeat(run, rawWords);
            bool comma = Conjunctions.Contains(word) && keptOutput.Contains(word) && run.Words.Count == 1;
            bool article = Articles.Contains(word) && run.Words.Count == 1;
            bool grammarDrop = grammarDrops.Contains(word) && run.Words.Count <= MaxGrammarRun;
            if (!filler && !repeat && !comma && !article && !grammarDrop)
            {
                return GuardResult.Reject($"dropped '{word}'");
            }
        }

        return GuardResult.Accept;
    }

    /// <summary>A dropped run made only of Spoken symbol names, none of them right after "the", "a" or
    /// the like, whose character the output now holds; or a lone "literal".</summary>
    private static bool IsSpokenSymbol(Run run, List<string> rawWords, string output)
    {
        if (!run.Words.All(SpokenSymbols.TableWords.Contains))
        {
            return false;
        }

        for (int k = run.Start; k < run.Start + run.Words.Count; k++)
        {
            if (k > 0 && SpokenSymbols.Determiners.Contains(rawWords[k - 1]))
            {
                return false;
            }
        }

        return run.Words.All(word => word == SpokenSymbols.Escape) ||
               SpokenSymbols.CharactersFor(run.Words).Any(character => output.Contains(character, StringComparison.Ordinal));
    }

    /// <summary>The "of" in "kind of" and "sort of".</summary>
    private static bool IsHedgeOf(string word, Run run)
    {
        int at = run.Words.IndexOf(word);
        return word == "of" && at > 0 && run.Words[at - 1] is "kind" or "sort";
    }

    private static bool IsAdjacentRepeat(Run run, List<string> rawWords)
    {
        int before = run.Start - 1;
        int after = run.Start + run.Words.Count;
        string first = run.Words[0];
        int count = run.Words.Count;

        // "if the, if the server": the whole run said twice in a row.
        bool twice = (run.Start >= count && rawWords.Skip(run.Start - count).Take(count).SequenceEqual(run.Words)) ||
                     rawWords.Skip(after).Take(count).SequenceEqual(run.Words);
        return twice || (before >= 0 && rawWords[before] == first) || (after < rawWords.Count && rawWords[after] == first);
    }

    /// <summary>"Most of it was m most of it made sense": a short run the speaker abandoned and
    /// started again, so the word right after it is the run's first word.</summary>
    private static bool IsFalseStart(Run run, List<string> rawWords)
    {
        int after = run.Start + run.Words.Count;
        if (run.Words.Count is < 2 or > 6)
        {
            return false;
        }

        bool restartsAfter = after < rawWords.Count && rawWords[after] == run.Words[0];

        // The alignment may keep the first attempt and drop the second: the run then ends with the
        // two words just before it.
        bool repeatsBefore = run.Start >= 2 && run.Words.Count >= 3 &&
                             run.Words[^2] == rawWords[run.Start - 2] && run.Words[^1] == rawWords[run.Start - 1];
        return restartsAfter || repeatsBefore;
    }

    /// <summary>A word the model wrote that is a letter or two off a word the speaker said and the
    /// model dropped: the recogniser's slip, mended. Or an acronym in capitals that ends a letter or
    /// two past a capitalised one the model dropped ("SQ" to "SQL"): one the recogniser cut short,
    /// completed. Returns the dropped word, or null.</summary>
    private static string? TryRepair(string word, List<Run> deletions, string raw, string output)
    {
        IEnumerable<string> dropped = deletions.SelectMany(run => run.Words);
        if (word.Length >= MinRepairLength &&
            dropped.FirstOrDefault(said => said.Length >= MinRepairLength && said != word && EditDistance(said, word) <= MaxRepairDistance &&
                                           !IsSpellingVariant(said, word)) is { } mended)
        {
            return mended;
        }

        if (!Acronyms(output).Contains(word))
        {
            return null;
        }

        HashSet<string> rawAcronyms = Acronyms(raw);
        return dropped.FirstOrDefault(said =>
            rawAcronyms.Contains(said) && word.StartsWith(said, StringComparison.Ordinal) && word.Length - said.Length <= MaxAcronymCompletion);
    }

    /// <summary>The words of <paramref name="text"/> written in capitals, two letters or more, lower-cased.</summary>
    private static HashSet<string> Acronyms(string text) =>
        AcronymPattern().Matches(text).Select(match => match.Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);

    /// <summary>True when <paramref name="glued"/> is one word of the output, or a few in a row run
    /// together: "3:30" is the words "3" and "30", "I'll" is "i" and "will", "Jean-Luc" is "jean" and "luc".</summary>
    private static bool GluedIn(List<string> outWords, string glued)
    {
        for (int start = 0; start < outWords.Count; start++)
        {
            string joined = string.Empty;
            for (int k = start; k < outWords.Count && k - start < 4 && joined.Length < glued.Length; k++)
            {
                joined += outWords[k];
                if (joined == glued)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool StartsWith(List<string> words, string[] opening) =>
        words.Count >= opening.Length && words.Take(opening.Length).SequenceEqual(opening, StringComparer.Ordinal);

    /// <summary>True when some word, or some run of up to three adjacent words, of the dropped span
    /// sounds like the Dictionary term (or like something it is "also heard as").</summary>
    private static bool SoundsLikeTerm(Run run, string term, Dictionary<string, List<string>> heardAs)
    {
        List<string> candidates = heardAs.TryGetValue(term, out List<string>? known) ? known : [term];
        for (int start = 0; start < run.Words.Count; start++)
        {
            string glued = string.Empty;
            for (int length = 1; length <= 3 && start + length <= run.Words.Count; length++)
            {
                glued += run.Words[start + length - 1];
                if (candidates.Any(candidate => EditDistance(glued, candidate) <= Math.Max(2, candidate.Length / 3)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static int EditDistance(string a, string b)
    {
        int[] previous = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; i <= a.Length; i++)
        {
            int[] current = new int[b.Length + 1];
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int substitution = previous[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1);
                current[j] = Math.Min(substitution, Math.Min(previous[j] + 1, current[j - 1] + 1));
            }

            previous = current;
        }

        return previous[b.Length];
    }

    private static bool IsNumberWord(string word) => NumberWords.Contains(word) || HasDigit(word);

    private static bool HasDigit(string word) => word.Any(char.IsDigit);

    /// <summary>The capitalised (not sentence-opening) and numeric tokens of the raw text.</summary>
    private static IEnumerable<string> ProtectedTokens(string raw)
    {
        string[] tokens = raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool sentenceStart = true;
        foreach (string token in tokens)
        {
            string letters = Regex.Replace(token.Replace('’', '\''), @"[^\p{L}\p{N}']", string.Empty);
            bool isNumeric = letters.Any(char.IsDigit);
            // "I" and "I'll", "I'm": the pronoun, not a name.
            bool isCapitalised = letters.Length > 1 && char.IsUpper(letters[0]) && !sentenceStart && !letters.StartsWith("I'", StringComparison.Ordinal);
            if (letters.Length > 0 && (isNumeric || isCapitalised))
            {
                yield return letters;
            }

            sentenceStart = token.EndsWith('.') || token.EndsWith('?') || token.EndsWith('!');
        }
    }

    /// <summary>Lower-cased words: punctuation gone, contractions spelled out, apostrophes dropped.</summary>
    internal static List<string> Words(string text)
    {
        string spelled = text.ToLowerInvariant().Replace('’', '\'');

        // "p.m." and "PM" are one word, however the rules or the model write it.
        spelled = Meridiem().Replace(spelled, "${letter}m");
        spelled = spelled.Replace("won't", "will not").Replace("can't", "can not").Replace("cannot", "can not").Replace("ain't", "is not");
        spelled = ContractionPattern().Replace(spelled, match => match.Value switch
        {
            "n't" => " not",
            "'ve" => " have",
            "'ll" => " will",
            "'re" => " are",
            "'m" => " am",
            _ => match.Value,
        });
        spelled = PronounIs().Replace(spelled, "${pronoun} is");
        spelled = spelled.Replace("'", string.Empty);

        StringBuilder cleaned = new(spelled.Length);
        foreach (char c in spelled)
        {
            cleaned.Append(char.IsLetterOrDigit(c) ? c : ' ');
        }

        // The Formal Style's word swaps (ticket 56) count as the same words, so a model that makes
        // them itself ("yeah" as "yes") is not taken to have invented one.
        return cleaned.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(word => FormalSpelling.TryGetValue(word, out string[]? formal) ? formal : [word])
            .ToList();
    }

    private static readonly Dictionary<string, string[]> FormalSpelling = new(StringComparer.Ordinal)
    {
        ["yeah"] = ["yes"],
        ["yep"] = ["yes"],
        ["yup"] = ["yes"],
        ["nope"] = ["no"],
        ["nah"] = ["no"],
        ["gonna"] = ["going", "to"],
        ["wanna"] = ["want", "to"],
        ["gotta"] = ["have", "to"],
        ["kinda"] = ["kind", "of"],
        ["sorta"] = ["sort", "of"],
    };

    /// <summary>"it's" and the like, which Formal writes "it is".</summary>
    [GeneratedRegex(@"\b(?<pronoun>it|that|there|here|what|who|where|how|he|she|when|why|this)'s\b")]
    private static partial Regex PronounIs();

    private static string Normalise(string token) => string.Concat(Words(token));

    /// <summary>Words of <paramref name="raw"/> missing from the output (grouped into runs), and
    /// words of the output missing from <paramref name="raw"/>, by longest common subsequence.</summary>
    private static (List<Run> Deletions, List<string> Insertions) Align(List<string> raw, List<string> output)
    {
        int n = raw.Count;
        int m = output.Count;
        int[,] lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                lcs[i, j] = raw[i] == output[j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
            }
        }

        List<string> insertions = [];
        bool[] rawKept = new bool[n];
        int a = 0;
        int b = 0;
        while (a < n && b < m)
        {
            if (raw[a] == output[b])
            {
                rawKept[a] = true;
                a++;
                b++;
            }
            else if (lcs[a + 1, b] >= lcs[a, b + 1])
            {
                a++;
            }
            else
            {
                insertions.Add(output[b]);
                b++;
            }
        }

        while (b < m)
        {
            insertions.Add(output[b++]);
        }

        List<Run> runs = [];
        for (int i = 0; i < n; i++)
        {
            if (rawKept[i])
            {
                continue;
            }

            int start = i;
            List<string> words = [];
            while (i < n && !rawKept[i])
            {
                words.Add(raw[i]);
                i++;
            }

            i--;
            runs.Add(new Run(start, words, ContainsMarker(raw, start, words.Count)));
        }

        return (runs, insertions);
    }

    private static bool ContainsMarker(List<string> raw, int start, int count)
    {
        string span = string.Join(' ', raw.Skip(start).Take(count));
        return RetractionMarkers.Any(marker => ($" {span} ").Contains($" {marker} ", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"(?<=\w)n't|'ve|'ll|'re|'m")]
    private static partial Regex ContractionPattern();

    [GeneratedRegex(@"^\s*(?:\d+[.)]|[-*])\s", RegexOptions.Multiline)]
    private static partial Regex ListLine();

    [GeneratedRegex(@"\b\p{Lu}{2,}\b")]
    private static partial Regex AcronymPattern();

    [GeneratedRegex(@"\b(?<letter>[ap])\.\s?m\b\.?")]
    private static partial Regex Meridiem();

    private sealed record Run(int Start, List<string> Words, bool HasRetraction);
}
