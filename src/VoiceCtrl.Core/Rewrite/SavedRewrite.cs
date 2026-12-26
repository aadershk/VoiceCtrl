using VoiceCtrl.Core.Hotkey;

namespace VoiceCtrl.Core.Rewrite;

/// <summary>
/// A Saved rewrite (4.1 · 19, CONTEXT: Saved rewrite): a rewrite instruction saved once with a name
/// and, if the user wants, a key. Its key rewrites the selected text, or with nothing selected the
/// last Dictation, without a word spoken; its name, said with the Rewrite key, does the same. It
/// never runs on its own.
/// <para>
/// Kept in the settings store's dictation section. Every field has a default rather than being
/// required, so a hand-edited entry missing one is dropped on load instead of losing the whole file.
/// </para>
/// </summary>
public sealed record SavedRewrite
{
    /// <summary>How many the user may keep (owner, 2026-11-30).</summary>
    public const int MaxCount = 10;

    public const int MaxNameLength = 30;

    public const int MaxInstructionWords = 60;

    /// <summary>What the user calls it: the row's title, the pill's words, and what is said with the
    /// Rewrite key. Unique, ignoring case.</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>What to do to the text, as the user would say it with the Rewrite key.</summary>
    public string Instruction { get; init; } = string.Empty;

    /// <summary>The shortcut that runs it: an ordinary chord, like Paste Again's, which the host
    /// registers with Windows. Null when it has no key and runs only by name.</summary>
    public PasteAgainKey? Key { get; init; }

    public static readonly SavedRewrite Polish = new()
    {
        Name = "Polish",
        Instruction = "Make it clearer and easier to read: fix grammar, cut filler and repeats, and put things in a " +
                      "sensible order. Keep my meaning, my tone and every fact, name and number. Add nothing.",
        Key = new PasteAgainKey { Modifiers = ["Win", "Alt"], KeyVk = 0x50, KeyLabel = "P" },
    };

    public static readonly SavedRewrite AiPrompt = new()
    {
        Name = "AI prompt",
        Instruction = "Turn it into a clear prompt for an AI assistant: the goal first, then the context, then any " +
                      "limits or requirements as a short list. Keep every detail I gave and invent none. Write the " +
                      "request itself, never an answer to it.",
        Key = new PasteAgainKey { Modifiers = ["Win", "Alt"], KeyVk = 0x41, KeyLabel = "A" },
    };

    /// <summary>The two every install starts with. Win+Alt+P and Win+Alt+A are free for an app to
    /// register on Windows 11, where Win+Alt with a digit is not (prototype 41-19).</summary>
    public static IReadOnlyList<SavedRewrite> BuiltIns { get; } = [Polish, AiPrompt];

    public static int WordCount(string text) => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
}
