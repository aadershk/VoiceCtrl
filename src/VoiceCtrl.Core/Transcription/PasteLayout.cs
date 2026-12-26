using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// The last step before a Transcription is pasted (ticket 55): the parts of each app kind's layout
/// that a rule settles for certain, done in code on either engine's text so Online and Offline agree.
/// It moves line breaks and punctuation; the only words it takes out are a spelled-out list's
/// "first ... and second" or "one ... two" (now its numbers), and, at Standard and Aggressive only,
/// an opening "So," or "Okay so" and a "like" or "you know" set off as a filler.
/// An email's greeting and sign-off go on their own lines, a list is set off from the text around
/// it, a chat message reads like a typed text (ticket 59), and no Markdown hard break (two trailing spaces)
/// reaches the app. Then the app's Style (<see cref="StyleRules"/>).
/// </summary>
internal static partial class PasteLayout
{
    /// <summary>A lead-in this short ("It should:") reads better on its sentence's line.</summary>
    private const int MinOwnLineLeadInWords = 4;

    /// <param name="isOrdinaryWord">For Very casual: whether a lower-case word is ordinary English,
    /// not a name, so it may start a sentence in lower case. Null keeps every capital.</param>
    public static string Finish(string text, PromptContext context, Func<string, bool>? isOrdinaryWord = null)
    {
        string laidOut = Tidy(text);
        if (laidOut.Length == 0)
        {
            return laidOut;
        }

        if (context.CleanupLevel is CleanupLevels.Standard or CleanupLevels.Aggressive)
        {
            laidOut = WithoutOpeningFiller(laidOut);
        }

        laidOut = WithoutFillers(laidOut, context.CleanupLevel, isOrdinaryWord);

        laidOut = SpokenLists.Format(laidOut);
        laidOut = LeadInsOnTheirOwnLines(laidOut);
        if (context.EmailLayout)
        {
            laidOut = EmailParts(laidOut);
        }

        // A work chat's paragraphs too: its sign-off after a list was left to the model, which dropped
        // the blank line when 4.1 · 86 grew its examples.
        if (context.EmailLayout || FormattingHintMapper.IsParagraphs(context.FormattingHint) || context.Chat == ChatLayout.Paragraphs)
        {
            laidOut = ListsSetOff(laidOut);
        }

        if (context.Chat != ChatLayout.None)
        {
            laidOut = ChatParagraphs(laidOut, context.Chat, isOrdinaryWord);
        }

        // On the finished layout: the Style changes capitals, closing punctuation and register.
        if (context.Style is { } style)
        {
            laidOut = StyleRules.Apply(laidOut, style, context.CleanupLevel, isOrdinaryWord);
        }

        // An email address is written in lower case; the speech model and the built-in names list
        // capitalise its parts ("Sara.Jones@Gmail.com", 4.1 · 63), and a sentence start or Style may too.
        laidOut = EmailAddress().Replace(laidOut, match => match.Value.ToLowerInvariant());

        // Last: a slash command and a terminal line read as typed, whatever the Style did (ticket 31).
        return SpokenSymbolRules.FinishCommands(laidOut, context.Terminal, context.SpokenSymbols);
    }

    /// <summary>Flash-Lite (4.1 · 69) breaks a short prompt or note into a line or paragraph a sentence; in an
    /// AI tool or a plain app, where no layout of its own applies, a text this short is one block, its list
    /// kept. Not when the speaker asked for a break: <paramref name="said"/> holds what was said.</summary>
    internal static string ShortTextAsOneBlock(string text, string said, PromptContext context, Func<string, bool>? isOrdinaryWord)
    {
        bool ownLayout = context.Chat != ChatLayout.None || context.EmailLayout || FormattingHintMapper.IsParagraphs(context.FormattingHint);
        int words = text.Split((char[])[' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Length;
        return ownLayout || words > MaxOneBlockWords || SaidABreak().IsMatch(said)
            ? text
            : ChatParagraphs(Tidy(text), ChatLayout.OneParagraph, isOrdinaryWord);
    }

    /// <summary>A short prompt or message; a longer text keeps the model's paragraphs.</summary>
    private const int MaxOneBlockWords = 60;

    [GeneratedRegex(@"\b(?:new|next)\s+(?:line|paragraph)\b|\bline\s+break\b|\bskip\s+a\s+line\b", RegexOptions.IgnoreCase)]
    private static partial Regex SaidABreak();

    /// <summary>A chat message reads like a typed text (ticket 59, owner): a personal chat's is one
    /// paragraph, a work chat's keeps the breaks between its topics. A line the model broke off is
    /// joined back into its paragraph; a list keeps its lines.</summary>
    private static string ChatParagraphs(string text, ChatLayout layout, Func<string, bool>? isOrdinaryWord)
    {
        string blocks = layout == ChatLayout.OneParagraph ? BlankLines().Replace(text, "\n") : text;
        return string.Join("\n\n", blocks.Split("\n\n").Select(block =>
        {
            List<string> lines = [.. block.Split('\n')];
            for (int i = lines.Count - 2; i >= 0; i--)
            {
                if (!IsListItem(lines[i]) && !IsListItem(lines[i + 1]) && lines[i].Trim().Length > 0)
                {
                    lines[i] = JoinLines(lines[i], lines[i + 1], isOrdinaryWord);
                    lines.RemoveAt(i + 1);
                }
            }

            return string.Join('\n', lines);
        }));
    }

    /// <summary>Two lines as one sentence run: after a full stop as they are; after a comma or a
    /// greeting line ("Hey Emma") the next line went on the same sentence, so its capital was only
    /// the line's; any other line ended a sentence the model left unpunctuated.</summary>
    private static string JoinLines(string previous, string next, Func<string, bool>? isOrdinaryWord)
    {
        previous = previous.TrimEnd();
        next = next.TrimStart();
        if (next.Length == 0)
        {
            return previous;
        }

        char last = previous[^1];
        return last is '.' or '!' or '?' or ':' or ';' or '…' ? previous + " " + next
            : last == ',' ? previous + " " + Continuing(next, isOrdinaryWord)
            : GreetingLine().IsMatch(previous) ? previous + ", " + Continuing(next, isOrdinaryWord)
            : previous + ". " + next;
    }

    /// <summary>The next line's first word in lower case when it is an ordinary word; "I" and names keep
    /// their capitals, and without the word list every capital stays.</summary>
    private static string Continuing(string next, Func<string, bool>? isOrdinaryWord)
    {
        string word = FirstWord().Match(next).Value;
        bool keep = isOrdinaryWord is null || word.Length == 0 || word == "I" || word.StartsWith("I'", StringComparison.Ordinal) ||
                    word.Skip(1).Any(char.IsUpper) || !isOrdinaryWord(word.ToLowerInvariant());
        return keep ? next : char.ToLowerInvariant(next[0]) + next[1..];
    }

    private static string Tidy(string text)
    {
        string lines = string.Join('\n', text.Replace("\r\n", "\n").Split('\n').Select(line => line.TrimEnd()));
        return ExtraBlankLines().Replace(lines, "\n\n").Trim();
    }

    /// <summary>"The build is done. Two things:" above a list becomes two lines, so the list's
    /// lead-in sits right above it.</summary>
    private static string LeadInsOnTheirOwnLines(string text)
    {
        List<string> lines = [.. text.Split('\n')];
        for (int i = lines.Count - 2; i >= 0; i--)
        {
            if (!IsListItem(lines[i]) && IsListItem(lines[i + 1]) && lines[i].EndsWith(':') &&
                LastSentenceStart().Match(lines[i]) is { Success: true } boundary &&
                lines[i][boundary.Index..].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= MinOwnLineLeadInWords)
            {
                lines[i] = lines[i][..boundary.Index].TrimEnd() + "\n" + lines[i][boundary.Index..];
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>A blank line before a list (or its lead-in) and after it, as in an email or a document.</summary>
    private static string ListsSetOff(string text)
    {
        List<string> lines = [.. text.Split('\n')];
        for (int i = 1; i < lines.Count; i++)
        {
            bool startsList = IsListItem(lines[i]) && !IsListItem(lines[i - 1]);
            int blockStart = startsList && lines[i - 1].EndsWith(':') ? i - 1 : i;
            if (startsList && blockStart > 0 && lines[blockStart - 1].Length > 0)
            {
                lines.Insert(blockStart, string.Empty);
                i++;
            }

            bool endsList = IsListItem(lines[i - 1]) && !IsListItem(lines[i]);
            if (endsList && lines[i].Length > 0)
            {
                lines.Insert(i, string.Empty);
                i++;
            }
        }

        return string.Join('\n', lines);
    }

    /// <summary>The greeting and the sign-off on their own lines, the sender's name under the sign-off.
    /// Only words the speaker said: an email with neither is left as it is.</summary>
    private static string EmailParts(string text)
    {
        string? greeting = null;
        string body = text;

        if (Greeting().Match(body) is { Success: true } hello)
        {
            greeting = hello.Groups["words"].Value + (hello.Groups["mark"].Value == "!" ? "!" : ",");
            body = Capitalise(hello.Groups["rest"].Value);
        }

        string? signOff = null;
        if (SignOff().Match(body) is { Success: true } bye && bye.Index > 0)
        {
            string name = bye.Groups["name"].Value;
            signOff = name.Length > 0
                ? bye.Groups["words"].Value + ",\n" + name
                : bye.Groups["words"].Value + bye.Groups["mark"].Value;
            body = body[..bye.Index].TrimEnd();
        }

        if (body.Length == 0)
        {
            return text;
        }

        body = ParagraphsOfLines(body);

        return string.Join("\n\n", new[] { greeting, body, signOff }.Where(part => part is not null));
    }

    /// <summary>An email's paragraphs are blocks between blank lines; a body written a sentence a line
    /// is joined back into its paragraph. A list and the lead-in above it keep their lines.</summary>
    private static string ParagraphsOfLines(string body) =>
        string.Join("\n\n", body.Split("\n\n").Select(block =>
        {
            List<string> lines = [.. block.Split('\n')];
            for (int i = lines.Count - 2; i >= 0; i--)
            {
                bool leadIn = i + 2 < lines.Count && IsListItem(lines[i + 2]);
                if (!IsListItem(lines[i]) && !IsListItem(lines[i + 1]) && !leadIn)
                {
                    lines[i] += " " + lines[i + 1];
                    lines.RemoveAt(i + 1);
                }
            }

            return string.Join('\n', lines);
        }));

    /// <summary>"So," "Well," "Okay so" opening the text: a filler, not the first word of the message.
    /// "So far" and "So the plan is" stay, since without the comma "so" can belong to the sentence.</summary>
    private static string WithoutOpeningFiller(string text)
    {
        Match filler = OpeningFiller().Match(text);
        string rest = text[filler.Length..];
        return filler.Success && rest.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2 ? Capitalise(rest) : text;
    }

    /// <summary>"like" and "you know" set off by commas are fillers (ticket 20), and so is "like" before an
    /// amount after "in", "for", "took" ("in like five minutes") or before "so", "really" after "is"
    /// ("it's like so sad"). Either engine leaves one in now and
    /// then, most often in a chat. "I like it", "like chips and dip" and "you know what" have no such
    /// commas and stay. Only at Standard and Aggressive; Offline also runs it before Smart cleanup.</summary>
    internal static string WithoutFillers(string text, string cleanupLevel, Func<string, bool>? isOrdinaryWord)
    {
        if (cleanupLevel is not (CleanupLevels.Standard or CleanupLevels.Aggressive))
        {
            return text;
        }

        text = SentenceOpeningFiller().Replace(text, filler => filler.Groups["next"].Value.ToUpperInvariant());
        text = MidSentenceFiller().Replace(text, filler =>
        {
            string previous = filler.Groups["previous"].Value;
            return previous + (KeepsComma(previous, filler.Groups["next"].Value, isOrdinaryWord) ? ", " : " ");
        });
        text = ClosingFiller().Replace(text, string.Empty);
        text = JoinedFiller().Replace(text, "${before} ");
        text = IntensifyingLike().Replace(text, "${before} ");
        return ApproximateLike().Replace(text, "${before} ");
    }

    /// <summary>A comma stays where one would without the filler: before a new clause ("on Friday, when
    /// we meet") or after a name ("Hey Sam, what time"), never after "and", "but", "so".</summary>
    private static bool KeepsComma(string previous, string next, Func<string, bool>? isOrdinaryWord)
    {
        if (Joiner().IsMatch(previous))
        {
            return false;
        }

        string stem = previous.Split('\'', '’')[0];
        bool name = stem.Length > 0 && char.IsUpper(stem[0]) && stem != "I" && (isOrdinaryWord is null || !isOrdinaryWord(stem.ToLowerInvariant()));
        return name || ClauseOpener().IsMatch(next);
    }

    private static string Capitalise(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    [GeneratedRegex(@"\b[\w.+-]+@[\w-]+(?:\.[\w-]+)+\b")]
    private static partial Regex EmailAddress();

    [GeneratedRegex(@"^(?:(?:okay|ok|alright|well|so),\s+|(?:okay|ok|alright),?\s+so,?\s+)+", RegexOptions.IgnoreCase)]
    private static partial Regex OpeningFiller();

    /// <summary>"Like," or "You know," opening a sentence; the next letter takes the capital.</summary>
    [GeneratedRegex(@"(?<=^|[.!?][^\S\n]+|\n)(?:like|you know)(?:[^\S\n]*,[^\S\n]*(?:like|you know))*,[^\S\n]+(?<next>\p{L})?", RegexOptions.IgnoreCase)]
    private static partial Regex SentenceOpeningFiller();

    /// <summary>"It's, like, so sad", "on Friday, you know, when": a word, then one or more fillers between commas.</summary>
    [GeneratedRegex(@"(?<previous>[\p{L}\d'’]+)(?:[^\S\n]*,[^\S\n]*(?:like|you know))+[^\S\n]*,[^\S\n]*(?=(?<next>[\p{L}'’]+))", RegexOptions.IgnoreCase)]
    private static partial Regex MidSentenceFiller();

    /// <summary>", you know." closing a sentence or a line; the full stop stays. A question's "you know?" stays.</summary>
    [GeneratedRegex(@"[^\S\n]*,[^\S\n]*(?:like|you know)(?=[^\S\n]*(?:[.!]|\n|$))", RegexOptions.IgnoreCase)]
    private static partial Regex ClosingFiller();

    /// <summary>"so like, pack light", "and you know, it worked": a filler right after "so", "and", "but"
    /// that kept only its closing comma.</summary>
    [GeneratedRegex(@"\b(?<before>so|and|but|or|because)[^\S\n]+(?:like|you know),[^\S\n]*(?=\S)", RegexOptions.IgnoreCase)]
    private static partial Regex JoinedFiller();

    /// <summary>"It's like so sad", "the contract is like almost ready": both engines drop a filler's commas
    /// now and then and keep the word. "It's like so many others" is a comparison and stays.</summary>
    [GeneratedRegex(
        @"\b(?<before>is|was|are|were|am|be|been|[\p{L}]+['’](?:s|m|re))[^\S\n]+like[^\S\n]+" +
        @"(?=(?:so(?![^\S\n]+(?:many|much)\b)|really|totally|super|literally|almost)\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex IntensifyingLike();

    /// <summary>"in like five minutes", "took like an hour", "only like two people": "like" as "about".
    /// "feels like five years" and "like a dream" are comparisons and stay.</summary>
    [GeneratedRegex(
        @"\b(?<before>in|for|at|after|within|take|takes|took|wait|waited|only)[^\S\n]+like[^\S\n]+(?=\d|half\b|a[^\S\n]+(?:few|couple)\b|" +
        @"an?[^\S\n]+(?:second|minute|hour|day|week|month|year)s?\b|" +
        @"(?:one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve|fifteen|twenty|thirty|forty|fifty|sixty|hundred)\b)",
        RegexOptions.IgnoreCase)]
    private static partial Regex ApproximateLike();

    [GeneratedRegex(@"^(?:and|but|or|so|because|cause|then|plus)$", RegexOptions.IgnoreCase)]
    private static partial Regex Joiner();

    /// <summary>A word that starts a clause of its own, so the comma before it stays.</summary>
    [GeneratedRegex(
        @"^(?:(?:i|we|you|he|she|they|it|there|what)(?:['’](?:m|s|re|ve|ll|d))?|" +
        @"when|where|why|how|who|which|if|because|since|while|although|though|but|and|or)$",
        RegexOptions.IgnoreCase)]
    private static partial Regex ClauseOpener();

    private static bool IsListItem(string line) => ListItem().IsMatch(line);

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExtraBlankLines();

    [GeneratedRegex(@"\n{2,}")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"^[\p{L}']+")]
    private static partial Regex FirstWord();

    /// <summary>A line that is only a greeting: "Hey Emma", "Hi all", "Hello".</summary>
    [GeneratedRegex(@"^(?i:hi|hello|hey|hiya|dear|morning|good (?:morning|afternoon|evening))(?:\s+[\p{L}'.-]+){0,2}$")]
    private static partial Regex GreetingLine();

    [GeneratedRegex(@"^\s*(?:\d+[.)]|[-*•])\s")]
    private static partial Regex ListItem();

    /// <summary>Where the last sentence of a line starts, when the line holds more than one.</summary>
    [GeneratedRegex(@"(?<=[.!?]\s+)(?=[^.!?]+$)")]
    private static partial Regex LastSentenceStart();

    /// <summary>"Hi Sarah," "Dear Mr Lee," "Hello team," "Good morning Priya." at the very start,
    /// then the rest. Only capitalised names or a few group words count as who is greeted, so
    /// "Hello world is the first program" is not a greeting.</summary>
    [GeneratedRegex(
        @"^(?<words>(?i:hi|hello|hey|hiya|dear|greetings|good (?:morning|afternoon|evening))" +
        @"(?:\s+(?:\p{Lu}[\p{L}'.-]*|(?i:all|team|everyone|there|guys|folks|both|again)))*)" +
        @"(?<mark>[,!.:])\s*(?<rest>\S[\s\S]*)$")]
    private static partial Regex Greeting();

    /// <summary>"Thanks, Alex." "Best regards, Priya" "Cheers!" "Thank you." at the very end, after a
    /// sentence or a line. A sign-off is followed only by the sender's capitalised name.</summary>
    [GeneratedRegex(
        @"(?<=(?:^|[.!?:]\s+|\n))(?<words>(?i:thanks(?: again| so much)?|thank you(?: so much)?|many thanks|cheers|" +
        @"best|best wishes|best regards|kind regards|warm regards|regards|all the best|sincerely|yours sincerely|" +
        @"yours truly|take care|talk soon|speak soon))(?<mark>[,.!]?)" +
        @"(?:\s+(?<name>\p{Lu}[\p{L}'-]*(?:\s\p{Lu}[\p{L}'-]*){0,2}))?[.!]?\s*$")]
    internal static partial Regex SignOff();
}
