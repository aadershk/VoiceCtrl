namespace VoiceCtrl.Core.Transcription;

/// <summary>How a spoken name turns into its character (ticket 31, CONTEXT.md Spoken symbol).</summary>
internal enum SymbolRule
{
    /// <summary>A long name nobody says as a word ("forward slash", "at sign", "open quote"): always the character.</summary>
    Always,

    /// <summary>Sentence punctuation ("comma", "question mark"): the mark, unless the word is the sentence's
    /// subject or object ("the comma is missing").</summary>
    Sentence,

    /// <summary>"slash": at the start, between two words, in a path, or naming a real command.</summary>
    Slash,

    /// <summary>"dot": before a file type, in an address, or opening a dotfile (".env").</summary>
    Dot,

    /// <summary>"dash": before a single letter (a flag, "-g") or opening a line (a bullet).</summary>
    Dash,

    /// <summary>"hyphen" and "underscore": joining two words.</summary>
    Join,

    /// <summary>"at": only inside an email address.</summary>
    At,
}

/// <summary>Which side a character sticks to: "(" to the next word, "," to the one before, "/" in a path to both.</summary>
[Flags]
internal enum Glue
{
    None = 0,
    Left = 1,
    Right = 2,
    Both = Left | Right,
}

/// <summary>One spoken name and the character it stands for.</summary>
internal sealed record SpokenSymbol(string Spoken, string Character, SymbolRule Rule, Glue Glue)
{
    public string[] Words { get; } = Spoken.Split(' ');
}

/// <summary>
/// The one table of Spoken symbols (ticket 31, from research 29 §5): what the rules convert, what the
/// prompts describe, what lets a short Dictation through to Smart cleanup and what the guard accepts
/// as a symbol said aloud. Kept in one place so the three cannot drift apart.
/// </summary>
internal static class SpokenSymbols
{
    /// <summary>"literal slash" keeps the word "slash" and drops "literal".</summary>
    public const string Escape = "literal";

    public static IReadOnlyList<SpokenSymbol> Table { get; } =
    [
        // Sentence punctuation.
        new("comma", ",", SymbolRule.Sentence, Glue.Left),
        new("period", ".", SymbolRule.Sentence, Glue.Left),
        new("full stop", ".", SymbolRule.Sentence, Glue.Left),
        new("question mark", "?", SymbolRule.Sentence, Glue.Left),
        new("exclamation mark", "!", SymbolRule.Sentence, Glue.Left),
        new("exclamation point", "!", SymbolRule.Sentence, Glue.Left),
        new("colon", ":", SymbolRule.Sentence, Glue.Left),
        new("semicolon", ";", SymbolRule.Sentence, Glue.Left),
        new("semi colon", ";", SymbolRule.Sentence, Glue.Left),
        new("ellipsis", "...", SymbolRule.Sentence, Glue.Left),
        new("dot dot dot", "...", SymbolRule.Always, Glue.Left),
        new("em dash", "—", SymbolRule.Always, Glue.Both),

        // Brackets and quotes.
        new("open paren", "(", SymbolRule.Always, Glue.Right),
        new("open parenthesis", "(", SymbolRule.Always, Glue.Right),
        new("left paren", "(", SymbolRule.Always, Glue.Right),
        new("close paren", ")", SymbolRule.Always, Glue.Left),
        new("close parenthesis", ")", SymbolRule.Always, Glue.Left),
        new("right paren", ")", SymbolRule.Always, Glue.Left),
        new("open bracket", "[", SymbolRule.Always, Glue.Right),
        new("open square bracket", "[", SymbolRule.Always, Glue.Right),
        new("close bracket", "]", SymbolRule.Always, Glue.Left),
        new("close square bracket", "]", SymbolRule.Always, Glue.Left),
        new("open brace", "{", SymbolRule.Always, Glue.Right),
        new("open curly brace", "{", SymbolRule.Always, Glue.Right),
        new("close brace", "}", SymbolRule.Always, Glue.Left),
        new("close curly brace", "}", SymbolRule.Always, Glue.Left),
        new("open angle bracket", "<", SymbolRule.Always, Glue.Right),
        new("close angle bracket", ">", SymbolRule.Always, Glue.Left),
        new("open quote", "\"", SymbolRule.Always, Glue.Right),
        new("begin quote", "\"", SymbolRule.Always, Glue.Right),
        new("close quote", "\"", SymbolRule.Always, Glue.Left),
        new("end quote", "\"", SymbolRule.Always, Glue.Left),
        new("unquote", "\"", SymbolRule.Always, Glue.Left),
        new("open single quote", "'", SymbolRule.Always, Glue.Right),
        new("close single quote", "'", SymbolRule.Always, Glue.Left),
        new("backtick", "`", SymbolRule.Always, Glue.None),
        new("back tick", "`", SymbolRule.Always, Glue.None),

        // Code symbols.
        new("forward slash", "/", SymbolRule.Always, Glue.Right),
        new("slash", "/", SymbolRule.Slash, Glue.Both),
        new("backslash", "\\", SymbolRule.Always, Glue.Right),
        new("back slash", "\\", SymbolRule.Always, Glue.Right),
        new("dot", ".", SymbolRule.Dot, Glue.Both),
        new("dash dash", "--", SymbolRule.Always, Glue.Right),
        new("double dash", "--", SymbolRule.Always, Glue.Right),
        new("dash", "-", SymbolRule.Dash, Glue.Right),
        new("hyphen", "-", SymbolRule.Join, Glue.Both),
        new("underscore", "_", SymbolRule.Join, Glue.Both),
        new("at sign", "@", SymbolRule.Always, Glue.Right),
        new("at", "@", SymbolRule.At, Glue.Both),
        new("hash sign", "#", SymbolRule.Always, Glue.Right),
        new("hashtag", "#", SymbolRule.Always, Glue.Right),
        new("number sign", "#", SymbolRule.Always, Glue.Right),
        new("pound sign", "#", SymbolRule.Always, Glue.Right),
        new("tilde", "~", SymbolRule.Always, Glue.Right),
        new("vertical bar", "|", SymbolRule.Always, Glue.None),
        new("pipe symbol", "|", SymbolRule.Always, Glue.None),
        new("ampersand", "&", SymbolRule.Always, Glue.None),
        new("asterisk", "*", SymbolRule.Always, Glue.Right),
        new("plus sign", "+", SymbolRule.Always, Glue.None),
        new("equals sign", "=", SymbolRule.Always, Glue.None),
        new("equal sign", "=", SymbolRule.Always, Glue.None),
        new("percent sign", "%", SymbolRule.Always, Glue.Left),
        new("dollar sign", "$", SymbolRule.Always, Glue.Right),
    ];

    /// <summary>Longest first, so "dash dash" wins over "dash" and "at sign" over "at".</summary>
    public static IReadOnlyList<SpokenSymbol> LongestFirst { get; } = Table.OrderByDescending(s => s.Words.Length).ToList();

    /// <summary>Every word that is part of a spoken name, plus the escape: what a guard may see dropped
    /// when the character took its place.</summary>
    public static IReadOnlySet<string> TableWords { get; } =
        Table.SelectMany(s => s.Words).Append(Escape).ToHashSet(StringComparer.Ordinal);

    /// <summary>Characters a model may only write when the speaker said them or their name: code
    /// symbols, which never come from ordinary punctuation of a sentence.</summary>
    public static IReadOnlySet<char> CodeCharacters { get; } = "/\\@#_~|[]{}<>`".ToHashSet();

    /// <summary>The characters <paramref name="words"/> (all of them table words) may have become.</summary>
    public static IEnumerable<string> CharactersFor(IEnumerable<string> words)
    {
        HashSet<string> said = words.ToHashSet(StringComparer.Ordinal);
        return Table.Where(s => s.Words.All(said.Contains)).Select(s => s.Character).Distinct();
    }

    /// <summary>How many times <paramref name="character"/>'s names were said in <paramref name="heard"/>.</summary>
    public static int NamesSaid(IReadOnlyList<string> heard, char character)
    {
        int count = 0;
        for (int i = 0; i < heard.Count; i++)
        {
            SpokenSymbol? match = LongestFirst.FirstOrDefault(s => s.Character.Contains(character) && Matches(heard, i, s.Words));
            if (match is not null)
            {
                count += match.Character.Count(c => c == character);
                i += match.Words.Length - 1;
            }
        }

        return count;
    }

    private static bool Matches(IReadOnlyList<string> words, int at, string[] name)
    {
        if (at + name.Length > words.Count)
        {
            return false;
        }

        for (int k = 0; k < name.Length; k++)
        {
            if (words[at + k] != name[k])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Words in front of a name that make it the thing talked about, not the character: "the
    /// comma is missing", "a dash of humour", "the slash command".</summary>
    public static IReadOnlySet<string> Determiners { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "this", "that", "these", "those", "its", "his", "her", "my", "your", "our", "their",
        "each", "every", "no", "any", "some", "one", "another", "which", "what",
    };

    /// <summary>Smart cleanup's rule: the careful rules have already written the symbols, and a 4B model
    /// asked to judge them itself did worse than the rules (ticket 32's bench: 16 of 24 against 21),
    /// so it only keeps them. Nothing here may sound like "no punctuation": a first wording that also said
    /// "never turn a word into a symbol" made the 4B leave whole chat messages unpunctuated (Style bench).</summary>
    public const string KeepRule =
        "Code written in the transcript (/research, config.json, --force, snake_case, john@example.com) was " +
        "said on purpose: keep each one exactly as written, with no space added inside it.";

    /// <summary>Flash-Lite's rule (4.1 · 69): asked to judge symbols itself, it turned "slash research" into
    /// /search and "the slash route" into "the scenic route", so it writes the names as words and the careful
    /// rules write the characters, as Offline.</summary>
    public const string WordsRule =
        "Spoken symbols: when the speaker says a symbol's name (\"slash\", \"dot\", \"dash\", \"underscore\", " +
        "\"at\", \"open quote\", \"open paren\"), write the name as the words they said, never the " +
        "character, and keep every word around it as said: \"slash research then look up the docs\" stays " +
        "slash research then look up the docs, and \"config dot json\" stays config dot json. VoiceCtrl writes " +
        "the characters itself. Keep each word apart (\"the dot com team\" stays the dot com team), with no hyphens " +
        "joining them, and never correct a name or phrase to a familiar one.";

    /// <summary>The rule shared by the Online prompts, in every app.</summary>
    public const string PromptRule =
        "Spoken symbols: the speaker may say a symbol's name to type the symbol. Decide from the sentence " +
        "whether they mean the character or the word. Write the character where it belongs: \"slash research\" " +
        "at the start is /research, \"src slash app\" is src/app, \"config dot json\" is config.json, \"dash dash " +
        "force\" is --force, \"dash g\" is -g, \"snake underscore case\" is snake_case, \"john at example dot com\" " +
        "is john@example.com, \"open quote hi close quote\" is \"hi\", and \"comma\", \"period\" or \"question mark\" " +
        "said where that mark goes is the mark. Long names (\"forward slash\", \"at sign\", \"hash sign\", \"open " +
        "paren\") always mean the character. Keep the word when it is talked about or used as an ordinary word: " +
        "\"the comma is missing\", \"the slash command\", \"the dot com team\", \"slash the budget\", \"at least\", " +
        "\"look at Sarah\", \"a dash of humour\". \"at\" is @ only inside an email address. After \"literal\", keep " +
        "the next word as a word and leave \"literal\" out. A command starting with / stays lower case, with its " +
        "words joined by hyphens when they name one command (\"slash code review\" is /code-review), and gets no " +
        "closing full stop.";
}
