using VoiceCtrl.Core.Bridge;
using VoiceCtrl.Core.Config;
using VoiceCtrl.Core.Hotkey;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Web;

/// <summary>
/// The Saved rewrites rows' edits (4.1 · 19): save, remove and the remove toast's Undo. Each is a
/// <see cref="SavedRewriteList"/> rule applied to the list in use and saved as the user's own, so
/// the first edit of a built-in stores the whole list. The keys follow through the store's dictation
/// change, which re-registers them and refreshes the page.
/// </summary>
internal static class SavedRewriteCommands
{
    public static void Register(BridgeDispatcher dispatcher, SettingsStore settings)
    {
        dispatcher.Handle<SaveSavedRewrite, SavedRewriteSaveResult>(args =>
            Task.FromResult(new SavedRewriteSaveResult(Edit(settings, (list, pasteAgain) =>
            {
                SavedRewriteEditError error = SavedRewriteList.Save(list, args.Index, From(args.Name, args.Instruction, args.Key), pasteAgain, out var updated);
                return (error, updated);
            }))));

        dispatcher.Handle<RemoveSavedRewrite>(args =>
        {
            Edit(settings, (list, _) =>
            {
                SavedRewrite? removed = SavedRewriteList.Remove(list, args.Index, out var updated);
                return (removed is null ? SavedRewriteEditError.NotFound : SavedRewriteEditError.None, updated);
            });
            return Task.CompletedTask;
        });

        dispatcher.Handle<RestoreSavedRewrite, SavedRewriteSaveResult>(args =>
            Task.FromResult(new SavedRewriteSaveResult(Edit(settings, (list, pasteAgain) =>
            {
                SavedRewriteEditError error = SavedRewriteList.Restore(list, args.Index, From(args.Name, args.Instruction, args.Key), pasteAgain, out var updated);
                return (error, updated);
            }))));
    }

    private static SavedRewrite From(string? name, string? instruction, SavedRewriteKey? key) =>
        new() { Name = name ?? string.Empty, Instruction = instruction ?? string.Empty, Key = key?.ToChord() };

    /// <summary>Applies <paramref name="change"/> to the list in use and saves it when it succeeded.
    /// Read and written in one store update, so two quick edits can't lose each other.</summary>
    private static SavedRewriteEditError Edit(
        SettingsStore settings,
        Func<IReadOnlyList<SavedRewrite>, PasteAgainKey, (SavedRewriteEditError Error, IReadOnlyList<SavedRewrite> Updated)> change)
    {
        SavedRewriteEditError result = SavedRewriteEditError.None;
        settings.Update(s =>
        {
            (SavedRewriteEditError error, IReadOnlyList<SavedRewrite> updated) = change(s.Dictation.SavedRewritesInUse, s.Dictation.PasteAgain);
            result = error;
            return error == SavedRewriteEditError.None ? s with { Dictation = s.Dictation with { SavedRewrites = updated } } : s;
        });
        return result;
    }
}
