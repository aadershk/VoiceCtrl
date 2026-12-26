using System.IO;

namespace VoiceCtrl.Core.Transcription;

/// <summary>
/// The slash commands a speaker can name (ticket 31): Claude Code's own, plus the skills and
/// commands in the user's Claude folder, read on this PC and never sent anywhere. "slash code review"
/// becomes /code-review only because code-review is one of these; an unknown command keeps one word.
/// </summary>
internal static class SlashCommands
{
    /// <summary>Claude Code's built-in commands, as of 2026-11.</summary>
    private static readonly string[] BuiltIn =
    [
        "add-dir", "agents", "bashes", "bug", "clear", "code-review", "compact", "config", "context", "cost", "doctor",
        "effort", "exit", "export", "fast", "feedback", "help", "hooks", "ide", "init", "install-github-app", "login",
        "logout", "mcp", "memory", "model", "output-style", "permissions", "plugin", "pr-comments", "privacy-settings",
        "release-notes", "resume", "review", "rewind", "sandbox", "security-review", "status", "statusline",
        "terminal-setup", "todos", "upgrade", "usage", "vim",
    ];

    private static readonly TimeSpan RereadAfter = TimeSpan.FromMinutes(1);
    private static readonly object Gate = new();
    private static IReadOnlySet<string>? _known;
    private static DateTime _readAt;

    /// <summary>Test seam: the folder whose skills and commands count; null is the user's .claude folder.</summary>
    internal static string? ClaudeFolderOverride { get; set; }

    /// <summary>Every known command, lower case and hyphenated ("code-review"), without the slash.</summary>
    public static IReadOnlySet<string> Known
    {
        get
        {
            lock (Gate)
            {
                if (_known is null || DateTime.UtcNow - _readAt > RereadAfter)
                {
                    _known = Read();
                    _readAt = DateTime.UtcNow;
                }

                return _known;
            }
        }
    }

    /// <summary>Forgets what was read, so the next look reads the folder again (tests).</summary>
    internal static void Reset()
    {
        lock (Gate)
        {
            _known = null;
        }
    }

    private static HashSet<string> Read()
    {
        HashSet<string> names = new(BuiltIn, StringComparer.OrdinalIgnoreCase);
        string folder = ClaudeFolderOverride ??
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        try
        {
            string skills = Path.Combine(folder, "skills");
            if (Directory.Exists(skills))
            {
                names.UnionWith(Directory.EnumerateDirectories(skills).Select(Path.GetFileName).OfType<string>());
            }

            string commands = Path.Combine(folder, "commands");
            if (Directory.Exists(commands))
            {
                names.UnionWith(Directory.EnumerateFiles(commands, "*.md").Select(Path.GetFileNameWithoutExtension).OfType<string>());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only the built-in list, then: a folder that cannot be read is not worth a failed Dictation.
        }

        return names.Select(name => name.ToLowerInvariant()).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The longest run of <paramref name="words"/> from <paramref name="start"/> (up to four)
    /// that, joined by hyphens, is a known command; its length and name, or (0, null).</summary>
    public static (int Length, string? Name) Match(IReadOnlyList<string> words, int start)
    {
        IReadOnlySet<string> known = Known;
        for (int length = Math.Min(4, words.Count - start); length >= 1; length--)
        {
            string name = string.Join('-', words.Skip(start).Take(length)).ToLowerInvariant();
            if (known.Contains(name))
            {
                return (length, name);
            }
        }

        return (0, null);
    }
}
