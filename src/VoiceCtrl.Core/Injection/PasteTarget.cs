namespace VoiceCtrl.Core.Injection;

/// <summary>
/// Where a Dictation began (CONTEXT: Paste target): the window and, with Paste where I started
/// on, the text box that had the cursor. The engine only carries it around; what it records and
/// how it is compared is the <see cref="IPasteTargets"/> implementation's business.
/// </summary>
public sealed class PasteTarget
{
    /// <summary>The start window's app as the pill names it ("Slack"), or null when unreadable.</summary>
    public string? AppName { get; init; }

    /// <summary>The implementation's own record of the window and the box.</summary>
    public object? Record { get; init; }
}

/// <summary>Where the cursor is now, measured against a <see cref="PasteTarget"/>.</summary>
public enum PasteTargetCheck
{
    /// <summary>The cursor is in the start box (or, when the box couldn't be read at the start, the
    /// start window is in front): paste as usual.</summary>
    InTheBox,

    /// <summary>The user is somewhere else; the start box is still there.</summary>
    Elsewhere,

    /// <summary>The start window was closed or the box removed: nothing can go there any more.</summary>
    Gone,
}

/// <summary>Paste where I started (ticket 08, VED-92): records the start box and finds it again.</summary>
public interface IPasteTargets
{
    /// <summary>
    /// Notes the window in front now, at a Dictation's start. Per-app reads (App kind, Style, the
    /// email check) use this window from now until the next capture, so a Dictation is formatted
    /// for the app it began in even if the user moves on. With <paramref name="recordBox"/> the
    /// focused text box is recorded too, in the background. Never throws.
    /// </summary>
    PasteTarget Capture(bool recordBox);

    /// <summary>Where the cursor is now. Never throws; a read that fails or runs out of time is
    /// <see cref="PasteTargetCheck.Elsewhere"/>, so nothing is pasted on a guess. With
    /// <paramref name="exactBox"/> (a rewrite), only the very box counts: a chat app's message box
    /// in another chat is elsewhere.</summary>
    Task<PasteTargetCheck> CheckAsync(PasteTarget target, bool exactBox = false);

    /// <summary>Puts <paramref name="text"/> at the start box's caret without touching the focus.
    /// Only old-style plain text boxes allow it; false (and nothing changed) for every other box.</summary>
    Task<bool> TryInsertInBackgroundAsync(PasteTarget target, string text);
}
