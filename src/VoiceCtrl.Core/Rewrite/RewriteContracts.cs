namespace VoiceCtrl.Core.Rewrite;

/// <summary>How a rewrite ended, short of an exception. The words for each are the Overlay page's.</summary>
public enum RewriteOutcomeKind
{
    /// <summary><see cref="RewriteOutcome.Text"/> replaces the source.</summary>
    Rewritten,

    /// <summary>Nothing intelligible was said: there is no instruction to follow.</summary>
    NoInstruction,

    /// <summary>Offline, and the local language model is not on disk.</summary>
    NeedsLanguageModel,

    /// <summary>The model timed out or answered with something that is not an edit of the text.
    /// The source stays as it was.</summary>
    CouldNotRewrite,
}

public sealed record RewriteOutcome(RewriteOutcomeKind Kind, string? Text = null)
{
    public static RewriteOutcome Rewritten(string text) => new(RewriteOutcomeKind.Rewritten, text);

    public static readonly RewriteOutcome NoInstruction = new(RewriteOutcomeKind.NoInstruction);
    public static readonly RewriteOutcome NeedsLanguageModel = new(RewriteOutcomeKind.NeedsLanguageModel);
    public static readonly RewriteOutcome CouldNotRewrite = new(RewriteOutcomeKind.CouldNotRewrite);
}

/// <summary>
/// Applies a spoken instruction ("make this shorter", "turn this into bullets", "translate to
/// Dutch") to a text: Gemini Online, the local language model Offline. A rewrite is meant to change
/// words, so unlike Smart cleanup it has no word guard; what bounds it is the user's own view of the
/// result, the kept Original, and the app's undo.
/// </summary>
public interface IRewriteClient
{
    /// <summary>Hears <paramref name="instructionAudio"/> (a WAV clip) and applies it to
    /// <paramref name="source"/>. <paramref name="heard"/> is the instruction's words when
    /// <see cref="HearAsync"/> already wrote them down, so the speech model need not run twice.
    /// Throws what the transcription clients throw for a network or service failure.</summary>
    Task<RewriteOutcome> RewriteAsync(byte[] instructionAudio, string source, CancellationToken cancellationToken, string? heard = null);

    /// <summary>The instruction's words alone, nothing applied: for an instruction that may ask for
    /// a new email rather than an edit (ticket 57). Null when there was no speech. Throws as
    /// <see cref="RewriteAsync"/> does.</summary>
    Task<string?> HearAsync(byte[] instructionAudio, CancellationToken cancellationToken);

    /// <summary>Applies a written <paramref name="instruction"/>, a Saved rewrite's, to
    /// <paramref name="source"/>: nothing to hear (4.1 · 19). Throws as <see cref="RewriteAsync"/> does.</summary>
    Task<RewriteOutcome> ApplyAsync(string instruction, string source, CancellationToken cancellationToken);

    /// <summary>Best-effort warm-up while the user is still speaking: connection or model load.
    /// Never throws.</summary>
    Task PrewarmAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Best-effort, while the user is still speaking: the local model reads
    /// <paramref name="source"/> ahead of the instruction (4.1 · 88). Online has nothing to read.</summary>
    Task ReadAheadAsync(string source, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The focused app's selection, read and re-made the only way every app allows: through
/// the clipboard and the keyboard.</summary>
public interface ISelectionAccess
{
    /// <summary>The text selected in the focused app, or null when nothing is selected (or the app
    /// can't be read, e.g. it runs elevated). The clipboard is put back as it was.</summary>
    Task<string?> CopySelectionAsync(CancellationToken cancellationToken);

    /// <summary>Waits until Ctrl, Shift, Alt and Win are up, so the keys sent next mean what they
    /// say: at once while a Rewrite hold has lifted them (4.1 · 84), otherwise at its release.
    /// False when one stays down for minutes.</summary>
    Task<bool> WaitForKeysUpAsync(CancellationToken cancellationToken);

    /// <summary>Finds <paramref name="text"/>, the last Dictation, just before the caret in the window
    /// it was pasted into, and makes it ready to be replaced (4.1 · 84): selected, or in a command
    /// line, where nothing can be selected, left to <see cref="EraseInTerminalAsync"/> just before the
    /// paste. <see cref="PrecedingText.NotThere"/>, with the caret where it was, when it is not there
    /// (the user moved on, or is in another window).</summary>
    Task<PrecedingText> SelectPrecedingAsync(string text, CancellationToken cancellationToken);

    /// <summary>True when what <see cref="SelectPrecedingAsync"/> selected is still selected, so the
    /// paste replaces it and nothing else.</summary>
    Task<bool> IsStillSelectedAsync(CancellationToken cancellationToken);

    /// <summary>In a command line: erases the last Dictation found by <see cref="SelectPrecedingAsync"/>
    /// if it is still just before the cursor. False when it is not, and nothing is erased.</summary>
    Task<bool> EraseInTerminalAsync(CancellationToken cancellationToken);

    /// <summary>Puts the caret back where it was after what <see cref="SelectPrecedingAsync"/>
    /// selected, when the rewrite did not replace it. Never throws.</summary>
    Task UnselectAsync();
}

/// <summary>Where the last Dictation is, for a rewrite with nothing selected (4.1 · 84).</summary>
public enum PrecedingText
{
    /// <summary>Not just before the caret, or in another window: nothing is replaced.</summary>
    NotThere,

    /// <summary>Selected in the app, ready for the paste to replace it.</summary>
    Selected,

    /// <summary>Just before a command line's cursor, to be erased right before the paste.</summary>
    InTerminal,
}
