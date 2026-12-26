using System.Text;
using VoiceCtrl.Core.Logging;

namespace VoiceCtrl.Core.Rewrite;

/// <summary>
/// Saying a Saved rewrite's name with the Rewrite key ("polish", "AI prompt, please") runs it as if
/// its key were pressed (4.1 · 19). A spoken instruction counts only when, apart from a leading
/// "run", "do", "apply" or "use" and a trailing "this", "it", "that" or "please", it is exactly the
/// name: "polish the second paragraph" stays an instruction of its own.
/// </summary>
public static class SavedRewriteNames
{
    private static readonly string[] Leading = ["please", "run", "do", "apply", "use"];

    private static readonly string[] Trailing = ["on this", "on it", "to this", "to it", "this", "it", "that", "please"];

    /// <summary>The Saved rewrite <paramref name="heard"/> names, or null.</summary>
    public static SavedRewrite? Match(string? heard, IReadOnlyList<SavedRewrite> rewrites)
    {
        if (string.IsNullOrWhiteSpace(heard) || rewrites.Count == 0)
        {
            return null;
        }

        string said = Normalize(heard);
        foreach (SavedRewrite rewrite in rewrites)
        {
            string name = Normalize(rewrite.Name);
            if (name.Length > 0 && (said == name || Strip(said) == name || Strip(said) == Strip(name)))
            {
                return rewrite;
            }
        }

        return null;
    }

    /// <summary>The instruction to apply for <paramref name="heard"/>: a named Saved rewrite's own
    /// instruction, or the words as heard. Logs only that a name was used, never which or the words.</summary>
    public static string Resolve(string heard, IReadOnlyList<SavedRewrite> rewrites)
    {
        if (Match(heard, rewrites) is not { } named)
        {
            return heard;
        }

        SimpleFileLogger.LogInfo("Rewrite: saved rewrite by name");
        return named.Instruction;
    }

    /// <summary>Lower case, letters, digits and single spaces only: "A.I. prompt!" is "ai prompt".</summary>
    internal static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (char.IsWhiteSpace(c) || c is '-' or '_' or '/')
            {
                builder.Append(' ');
            }
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>Takes off one leading verb ("run", "use the") and any trailing "this", "please".</summary>
    private static string Strip(string said)
    {
        string text = said;
        foreach (string word in Leading)
        {
            if (text.StartsWith(word + " ", StringComparison.Ordinal))
            {
                text = text[(word.Length + 1)..];
                break;
            }
        }

        if (text.StartsWith("the ", StringComparison.Ordinal))
        {
            text = text[4..];
        }

        for (bool trimmed = true; trimmed;)
        {
            trimmed = false;
            foreach (string phrase in Trailing)
            {
                if (text.EndsWith(" " + phrase, StringComparison.Ordinal))
                {
                    text = text[..^(phrase.Length + 1)];
                    trimmed = true;
                    break;
                }
            }
        }

        return text;
    }
}
