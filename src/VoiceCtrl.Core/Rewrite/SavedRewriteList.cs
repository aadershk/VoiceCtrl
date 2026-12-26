using VoiceCtrl.Core.Hotkey;

namespace VoiceCtrl.Core.Rewrite;

/// <summary>Why a Saved rewrite wasn't saved. The Hub shows each under the field it names.</summary>
public enum SavedRewriteEditError
{
    None,
    NameMissing,
    NameTooLong,

    /// <summary>Another Saved rewrite has that name (ignoring case): saying it would be ambiguous.</summary>
    NameTaken,
    InstructionMissing,
    InstructionTooLong,

    /// <summary>Paste Again or another Saved rewrite already has that key.</summary>
    KeyInUse,

    /// <summary>There are already <see cref="SavedRewrite.MaxCount"/>.</summary>
    Full,

    /// <summary>The rewrite being edited is no longer there (removed meanwhile).</summary>
    NotFound,
}

/// <summary>
/// The rules of the Saved rewrites list, kept apart from the store and the bridge so they are tested
/// alone: what a valid entry is, what loading keeps of a hand-edited file, and each edit the Settings
/// rows make. Every method returns a new list; the caller saves it.
/// </summary>
public static class SavedRewriteList
{
    /// <summary>What a stored list keeps: entries with a usable name and instruction, the first of each
    /// name, at most <see cref="SavedRewrite.MaxCount"/>. A key Windows couldn't register, or that is
    /// Paste Again's or an earlier entry's, is dropped and the rewrite kept, so it still runs by name.</summary>
    public static IReadOnlyList<SavedRewrite> Sanitize(IReadOnlyList<SavedRewrite?> stored, PasteAgainKey pasteAgain)
    {
        List<SavedRewrite> kept = [];
        foreach (SavedRewrite? entry in stored)
        {
            if (kept.Count == SavedRewrite.MaxCount)
            {
                break;
            }

            if (entry is null || Check(entry.Name, entry.Instruction) != SavedRewriteEditError.None)
            {
                continue;
            }

            SavedRewrite clean = entry with { Name = entry.Name.Trim(), Instruction = entry.Instruction.Trim() };
            if (kept.Any(other => SameName(other.Name, clean.Name)))
            {
                continue;
            }

            if (clean.Key is { } key && (!key.IsValid || key.SameChord(pasteAgain) || kept.Any(other => other.Key?.SameChord(key) == true)))
            {
                clean = clean with { Key = null };
            }

            kept.Add(clean);
        }

        return kept;
    }

    /// <summary>The name and instruction rules alone (lengths, not clashes).</summary>
    public static SavedRewriteEditError Check(string? name, string? instruction)
    {
        string trimmedName = name?.Trim() ?? string.Empty;
        if (trimmedName.Length == 0)
        {
            return SavedRewriteEditError.NameMissing;
        }

        if (trimmedName.Length > SavedRewrite.MaxNameLength)
        {
            return SavedRewriteEditError.NameTooLong;
        }

        int words = SavedRewrite.WordCount(instruction ?? string.Empty);
        return words == 0 ? SavedRewriteEditError.InstructionMissing
            : words > SavedRewrite.MaxInstructionWords ? SavedRewriteEditError.InstructionTooLong
            : SavedRewriteEditError.None;
    }

    /// <summary>Adds <paramref name="rewrite"/> at the end (<paramref name="index"/> null) or replaces
    /// the one at <paramref name="index"/>, in place.</summary>
    public static SavedRewriteEditError Save(
        IReadOnlyList<SavedRewrite> list, int? index, SavedRewrite rewrite, PasteAgainKey pasteAgain, out IReadOnlyList<SavedRewrite> updated)
    {
        updated = list;
        SavedRewriteEditError error = Check(rewrite.Name, rewrite.Instruction);
        if (error != SavedRewriteEditError.None)
        {
            return error;
        }

        if (index is { } at && (at < 0 || at >= list.Count))
        {
            return SavedRewriteEditError.NotFound;
        }

        if (index is null && list.Count >= SavedRewrite.MaxCount)
        {
            return SavedRewriteEditError.Full;
        }

        SavedRewrite clean = rewrite with { Name = rewrite.Name.Trim(), Instruction = rewrite.Instruction.Trim() };
        error = Clash(list, index, clean, pasteAgain);
        if (error != SavedRewriteEditError.None)
        {
            return error;
        }

        List<SavedRewrite> next = [.. list];
        if (index is { } replace)
        {
            next[replace] = clean;
        }
        else
        {
            next.Add(clean);
        }

        updated = next;
        return SavedRewriteEditError.None;
    }

    /// <summary>Takes out the one at <paramref name="index"/>; null when there is none.</summary>
    public static SavedRewrite? Remove(IReadOnlyList<SavedRewrite> list, int index, out IReadOnlyList<SavedRewrite> updated)
    {
        updated = list;
        if (index < 0 || index >= list.Count)
        {
            return null;
        }

        List<SavedRewrite> next = [.. list];
        SavedRewrite removed = next[index];
        next.RemoveAt(index);
        updated = next;
        return removed;
    }

    /// <summary>The remove toast's Undo: puts <paramref name="removed"/> back at <paramref name="index"/>
    /// (or the end). Its key comes back only while nothing else took it meanwhile.</summary>
    public static SavedRewriteEditError Restore(
        IReadOnlyList<SavedRewrite> list, int index, SavedRewrite removed, PasteAgainKey pasteAgain, out IReadOnlyList<SavedRewrite> updated)
    {
        updated = list;
        if (list.Count >= SavedRewrite.MaxCount)
        {
            return SavedRewriteEditError.Full;
        }

        SavedRewriteEditError error = Check(removed.Name, removed.Instruction);
        if (error != SavedRewriteEditError.None)
        {
            return error;
        }

        // A name added meanwhile keeps it; a key taken meanwhile only loses the key.
        error = Clash(list, null, removed with { Key = null }, pasteAgain);
        if (error != SavedRewriteEditError.None)
        {
            return error;
        }

        SavedRewrite back = Clash(list, null, removed, pasteAgain) == SavedRewriteEditError.None ? removed : removed with { Key = null };
        List<SavedRewrite> next = [.. list];
        next.Insert(Math.Clamp(index, 0, next.Count), back);
        updated = next;
        return SavedRewriteEditError.None;
    }

    /// <summary>The Saved rewrite whose key is <paramref name="key"/>, skipping the one at
    /// <paramref name="except"/>; null when none.</summary>
    public static SavedRewrite? WithKey(IReadOnlyList<SavedRewrite> list, PasteAgainKey key, int? except = null) =>
        list.Where((rewrite, i) => i != except && rewrite.Key?.SameChord(key) == true).FirstOrDefault();

    private static SavedRewriteEditError Clash(IReadOnlyList<SavedRewrite> list, int? index, SavedRewrite rewrite, PasteAgainKey pasteAgain)
    {
        if (list.Where((other, i) => i != index).Any(other => SameName(other.Name, rewrite.Name)))
        {
            return SavedRewriteEditError.NameTaken;
        }

        if (rewrite.Key is { } key && (!key.IsValid || key.SameChord(pasteAgain) || WithKey(list, key, index) is not null))
        {
            return SavedRewriteEditError.KeyInUse;
        }

        return SavedRewriteEditError.None;
    }

    private static bool SameName(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
