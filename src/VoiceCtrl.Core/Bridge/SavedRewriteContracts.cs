using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Bridge;

// The Saved rewrites rows under the Rewrite key in Settings (4.1 · 19). The list itself travels in
// DictationSettingsView, so every change arrives as settings.dictation like the other keys do.
// A rewrite is named by its place in the list: names can be edited, and the list is at most ten.

/// <summary>A Saved rewrite's key as the editor holds it: the modifiers in Windows' order, then one
/// key. The chips are the modifiers followed by <see cref="KeyLabel"/>.</summary>
public sealed record SavedRewriteKey(IReadOnlyList<string> Modifiers, int KeyVk, string KeyLabel)
{
    public static SavedRewriteKey From(PasteAgainKey key) => new(key.Modifiers, key.KeyVk, key.KeyLabel);

    public PasteAgainKey ToChord() => new() { Modifiers = [.. Modifiers], KeyVk = KeyVk, KeyLabel = KeyLabel };
}

/// <param name="Key">Null: it runs only by name, with the Rewrite key.</param>
/// <param name="KeyTaken">Windows refused the key: another app owns it, so it does nothing.</param>
public sealed record SavedRewriteView(string Name, string Instruction, SavedRewriteKey? Key, bool KeyTaken);

public sealed record SavedRewriteSaveResult(SavedRewriteEditError Error);

/// <summary>The editor's "Save rewrite": adds one (<paramref name="Index"/> null) or replaces the one
/// at <paramref name="Index"/>. The host answers, then raises <c>settings.dictation</c>.</summary>
[BridgeCommand("settings.saveSavedRewrite", Result = typeof(SavedRewriteSaveResult))]
public sealed record SaveSavedRewrite(int? Index, string Name, string Instruction, SavedRewriteKey? Key);

/// <summary>"Remove rewrite" in its editor. The page keeps what it showed for the toast's Undo.</summary>
[BridgeCommand("settings.removeSavedRewrite")]
public sealed record RemoveSavedRewrite(int Index);

/// <summary>The remove toast's Undo: puts the rewrite back where it was. Its key comes back only
/// while nothing else has taken it.</summary>
[BridgeCommand("settings.restoreSavedRewrite", Result = typeof(SavedRewriteSaveResult))]
public sealed record RestoreSavedRewrite(int Index, string Name, string Instruction, SavedRewriteKey? Key);

/// <param name="Key">The chord chosen; null when the listening ended without one (Esc, Cancel,
/// the Hub losing focus).</param>
/// <param name="Warning">A known Windows behaviour the key may set off; only ever a warning.</param>
public sealed record SavedRewriteKeyCapture(SavedRewriteKey? Key, string? Warning);

/// <summary>
/// The editor's key "Change": listens like <c>settings.captureKey</c>, with the same hints, but hands
/// the chord back to the editor instead of saving it, since a rewrite being added doesn't exist yet.
/// <paramref name="Index"/> is the rewrite being edited, whose own key may be pressed again.
/// </summary>
[BridgeCommand("settings.captureSavedRewriteKey", Result = typeof(SavedRewriteKeyCapture))]
public sealed record CaptureSavedRewriteKey(int? Index);
