using VoiceCtrl.Core.Logging;
using VoiceCtrl.Core.Rewrite;

namespace VoiceCtrl.Core.Dictation;

/// <summary>
/// A Saved rewrite run by its key (4.1 · 19): its written instruction is applied to the selection,
/// or with nothing selected to the last Dictation, exactly as a spoken rewrite's would be, through
/// the same tail (DictationController.Rewrite.cs). Nothing is recorded, so there is no Listening and
/// no start sound: the pill goes straight to Transcribing with the rewrite's name. Never an Email
/// request. Kept apart so the controller stays under the 500-line limit.
/// </summary>
public sealed partial class DictationController
{
    /// <summary>
    /// Runs <paramref name="rewrite"/>. The host calls it once the key's modifiers are up, so the
    /// selection copy's Ctrl+C is not read as Win+Alt+Ctrl+C. A press while something is Transcribing
    /// is a press on the pill; while a Dictation is Listening, or without a rewriter, it does nothing.
    /// </summary>
    public async Task RunSavedRewrite(SavedRewrite rewrite)
    {
        if (_active is { IsListening: false })
        {
            await PillPressed().ConfigureAwait(true);
            return;
        }

        if (_collaborators is not { Rewriter: not null, Selection: not null } || _active is not null
            || View.Phase is OverlayPhase.Listening or OverlayPhase.Transcribing)
        {
            return;
        }

        if (_collaborators.IsApiKeyMissing())
        {
            ShowNotice(OverlayNotice.AddApiKey);
            return;
        }

        var dictation = new ActiveDictation(_collaborators.Timer.UtcNow, startedByHold: false, _collaborators.ForegroundApp.CurrentAppName())
        {
            IsListening = false,
            IsRewrite = true,
            SavedRewrite = rewrite,
            Target = CapturePasteTarget(),
        };
        _active = dictation;
        BeginTranscribing(dictation);

        // The rewrite may replace the last Dictation: judge the user's own edits to it first.
        _collaborators.PasteEdits?.Stop();

        try
        {
            dictation.Source = FindRewriteSourceAsync(dictation);
            RewriteSource found = await dictation.Source.ConfigureAwait(true);
            if (IsSuperseded(dictation))
            {
                return;
            }

            await RewriteTextAndPasteAsync(
                dictation, found, (source, cancel) => _collaborators.Rewriter!.ApplyAsync(rewrite.Instruction, source, cancel)).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            // Never stuck on Transcribing, as a Dictation's stop guarantees.
            SimpleFileLogger.LogError("SavedRewrite", ex);
            if (ReferenceEquals(_active, dictation))
            {
                _active = null;
                ReturnToRest();
            }
        }
        finally
        {
            await ReleaseRewriteSourceAsync(dictation).ConfigureAwait(true);
        }
    }
}
