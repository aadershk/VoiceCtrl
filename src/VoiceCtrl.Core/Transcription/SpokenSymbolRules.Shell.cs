using System.Text.RegularExpressions;
using VoiceCtrl.Core.Personalization;

namespace VoiceCtrl.Core.Transcription;

/// <summary>A terminal line that is a command (4.1 · 63), the last step of <see cref="SpokenSymbolRules.FinishCommands"/>.</summary>
internal static partial class SpokenSymbolRules
{
    /// <summary>Programs a terminal line starts with when it is a command, not a sentence to an AI
    /// ("git checkout", not "Git keeps failing"). English words ("find", "make", "type") and AI names
    /// ("claude") are left out: a sentence opening with one keeps its capital.</summary>
    private static readonly HashSet<string> ShellCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "cd", "ls", "dir", "mkdir", "rmdir", "rm", "mv", "cp", "cls", "git", "gh", "npm", "npx", "pnpm", "yarn", "node",
        "deno", "bun", "python", "python3", "py", "pip", "pip3", "pipx", "uv", "conda", "poetry", "pytest", "jupyter",
        "dotnet", "cargo", "rustc", "docker", "kubectl", "helm", "terraform", "winget", "choco", "scoop", "brew", "az",
        "aws", "gcloud", "curl", "wget", "ssh", "scp", "grep", "java", "javac", "mvn", "gradle", "ruby", "gem", "php",
        "composer", "ipconfig", "ping",
    };

    /// <summary>A command with no code in it is short ("git status", "npm test").</summary>
    private const int MaxPlainCommandWords = 4;

    /// <summary>
    /// A terminal line that is a command reads as typed (4.1 · 63): "Git checkout -b feature/login" is
    /// "git checkout -b ...", and two words that make one known word or popular term ("type script",
    /// "check out", "up stream") are one lower-case word, as a package name or git verb must be. A command starts with a known program, has no ", " and no "is" or
    /// "can" after the program, and has code in it ("-b", "a/b", "main.py") or is short ("git status");
    /// anything else is a sentence to an AI in the terminal and keeps its capital.
    /// </summary>
    private static string ShellLine(string text)
    {
        string[] words = text.Split(' ');
        bool code = words.Skip(1).Any(word => word.StartsWith('-') || word.IndexOfAny(['/', '\\', '=']) >= 0 || CodeDot().IsMatch(word));
        if (!ShellCommands.Contains(words[0]) || text.Contains(", ", StringComparison.Ordinal) ||
            (words.Length > 1 && StopWords.Contains(words[1])) || (!code && words.Length > MaxPlainCommandWords))
        {
            return text;
        }

        List<string> typed = [words[0].ToLowerInvariant()];
        BuiltInVocabulary vocabulary = BuiltInVocabulary.Shared;
        for (int i = 1; i < words.Length; i++)
        {
            string joined = i + 1 < words.Length ? (words[i] + words[i + 1]).ToLowerInvariant() : string.Empty;
            if (joined.Length > 0 && joined.All(char.IsLetter) && vocabulary.IsEstablishedWord(joined))
            {
                typed.Add(joined);
                i++;
                continue;
            }

            typed.Add(words[i]);
        }

        return string.Join(' ', typed);
    }

    /// <summary>A full stop between letters or digits: "main.py", "example.com".</summary>
    [GeneratedRegex(@"\w\.\w")]
    private static partial Regex CodeDot();
}
