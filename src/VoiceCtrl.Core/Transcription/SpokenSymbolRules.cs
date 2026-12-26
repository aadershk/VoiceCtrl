using System.Text;
using System.Text.RegularExpressions;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// The careful rules for Spoken symbols (ticket 31): what turns a symbol's name into the character
/// when no model judges the sentence (no Smart cleanup, a slow PC, a refused answer), and after a
/// model has, for what it left. Long names always become the character; short words only in the
/// spots below; when unsure the word stays, since a wrong symbol in a sentence is worse than a word.
/// </summary>
internal static partial class SpokenSymbolRules
{
    /// <summary>Flags whose words a speaker says apart ("dash dash save dev"): written joined, as typed.
    /// Most words first, so "no cache dir" wins over "no cache".</summary>
    private static readonly string[][] KnownFlags =
        new[]
        {
            "save-dev", "save-exact", "save-optional", "dry-run", "no-verify", "no-edit", "no-ff", "force-with-lease",
            "set-upstream", "no-cache", "no-cache-dir", "legacy-peer-deps", "ignore-scripts", "frozen-lockfile",
        }.Select(flag => flag.Split('-')).OrderByDescending(parts => parts.Length).ToArray();

    /// <summary>Words a symbol never joins onto: "to slash the budget", "we slash prices", "the slash route".</summary>
    private static readonly HashSet<string> StopWords = new(SpokenSymbols.Determiners, StringComparer.OrdinalIgnoreCase)
    {
        "i", "you", "we", "they", "he", "she", "it", "me", "us", "them", "to", "will", "would", "can", "could", "should",
        "must", "may", "might", "do", "does", "did", "dont", "not", "is", "are", "was", "were", "be", "been", "am", "of",
        "in", "on", "for", "with", "by", "how", "why", "where", "when", "who", "about", "then", "also", "just", "please",
        "and", "or", "but", "so", "if", "than", "as", "into", "from", "up", "out", "over", "under", "between",
    };

    /// <summary>A punctuation word followed by one of these is the thing talked about: "comma is", "period of".</summary>
    private static readonly HashSet<string> NounFollowers = new(StringComparer.OrdinalIgnoreCase)
    {
        "of", "is", "was", "are", "were", "in", "after", "before", "should", "looks", "goes", "needs", "key", "sign",
        "has", "had", "will", "would", "for", "on", "from", "between", "inside", "here", "there",
    };

    private static readonly HashSet<string> FileTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "json", "jsonl", "ts", "tsx", "js", "jsx", "mjs", "cjs", "md", "mdx", "py", "ipynb", "cs", "csproj", "sln", "txt", "csv",
        "tsv", "html", "htm", "css", "scss", "yml", "yaml", "xml", "toml", "ini", "cfg", "conf", "log", "sql", "sh", "bash",
        "ps1", "bat", "exe", "dll", "msi", "png", "jpg", "jpeg", "gif", "svg", "webp", "pdf", "docx", "xlsx", "pptx", "zip",
        "tar", "gz", "rs", "go", "java", "kt", "swift", "rb", "php", "cpp", "hpp", "lock", "env", "rmd", "tex", "bib", "vue",
        "svelte", "dart", "lua", "wav", "mp3", "mp4",
    };

    private static readonly HashSet<string> TopLevelDomains = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "io", "ai", "dev", "app", "co", "uk", "nl", "de", "eu", "gov", "edu", "info",
    };

    /// <summary>Files known by a leading dot, so "the dot env file" is ".env" while "the dot com team" stays.</summary>
    private static readonly HashSet<string> Dotfiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "env", "gitignore", "gitattributes", "npmrc", "bashrc", "zshrc", "editorconfig", "vscode", "github", "claude",
        "prettierrc", "eslintrc", "dockerignore",
    };

    private const string SentenceMarks = ",.;:!?";

    /// <summary>The text with each Spoken symbol the rules are sure of turned into its character.</summary>
    public static string Apply(string text) => string.Join('\n', text.Split('\n').Select(ApplyLine));

    private sealed record Token(string Raw, string Core, string Trail);

    private sealed record Piece(string Text, Glue Glue, bool IsSymbol = false, bool StartsSentence = false);

    private static string ApplyLine(string line)
    {
        List<Token> tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ToToken).ToList();
        if (tokens.Count == 0)
        {
            return line;
        }

        List<Piece> pieces = [];
        bool firstRemoved = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Core == SpokenSymbols.Escape && i + 1 < tokens.Count && MatchAt(tokens, i + 1) is { } escaped)
            {
                // "literal slash": the words as said, without "literal".
                firstRemoved |= i == 0;
                for (int k = 1; k <= escaped.Words.Length; k++)
                {
                    pieces.Add(new Piece(tokens[i + k].Raw, Glue.None));
                }

                i += escaped.Words.Length;
                continue;
            }

            if (MatchAt(tokens, i) is { } symbol && Convert(symbol, tokens, i, pieces) is ({ } converted, int consumed))
            {
                firstRemoved |= i == 0 && converted.Text is "\"" or "(" or "[" or "{" or "'";
                pieces.Add(converted);
                string trail = tokens[i + symbol.Words.Length - 1].Trail;

                // A punctuation word's own full stop gives way to it: "late period." is "late.".
                if (trail.Length > 0 && !IsSentenceMark(converted.Text))
                {
                    pieces.Add(new Piece(trail, Glue.Left, IsSymbol: true));
                }

                i += consumed - 1;
                continue;
            }

            pieces.Add(new Piece(tokens[i].Raw, Glue.None));
        }

        // "zoom.us/j/eight four one": a link's numbers are digits.
        return LinkNumbers().Replace(Join(pieces, firstRemoved), match =>
            string.Concat(match.Value.Split(' ').Select(word => char.IsDigit(word[0]) ? word : Digit(word))));
    }

    private static string Digit(string word) =>
        Array.IndexOf(DigitWords, word.ToLowerInvariant()).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static readonly string[] DigitWords = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    /// <summary>Digits, said or written one by one, straight after a slash in a link ("zoom.us/j/"); a
    /// folder path ("src/app/one") has no domain and keeps its words.</summary>
    [GeneratedRegex(
        @"(?<=\w\.\p{L}{2,}(?:/[\w-]*)*/)(?:zero|one|two|three|four|five|six|seven|eight|nine|\d)(?: (?:zero|one|two|three|four|five|six|seven|eight|nine|\d))*\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex LinkNumbers();

    private static Token ToToken(string raw)
    {
        string core = raw.TrimEnd(SentenceMarks.ToCharArray());
        return new Token(raw, core.ToLowerInvariant(), raw[core.Length..]);
    }

    /// <summary>The longest table name starting at <paramref name="at"/>; only its last word may carry punctuation.</summary>
    private static SpokenSymbol? MatchAt(List<Token> tokens, int at) =>
        SpokenSymbols.LongestFirst.FirstOrDefault(s =>
        {
            if (at + s.Words.Length > tokens.Count)
            {
                return false;
            }

            for (int k = 0; k < s.Words.Length; k++)
            {
                Token token = tokens[at + k];
                if (token.Core != s.Words[k] || (k < s.Words.Length - 1 && token.Trail.Length > 0))
                {
                    return false;
                }
            }

            return true;
        });

    /// <summary>The piece a name becomes here and how many tokens it used, or null to keep the words.</summary>
    private static (Piece?, int) Convert(SpokenSymbol symbol, List<Token> tokens, int i, List<Piece> before)
    {
        int length = symbol.Words.Length;
        string? previous = before.Count == 0 ? null : before[^1].Text.TrimEnd(SentenceMarks.ToCharArray()).ToLowerInvariant();
        bool previousEndsSentence = before.Count > 0 && before[^1].Text.Length > 0 && before[^1].Text[^1] is '.' or '?' or '!';
        bool atStart = previous is null || previousEndsSentence;
        Token? next = i + length < tokens.Count ? tokens[i + length] : null;
        string? nextCore = next?.Core;
        bool joinsBefore = previous is not null && !previousEndsSentence && Joinable(previous);
        bool nextIsWord = nextCore is not null && nextCore.Length > 0 && !StopWords.Contains(nextCore);

        Piece Symbol(Glue glue) => new(symbol.Character, glue, IsSymbol: true);

        switch (symbol.Rule)
        {
            case SymbolRule.Always when symbol.Character == "/":
                return Slash(tokens, i + length, atStart, joinsBefore, nextIsWord, length, always: true);

            case SymbolRule.Always when symbol.Character == "@":
                return (Symbol(joinsBefore && AddressAhead(tokens, i + length) ? Glue.Both : Glue.Right), length);

            case SymbolRule.Always when symbol.Character == "\\":
                return (Symbol(joinsBefore && nextIsWord ? Glue.Both : Glue.Right), length);

            case SymbolRule.Always when symbol.Character == "`":
                bool closing = before.Count(p => p.Text == "`") % 2 == 1;
                return (Symbol(closing ? Glue.Left : Glue.Right), length);

            case SymbolRule.Always when symbol.Character == "--" && Flag(tokens, i + length) is ({ } flag, int flagTokens):
                return (new Piece("--" + flag + tokens[i + length + flagTokens - 1].Trail, Glue.None, IsSymbol: true), length + flagTokens);

            case SymbolRule.Always:
                return (new Piece(symbol.Character, symbol.Glue, IsSymbol: true, StartsSentence: symbol.Character == "..."), length);

            case SymbolRule.Sentence:
                // Talked about, not used: "the comma is missing", "a period of three weeks", or first in the line.
                if (previous is null || SpokenSymbols.Determiners.Contains(previous) || (nextCore is not null && NounFollowers.Contains(nextCore)))
                {
                    return (null, 0);
                }

                return (new Piece(symbol.Character, Glue.Left, IsSymbol: true, StartsSentence: symbol.Character is "." or "?" or "!"), length);

            case SymbolRule.Slash:
                return Slash(tokens, i + length, atStart, joinsBefore, nextIsWord, length, always: false, previous);

            case SymbolRule.Dot:
                if (joinsBefore && nextCore is not null && (FileTypes.Contains(nextCore) || TopLevelDomains.Contains(nextCore) || Addressy(previous!)))
                {
                    return (Symbol(Glue.Both), length);
                }

                return nextCore is not null && Dotfiles.Contains(nextCore) && !joinsBefore ? (Symbol(Glue.Right), length) : (null, 0);

            case SymbolRule.Dash:
                if (nextCore is { Length: 1 } letter && char.IsLetter(letter[0]))
                {
                    return (Symbol(Glue.Right), length);
                }

                // "new line dash first item": a bullet.
                return previous is null && next is not null ? (new Piece("-", Glue.None, IsSymbol: true, StartsSentence: true), length) : (null, 0);

            case SymbolRule.Join:
                if (joinsBefore && nextIsWord)
                {
                    return (Symbol(Glue.Both), length);
                }

                return symbol.Character == "_" && previous is null && nextIsWord ? (Symbol(Glue.Right), length) : (null, 0);

            case SymbolRule.At:
                return joinsBefore && AddressAhead(tokens, i + length) ? (Symbol(Glue.Both), length) : (null, 0);

            default:
                return (null, 0);
        }
    }

    /// <summary>"slash": a real command anywhere ("slash code review"), at the start ("slash research"),
    /// between two words or in a path ("src slash app"). "forward slash" is the character even elsewhere.</summary>
    private static (Piece?, int) Slash(
        List<Token> tokens, int after, bool atStart, bool joinsBefore, bool nextIsWord, int length, bool always, string? previous = null)
    {
        List<string> rest = tokens.Skip(after).TakeWhile((_, k) => k == 0 || tokens[after + k - 1].Trail.Length == 0).Select(t => t.Core).ToList();
        (int commandLength, string? command) = SlashCommands.Match(rest, 0);

        // "src slash config slash app" is a path, even though config is also a command.
        bool pathGoesOn = commandLength > 0 && commandLength < rest.Count && rest[commandLength] is "slash" or "dot";
        bool namesCommand = command is not null && !pathGoesOn && (atStart || !joinsBefore || commandLength > 1 || JoinsAsCommand(previous));
        if (namesCommand)
        {
            Token last = tokens[after + commandLength - 1];
            return (new Piece("/" + command + last.Trail, Glue.None, IsSymbol: true), length + commandLength);
        }

        if (atStart && nextIsWord)
        {
            return (new Piece("/", Glue.Right, IsSymbol: true), length);
        }

        if (joinsBefore && nextIsWord)
        {
            return (new Piece("/", Glue.Both, IsSymbol: true), length);
        }

        return always ? (new Piece("/", joinsBefore ? Glue.Both : Glue.Right, IsSymbol: true), length) : (null, 0);
    }

    /// <summary>"run slash review": a verb before a command name is not half of a path.</summary>
    private static bool JoinsAsCommand(string? previous) => previous is "run" or "use" or "try" or "type" or "call" or "invoke";

    /// <summary>A word a symbol may stick to: not a function word ("the", "to", "we"), or already code ("~", "app/").</summary>
    private static bool Joinable(string previous) =>
        previous.Length > 0 && (!char.IsLetterOrDigit(previous[^1]) || Addressy(previous) || !StopWords.Contains(previous));

    private static bool Addressy(string word) => word.Contains('.') || word.Contains('@') || word.Contains('/');

    /// <summary>"example.com" next, or "example dot com": the rest of an email address.</summary>
    private static bool AddressAhead(List<Token> tokens, int at)
    {
        if (at >= tokens.Count)
        {
            return false;
        }

        string core = tokens[at].Core;
        int dot = core.LastIndexOf('.');
        if (dot > 0 && TopLevelDomains.Contains(core[(dot + 1)..]))
        {
            return true;
        }

        return at + 2 < tokens.Count && tokens[at].Trail.Length == 0 && tokens[at + 1].Core == "dot" && TopLevelDomains.Contains(tokens[at + 2].Core);
    }

    /// <summary>The known flag whose words start at <paramref name="at"/>, a "dash" or "hyphen" allowed
    /// between them, and how many tokens it used; only its last word may carry punctuation.</summary>
    private static (string?, int) Flag(List<Token> tokens, int at)
    {
        foreach (string[] parts in KnownFlags)
        {
            int next = at;
            int matched = 0;
            while (matched < parts.Length && next < tokens.Count && (matched == 0 || tokens[next - 1].Trail.Length == 0))
            {
                if (matched > 0 && tokens[next].Core is "dash" or "hyphen" && tokens[next].Trail.Length == 0 && next + 1 < tokens.Count)
                {
                    next++;
                }

                if (tokens[next].Core != parts[matched])
                {
                    break;
                }

                matched++;
                next++;
            }

            if (matched == parts.Length)
            {
                return (string.Join('-', parts), next - at);
            }
        }

        return (null, 0);
    }

    private static bool IsSentenceMark(string text) => text.Length > 0 && text.All(c => SentenceMarks.Contains(c));

    private static string Join(List<Piece> pieces, bool capitaliseFirst)
    {
        StringBuilder line = new();
        bool glueNext = false;
        bool capitalise = capitaliseFirst;
        foreach (Piece piece in pieces)
        {
            string text = piece.Text;
            if (piece.IsSymbol && IsSentenceMark(text) && piece.Glue.HasFlag(Glue.Left))
            {
                // "tonight?" then "question mark": one mark, the one said.
                while (line.Length > 0 && SentenceMarks.Contains(line[^1]) && !EndsWithEllipsis(line))
                {
                    line.Length--;
                }
            }

            if (line.Length > 0 && !glueNext && !piece.Glue.HasFlag(Glue.Left))
            {
                line.Append(' ');
            }

            if (capitalise && !piece.IsSymbol && text.Length > 0 && char.IsLower(text[0]))
            {
                text = char.ToUpperInvariant(text[0]) + text[1..];
            }

            if (!piece.IsSymbol || text.Any(char.IsLetter))
            {
                capitalise = false;
            }

            capitalise |= piece.StartsSentence;
            line.Append(text);
            glueNext = piece.Glue.HasFlag(Glue.Right);
        }

        return line.ToString();
    }

    private static bool EndsWithEllipsis(StringBuilder line) => line.Length >= 3 && line[^1] == '.' && line[^2] == '.' && line[^3] == '.';

    /// <summary>
    /// True when <paramref name="written"/> lost a symbol's name the speaker plainly talked about: one
    /// right after "the", "a" or the like ("the slash command", "the dot com team"). An Online model
    /// that heard the clip sometimes turns those into code ("the /include command"); its answer is then
    /// not trusted, and the words as said go through these rules instead (ticket 32).
    /// </summary>
    public static bool DroppedNameTalkedAbout(string said, string written)
    {
        List<string> heard = SmartCleanupGuard.Words(said);
        List<string> kept = SmartCleanupGuard.Words(written);
        foreach (string name in heard.Where((word, i) => i > 0 && SpokenSymbols.Determiners.Contains(heard[i - 1]) && IsShortName(word)).Distinct())
        {
            int talkedAbout = heard.Where((word, i) => word == name && i > 0 && SpokenSymbols.Determiners.Contains(heard[i - 1])).Count();
            if (kept.Count(word => word == name) < talkedAbout)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether two texts of the same words hold different symbols: a code character, a quote or a
    /// bracket a different number of times, or a different number of "-" bullets (4.1 · 69).</summary>
    public static bool SymbolsDiffer(string first, string second)
    {
        static int Count(string text, char c) => text.Count(ch => ch == c);
        static int Bullets(string text) => text.Split('\n').Count(line => line.TrimStart().StartsWith("- ", StringComparison.Ordinal));
        return SymbolsCompared.Any(c => Count(first, c) != Count(second, c)) || Bullets(first) != Bullets(second);
    }

    private static readonly char[] SymbolsCompared = [.. SpokenSymbols.CodeCharacters, '"', '(', ')'];

    /// <summary>"the .com team" back to "the dot com team": ".com" (or .net, .org, .io) as a word after "the", "a" or
    /// another determiner is the name talked about, not an address; "the .env file" stays a dotfile (4.1 · 69, Flash-Lite).</summary>
    public static string DotAfterDeterminerAsWord(string text) => DotAfterDeterminer.Replace(text, "$1 dot ");

    private static readonly Regex DotAfterDeterminer = new(
        $@"\b({string.Join('|', SpokenSymbols.Determiners)})\s\.(?=(?:com|net|org|io) )", RegexOptions.IgnoreCase);

    /// <summary>A one-word name that is also an everyday word ("slash", "dot", "comma"), as opposed to a long name.</summary>
    private static bool IsShortName(string word) =>
        SpokenSymbols.Table.Any(s => s.Rule != SymbolRule.Always && s.Spoken == word && s.Spoken != "at");

    // ---- The last step, on either engine's text.

    /// <summary>
    /// What a command and a terminal get whatever wrote the text (ticket 31): a Dictation that starts with
    /// "/" keeps the command lower case, hyphenated when its words name one known command, and loses a
    /// closing full stop when it is one line or ends in code; a terminal never gets a closing full stop.
    /// A "literal" the model left in front of a symbol's name goes.
    /// </summary>
    public static string FinishCommands(string text, bool terminal, bool spokenSymbols)
    {
        if (spokenSymbols)
        {
            text = WithoutEscapes(text);
        }

        bool command = text.Length > 1 && text[0] == '/' && char.IsLetter(text[1]);
        if (command)
        {
            int lineEnd = text.IndexOf('\n');
            string firstLine = lineEnd < 0 ? text : text[..lineEnd];
            string otherLines = lineEnd < 0 ? string.Empty : text[lineEnd..];
            string[] words = firstLine[1..].Split(' ');
            List<string> cores = words.Select(w => w.TrimEnd(SentenceMarks.ToCharArray()).ToLowerInvariant()).ToList();

            // "/code review the diff" from a model that did not know the command: one name, hyphenated.
            (int length, string? known) = SlashCommands.Match(cores, 0);
            int nameWords = known is null ? 1 : length;
            string name = known ?? cores[0];
            // A command takes its words after a space: "/research: how..." is a model treating it as a heading.
            string trail = words[nameWords - 1][cores[nameWords - 1].Length..].TrimStart(',', ':', ';');
            text = "/" + name + trail + string.Concat(words.Skip(nameWords).Select(w => " " + w)) + otherLines;
        }

        bool oneLine = !text.Contains('\n');
        string lastWord = text.TrimEnd('.').Split([' ', '\n']).Last();
        bool endsInCode = lastWord.Contains('/') || lastWord.Contains('.') || lastWord.StartsWith('-');
        if ((terminal || (command && (oneLine || endsInCode))) && text.EndsWith('.') && !text.EndsWith("..", StringComparison.Ordinal))
        {
            text = text[..^1];
        }

        return terminal && oneLine ? ShellLine(text) : text;
    }

    private static string WithoutEscapes(string text)
    {
        if (!text.Contains(SpokenSymbols.Escape, StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        return string.Join('\n', text.Split('\n').Select(line =>
        {
            List<Token> tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(ToToken).ToList();
            List<string> kept = [];
            for (int i = 0; i < tokens.Count; i++)
            {
                if (tokens[i].Core == SpokenSymbols.Escape && tokens[i].Trail.Length == 0 && i + 1 < tokens.Count)
                {
                    if (MatchAt(tokens, i + 1) is not null)
                    {
                        continue;
                    }

                    // "literal /between": the model wrote the symbol anyway; "literal" asked for its word.
                    string next = tokens[i + 1].Raw;
                    // A code name first: "literal .env" is "dot env", not "period env".
                    if (SpokenSymbols.Table.OrderBy(s => s.Rule == SymbolRule.Sentence)
                            .FirstOrDefault(s => s.Rule != SymbolRule.Always && next.StartsWith(s.Character, StringComparison.Ordinal)) is { } named)
                    {
                        string rest = next[named.Character.Length..];
                        kept.Add(rest.Length == 0 ? named.Spoken : $"{named.Spoken} {rest}");
                        i++;
                        continue;
                    }
                }

                kept.Add(tokens[i].Raw);
            }

            string joined = string.Join(' ', kept);
            return line.Length > 0 && char.IsUpper(line[0]) && joined.Length > 0 ? char.ToUpperInvariant(joined[0]) + joined[1..] : joined;
        }));
    }
}
