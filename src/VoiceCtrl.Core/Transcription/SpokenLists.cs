using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// A list the speaker spelled out with ordinals ("first ... second ... and third ...") or numbers
/// ("one, ... two, ... three, ...") becomes a numbered list, in code (tickets 55 and 20). Either
/// engine usually lays it out already, but a small model sometimes keeps the words, writes them one a
/// line, or has its answer refused, and the speaker asked for a list in every app. Only a "first" or
/// "one" opening a clause (the text's start or after a punctuation mark) and a "second" or "two" after
/// it start a list, so "the first and second quarter" or "first of all, the second draft" stay as they
/// are. A number also needs its comma ("one, buy a cake"): "one book" or "table for one, two" is not
/// an item.
/// </summary>
internal static partial class SpokenLists
{
    private const int MaxItemWords = 20;

    /// <summary>How many markers make a list without their commas or with "first" mid-clause.</summary>
    private const int MinLooseItems = 3;

    /// <summary>Words after which "first" or "one" is part of a phrase ("at first", "in one week").</summary>
    private static readonly HashSet<string> NotAListOpener = new(StringComparer.OrdinalIgnoreCase)
    {
        "at", "in", "on", "for", "by", "of", "with", "from",
    };

    private static readonly string[][] Sequences =
    [
        ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"],
        ["one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten"],
        // Gemini sometimes writes the numbers as digits but keeps the list in its sentence: "on the way
        // home? 1. Milk 2. Eggs 3. Bread".
        ["1", "2", "3", "4", "5", "6", "7", "8", "9", "10"],
    ];

    public static string Format(string text) =>
        string.Join('\n', OrdinalLines(text.Split('\n')).Select(InlineList));

    /// <summary>The sequence <paramref name="word"/> opens ("first" or "one"), or null.</summary>
    private static string[]? SequenceStartedBy(string word) =>
        Sequences.FirstOrDefault(sequence => sequence[0].Equals(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>"First, update the page" / "second, send the report" on lines of their own, bulleted or not.</summary>
    private static List<string> OrdinalLines(string[] lines)
    {
        List<string> result = [.. lines];
        for (int start = 0; start < result.Count; start++)
        {
            if (OrdinalLine().Match(result[start]) is not { Success: true } opening ||
                SequenceStartedBy(opening.Groups["ordinal"].Value) is not { } sequence)
            {
                continue;
            }

            int count = 0;
            while (start + count < result.Count && count < sequence.Length &&
                   OrdinalLine().Match(result[start + count]) is { Success: true } line &&
                   line.Groups["ordinal"].Value.Equals(sequence[count], StringComparison.OrdinalIgnoreCase))
            {
                count++;
            }

            if (count < 2)
            {
                continue;
            }

            for (int i = 0; i < count; i++)
            {
                string item = Item(OrdinalLine().Match(result[start + i]).Groups["item"].Value);
                result[start + i] = $"{i + 1}. {item}";
            }

            start += count - 1;
        }

        return result;
    }

    /// <summary>"Two things: first, X, and second, Y. Thanks." in one line.</summary>
    private static string InlineList(string line)
    {
        if (ListItem().IsMatch(line))
        {
            return line;
        }

        List<Match> markers = Markers(line, numbersNeedComma: true);

        // Three in a row are a list even when the speech model dropped their commas ("the agenda for
        // Monday: one budget review, two hiring plan, three the office move") or ran "first" on from
        // the lead-in ("The next steps are first update ..."): owner, 4.1 · 63.
        if (markers.Count < 2 && Markers(line, numbersNeedComma: false, looseFirst: true) is { Count: >= MinLooseItems } loose)
        {
            markers = loose;
        }

        // "Three things for my trip, one book the hotel, two ..., three ...": the count said first
        // makes the numbers items even without their commas, when exactly that many follow.
        if (markers.Count < 2 && AnnouncedCount().Match(line) is { Success: true } announced)
        {
            markers = Markers(line, numbersNeedComma: false);
            int count = Array.IndexOf(Sequences[1], announced.Groups["count"].Value.ToLowerInvariant()) + 1;
            if (markers.Count != count || markers[0].Index < announced.Index + announced.Length)
            {
                return line;
            }
        }

        if (markers.Count < 2)
        {
            return line;
        }

        // The last item runs to the end of its sentence; whatever follows starts a new line.
        int lastStart = markers[^1].Index + markers[^1].Length;
        Match sentenceEnd = SentenceEnd().Match(line, lastStart);
        int listEnd = sentenceEnd.Success ? sentenceEnd.Index : line.Length;

        List<string> items = [];
        for (int i = 0; i < markers.Count; i++)
        {
            int from = markers[i].Index + markers[i].Length;
            int to = i + 1 < markers.Count ? markers[i + 1].Index : listEnd;
            string item = Item(line[from..to]);
            int words = item.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            if (words == 0 || words > MaxItemWords)
            {
                return line;
            }

            items.Add($"{i + 1}. {item}");
        }

        // A question or an exclamation keeps its own mark above the list ("on the way home?").
        string leadIn = line[..markers[0].Index].TrimEnd().TrimEnd(',', ';', ':', '.').TrimEnd();
        string rest = sentenceEnd.Success ? line[(sentenceEnd.Index + sentenceEnd.Length)..].Trim() : string.Empty;
        IEnumerable<string> parts = (leadIn.Length > 0 ? [leadIn.EndsWith('?') || leadIn.EndsWith('!') ? leadIn : leadIn + ":"] : Array.Empty<string>())
            .Concat(items)
            .Concat(rest.Length > 0 ? [InlineList(rest)] : Array.Empty<string>());
        return string.Join('\n', parts);
    }

    /// <summary>The markers of one list in order ("first", "second" or "one", "two"), each after the last.
    /// With <paramref name="looseFirst"/>, a "first" or "one" may follow a plain word ("the steps are
    /// first", "we need one"), though not "the first", "at first" or "in one".</summary>
    private static List<Match> Markers(string line, bool numbersNeedComma, bool looseFirst = false)
    {
        List<Match> markers = [];
        string[]? sequence = null;
        foreach (Match marker in OrdinalMarker().Matches(line))
        {
            string word = marker.Groups["ordinal"].Value;
            bool first = markers.Count == 0;
            string[]? candidate = first ? SequenceStartedBy(word) : sequence;
            if (candidate is null ||
                !word.Equals(candidate[markers.Count], StringComparison.OrdinalIgnoreCase) ||
                (numbersNeedComma && candidate == Sequences[1] && !marker.Groups["comma"].Success) ||
                (first && marker.Groups["joiner"].Success) ||
                (marker.Groups["loose"].Success &&
                 !(looseFirst && first && !NotAListOpener.Contains(WordBefore(line, marker)) && !SpokenSymbols.Determiners.Contains(WordBefore(line, marker)))) ||
                (!first && marker.Index < markers[^1].Index + markers[^1].Length))
            {
                continue;
            }

            sequence = candidate;
            markers.Add(marker);
            if (markers.Count == sequence.Length)
            {
                break;
            }
        }

        // The speech model writes a spoken list as "Notes for the review 1. Check the budget 2. Send
        // the slides" (4.1 · 40), so a first digit may follow a plain word too; but the same word before
        // each number makes them labels ("section 1. ... section 2."), not a list.
        if (markers.Count > 1 && markers[0].Groups["spaced"].Success)
        {
            string label = WordBefore(line, markers[0]);
            if (markers.Skip(1).Any(marker => WordBefore(line, marker).Equals(label, StringComparison.OrdinalIgnoreCase)))
            {
                return [];
            }
        }

        return markers;
    }

    private static string WordBefore(string line, Match marker) => WordBeforePattern().Match(line[..marker.Index]).Value;

    /// <summary>An item without the commas and "and" that joined it to the next, with a capital.</summary>
    private static string Item(string text)
    {
        string item = TrailingJoiner().Replace(text.Trim(), string.Empty).Trim().TrimEnd('.', ',', ';').Trim();
        return item.Length == 0 ? item : char.ToUpperInvariant(item[0]) + item[1..];
    }

    [GeneratedRegex(@"^\s*(?:\d+[.)]|[-*•])\s")]
    private static partial Regex ListItem();

    private const string OrdinalWords = "first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth";
    private const string NumberWords = "one|two|three|four|five|six|seven|eight|nine|ten";

    // A bullet may come first when its ordinal has a comma: Flash-Lite writes "- First, update the page"
    // (4.1 · 69), while "- first item" said as "dash first item" is the speaker's own bullet.
    [GeneratedRegex(
        @"^\s*(?:[-*•]\s+(?:(?<ordinal>" + OrdinalWords + @")\b|(?<ordinal>" + NumberWords + @"))[,:]|" +
        @"(?<ordinal>" + OrdinalWords + @")\b[,:]?|(?<ordinal>" + NumberWords + @")[,:])\s+(?<item>\S.*)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex OrdinalLine();

    /// <summary>An ordinal or a number opening a clause: at the start, after a punctuation mark, or (for
    /// the second and later) after "and" or "then". "First of all" is a phrase, not a list. A number
    /// notes the comma or colon that sets it off ("one, buy a cake"); without one, "one is that" and
    /// "one of them" are never items. A digit always has its mark ("1." "2,"); one after a plain word
    /// is noted as spaced, so <see cref="Markers"/> can tell "review 1. Check" from "section 1.". A word
    /// after a plain word is noted as loose, and only <see cref="Markers"/>' looseFirst takes it. The
    /// space after a marker is left for the next one, which may need it.</summary>
    [GeneratedRegex(
        @"(?:(?:^|(?<=[,;:.!?])\s*|\s+(?<joiner>and\s+then|and|then)\s+|(?<loose>(?<=\w)\s+))" +
        @"(?:(?<ordinal>first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)\b(?!\s+of\b)[,:]?|" +
        @"(?<ordinal>one|two|three|four|five|six|seven|eight|nine|ten)(?:(?<comma>[,:])|\b(?!\s+(?:is|was|of|or|more)\b)))|" +
        @"(?:(?<=^|[,;:.!?])\s*|(?<spaced>(?<=\w)\s+))(?<ordinal>10|[1-9])(?<comma>[.,):]))(?=\s+\S)",
        RegexOptions.IgnoreCase)]
    private static partial Regex OrdinalMarker();

    /// <summary>"three things", "two quick questions": the speaker counting the items to come.</summary>
    [GeneratedRegex(
        @"\b(?<count>two|three|four|five|six|seven|eight|nine|ten)\s+(?:\w+\s+)?(?:things|items|points|steps|tasks|reasons|questions|options|ideas|issues|topics)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex AnnouncedCount();

    [GeneratedRegex(@"[.!?](?=\s|$)")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\w+(?=\W*$)")]
    private static partial Regex WordBeforePattern();

    [GeneratedRegex(@"(?:[,;]?\s*\b(?:and\s+then|and|then)\s*)$|[,;]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex TrailingJoiner();
}
